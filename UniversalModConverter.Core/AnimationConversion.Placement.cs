namespace UniversalModConverter.Core;

public sealed partial class AnimationConversionPlanner
{
    private sealed partial class Session
    {
        private readonly HashSet<string> _borrowNotes = new(StringComparer.Ordinal);
        private PapLoadTable? _loadTable;
        private bool _loadTableRead;

        /// <summary>
        /// Places the animation at one destination, renamed for it, in the containers it comes from.
        /// The races that played a file at the source go along to the file each plays at the
        /// destination (see <see cref="FollowerDestinations"/>), after every race's own placement,
        /// which they never replace, in their own container or in one it would win over, nor a file
        /// the mod already has there.
        /// </summary>
        private void PlanDestination(AnimationSwapVariant variant, List<Provider> sources)
        {
            _destinationLabel = variant.Label;
            var placements = new List<(Provider Provider, PapPath Own)>();
            foreach (var provider in sources)
            {
                if (!variant.Locations.ContainsKey(provider.Path.Location))
                {
                    // Said once for every race: the message names the part, not the race.
                    Warn("unpaired", Unpaired(variant, provider));
                    continue;
                }
                foreach (var destinationLocation in variant.Destinations(provider.Path.Location))
                    if (FromLocation(provider.Path.Race, destinationLocation) is { } own)
                        placements.Add((provider, own));
            }

            // Races that load their own file first: a race borrowing that file then finds it taken.
            var placed = new List<(string GamePath, ModContainer Container)>();
            foreach (var (provider, own) in placements.OrderBy(p => Loaded(p.Own).GamePath != p.Own.GamePath))
            {
                var destination = Loaded(own);
                if (!GameHas(destination, variant.Label, provider, _request.Mode.IsNewMod() ? "is left out there."
                        : Keeps ? "stays where it is." : "is removed from the mod with the rest.")) continue;
                if (CopyPath(provider, own) == null) continue;
                if (PlaceSwapped(provider, destination)) placed.Add((destination.GamePath, provider.Container));
            }

            // Then the races that followed a file at the source, in race order: the first file to
            // reach a destination keeps it.
            var followed = new Dictionary<(ContainerAddress Container, string GamePath), Provider>();
            foreach (var (provider, own) in placements.OrderBy(p => p.Provider.Path.Race))
            foreach (var (destination, races) in FollowerDestinations(provider, own))
            {
                var place = (provider.Container.Address, destination.GamePath);
                if (followed.TryGetValue(place, out var first))
                {
                    if (first != provider)
                        Warn("shared_follower", $"{provider.Container.Label}: races that played this mod's {RaceNames.Name(first.Path.Race)} " +
                                                $"{first.Path.Key} and races that played its {RaceNames.Name(provider.Path.Race)} {provider.Path.Key} " +
                                                $"both play the {RaceNames.Name(destination.Race)} file for {destination.Key}, which gets the " +
                                                $"{RaceNames.Name(first.Path.Race)} one.");
                    continue;
                }
                // A race's own placement, or a file the mod already has there, stays.
                if (KeepsModsOwn(provider, destination, races) ||
                    Result.GetContainer(provider.Container.Address).Files is { } files && GamePath.FindKey(files, destination.GamePath) != null) continue;
                // So does one in a container this one would win over. Where it would not, the race's own plays anyway,
                // and where the other is off (another version's option), the followers keep theirs.
                if (placed.FirstOrDefault(p => p.GamePath == destination.GamePath && Outranks(provider.Container, p.Container)).Container is { } holder)
                {
                    NoteStays(provider, destination, races, $"'{holder.Label}' has another race's own animation");
                    continue;
                }
                if (!PlaceSwapped(provider, destination, follower: true)) continue;
                followed[place] = provider;
                NoteFollowers(provider, destination, races);
            }
        }

