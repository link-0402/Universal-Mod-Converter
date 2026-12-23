using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public sealed partial class AnimationConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>Placements for a provider's own race, which make a group more than its followers.</summary>
        private int _ownPlacements;

        /// <summary>
        /// Gives every race the animation is written for a single-select group of its own, with an
        /// option per destination, in the order given (slot order), that places the race's file
        /// there, renamed for it, after an empty "-" that places it nowhere, which every group
        /// starts on. The groups outrank the mod's other groups, so the chosen slot wins over
        /// anything else the mod has there. A race goes where it loads the file (see
        /// <see cref="CopyPath"/>), so one that loads a file another race's group holds, the lender's or
        /// an earlier borrower's, follows that group for that file. In every output mode an idle leaves the
        /// containers it was in for the groups (see <see cref="Keeps"/>): its own files become
        /// the option for its own slot, so choosing a slot is all that decides where it plays.
        /// One group holds one file per game path, so where options of the mod each have their
        /// own version, the chosen one is used and the others are left out. Swaps to several emotes
        /// (<see cref="AnimationConversionRequest.ChoosesEmote"/>) make one group for every race
        /// instead, whose options each hold all races' files (see <see cref="PlaceForEveryRace"/>).
        /// Every option also holds what its files load from the options they were taken from (see
        /// <see cref="AddOptionCompanions"/>).
        /// </summary>
        private void PlanSlotGroups(List<Provider> sources)
        {
            var chosen = OneSourcePerPath(sources);
            if (_plan.HasBlockers) return;
            var left = sources.Where(p => p.RetargetedFrom == null && !chosen.Any(c => c.Path.GamePath == p.Path.GamePath &&
                    string.Equals(GamePath.NormalizeLocal(c.Local), GamePath.NormalizeLocal(p.Local), StringComparison.Ordinal)))
                .Select(p => $"'{p.Container.Label}'")
                .Distinct()
                .ToList();
            if (left.Count > 0)
                Warn("versions_left_out", $"{string.Join(", ", left)} {(left.Count == 1 ? "has its" : "have their")} own version " +
                                          "of this animation, which is left out: the option groups hold the one chosen under " +
                                          "\"Take it from\".");

            var priority = ModGroupBuilder.TopPriority(Result) + 1;
            var directs = DirectDestinations(chosen);
            if (_request.ChoosesEmote)
            {
                var name = NewGroupName(_request.SlotGroupName!);
                var options = new JsonArray { ModGroupBuilder.OffOption() };
                var ownBefore = _ownPlacements;
                var byRace = chosen.OrderBy(p => p.Path.Race).ToList();
                foreach (var variant in Variants)
                {
                    _destinationLabel = variant.Label;
                    var files = new JsonObject();
                    PlaceForEveryRace(byRace, new OptionFill(variant, files, $"{name} / {variant.Label}", directs));
                    if (files.Count > 0) options.Add(ModGroupBuilder.Option(variant.Label, string.Empty, files));
                }
                if (options.Count == 1) return;
                AddOptionCompanions(byRace, TakenFrom(byRace), options, name, moves: !Keeps);
                _plan.Changes.Add(ModGroupBuilder.Add(Result, name,
                    "Choose the emote this animation plays as. Created by Universal Mod Converter.", priority, "Single", 0, options));
                if (_ownPlacements == ownBefore) _followerChanges++; // a group of followers only
                return;
            }
            var ownFiles = DirectDestinations(chosen, ownOnly: true);
            var borrowedBy = new Dictionary<string, ushort>(StringComparer.Ordinal);
            foreach (var race in chosen.Select(p => p.Path.Race).Distinct().Order())
            {
                var name = NewGroupName($"{_request.SlotGroupName} ({RaceNames.Name(race)})");
                var options = new JsonArray { ModGroupBuilder.OffOption() };
                var ownBefore = _ownPlacements;
                foreach (var variant in Variants)
                {
                    _destinationLabel = variant.Label;
                    var files = new JsonObject();
                    var fill = new OptionFill(variant, files, $"{name} / {variant.Label}", directs)
                        { OwnFiles = ownFiles, BorrowedBy = borrowedBy };
                    foreach (var provider in chosen.Where(p => p.Path.Race == race))
                    {
                        PlaceOwn(provider, fill);
                        PlaceFollowers(provider, fill);
                    }
                    if (files.Count > 0) options.Add(ModGroupBuilder.Option(variant.Label, string.Empty, files));
                }
                if (options.Count == 1) continue;
                var ofRace = chosen.Where(p => p.Path.Race == race).ToList();
                AddOptionCompanions(ofRace, TakenFrom(ofRace), options, name, moves: !Keeps);
                _plan.Changes.Add(ModGroupBuilder.Add(Result, name,
                    $"Choose the slot {RaceNames.Name(race)} plays this animation in. Created by Universal Mod Converter.",
                    priority, "Single", 0, options));
                if (_ownPlacements == ownBefore) _followerChanges++; // a group of followers only
            }
        }

        /// <summary>
        /// Fills an option of a group that every race shares with the files of <paramref name="providers"/>
        /// (in race order): every race's own files first, then the files races borrow
        /// from another race, then the races that followed a file; the first file to reach a game path
        /// keeps it. A race leaves a file it borrows only to a file already placed there, the lender's
        /// own or an earlier borrower's, so the option never leaves it to a race that placed nothing there.
        /// </summary>
        private void PlaceForEveryRace(List<Provider> providers, OptionFill fill)
        {
            foreach (var provider in providers) PlaceOwn(provider, fill, borrowed: false);
            foreach (var provider in providers) PlaceOwn(provider, fill, own: false);
            foreach (var provider in providers) PlaceFollowers(provider, fill);
        }

        /// <summary>
        /// An option being filled: its <paramref name="Files"/>, for the destinations of <paramref name="Variant"/>.
        /// </summary>
        /// <param name="Name">What the preview calls the option.</param>
        /// <param name="Directs">
        /// The files some race's own request plays, which the races that followed a file leave to that race. With
        /// versions, only those of this option's version: a file only another version's own race plays stays
        /// with the followers here.
        /// </param>
        private sealed record OptionFill(AnimationSwapVariant Variant, JsonObject Files, string Name, ISet<string> Directs)
        {
            /// <summary>
            /// With a group per race, the files the races' own groups hold. Null for an option every race
            /// shares, which has no groups of other races to defer to.
            /// </summary>
            public ISet<string>? OwnFiles { get; init; }

            /// <summary>
            /// The race that placed each file that is not its own: in this option, or with a group per race,
            /// in any of the groups.
            /// </summary>
            public Dictionary<string, ushort> BorrowedBy { get; init; } = new(StringComparer.Ordinal);

            /// <summary>
            /// When given, the destination each game path was first placed for: two destinations that share a
            /// file would be two groups fighting over it, so the second leaves it to the first.
            /// </summary>
            public Dictionary<string, string>? Claimed { get; init; }

            /// <summary>Whether a file that cannot be renamed is left out with a warning, instead of blocking the plan.</summary>
            public bool SkipFailed { get; init; }
        }

        /// <summary>
        /// Places <paramref name="provider"/>'s file, renamed, at every destination it has in the option. A race
        /// goes where it loads the file: its <paramref name="own"/>, or one <paramref name="borrowed"/> from
        /// another race, unless that file is covered already (see <see cref="CoveredBy"/>).
        /// </summary>
        private void PlaceOwn(Provider provider, OptionFill fill, bool own = true, bool borrowed = true)
        {
            var (variant, race) = (fill.Variant, provider.Path.Race);
            if (!variant.Locations.ContainsKey(provider.Path.Location))
            {
                Warn("unpaired", Unpaired(variant, provider));
                return;
            }
            foreach (var location in variant.Destinations(provider.Path.Location))
            {
                if (FromLocation(race, location) is not { } asked) continue;
                var destination = Loaded(asked);
                if (destination.Race == race ? !own : !borrowed) continue;
                var leavesMod = _request.Mode.EditsSourceMod() && !Keeps && !GroupsOwnSlot && !_request.EveryVersion && !GoesSomewhere(provider);
                if (!GameHas(destination, variant.Label, provider,
                        leavesMod ? "is removed from the mod with the rest." : "is left out there.")) continue;
                if (IsMoved(asked, destination)) continue;
                if (destination.Race != race)
                {
                    var holder = CoveredBy(fill, destination, race);
                    NoteBorrowed($"{RaceNames.Name(race)} plays the {RaceNames.Name(destination.Race)} file for {destination.Key}, so " +
                                 (holder is not { } other ? "its option there changes that file."
                                     : fill.OwnFiles == null ? $"the {RaceNames.Name(other)} files in the same option cover it."
                                     : $"it follows the {RaceNames.Name(other)} group there."));
                    if (holder != null) continue;
                }
                Place(provider, fill, destination, follower: false);
            }
        }

        /// <summary>Whether the game has a file for <paramref name="provider"/>'s race at any destination of the swap.</summary>
        private bool GoesSomewhere(Provider provider)
            => Variants.SelectMany(v => v.Destinations(provider.Path.Location)).Any(location =>
                FromLocation(provider.Path.Race, location) is { } asked && Loaded(asked) is var path &&
                (path.IsFacial || Game(path.GamePath) != null));

        /// <summary>
        /// The race whose placement covers <paramref name="destination"/>, a file of another race that
        /// <paramref name="race"/> plays, or null when it is this race's to place, which is remembered. In an option
        /// every race shares, that is whoever placed a file there: every race's own files are placed before any
        /// borrowed one. With a group per race, it is the lender where its own group holds the file, or else the
        /// first race to come for it.
        /// </summary>
        private static ushort? CoveredBy(OptionFill fill, PapPath destination, ushort race)
        {
            var path = destination.GamePath;
            ushort? holder =
                fill.OwnFiles == null ? fill.Files.ContainsKey(path) ? fill.BorrowedBy.GetValueOrDefault(path, destination.Race) : null
                : fill.OwnFiles.Contains(path) ? destination.Race
                : fill.BorrowedBy.TryGetValue(path, out var first) && first != race ? first : null;
            if (holder == null) fill.BorrowedBy[path] = race;
            return holder;
        }

        /// <summary>
        /// The races that played the provider's file at the source go along to the file each plays
        /// at the destination (see <see cref="FollowerDestinations"/>), in the same option, so
        /// a race's own group chooses for them too. A file some race's own request plays is left to that
        /// race (see <see cref="OptionFill.Directs"/>), one another race's group has to that group, and a file
        /// the mod had before the swap stays. In an option every race shares, the first follower to
        /// reach a file keeps it.
        /// </summary>
        private void PlaceFollowers(Provider provider, OptionFill fill)
        {
            foreach (var location in fill.Variant.Destinations(provider.Path.Location))
            {
                if (FromLocation(provider.Path.Race, location) is not { } own) continue;
                foreach (var (destination, races) in FollowerDestinations(provider, own))
                {
                    if (fill.Directs.Contains(destination.GamePath) || fill.Files.ContainsKey(destination.GamePath) ||
                        KeepsModsOwn(provider, destination, races)) continue;
                    if (CoveredBy(fill, destination, provider.Path.Race) is { } holder)
                    {
                        NoteFollowed($"{string.Join(", ", races.Select(RaceNames.Name))} played the {RaceNames.Name(provider.Path.Race)} file for " +
                                     $"{provider.Path.Key} and play the {RaceNames.Name(destination.Race)} file for {destination.Key}, so they " +
                                     $"follow the {RaceNames.Name(holder)} group there.");
                        continue;
                    }
                    if (Place(provider, fill, destination, follower: true)) NoteFollowers(provider, destination, races);
                }
            }
        }

        /// <summary>
        /// Puts <paramref name="provider"/>'s file, renamed for <paramref name="destination"/>, into the option; false when it
        /// is left to another destination (see <see cref="OptionFill.Claimed"/>) or cannot be renamed.
        /// </summary>
        private bool Place(Provider provider, OptionFill fill, PapPath destination, bool follower)
        {
            var label = fill.Variant.Label;
            if (fill.Claimed is { } claimed && !claimed.TryAdd(destination.GamePath, label) &&
                claimed[destination.GamePath] is var first && first != label)
            {
                Warn("shared_destination", $"{label} plays the same {destination.Key} as {first}, " +
                                           $"so it is left to the {first} group, which chooses it for both.");
                return false;
            }
            if (SwapContent(provider, destination, fill.SkipFailed, follower) is not { } local) return false;
            // Only the provider's own race placed takes its version out of its option.
            if (follower) _followerChanges++;
            else
            {
                _ownPlacements++;
                _placedVersions.Add((provider.Container.Address, GamePath.Normalize(provider.Key)));
            }
            fill.Files[destination.GamePath] = GamePath.ToLocal(local);
            _plan.Changes.Add(new PlanChange(provider.RetargetedFrom == null ? "Option" : "Retarget",
                fill.Name, GamePath.Normalize(provider.Key), destination.GamePath));
            return true;
        }

        /// <summary>
        /// Every file some provider's own race plays at a destination of the swap: the races that only
        /// followed a file there leave it to that race (see <see cref="PlaceFollowers"/>). With
        /// <paramref name="ownOnly"/>, without the files a race borrows from another.
        /// </summary>
        private HashSet<string> DirectDestinations(IEnumerable<Provider> providers, bool ownOnly = false)
        {
            var directs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var provider in providers)
            foreach (var variant in Variants)
            foreach (var location in variant.Destinations(provider.Path.Location))
                if (PapPath.TryAt(provider.Path.Race, location, out var own) &&
                    Loaded(own) is var loaded && (!ownOnly || loaded.GamePath == own.GamePath))
                    directs.Add(loaded.GamePath);
            return directs;
        }

        /// <summary>
        /// The containers the options of slot groups or of an expression take <paramref name="files"/> from, the chosen one
        /// (see <see cref="AnimationConversionRequest.SourceContainer"/>) first. Default is none of
        /// them, nor is an option whose animation another container holds as well, unless chosen:
        /// such options choose what goes with one animation, and go on doing so.
        /// </summary>
        private List<ModContainer> TakenFrom(List<Provider> files)
            => files.Where(p => !p.Container.Address.IsDefault &&
                                (p.Container.Address == _request.SourceContainer ||
                                 !_providers.Any(o => o.Container != p.Container && GamePath.Normalize(o.Key) == GamePath.Normalize(p.Key) &&
                                                      GamePath.NormalizeLocal(o.Local) == GamePath.NormalizeLocal(p.Local))))
                .Select(p => p.Container).Distinct()
                .OrderByDescending(c => c.Address == _request.SourceContainer).ToList();

        /// <summary>
        /// One provider per game path, for an option group, whose options hold one file per game
        /// path. Where the mod fills a location with a different file in each of several
        /// containers, the chosen container's version is used; without a choice the plan asks for one.
        /// A location the chosen container does not fill takes the version of its group: a mod
        /// that has an option per race in each of several groups has no option holding every
        /// race, so the option chosen stands for its group. Default's version comes before that of
        /// a group whose options exclude each other: it is the one that plays with the chosen option on.
        /// </summary>
        private List<Provider> OneSourcePerPath(List<Provider> providers)
        {
            static bool OneFile(IEnumerable<Provider> candidates)
                => candidates.Select(p => GamePath.NormalizeLocal(p.Local)).Distinct(StringComparer.Ordinal).Count() == 1;

            var sources = new List<Provider>();
            foreach (var same in providers.GroupBy(p => p.Path.GamePath))
            {
                if (OneFile(same))
                {
                    sources.Add(same.FirstOrDefault(p => p.Container.Address == _request.SourceContainer) ?? same.First());
                    continue;
                }
                if (same.FirstOrDefault(p => p.Container.Address == _request.SourceContainer) is { } chosen)
                {
                    sources.Add(chosen);
                    continue;
                }
                var inGroup = same.Where(p => !p.Container.Address.IsDefault && p.Container.Address.Group == _request.SourceContainer?.Group).ToList();
                var chosenGroup = _request.SourceContainer is { IsDefault: false } address ? _mod.Groups.ElementAtOrDefault(address.Group) : null;
                if (chosenGroup != null && (inGroup.Count == 0 || !chosenGroup.IsMulti) &&
                    same.FirstOrDefault(p => p.Container.Address.IsDefault) is { } byDefault)
                {
                    sources.Add(byDefault);
                    continue;
                }
                if (OneFile(inGroup))
                {
                    sources.Add(inGroup[0]);
                    continue;
                }
                Block("several_sources", $"{string.Join(", ", same.Select(p => $"'{p.Container.Label}'").Distinct())} each have " +
                                         $"their own {same.Key}, and one option group can hold only one of them. " +
                                         "Choose which one it uses under \"Take it from\".");
            }
            return sources;
        }
    }
}
