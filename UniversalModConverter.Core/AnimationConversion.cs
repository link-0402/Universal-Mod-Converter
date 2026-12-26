using System.Collections.Immutable;

namespace UniversalModConverter.Core;

/// <summary>
/// Plans animation swaps and race retargets on the game paths a mod redirects.
/// <para>
/// A swap moves a PAP to another location of the same race. The game finds an animation by
/// its entry name, which the destination's timeline expects to be its own, so the entry and
/// the embedded timeline's motion name are renamed to the destination's, read from the game
/// file. It goes to the file the race loads, which for a race that borrows is the lender's (see
/// <see cref="PapLoadTable"/>), as it is: the game converts it by the race its header names.
/// </para>
/// <para>
/// A retarget rebuilds the PAP's body animations for a skeleton of each target race and writes
/// them to the file that race loads: its own path, or the path of the race it borrows from (see
/// <see cref="PapLoadTable"/>), built for the race in the path as the game's own files are. Every
/// race that loads that file then plays it, converted by the game. The retargeter finds the
/// skeleton the animation was made for among the game's, the mod's own and those of other
/// installed mods, for the race the PAP declares it was made for; the target gets a standard
/// layout (see <see cref="SkeletonMatcher"/>), or the mod's own skeleton when it replaces one.
/// </para>
/// <para>
/// A swap may do both: an idle can go to several slots at once, stay where it is too, and be
/// retargeted on the way, the target races getting it wherever the others do. Its slots can also
/// become the options of an option group per race.
/// </para>
/// </summary>
public sealed partial class AnimationConversionPlanner(
    IGameFileProvider game, Func<ushort, ushort?> parentRace, IAnimationRetargeter? retargeter)
{
    /// <summary>
    /// The option group an expression added to this mod goes into (numbered when the mod already
    /// has one): "-" plays the animation without the face, the other option with it.
    /// </summary>
    public const string ExpressionGroupName = "Facial expression";

    private readonly IGameFileProvider _game = game;
    private readonly Func<ushort, ushort?> _parentRace = parentRace;
    private readonly IAnimationRetargeter? _retargeter = retargeter;

    /// <param name="RetargetedFrom">
    /// Set for a target race of a retarget: the source race, whose file (<paramref name="Key"/>,
    /// <paramref name="Local"/> and <paramref name="FullPath"/> are the source race's) is rebuilt for
    /// the race of the path it goes to when it is first read (see <c>Session.Content</c>).
    /// <paramref name="Path"/> is the target race's own, which may not be where it goes
    /// (see <c>Session.CopyPath</c>).
    /// </param>
    private sealed record Provider(ModContainer Container, string Key, string Local, string FullPath, PapPath Path,
        ushort? RetargetedFrom = null);

    /// <summary>Plans one conversion on its own, finishing the mod definition as it goes.</summary>
    public AnimationConversionPlan Plan(string modDirectory, AnimationConversionRequest request)
    {
        var context = new ModPlanContext(modDirectory, request.Mode);
        var plan = Plan(context, request);
        context.RunFinalizers();
        return plan;
    }

    /// <summary>
    /// Plans one conversion into a shared context. The caller runs the finalizers once every
    /// conversion of the run has been planned.
    /// </summary>
    public AnimationConversionPlan Plan(ModPlanContext context, AnimationConversionRequest request)
    {
        if (context.Mode != request.Mode)
            throw new ArgumentException("The request and the planning context disagree about the output mode.",
                nameof(request));
        return new Session(this, context, request).Run();
    }

    /// <summary>
    /// The race whose animation a race plays for <paramref name="location"/>: the first race up
    /// its skeleton parents that has a file, according to <paramref name="has"/>.
    /// </summary>
    public static ushort? ResolvingRace(ushort race, Func<ushort, bool> has, Func<ushort, ushort?> parentRace)
    {
        var seen = new HashSet<ushort>();
        for (ushort? current = race; current is { } r && seen.Add(r); current = parentRace(r))
            if (has(r)) return r;
        return null;
    }

    private sealed partial class Session
    {
        private readonly AnimationConversionPlanner _owner;
        private readonly ModPlanContext _context;
        private readonly string _root;
        private readonly AnimationConversionRequest _request;
        private readonly PenumbraMod _mod;
        private readonly AnimationConversionPlan _plan;
        private readonly LocalAllocator _locals;
        private readonly HashSet<string> _sources;
        private readonly PlanFiles _files;
        private readonly Dictionary<(string File, string Destination), (string Local, string Hash)> _written = new();

        /// <summary>Where target races' copies were written, per container.</summary>
        private readonly HashSet<(ContainerAddress Container, string GamePath)> _targetFiles = [];

        /// <summary>The source's own files a target race plays, per container, which stay whatever else leaves.</summary>
        private readonly HashSet<(ContainerAddress Container, string GamePath)> _lentFiles = [];

        /// <summary>
        /// Option groups: the mod's own keys, per container, that a race's own placement put into at
        /// least one group. Only version groups read it, to take those versions out of their options.
        /// </summary>
        private readonly HashSet<(ContainerAddress Container, string Key)> _placedVersions = [];

        /// <summary>
        /// A group per version: the keys of the versions whose own group took the emotes as options,
        /// and of Default's files those use, which stay where they are whatever <see cref="_placedVersions"/> holds.
        /// </summary>
        private readonly HashSet<(ContainerAddress Container, string Key)> _stayingVersions = [];

        /// <summary>Game paths some container of the result mapped before the swap: a follower leaves them alone.</summary>
        private HashSet<string> _mapped = new(StringComparer.Ordinal);

        /// <summary>
        /// Changes that write nothing for the destinations: the followers' placements, a version's
        /// option for the emote it was made for, and groups that hold nothing else.
        /// </summary>
        private int _followerChanges;

        /// <summary>Expression timelines a face swap moved away from, for the orphan check.</summary>
        private readonly List<string> _movedTimelines = [];

        /// <summary>Files of the mod's own entries that a conversion replaced, for the orphan check.</summary>
        private readonly List<string> _replacedLocals = [];

        /// <summary>What the current swap is aiming at ("Box"), for messages. Null while retargeting.</summary>
        private string? _destinationLabel;
        private int _races;

        /// <summary>Every file the mod has for the selected animation, whatever becomes of it.</summary>
        private List<Provider> _providers = [];

        public Session(AnimationConversionPlanner owner, ModPlanContext context, AnimationConversionRequest request)
        {
            _owner = owner;
            _context = context;
            _root = context.ModDirectory;
            _request = request;
            _mod = context.Source;
            _plan = new AnimationConversionPlan(request, context.Result);
            _files = new PlanFiles(_root, owner._game, _plan, missingBlocks: true);
            _locals = context.Locals;
            _sources = request.SourceLocations.ToHashSet(StringComparer.Ordinal);
        }

        private PenumbraMod Result => _plan.Result;

        /// <summary>
        /// Where the swap places the animation: in slot groups, every slot it plays in, its own
        /// among them while it stays there; otherwise every destination but its own slot, where
        /// staying is <see cref="AnimationConversionRequest.StaysAtSource"/>'s to say.
        /// </summary>
        private ImmutableArray<AnimationSwapVariant> Variants
            => _variants ??= InSlotGroups
                ? [.. _request.PlayedSlots]
                : [.. (_request.Variants.IsDefault ? [] : _request.Variants).Where(v => !AnimationConversionRequest.IsOwnSlot(v))];

        private ImmutableArray<AnimationSwapVariant>? _variants;

        /// <summary>
        /// Whether the animation's own keys stay: a swap that keeps it, or one that also converts it
        /// where it is. In slot groups that include its own slot (an idle) they never do: they move
        /// into the groups, whatever the mode. A looped emote's own place, or that of an idle going
        /// to another family's slots, is no option of the groups, so its keys stay or go as in any swap.
        /// Every version as an option, a group per emote, keeps them in the mod it edits: the group
        /// they came from still plays each version as the emote it was made for.
        /// </summary>
        private bool Keeps => (_request.KeepOriginal || _request.StaysAtSource ||
                               _request is { EveryVersion: true, GroupPerVersion: false } && _request.Mode.EditsSourceMod()) &&
                              !GroupsOwnSlot;

        /// <summary>Whether the slot groups have an option for the animation's own slot, which its files move into.</summary>
        private bool GroupsOwnSlot => InSlotGroups && Variants.Any(AnimationConversionRequest.IsOwnSlot);

        /// <summary>
        /// Whether the swap goes into option groups, one per race, or one for all of them when it chooses an emote
        /// (see <see cref="AnimationConversionRequest.InSlotGroups"/>).
        /// </summary>
        private bool InSlotGroups => _request.InSlotGroups;

        /// <summary>The races to retarget to, without the source race.</summary>
        private List<ushort> TargetRaces()
            => _request.TargetRaces.IsDefault ? [] : _request.TargetRaces.Where(r => r != _request.SourceRace).Distinct().ToList();

        /// <summary>Retargeting: whether the source race keeps its animation, as the output mode decides.</summary>
        private bool SourceRaceStays => _request.Mode.KeepsSourceRace(_request.IncludeSourceRace, InSlotGroups);

        public AnimationConversionPlan Run()
        {
            var providers = _providers = CollectProviders();
            _races = providers.Select(p => p.Path.Race).Distinct().Count();
            if (providers.Count == 0)
            {
                Block("empty_plan", "This mod does not replace the selected animation" +
                                    (_request.Operation == AnimationOperation.Retarget
                                        ? $" for {RaceNames.Describe(_request.SourceRace)}."
                                        : "."));
                return _plan;
            }

            // A face pack plays on the face skeleton and is itself the face: it can only move, to one place.
            if (providers.Any(p => p.Path.IsFacial) &&
                (_request.Operation != AnimationOperation.Swap || _request.Expression != null || _request.StaysAtSource ||
                 TargetRaces().Count > 0 || Variants.Length > 1 || InSlotGroups || _request.EveryVersion))
            {
                Block("facial_swap_only", "A facial expression can only be swapped to another expression, as a plain replacement.");
                return _plan;
            }

            switch (_request.Operation)
            {
                case AnimationOperation.Swap:     PlanSwap(providers); break;
                case AnimationOperation.Retarget: PlanRetarget(providers); break;
                default:                          PlanExpression(providers); break;
            }
            if (_plan.HasBlockers) return _plan;

            // Additive mode keeps every source key, but a file of the mod's own that a conversion
            // replaced is orphaned in every mode that edits the mod, so all of them clean up the same
            // way. Each conversion of a run checks its own files, once all of them have planned: a
            // file another conversion still uses stays.
            if (_request.Mode.EditsSourceMod())
                _context.AddFinalizer(_ => DeleteOrphans(
                    providers.Select(p => p.Local).Concat(_movedTimelines).Concat(_replacedLocals)));
            else
            {
                AddCompanions();
                _context.AddFinalizerOnce("new-mod", mod =>
                {
                    ModGroupPruning.Prune(mod, _mod, group => _plan.Changes.Add(
                        new PlanChange("Group", group.Name, "option group", "not included (no converted animation)")),
                        _context.KeptGroups(), option => _plan.Changes.Add(
                        new PlanChange("Group", option.Label, "option", "not included (no converted animation)")));
                    mod.Meta.Remove("DefaultPreferredItems");
                    mod.Meta["Identifier"] = Guid.NewGuid().ToString();
                });
                // By ID: undoing another conversion of the run reads every group anew.
                foreach (var (name, wanted) in _numberedNames)
                    if (Result.Groups.FirstOrDefault(g => g.Name == name) is { } added && Json.GetString(added.Node["Id"]) is { } id)
                        _context.AddFinalizer(mod => TakeFreedName(mod, id, name, wanted));
            }
            return _plan;
        }

        /// <summary>New groups that got a number because the mod has a group of the name they wanted.</summary>
        private readonly Dictionary<string, string> _numberedNames = new(StringComparer.Ordinal);

        /// <summary>
        /// The name of a new group: <paramref name="wanted"/>, numbered where the result has a group of
        /// that name. While a new mod is planned, every group of the source mod is still in the result,
        /// so a number may turn out not to be needed (see <see cref="TakeFreedName"/>).
        /// </summary>
        private string NewGroupName(string wanted)
        {
            var name = ModGroupBuilder.UniqueName(Result, wanted);
            if (name == wanted) _numberedNames.Remove(name);
            else _numberedNames[name] = wanted;
            return name;
        }

        /// <summary>
        /// Gives the new group with the ID <paramref name="id"/> the name it wanted, or the lowest number
        /// free, once the groups a new mod has no use for are gone, and corrects the preview's lines.
        /// </summary>
        private void TakeFreedName(PenumbraMod mod, string id, string name, string wanted)
        {
            if (mod.Groups.FirstOrDefault(g => Json.GetString(g.Node["Id"]) == id) is not { } group) return;
            group.Node["Name"] = string.Empty;
            var free = ModGroupBuilder.UniqueName(mod, wanted);
            group.Node["Name"] = free;
            if (free == name) return;

            string Renamed(string scope)
                => scope == name || scope.StartsWith($"{name} / ", StringComparison.Ordinal) ? free + scope[name.Length..] : scope;
            for (var i = 0; i < _plan.Changes.Count; i++) _plan.Changes[i] = _plan.Changes[i] with { Scope = Renamed(_plan.Changes[i].Scope) };
            for (var i = 0; i < _plan.Outputs.Count; i++) _plan.Outputs[i] = _plan.Outputs[i] with { Scope = Renamed(_plan.Outputs[i].Scope) };
        }

        private List<Provider> CollectProviders()
        {
            var providers = new List<Provider>();
            foreach (var container in _mod.Containers)
            {
                foreach (var (key, local) in container.FileEntries())
                {
                    if (!PapPath.TryParse(key, out var path) || !_sources.Contains(path.Location)) continue;
                    if (_request.Operation == AnimationOperation.Retarget && path.Race != _request.SourceRace) continue;
                    var full = _context.Folder.Resolve(GamePath.ToLocal(local));
                    providers.Add(new Provider(container, key, local, full, path));
                }
                foreach (var (key, _) in container.SwapEntries())
                    if (PapPath.TryParse(key, out var swapped) && _sources.Contains(swapped.Location))
                        Warn("file_swap", $"{container.Label}: the file swap for {GamePath.Normalize(key)} is not converted.");
            }
            return providers;
        }

        /// <summary>
        /// Places the animation at every destination, renamed for each, in the containers it
        /// comes from, and where it is when it stays there too. Retargeting on the way, the target
        /// races get the source race's animation rebuilt for them wherever the other races get
        /// theirs, in place of any version of their own the mod has; the source race keeps its
        /// own only where the output mode says so (see <see cref="SourceRaceStays"/>). In slot
        /// groups, every race gets an option per destination instead (see <see cref="PlanSlotGroups"/>).
        /// </summary>
        private void PlanSwap(List<Provider> providers)
        {
            var variants = Variants;
            if (variants.IsEmpty && !_request.StaysAtSource) { Block("no_destination", "Choose where the animation goes."); return; }

            var sources = providers;
            var targets = TargetRaces();
            if (targets.Count > 0)
            {
                var from = providers.Where(p => p.Path.Race == _request.SourceRace).ToList();
                if (from.Count == 0)
                {
                    Block("empty_plan", $"This mod does not replace the selected animation for {RaceNames.Describe(_request.SourceRace)}.");
                    return;
                }
                if (Retargeter() == null) return;
                sources =
                [
                    .. providers.Where(p => !targets.Contains(p.Path.Race) && (SourceRaceStays || p.Path.Race != _request.SourceRace)),
                    .. targets.SelectMany(t => from.Select(p => RetargetedTo(p, t))),
                ];
                _races = sources.Select(p => p.Path.Race).Distinct().Count();
            }

            var planned = _plan.Changes.Count;
            _mapped = Result.Containers.SelectMany(c => c.FileEntries()).Select(e => GamePath.Normalize(e.Key)).ToHashSet(StringComparer.Ordinal);
            if (_request.EveryVersion)
            {
                if (_request.GroupPerVersion) PlanGroupPerVersion(sources, providers);
                else PlanVersionGroups(sources);
            }
            else if (InSlotGroups) PlanSlotGroups(sources);
            else
            {
                if (_request.StaysAtSource) PlanAtSource(sources);
                foreach (var variant in variants) PlanDestination(variant, sources);
            }
            // Every destination may lack a game animation of its own to convert to (a race with no
            // file for the slot): the mod's animation would then go with nothing to take its place.
            // Races that only followed a file there (see FollowerDestinations) do not count, nor do
            // versions kept for the emote they were made for. In place, versions whose own group
            // took the emotes leave nothing.
            var removes = !Keeps && !(_request.EveryVersion && _request.Mode.EditsSourceMod() &&
                                      _placedVersions.All(_stayingVersions.Contains)) ||
                          targets.Count > 0 && !SourceRaceStays;
            if (removes && _plan.Changes.Count - _followerChanges == planned && _lentFiles.Count == 0 && !_plan.HasBlockers)
            {
                Block("nothing_written", "Nothing would be written for the chosen destinations, yet the mod's own animation would " +
                                         "be removed. Choose a destination or race the game has an animation for, or keep the original.");
                return;
            }
            if (providers.Any(p => p.Path.IsFacial)) SwapFaceTimelines(variants[0]);

            if (!Keeps)
                foreach (var provider in providers)
                {
                    // Unpaired parts (a start without a counterpart) leave together with the rest.
                    // A location that is also a destination was just rewritten; leave it. Slot
                    // groups rewrite nothing where it is: they hold all of it, as do version groups.
                    if (!InSlotGroups && !_request.EveryVersion && variants.Any(v => v.IsDestination(provider.Path.Location))) continue;
                    // A version no group could take stays where it is in the mod it came from, as does
                    // one whose own group took the emotes.
                    var version = (provider.Container.Address, GamePath.Normalize(provider.Key));
                    if (_request.EveryVersion && _request.Mode.EditsSourceMod() &&
                        (!_placedVersions.Contains(version) || _stayingVersions.Contains(version))) continue;
                    RemoveKey(provider);
                }
            else if (targets.Count > 0 && !SourceRaceStays)
                // Converting in place, the animation goes from the source race to the target races.
                foreach (var provider in providers.Where(p => p.Path.Race == _request.SourceRace)) RemoveKey(provider);
            RemoveMovedCompanions();

            if (targets.Count > 0 && !_plan.HasBlockers) DescribeInheritance(OutputLocations(providers, variants), targets);
        }

        /// <summary>
        /// Maps <paramref name="gamePath"/> to <paramref name="local"/> in a container of the result, in place of what it had
        /// there, whose file is kept for the orphan check; with <paramref name="warn"/>, that is said.
        /// </summary>
        private void MapFile(ModContainer container, string gamePath, string local, bool warn)
        {
            var files = container.GetOrCreateFiles();
            if (GamePath.FindKey(files, gamePath) is { } existing)
            {
                if (warn) Warn("destination_replaced", $"{container.Label}: the mod's own {gamePath} is replaced.");
                if (Json.GetString(files[existing]) is { Length: > 0 } replaced) _replacedLocals.Add(replaced);
                files.Remove(existing);
            }
            files[gamePath] = GamePath.ToLocal(local);
        }

        /// <summary>Takes a provider's own key out of the result's container, unless a target race plays from it.</summary>
        private void RemoveKey(Provider provider)
        {
            var place = (provider.Container.Address, GamePath.Normalize(provider.Key));
            if (_targetFiles.Contains(place) || _lentFiles.Contains(place)) return;
            var files = Result.GetContainer(provider.Container.Address).Files;
            if (files != null && GamePath.FindKey(files, provider.Key) is { } key) files.Remove(key);
        }

        /// <summary>
        /// The animation stays where it is, converted there like at its destinations: the target
        /// races get theirs beside the source race's, and everything gets the expression. Added to
        /// this mod, the expression goes into an option group, so the animation still plays
        /// without it; a new mod gets its own copy of all of it.
        /// </summary>
        private void PlanAtSource(List<Provider> sources)
        {
            var grouped = _request.Expression != null && _request.Mode.KeepsSource();
            // In the group the face can be switched off, so the target races are given their
            // animation without it, and the group plays it with the face.
            foreach (var provider in sources.Where(p => p.RetargetedFrom != null)) PlaceRetargeted(provider, withExpression: !grouped);
            if (grouped) PlanExpressionGroup(sources, _request.Expression!.Label);
            else if (_request.Expression != null || _request.Mode.IsNewMod()) EditAtSource([.. sources.Where(p => p.RetargetedFrom == null)]);
        }

        /// <summary>Every location the swap writes, for any race: its destinations, and where it is when it stays there.</summary>
        private List<PapPath> OutputLocations(List<Provider> providers, ImmutableArray<AnimationSwapVariant> variants)
        {
            var locations = new List<PapPath>();
            foreach (var path in providers.Select(p => p.Path).DistinctBy(p => p.Location))
            {
                if (_request.StaysAtSource) locations.Add(path);
                foreach (var variant in variants)
                foreach (var to in variant.Destinations(path.Location))
                    if (PapPath.TryAt(path.Race, to, out var destination))
                        locations.Add(destination);
            }
            return [.. locations.DistinctBy(p => p.Location)];
        }

        /// <summary>
        /// Explains a source animation the destination has no equivalent of: /Box may simply
        /// have no start animation, in which case the mod's start animation has nowhere to go.
        /// </summary>
        private string Unpaired(AnimationSwapVariant variant, Provider provider)
        {
            var role    = variant.SourceRoles.GetValueOrDefault(provider.Path.Location);
            var missing = role == null ? $"counterpart for {provider.Path.Key}" : $"{role} animation of its own";
            var subject = role == null ? $"this mod's {provider.Path.Key}" : $"this mod's {role} animation";
            var outcome = Variants.Any(v => v.Locations.ContainsKey(provider.Path.Location))
                ? "is left out there."
                : _request.GroupPerVersion
                    ? _stayingVersions.Contains((provider.Container.Address, GamePath.Normalize(provider.Key)))
                        ? "stays where it is."
                        : $"plays only as {SourceEmoteOption}, from its version group's option for it."
                : Keeps
                    ? "stays where it is instead of moving."
                    : _request.Mode.IsNewMod()
                        ? "has nothing to convert to and is left out of the new mod. Everything else converts normally."
                        : "has nothing to convert to and is removed from the mod. Everything else converts normally.";
            return $"{variant.Label} has no {missing}, so {subject} {outcome}";
        }

        /// <summary>In place, source files no container references any more are removed.</summary>
        private void DeleteOrphans(IEnumerable<string> sources)
        {
            var referenced = Result.Containers.SelectMany(c => c.FileEntries())
                .Select(e => GamePath.NormalizeLocal(e.Local)).ToHashSet(StringComparer.Ordinal);
            foreach (var local in sources.Select(GamePath.ToLocal).Distinct(StringComparer.OrdinalIgnoreCase))
                if (!referenced.Contains(GamePath.NormalizeLocal(local)))
                    _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Delete, local, local, null, "no longer used"));
        }

        private byte[]? Local(string fullPath) => _files.Local(fullPath);

        private byte[]? Game(string path) => _files.Game(path);

        private void Note(string code, string message) => Warn(code, message);

        private void Warn(string code, string message) => _plan.Report(code, message, false);

        private void Block(string code, string message) => _plan.Report(code, message, true);
    }
}