        /// <summary>
        /// Whether some container of the mod already had a file at a follower's
        /// <paramref name="destination"/> before the swap: it stays, whatever option would outrank it, which is said.
        /// </summary>
        private bool KeepsModsOwn(Provider provider, PapPath destination, List<ushort> races)
        {
            if (!_mapped.Contains(destination.GamePath)) return false;
            NoteStays(provider, destination, races, "the mod has its own file");
            return true;
        }

        /// <summary>Says why races that followed <paramref name="provider"/>'s file do not get it at <paramref name="destination"/>.</summary>
        private void NoteStays(Provider provider, PapPath destination, List<ushort> races, string what)
            => NoteFollowed($"{string.Join(", ", races.Select(RaceNames.Name))} played the {RaceNames.Name(provider.Path.Race)} file for " +
                            $"{provider.Path.Key} and play the {RaceNames.Name(destination.Race)} file for {destination.Key}, where {what}, " +
                            "which stays.");

        /// <summary>Maps <paramref name="destination"/> to the provider's file, renamed for it, in the provider's container.</summary>
        private bool PlaceSwapped(Provider provider, PapPath destination, bool follower = false)
        {
            if (SwapContent(provider, destination, follower: follower) is not { } local) return false;
            // Two target races may load the same file.
            if (provider.RetargetedFrom != null && !_targetFiles.Add((provider.Container.Address, destination.GamePath))) return false;
            if (follower) _followerChanges++;

            var container = Result.GetContainer(provider.Container.Address);
            MapFile(container, destination.GamePath, local, warn: !_sources.Contains(destination.Location));
            _plan.Changes.Add(new PlanChange(provider.RetargetedFrom == null ? "Game path" : "Retarget", container.Label,
                GamePath.Normalize(provider.Key), destination.GamePath));
            return true;
        }

        /// <summary>
        /// Where the races that played <paramref name="provider"/>'s file at the source, besides its own
        /// race, play <paramref name="own"/>'s location (the provider's own request there), each with
        /// the races that play it. At the source the load table sends many races to one race's file;
        /// at the destination it may send them to several, and each gets the animation. Left out: the
        /// file the provider's own race plays, a file the game does not have, and one in another
        /// folder (see <see cref="IsMoved"/>). A target race of a retarget and a face have none.
        /// </summary>
        private List<(PapPath Destination, List<ushort> Races)> FollowerDestinations(Provider provider, PapPath own)
        {
            var found = new List<(PapPath Destination, List<ushort> Races)>();
            if (provider.RetargetedFrom != null || provider.Path.IsFacial || LoadTable == null) return found;
            var direct = Loaded(own).GamePath;
            foreach (var race in GenderRaces.Playable)
            {
                if (race == provider.Path.Race || Loaded(provider.Path.WithRace(race)).GamePath != provider.Path.GamePath) continue;
                var request = own.WithRace(race);
                var destination = Loaded(request);
                if (destination.GamePath == direct || Game(destination.GamePath) == null) continue;
                if (found.FindIndex(f => f.Destination.GamePath == destination.GamePath) is var index and >= 0)
                {
                    found[index].Races.Add(race);
                    continue;
                }
                if (IsMoved(request, destination)) continue;
                found.Add((destination, [race]));
            }
            return found;
        }

        /// <summary>
        /// Says which races followed <paramref name="provider"/>'s file to <paramref name="destination"/>,
        /// and which races play that file without having played the provider's: they get it too.
        /// </summary>
        private void NoteFollowers(Provider provider, PapPath destination, List<ushort> races)
        {
            string Names(IEnumerable<ushort> list) => string.Join(", ", list.OrderBy(r => r != destination.Race).ThenBy(r => r).Select(RaceNames.Name));
            NoteFollowed($"{Names(races)} played the {RaceNames.Name(provider.Path.Race)} file for {provider.Path.Key}, " +
                         $"so it also goes to the {RaceNames.Name(destination.Race)} file for {destination.Key}.");
            var others = GenderRaces.Playable.Where(r => r != provider.Path.Race && !races.Contains(r) &&
                                                         Loaded(destination.WithRace(r)).GamePath == destination.GamePath).ToList();
            if (others.Count > 0)
                NoteFollowed($"{Names(others)} play the {RaceNames.Name(destination.Race)} file for {destination.Key} as well, though they " +
                             $"did not play the {RaceNames.Name(provider.Path.Race)} file for {provider.Path.Key}, so they get this animation there too.");
        }

        private void NoteFollowed(string message)
        {
            if (_borrowNotes.Add(message)) Note("followed_file", message);
        }

        private readonly HashSet<string> _noRaceFile = new(StringComparer.Ordinal);

        /// <summary>
        /// Whether the game has a body animation of its own at <paramref name="destination"/>. It asks
        /// for a race's own file only where it has one; a race without one plays the file of a race it
        /// borrows from, so a file written for it would never load, and none is. Reported once per
        /// destination, with what becomes of the source's file (<paramref name="outcome"/>). Face packs
        /// are placed either way (see <see cref="RenameFace"/>).
        /// </summary>
        private bool GameHas(PapPath destination, string label, Provider provider, string outcome)
        {
            if (destination.IsFacial || Game(destination.GamePath) != null) return true;
            if (!_noRaceFile.Add($"{provider.Path.Race}:{destination.GamePath}")) return false;
            if (LoadTable != null)
                Warn("no_race_file", $"The game has no {label} animation for {RaceNames.Describe(provider.Path.Race)} " +
                                     $"({destination.Key}), so nothing is written there for it" +
                                     (provider.RetargetedFrom == null ? $"; this mod's {provider.Path.Key} for it {outcome}" : "."));
            else
                Warn("no_race_file",
                    $"{RaceNames.Describe(destination.Race)} has no {label} animation of its own ({destination.Key}) in the game " +
                    "and plays the one of a race it inherits from, so nothing is written there for it" +
                    (provider.RetargetedFrom == null ? $"; this mod's {provider.Path.Key} for it {outcome}" : "."));
            return false;
        }

        /// <summary>The game's load table, read once. Without one, every race is taken to load its own path.</summary>
        private PapLoadTable? LoadTable
        {
            get
            {
                if (_loadTableRead) return _loadTable;
                _loadTableRead = true;
                _loadTable = PapLoadTable.TryRead(_owner._game, out var problem);
                if (problem != null)
                    Warn("load_table_unreadable", "The game's animation load table cannot be read, so every race's animation is written " +
                                                  $"at its own path, where a race that borrows another's never loads it. ({problem})");
                return _loadTable;
            }
        }

        /// <summary>The file the game loads when <paramref name="path"/>'s race asks for it.</summary>
        private PapPath Loaded(PapPath path) => LoadTable?.Resolve(path) ?? path;

        /// <summary>
        /// Where a race's file for <paramref name="own"/>, the race's own path, goes: the file the race
        /// loads. The game never asks for a borrowing race's own path, so its file goes to the lender's
        /// and changes that file for every race that loads it. A swap's file goes there as it is, and
        /// a target race's copy built for the lender. Null when it needs none there, which is reported:
        /// the source's own file stays there, or the mod has another file of its own there for a race
        /// that was not chosen, or the file is in another folder (see <see cref="IsMoved"/>).
        /// </summary>
        private PapPath? CopyPath(Provider provider, PapPath own)
        {
            var loaded = Loaded(own);
            if (loaded.GamePath == own.GamePath) return own;
            if (IsMoved(own, loaded)) return null;
            var address = provider.Container.Address;
            var retargeted = provider.RetargetedFrom != null;
            if (retargeted && _targetFiles.Contains((address, loaded.GamePath))) return loaded;

            var (race, lender) = (RaceNames.Name(own.Race), RaceNames.Name(loaded.Race));
            var isSource = provider.RetargetedFrom is { } from && loaded.GamePath == provider.Path.WithRace(from).GamePath;
            // A new mod holds the source's file only if the source race comes along. Converting in
            // place it stays for the race that plays it, unless it has to be given a face.
            if (isSource && (SourceRaceStays || _request.Mode.EditsSourceMod() && _request.Expression == null))
            {
                _lentFiles.Add((address, loaded.GamePath));
                NoteBorrowed($"{race} plays the {lender} file for {own.Key}, which is this mod's own, so it needs no copy.");
                return null;
            }
            if (!isSource && (!retargeted || !TargetRaces().Contains(loaded.Race)) &&
                Result.GetContainer(address).Files is { } files && GamePath.FindKey(files, loaded.GamePath) != null)
            {
                NoteBorrowed($"{race} plays the {lender} file for {own.Key}, and the mod has its own there, which stays as it is.");
                return null;
            }
            if (retargeted)
                NoteBorrowed($"{race} plays the {lender} file for {own.Key}, so its animation goes there, built for {lender}.");
            else
            {
                var others = GenderRaces.Playable.Where(r => r != own.Race && Loaded(own.WithRace(r)).GamePath == loaded.GamePath);
                NoteBorrowed($"{race} plays the {lender} file for {own.Key}, so its animation goes there, " +
                             $"where {string.Join(", ", others.Select(RaceNames.Name))} play it too.");
            }
            return loaded;
        }

        /// <summary>
        /// Whether the race loads a file of another set or folder than it asks for, which is common in
        /// the job and weapon folders: that file also plays for other requests, so a copy there could
        /// change another animation, and none is written. Reported.
        /// </summary>
        private bool IsMoved(PapPath own, PapPath loaded)
        {
            if (loaded.Set == own.Set && loaded.Directory == own.Directory) return false;
            var message = $"{RaceNames.Name(own.Race)} plays {loaded.GamePath} for {own.Key}. Another animation may use that file, so nothing is written for it.";
            if (_borrowNotes.Add(message)) Warn("moved_request", message);
            return true;
        }

        private void NoteBorrowed(string message)
        {
            if (_borrowNotes.Add(message)) Note("borrowed_file", message);
        }

        /// <summary>
        /// Reports which other races will play a retargeted file at each of the
        /// <paramref name="locations"/> written, as the load table says. Without one, a race without
        /// its own file plays the one of the first race up its skeleton parents that has one.
        /// </summary>
        private void DescribeInheritance(List<PapPath> locations, List<ushort> targets)
        {
            foreach (var location in locations)
            {
                bool Has(ushort race) => Game(location.WithRace(race).GamePath) != null;
                PapPath Plays(ushort race)
                    => LoadTable != null
                        ? Loaded(location.WithRace(race))
                        : location.WithRace(ResolvingRace(race, Has, _owner._parentRace) ?? race);
                var written = targets.Where(t => LoadTable != null || Has(t)).Select(Plays).DistinctBy(p => p.GamePath)
                    .Where(p => Game(p.GamePath) != null && p.Set == location.Set && p.Directory == location.Directory);
                foreach (var file in written)
                {
                    var users = GenderRaces.Playable.Where(r => !targets.Contains(r) && Plays(r).GamePath == file.GamePath &&
                                                                !(r == file.Race && r == _request.SourceRace && SourceRaceStays)).ToList();
                    if (users.Count > 0)
                        Note("inherited_by",
                            $"{location.Key}: {string.Join(", ", users.Select(RaceNames.Name))} have no animation of their own, " +
                            $"so the game plays the {RaceNames.Name(file.Race)} version for them too.");
                }
            }
        }

        private PapPath? FromLocation(ushort race, string location)
        {
            if (PapPath.TryAt(race, location, out var path)) return path;
            Block("invalid_destination", $"'{location}' is not an animation location.");
            return null;
        }
    }
}
