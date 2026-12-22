using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public enum AnimationOperation
{
    /// <summary>
    /// Move the animation to other locations of the same race: another emote or expression, or
    /// any number of idle slots. It may be retargeted to other races on the way (see
    /// <see cref="AnimationConversionRequest.TargetRaces"/>).
    /// </summary>
    Swap,

    /// <summary>Rebuild the animation for the skeleton of other races.</summary>
    Retarget,

    /// <summary>Only attach a facial expression; the animation stays where it is.</summary>
    Expression,
}

/// <summary>
/// One destination of a swap: which location (see <see cref="PapPath.Location"/>) each source
/// location moves to. A swap places the animation at every destination it is given.
/// </summary>
public sealed record AnimationSwapVariant(string Label, ImmutableDictionary<string, string> Locations)
{
    /// <summary>
    /// What each source location is for, in the words the game uses: "start", "looping",
    /// "ground sitting". Only used to make messages readable, so it may be incomplete.
    /// </summary>
    public ImmutableDictionary<string, string> SourceRoles { get; init; } =
        ImmutableDictionary<string, string>.Empty;

    /// <summary>
    /// Further destinations of a source location, beside its one in <see cref="Locations"/>: an
    /// emote that plays one animation in several positions (/Cheer's u_cheer, sitting and
    /// standing) swapped to one with an animation for each.
    /// </summary>
    public ImmutableDictionary<string, ImmutableArray<string>> AlsoTo { get; init; } =
        ImmutableDictionary<string, ImmutableArray<string>>.Empty;

    /// <summary>Every destination of a source location; none when it has no counterpart.</summary>
    public IEnumerable<string> Destinations(string location)
        => Locations.TryGetValue(location, out var to)
            ? AlsoTo.TryGetValue(location, out var more) ? more.Prepend(to) : [to]
            : [];

    /// <summary>Every location some source location goes to.</summary>
    public IEnumerable<string> AllDestinations => Locations.Values.Concat(AlsoTo.Values.SelectMany(more => more));

    /// <summary>Whether some source location goes to <paramref name="location"/>.</summary>
    public bool IsDestination(string location) => AllDestinations.Contains(location);
}

/// <summary>
/// Pairs the body animations of two emotes by position (Emote.ActionTimeline: main, start, ground
/// sitting, chair sitting, upper body). One animation may play in several positions: /Cheer plays
/// u_cheer for both kinds of sitting and the upper body.
/// </summary>
public static class EmotePairing
{
    /// <summary>One animation of an emote and every position it plays in.</summary>
    public readonly record struct Timeline(string Location, ImmutableArray<int> Positions);

    /// <summary>
    /// Every position a source animation plays in goes to the animation the destination plays
    /// there, so one source animation may go to several. Where the destination plays one
    /// animation in several positions, only one source animation can take it: the one that plays
    /// in the same positions, else the upper body one (what the destination plays standing), else
    /// the earliest. Emotes with one animation each pair them whatever their positions.
    /// </summary>
    public static (ImmutableDictionary<string, string> Locations, ImmutableDictionary<string, ImmutableArray<string>> AlsoTo)
        Pair(IReadOnlyList<Timeline> from, IReadOnlyList<Timeline> to)
    {
        const int upperBody = 4;
        var claims = new Dictionary<string, List<Timeline>>(StringComparer.Ordinal);
        foreach (var source in from)
        foreach (var position in source.Positions)
            if (to.FirstOrDefault(t => t.Positions.Contains(position)) is { Location: not null } match)
            {
                if (!claims.TryGetValue(match.Location, out var list)) claims[match.Location] = list = [];
                if (!list.Contains(source)) list.Add(source);
            }

        var destinations = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var target in to)
        {
            if (!claims.TryGetValue(target.Location, out var candidates)) continue;
            var winner = candidates
                .OrderByDescending(c => c.Positions.SequenceEqual(target.Positions))
                .ThenByDescending(c => c.Positions.Contains(upperBody))
                .ThenBy(c => c.Positions.Min())
                .First();
            if (!destinations.TryGetValue(winner.Location, out var list)) destinations[winner.Location] = list = [];
            list.Add(target.Location);
        }
        if (destinations.Count == 0 && from.Count == 1 && to.Count == 1)
            destinations[from[0].Location] = [to[0].Location];

        return (destinations.ToImmutableDictionary(d => d.Key, d => d.Value[0], StringComparer.Ordinal),
            destinations.Where(d => d.Value.Count > 1)
                .ToImmutableDictionary(d => d.Key, d => d.Value.Skip(1).ToImmutableArray(), StringComparer.Ordinal));
    }
}

public sealed record AnimationConversionRequest(
    ImmutableArray<string> SourceLocations,
    AnimationOperation Operation,
    ConversionOutputMode Mode,
    string Description)
{
    /// <summary>
    /// Swap: the destinations. The animation is placed at every one of them. One may leave it
    /// where it is (see <see cref="IsOwnSlot"/>): it only counts in slot groups, as the option for
    /// its own slot, and only while the animation stays there.
    /// </summary>
    public ImmutableArray<AnimationSwapVariant> Variants { get; init; } = [];

    /// <summary>
    /// Swap: the animation also stays where it is, converted there like at its destinations:
    /// the target races get it there too, and it gets the expression. It then needs no
    /// destination besides.
    /// </summary>
    public bool StaysAtSource { get; init; }

    /// <summary>
    /// Swap of an idle: the name its slot groups start with, "Standing idle". When the idle plays
    /// in more than one slot (see <see cref="InSlotGroups"/>), every race it is written for gets a
    /// single-select option group of its own, "{SlotGroupName} ({race})", with an option per slot,
    /// so the player picks the slot each race plays it in. An idle then leaves the containers it
    /// was in for the groups, whatever the mode, its own slot being one of the options; a looped
    /// emote, or an idle going to another family's slots, whose place is none of them, stays or
    /// goes as the mode says. Null places it at every
    /// destination.
    /// </summary>
    public string? SlotGroupName { get; init; }

    /// <summary>
    /// Slot groups whose options are emotes rather than idle slots: plain swaps of one animation to
    /// several emotes, planned together (see <see cref="AnimationSwapChoices"/>). They make one
    /// group, named <see cref="SlotGroupName"/>, whose options hold every race's files, rather than
    /// a group per race.
    /// </summary>
    public bool ChoosesEmote { get; init; }

    /// <summary>Swap: keep the animation where it is, as it is, instead of moving it away.</summary>
    public bool KeepOriginal { get; init; }

    /// <summary>Whether a variant leaves the animation where it is: every location maps to itself.</summary>
    public static bool IsOwnSlot(AnimationSwapVariant variant)
        => variant.Locations.Count > 0 && variant.Locations.All(l => l.Key == l.Value);

    /// <summary>
    /// The slots an idle plays in once converted, in the order given: every destination, its own
    /// slot only while it stays there (ticked, or kept by adding to the mod).
    /// </summary>
    public IEnumerable<AnimationSwapVariant> PlayedSlots
        => (Variants.IsDefault ? [] : Variants).Where(v => !IsOwnSlot(v) || StaysAtSource || KeepOriginal);

    /// <summary>Whether the swap goes into slot groups: an idle that plays in more than one slot.</summary>
    public bool InSlotGroups => SlotGroupName != null && PlayedSlots.Count() > 1;

    /// <summary>
    /// The request as it is planned in <paramref name="mode"/>, which may have changed since it was
    /// made: adding to the mod always keeps the animation where it is, converting in place keeps it
    /// there when asked to, and a new mod holds only what the conversion writes.
    /// </summary>
    public AnimationConversionRequest ForMode(ConversionOutputMode mode)
        => this with
        {
            Mode = mode,
            KeepOriginal = mode.KeepsSource() || mode == ConversionOutputMode.InPlace && KeepOriginal,
        };

    /// <summary>
    /// An expression attached where the animation is, added to this mod (see
    /// <see cref="ExpressionAtSource"/>): where several containers of the mod hold their own
    /// version of the animation, the one its option group uses. One group can hold only one
    /// version per location. A location this container does not fill takes Default's version or
    /// that of its group (see <see cref="AnimationConversionPlanner"/>'s OneSourcePerPath).
    /// </summary>
    public ContainerAddress? SourceContainer { get; init; }

    /// <summary>
    /// Swap to emotes, where several options of the mod, of one option group or several, each have
    /// their own version of the animation: every version becomes an option, instead of one being
    /// chosen (see <see cref="SourceContainer"/>). Each destination gets a single-select group named
    /// after it, with "-" and an option per version named after the option it comes from, holding
    /// every race's files, so every emote plays a version of its own; the versions stay where they
    /// are. With <see cref="GroupPerVersion"/> it is the other way round.
    /// </summary>
    public bool EveryVersion { get; init; }

    /// <summary>
    /// With <see cref="EveryVersion"/>: each version gets one single-select group for every race,
    /// named after the option it comes from, with "-", an option for the source emote that plays the
    /// version as it is, and an option per destination emote, so the player picks the emote each
    /// version plays as. The groups share one priority: where two of them pick the same emote,
    /// Penumbra takes each file from the one lower in the list. Moved away (converting in place),
    /// the versions leave their options, and a group they came from goes once it is empty. A version
    /// alone in a single-select group of the mod it edits, in an option named after the source emote
    /// (see <see cref="SourceEmoteLabel"/>), takes the emotes into that group instead.
    /// </summary>
    public bool GroupPerVersion { get; init; }

    /// <summary>
    /// Swap of an emote: its own name, as a swap to it would name its option ("Ball Dance", without
    /// what it shares its animations with). With <see cref="GroupPerVersion"/> it names each
    /// version's option for the emote it was made for, so a group that has it already is found.
    /// </summary>
    public string? SourceEmoteLabel { get; init; }

    /// <summary>Retarget, or a swap that retargets on the way: the race whose files are converted.</summary>
    public ushort SourceRace { get; init; }

    /// <summary>Retarget, or a swap that retargets on the way: the races to build the animation for.</summary>
    public ImmutableArray<ushort> TargetRaces { get; init; } = [];

    /// <summary>
    /// Retargeting into a new mod: whether it holds the source race's animation too. Adding to
    /// this mod always keeps it and converting in place always moves it to the target races,
    /// except in slot groups, where the source race keeps a group of its own (see
    /// <see cref="ConversionOutputModes.KeepsSourceRace(ConversionOutputMode, bool, bool)"/>).
    /// </summary>
    public bool IncludeSourceRace { get; init; } = true;

    /// <summary>
    /// Any operation: a facial expression to attach to every animation the conversion writes.
    /// With <see cref="AnimationOperation.Expression"/> it is the whole conversion.
    /// </summary>
    public ExpressionDonor? Expression { get; init; }

    /// <summary>
    /// Whether the expression is attached where the animation already is. Added to this mod, that
    /// goes into an option group beside the original, so the animation still plays without it.
    /// Slot groups carry it in their options instead.
    /// </summary>
    public bool ExpressionAtSource
        => Expression != null && (Operation == AnimationOperation.Expression ||
                                  Operation == AnimationOperation.Swap && StaysAtSource && !InSlotGroups);
}

/// <summary>Rebuilds a PAP's body animations for another race's skeleton.</summary>
public interface IAnimationRetargeter
{
    /// <summary>Why retargeting cannot run in this game build, or null.</summary>
    string? UnavailableReason { get; }

    RetargetedPap Retarget(RetargetRequest request);
}

/// <summary>A race's base skeleton the converted mod itself replaces, and the option it is in.</summary>
public sealed record ModSkeleton(ushort Race, string Label, byte[] Bytes);

/// <summary>
/// One PAP to rebuild: made for <see cref="SourceRace"/>, rebuilt for <see cref="TargetRace"/>.
/// The retargeter finds the skeletons itself (see <see cref="SkeletonMatcher"/>); those the mod
/// replaces (<see cref="ModSkeletons"/>) are among them, and one it has for the target race is
/// the one the result plays on.
/// </summary>
public sealed record RetargetRequest(byte[] Pap, ushort SourceRace, ushort TargetRace)
{
    public ImmutableArray<ModSkeleton> ModSkeletons { get; init; } = [];

    /// <summary>The skeleton parent of a race, for finding the skeletons it inherits.</summary>
    public Func<ushort, ushort?> ParentRace { get; init; } = _ => null;
}

/// <param name="Source">
/// The skeleton the animation was found to be made for, in words, when it is not the game's own
/// for its race: "the Miqo'te Female skeleton from IVCS (168 bones)". Said once per file.
/// </param>
public sealed record RetargetedPap(byte[] Bytes, ImmutableArray<string> Notes, string? Source = null)
{
    /// <summary>What was done that changes nothing about how the animation looks, for the technical details.</summary>
    public ImmutableArray<string> Details { get; init; } = [];
}

/// <summary>A file the plan produces, used to verify the published mod.</summary>
public sealed record AnimationOutput(string Scope, string GamePath, string Local, string Hash);
public sealed class AnimationConversionPlan : ModFilePlan
{
    internal AnimationConversionPlan(AnimationConversionRequest request, PenumbraMod result) : base(result)
    {
        Request = request;
    }

    public AnimationConversionRequest Request { get; }

    public override ConversionOutputMode Mode => Request.Mode;

    public List<AnimationOutput> Outputs { get; } = [];

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}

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
public sealed class AnimationConversionPlanner(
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

    private sealed class Session
    {
        private readonly AnimationConversionPlanner _owner;
        private readonly ModPlanContext _context;
        private readonly string _root;
        private readonly AnimationConversionRequest _request;
        private readonly PenumbraMod _mod;
        private readonly AnimationConversionPlan _plan;
        private readonly GearConversionPlanner.LocalAllocator _locals;
        private readonly HashSet<string> _sources;
        private readonly Dictionary<string, byte[]?> _gameCache = new(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]?> _localCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string File, string Destination), string> _written = new();
        private readonly Dictionary<string, string> _hashes = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Source race files rebuilt for a target race, and the race each was made for.</summary>
        private readonly Dictionary<(string File, ushort Race), (byte[] Bytes, ushort Authored)?> _rebuilt = new();

        /// <summary>Where target races' copies were written, per container.</summary>
        private readonly HashSet<(ContainerAddress Container, string GamePath)> _targetFiles = [];

        /// <summary>The source's own files a target race plays, per container, which stay whatever else leaves.</summary>
        private readonly HashSet<(ContainerAddress Container, string GamePath)> _lentFiles = [];

        private readonly HashSet<string> _borrowNotes = new(StringComparer.Ordinal);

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

        /// <summary>Placements for a provider's own race, which make a group more than its followers.</summary>
        private int _ownPlacements;

        private PapLoadTable? _loadTable;
        private bool _loadTableRead;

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
                              !(InSlotGroups && Variants.Any(AnimationConversionRequest.IsOwnSlot));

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
                        new GearPlanChange("Group", group.Name, "option group", "not included (no converted animation)")),
                        _context.KeptGroups());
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
                    var full = PathSafety.ResolveRelative(_root, GamePath.ToLocal(local));
                    providers.Add(new Provider(container, key, local, full, path));
                }
                foreach (var (key, _) in container.SwapEntries())
                    if (PapPath.TryParse(key, out var swapped) && _sources.Contains(swapped.Location))
                        Warn("file_swap", $"{container.Label}: the file swap for {GamePath.Normalize(key)} is not converted.");
            }
            return providers;
        }

        // ── Swaps ───────────────────────────────────────────────────────────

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

        /// <summary>Takes a replaced entry out of <paramref name="files"/>, keeping its file for the orphan check.</summary>
        private void Replace(JsonObject files, string key)
        {
            if (Json.GetString(files[key]) is { Length: > 0 } local) _replacedLocals.Add(local);
            files.Remove(key);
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
            var files = container.GetOrCreateFiles();
            if (GamePath.FindKey(files, destination.GamePath) != null && !_sources.Contains(destination.Location))
                Warn("destination_replaced", $"{container.Label}: the mod's own {destination.GamePath} is replaced.");
            if (GamePath.FindKey(files, destination.GamePath) is { } stale) Replace(files, stale);
            files[destination.GamePath] = GamePath.ToLocal(local);
            _plan.Changes.Add(new GearPlanChange(provider.RetargetedFrom == null ? "Game path" : "Retarget", container.Label,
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
                var options = new JsonArray { ModGroupBuilder.Option(ModGroup.OffOptionName, string.Empty, new JsonObject()) };
                var ownBefore = _ownPlacements;
                var byRace = chosen.OrderBy(p => p.Path.Race).ToList();
                foreach (var variant in Variants)
                {
                    _destinationLabel = variant.Label;
                    var files = new JsonObject();
                    PlaceForEveryRace(byRace, variant, directs, directs, files, $"{name} / {variant.Label}", skipFailed: false);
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
                var options = new JsonArray { ModGroupBuilder.Option(ModGroup.OffOptionName, string.Empty, new JsonObject()) };
                var ownBefore = _ownPlacements;
                foreach (var variant in Variants)
                {
                    _destinationLabel = variant.Label;
                    var files = new JsonObject();
                    foreach (var provider in chosen.Where(p => p.Path.Race == race))
                        PlaceInOption(provider, variant, race, ownFiles, borrowedBy, directs, directs, files, $"{name} / {variant.Label}",
                            skipFailed: false);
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
        /// Fills <paramref name="files"/>, an option of a group that every race shares, with the files of
        /// <paramref name="providers"/> (in race order) for <paramref name="variant"/> (see
        /// <see cref="PlaceInOption"/>): every race's own files first, then the files races borrow
        /// from another race, then the races that followed a file; the first file to reach a game path
        /// keeps it. A race leaves a file it borrows only to a file already placed there, the lender's
        /// own or an earlier borrower's, so the option never leaves it to a race that placed nothing there.
        /// </summary>
        private void PlaceForEveryRace(List<Provider> providers, AnimationSwapVariant variant, ISet<string> directs,
            ISet<string> allDirects, JsonObject files, string option, bool skipFailed, Dictionary<string, string>? claimed = null)
        {
            var borrowedBy = new Dictionary<string, ushort>(StringComparer.Ordinal);
            foreach (var pass in new[] { OptionPasses.Own, OptionPasses.Borrowed, OptionPasses.Followers })
            foreach (var provider in providers)
                PlaceInOption(provider, variant, provider.Path.Race, new HashSet<string>(), borrowedBy, directs, allDirects, files, option,
                    skipFailed, claimed, pass, shared: true);
        }

        /// <summary>The placements of <see cref="PlaceInOption"/>, which an option shared by every race makes one after another.</summary>
        [Flags]
        private enum OptionPasses
        {
            /// <summary>The files the race itself loads at its destinations.</summary>
            Own = 1,
            /// <summary>The files of another race that the race loads at its destinations.</summary>
            Borrowed = 2,
            /// <summary>The files of the races that played the provider's file at the source.</summary>
            Followers = 4,
            All = Own | Borrowed | Followers,
        }

        /// <summary>
        /// Places <paramref name="provider"/>'s file, renamed, at every destination it has in
        /// <paramref name="variant"/>, into the <paramref name="files"/> of an option of
        /// <paramref name="race"/>'s group (<paramref name="option"/> names it in the preview). A race
        /// goes where it loads the file: one that loads a file the lender's own group holds
        /// (<paramref name="ownFiles"/>), or another race's group already does
        /// (<paramref name="borrowedBy"/>), follows that group there. A file that cannot be
        /// renamed blocks the plan, or with <paramref name="skipFailed"/> is left out with a warning.
        /// <paramref name="claimed"/>, when given, holds the destination each game path was first
        /// placed for: two destinations that share a file would be two groups fighting over it, so the
        /// second leaves it to the first.
        /// <para>
        /// The races that played the provider's file at the source go along to the file each plays
        /// at the destination (see <see cref="FollowerDestinations"/>), in the same option, so this
        /// race's group chooses for them too. A file some race's own request plays
        /// (<paramref name="directs"/>) is left to that race; between groups,
        /// <paramref name="borrowedBy"/> decides. With versions, <paramref name="directs"/>
        /// are those of this option's version and <paramref name="allDirects"/> those of every
        /// version: a file only another version's own race plays stays with the followers here,
        /// without being taken from that race's group. A file the mod had before the swap stays.
        /// </para>
        /// <para>
        /// <paramref name="passes"/> says which of the placements to make; <paramref name="shared"/>
        /// marks an option every race shares (see <see cref="PlaceForEveryRace"/>), which has no groups
        /// of other races to defer to (<paramref name="ownFiles"/> goes unused): a borrowed file is
        /// left out only where a placement before it took that game path, and a follower's also where
        /// some race's own request plays it (<paramref name="directs"/>).
        /// </para>
        /// </summary>
        private void PlaceInOption(Provider provider, AnimationSwapVariant variant, ushort race, ISet<string> ownFiles,
            Dictionary<string, ushort> borrowedBy, ISet<string> directs, ISet<string> allDirects, JsonObject files, string option,
            bool skipFailed, Dictionary<string, string>? claimed = null, OptionPasses passes = OptionPasses.All, bool shared = false)
        {
            if (!variant.Locations.ContainsKey(provider.Path.Location))
            {
                Warn("unpaired", Unpaired(variant, provider));
                return;
            }
            foreach (var location in variant.Destinations(provider.Path.Location))
            {
                if (FromLocation(race, location) is not { } own) continue;
                var destination = Loaded(own);
                if (!passes.HasFlag(destination.Race == race ? OptionPasses.Own : OptionPasses.Borrowed)) continue;
                if (!GameHas(destination, variant.Label, provider, "is left out there.")) continue;
                if (IsMoved(own, destination)) continue;
                if (destination.Race != race && shared)
                {
                    // Every race's own files are placed by now: a file one of them, or a borrower
                    // before this race, placed covers this race; any other is this race's to place.
                    var borrows = $"{RaceNames.Name(race)} plays the {RaceNames.Name(destination.Race)} file for {destination.Key}, so ";
                    if (files.ContainsKey(destination.GamePath))
                    {
                        var holder = borrowedBy.GetValueOrDefault(destination.GamePath, destination.Race);
                        NoteBorrowed(borrows + $"the {RaceNames.Name(holder)} files in the same option cover it.");
                        continue;
                    }
                    borrowedBy[destination.GamePath] = race;
                    NoteBorrowed(borrows + "its option there changes that file.");
                }
                else if (destination.Race != race)
                {
                    var holder = ownFiles.Contains(destination.GamePath) ? destination.Race
                        : borrowedBy.TryAdd(destination.GamePath, race) ? race : borrowedBy[destination.GamePath];
                    NoteBorrowed(holder == race
                        ? $"{RaceNames.Name(race)} plays the {RaceNames.Name(destination.Race)} file for {destination.Key}, so its option there changes that file."
                        : $"{RaceNames.Name(race)} plays the {RaceNames.Name(destination.Race)} file for {destination.Key}, so it follows the {RaceNames.Name(holder)} group there.");
                    if (holder != race) continue;
                }
                Place(destination, follower: false);
            }

            if (!passes.HasFlag(OptionPasses.Followers)) return;
            foreach (var location in variant.Destinations(provider.Path.Location))
            {
                if (FromLocation(race, location) is not { } own) continue;
                foreach (var (destination, races) in FollowerDestinations(provider, own))
                {
                    if (directs.Contains(destination.GamePath) || files.ContainsKey(destination.GamePath) ||
                        KeepsModsOwn(provider, destination, races)) continue;
                    // A file another version's own race plays is that race's where it has the version
                    // chosen; where this version is chosen, the followers keep it, without taking it over.
                    // In an option every race shares, the first follower to reach a file keeps it.
                    if (!shared && !allDirects.Contains(destination.GamePath))
                    {
                        var holder = borrowedBy.TryAdd(destination.GamePath, race) ? race : borrowedBy[destination.GamePath];
                        if (holder != race)
                        {
                            NoteFollowed($"{string.Join(", ", races.Select(RaceNames.Name))} played the {RaceNames.Name(provider.Path.Race)} file for " +
                                         $"{provider.Path.Key} and play the {RaceNames.Name(destination.Race)} file for {destination.Key}, so they " +
                                         $"follow the {RaceNames.Name(holder)} group there.");
                            continue;
                        }
                    }
                    if (Place(destination, follower: true)) NoteFollowers(provider, destination, races);
                }
            }

            bool Place(PapPath destination, bool follower)
            {
                if (claimed != null)
                {
                    if (!claimed.TryAdd(destination.GamePath, variant.Label) && claimed[destination.GamePath] != variant.Label)
                    {
                        Warn("shared_destination", $"{variant.Label} plays the same {destination.Key} as {claimed[destination.GamePath]}, " +
                                                   $"so it is left to the {claimed[destination.GamePath]} group, which chooses it for both.");
                        return false;
                    }
                }
                if (SwapContent(provider, destination, skipFailed, follower) is not { } local) return false;
                // Only the provider's own race placed takes its version out of its option.
                if (follower) _followerChanges++;
                else
                {
                    _ownPlacements++;
                    _placedVersions.Add((provider.Container.Address, GamePath.Normalize(provider.Key)));
                }
                files[destination.GamePath] = GamePath.ToLocal(local);
                _plan.Changes.Add(new GearPlanChange(provider.RetargetedFrom == null ? "Option" : "Retarget",
                    option, GamePath.Normalize(provider.Key), destination.GamePath));
                return true;
            }
        }

        /// <summary>
        /// Every file some provider's own race plays at a destination of the swap: the races that only
        /// followed a file there leave it to that race (see <see cref="PlaceInOption"/>). With
        /// <paramref name="ownOnly"/>, without the files a race borrows from another.
        /// </summary>
        private HashSet<string> DirectDestinations(IEnumerable<Provider> providers, bool ownOnly = false)
        {
            var directs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var provider in providers)
            foreach (var variant in Variants)
            foreach (var location in variant.Destinations(provider.Path.Location))
                if (PapPath.TryParse($"chara/human/c{provider.Path.Race:D4}/animation/{location}.pap", out var own) &&
                    Loaded(own) is var loaded && (!ownOnly || loaded.GamePath == own.GamePath))
                    directs.Add(loaded.GamePath);
            return directs;
        }

        /// <summary>
        /// Every version of the animation that options of the mod hold becomes an option (see
        /// <see cref="AnimationConversionRequest.EveryVersion"/>): each destination gets one
        /// single-select group named after it, "-" first, then an option per version in the mod's
        /// order, named after the option it comes from (see <see cref="OptionNames"/>) and holding
        /// that version renamed for the destination, for every race the option has it for (see
        /// <see cref="PlaceForEveryRace"/>). A location an option does not fill takes Default's
        /// version. The groups outrank the mod's other groups. A version that cannot be renamed for
        /// a destination is left out of that group with a warning instead of holding up the rest.
        /// Each option also holds what its version's files load from the option it comes from (see
        /// <see cref="AddOptionCompanions"/>). The versions stay in their options in the mod the swap edits (see <see cref="Keeps"/>),
        /// so the source emote still plays each of them.
        /// </summary>
        private void PlanVersionGroups(List<Provider> sources)
        {
            if (Versions(sources) is not { } versions) return;
            var fallback = sources.Where(p => p.Container.Address.IsDefault).ToList();
            var names = OptionNames(versions);
            var races = sources.Select(p => p.Path.Race).ToHashSet();
            var claimed = new Dictionary<string, string>(StringComparer.Ordinal);
            // The files each version's own races play (with Default's, which every option takes), and every version's.
            var allDirects = DirectDestinations(sources);
            var directs = versions.ToDictionary(v => v.Address,
                v => DirectDestinations(sources.Where(p => p.Container.Address == v.Address).Concat(fallback)));
            var priority = ModGroupBuilder.TopPriority(Result) + 1;
            var written = _plan.Files.Count;
            var added = new List<JsonObject>();
            var played = new Dictionary<ModContainer, (List<Provider> Files, List<JsonObject> Options)>();
            foreach (var variant in Variants)
            {
                _destinationLabel = variant.Label;
                var name = NewGroupName(variant.Label);
                var options = new JsonArray { ModGroupBuilder.Option(ModGroup.OffOptionName, string.Empty, new JsonObject()) };
                var ownBefore = _ownPlacements;
                foreach (var version in versions)
                {
                    // Every race with a version of its own in this option, each with Default's files it does not replace.
                    var providers = new List<Provider>();
                    foreach (var race in races.Order())
                    {
                        var own = sources.Where(p => p.Container.Address == version.Address && p.Path.Race == race).ToList();
                        if (own.Count == 0) continue;
                        providers.AddRange(own.Concat(fallback.Where(p => p.Path.Race == race && own.All(o => o.Path.GamePath != p.Path.GamePath))));
                    }
                    var files = new JsonObject();
                    PlaceForEveryRace(providers, variant, directs[version.Address], allDirects, files,
                        $"{name} / {names[version.Address]}", skipFailed: true, claimed);
                    if (files.Count == 0) continue;
                    var option = ModGroupBuilder.Option(names[version.Address], string.Empty, files);
                    options.Add(option);
                    if (!played.TryGetValue(version, out var plays)) played[version] = plays = (providers, []);
                    plays.Options.Add(option);
                }
                if (options.Count == 1) continue;
                _plan.Changes.Add(ModGroupBuilder.Add(Result, name, VersionGroupDescription(variant.Label), priority, "Single", 0, options));
                added.Add(Result.Groups[^1].Node);
                if (_ownPlacements == ownBefore) _followerChanges++; // a group of followers only
            }
            foreach (var (version, plays) in played)
                AddOptionCompanions(plays.Files, [version], plays.Options, names[version.Address], moves: false);
            NoteVersionCopies(written, "Every version is written once per emote");
            FinishVersionSource(versions, added);
        }

        /// <summary>
        /// Every version of the animation that options of the mod hold gets a group of its own (see
        /// <see cref="AnimationConversionRequest.GroupPerVersion"/>): one single-select group for every
        /// race, named after the option the version comes from (see <see cref="OptionNames"/>), "-"
        /// first, then an option for the source emote that plays the version as it is (see
        /// <see cref="SourceEmoteFiles"/>), then an option per destination in the order given, holding
        /// the version renamed for it for every race the version has (see <see cref="PlaceForEveryRace"/>).
        /// A location the version does not fill for a race takes Default's version, as with a group
        /// per emote; a race the version lacks altogether is left out of its group. Two destinations
        /// that load the same file are two options of one group, so both keep it. The groups share one
        /// priority above the mod's other groups; where two of them play the same emote, Penumbra takes
        /// each file from the one lower in the list. A version that cannot be renamed for a destination
        /// is left out of that option with a warning.
        /// <para>
        /// A version alone in a single-select group of the mod it edits, in an option named after the
        /// source emote (the mod is laid out a group per version already), gets no group: its own takes
        /// the destinations as options in name order among the others (see <see cref="SortAddedOptions"/>),
        /// which keep their order, as the group keeps its priority and default option and the version
        /// its own keys (see <see cref="_stayingVersions"/>).
        /// A destination that already names an option there is left out of it, which is said. Every
        /// option a version gets also holds what its files load from its own option (see
        /// <see cref="AddOptionCompanions"/>).
        /// </para>
        /// </summary>
        private void PlanGroupPerVersion(List<Provider> sources, List<Provider> all)
        {
            if (Versions(sources) is not { } versions) return;
            var fallback = sources.Where(p => p.Container.Address.IsDefault).ToList();
            var names = OptionNames(versions);
            var sourceEmote = SourceEmoteOption;
            var priority = ModGroupBuilder.TopPriority(Result) + 1;
            var written = _plan.Files.Count;
            var added = new List<JsonObject>();
            var extended = new HashSet<int>();
            var extendedWithOptions = 0;
            var kept = new Dictionary<string, int>(StringComparer.Ordinal);
            var alone = versions.GroupBy(v => v.Address.Group).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();
            foreach (var version in versions)
            {
                // Every race with a version of its own, in race order, each with Default's files it does not replace.
                var providers = new List<Provider>();
                foreach (var race in sources.Select(p => p.Path.Race).Distinct().Order())
                {
                    var own = sources.Where(p => p.Container.Address == version.Address && p.Path.Race == race).ToList();
                    if (own.Count == 0) continue;
                    providers.AddRange(own.Concat(fallback.Where(p => p.Path.Race == race && own.All(o => o.Path.GamePath != p.Path.GamePath))));
                }
                var asItIs = SourceEmoteProviders(version, all);

                // Laid out a group per version already: alone in a single-select group, as the option for the source emote.
                var group = _request.Mode.EditsSourceMod() && alone.Contains(version.Address.Group) &&
                            string.Equals(version.Group?.Type, "Single", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(Json.GetString(version.Node["Name"]), sourceEmote, StringComparison.OrdinalIgnoreCase)
                    ? Result.Groups[version.Address.Group]
                    : null;
                if (group != null)
                {
                    extended.Add(version.Address.Group);
                    foreach (var provider in providers.Concat(asItIs))
                        _stayingVersions.Add((provider.Container.Address, GamePath.Normalize(provider.Key)));
                }
                var name = group?.Name ?? NewGroupName(names[version.Address]);
                var taken = group == null
                    ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModGroup.OffOptionName }
                    : group.Options.Select(o => Json.GetString(o["Name"]) ?? string.Empty).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var options = new List<JsonObject>();
                if (group == null) options.Add(ModGroupBuilder.Option(ModGroup.OffOptionName, string.Empty, new JsonObject()));
                var ownBefore = _ownPlacements;
                if (taken.Add(sourceEmote) && SourceEmoteFiles(asItIs, $"{name} / {sourceEmote}") is { Count: > 0 } asItIsFiles)
                    options.Add(ModGroupBuilder.Option(sourceEmote, string.Empty, asItIsFiles));
                var directs = DirectDestinations(providers);
                foreach (var variant in Variants)
                {
                    if (!taken.Add(variant.Label))
                    {
                        kept[variant.Label] = kept.GetValueOrDefault(variant.Label) + 1;
                        continue;
                    }
                    _destinationLabel = variant.Label;
                    var files = new JsonObject();
                    // Without claims: two emotes that load the same file are two options here, and both keep it.
                    PlaceForEveryRace(providers, variant, directs, directs, files, $"{name} / {variant.Label}", skipFailed: true, claimed: null);
                    if (files.Count > 0) options.Add(ModGroupBuilder.Option(variant.Label, string.Empty, files));
                }
                if (options.Count(o => Json.GetString(o["Name"]) != ModGroup.OffOptionName) == 0) continue;
                AddOptionCompanions(asItIs, [version], options, name, moves: group == null && !Keeps, outranks: group == null);
                if (group != null)
                {
                    extendedWithOptions++;
                    if (group.Node["Options"] is not JsonArray existing) group.Node["Options"] = existing = new JsonArray();
                    foreach (var option in options) existing.Add(option);
                    // A group lists its options as it was built: rebuilt, the result sees the new ones.
                    Result.Groups[Result.Groups.IndexOf(group)] = new ModGroup(group.Node, group.Index);
                    var node = group.Node;
                    _context.AddFinalizer(mod => SortAddedOptions(mod, node, options));
                    _plan.Changes.Add(new GearPlanChange("Group", name, "option group",
                        $"{options.Count} option(s) added: {string.Join(", ", options.Select(o => Json.GetString(o["Name"])))}"));
                }
                else
                {
                    _plan.Changes.Add(ModGroupBuilder.Add(Result, name,
                        "Choose the emote this version plays as. Created by Universal Mod Converter.", priority, "Single", 0,
                        new JsonArray([.. options])));
                    added.Add(Result.Groups[^1].Node);
                }
                if (_ownPlacements == ownBefore) _followerChanges++; // a group of followers only
            }
            NoteVersionCopies(written, "Every version is written once for each emote it can play as");
            if (kept.Count > 0)
                Note("options_kept", string.Join(" ", kept.Select(k =>
                    $"'{k.Key}' is already an option in {k.Value} {(k.Value == 1 ? "group" : "groups")}; left as it is.")));
            if (added.Count + extendedWithOptions > 1)
                Note("version_groups", extendedWithOptions == 0
                    ? $"The {added.Count} version groups share one priority, above the mod's other groups: where two of them play " +
                      "the same emote, Penumbra takes each file from the one lower in the list."
                    : (added.Count == 0 ? string.Empty
                          : $"The {added.Count} new version {(added.Count == 1 ? "group has a priority" : "groups share one priority")} " +
                            $"above the mod's other groups, so {(added.Count == 1 ? "it wins" : "they win")} over the groups that " +
                            "took the emotes as options. ") +
                      $"The {extendedWithOptions} {(extendedWithOptions == 1 ? "group that took the emotes as options keeps its" : "groups that took the emotes as options keep their")} " +
                      "own priority: where two groups of the same priority play the same emote, Penumbra takes each file from the one " +
                      "lower in the list.");
            FinishVersionSource(versions, added, extended);
        }

        /// <summary>
        /// Once the run has planned, a group that took the emotes as options (see
        /// <see cref="PlanGroupPerVersion"/>) gets each of them (<paramref name="added"/>, one by one)
        /// before the first of its options whose name sorts after its own, as the emote list sorts
        /// names, or last; "-" stays where it is. Its other options keep their order, and its default
        /// stays on the option it was. Done last, like a group moved (see <see cref="NameAsSourceChoice"/>):
        /// until then every option the run's plans address is where it was. Each collection keeps its
        /// choice in it: options that moved are put back by name once the mod is reloaded (see
        /// <see cref="ModGroupLayout"/>).
        /// </summary>
        private static void SortAddedOptions(PenumbraMod mod, JsonObject node, IReadOnlyList<JsonObject> added)
        {
            var index = mod.Groups.FindIndex(g => ReferenceEquals(g.Node, node));
            if (index < 0 || node["Options"] is not JsonArray options) return;
            var selected = Json.TryGetInt(node["DefaultSettings"], out var at) && at >= 0 && at < options.Count ? options[at] : null;
            foreach (var option in added) options.Remove(option);
            foreach (var option in added)
            {
                var name = Json.GetString(option["Name"]) ?? string.Empty;
                var next = options.ToList().FindIndex(o => Json.GetString(o?["Name"]) is { } other && other != ModGroup.OffOptionName &&
                                                           StringComparer.OrdinalIgnoreCase.Compare(other, name) > 0);
                options.Insert(next < 0 ? options.Count : next, option);
            }
            if (selected != null && options.IndexOf(selected) is var now && now != at) node["DefaultSettings"] = now;
            mod.Groups[index] = new ModGroup(node, mod.Groups[index].Index);
        }

        /// <summary>The name the source emote goes by: swaps planned together carry it; one alone says it first in its description.</summary>
        private string SourceEmoteName => _request.SlotGroupName ?? _request.Description.Split(" → ")[0];

        /// <summary>
        /// What the source emote's option and group are named: its own name, as a swap to it names
        /// its option (see <see cref="AnimationConversionRequest.SourceEmoteLabel"/>), where known.
        /// </summary>
        private string SourceEmoteOption => _request.SourceEmoteLabel ?? SourceEmoteName;

        /// <summary>
        /// Everything <paramref name="version"/> holds for the source emote's locations, for every
        /// race, with Default's files for the races it has where it holds none of its own: the files
        /// it plays as the emote it was made for, parts no destination takes included.
        /// </summary>
        private static List<Provider> SourceEmoteProviders(ModContainer version, List<Provider> all)
        {
            var own = all.Where(p => p.RetargetedFrom == null && p.Container.Address == version.Address).ToList();
            var races = own.Select(p => p.Path.Race).ToHashSet();
            return
            [
                .. own,
                .. all.Where(p => p.RetargetedFrom == null && p.Container.Address.IsDefault && races.Contains(p.Path.Race) &&
                                  own.All(o => o.Path.GamePath != p.Path.GamePath)),
            ];
        }

        /// <summary>
        /// The files of a version's option for the source emote (<paramref name="option"/> names it
        /// in the preview): <paramref name="providers"/> (see <see cref="SourceEmoteProviders"/>) at
        /// their own game paths, as they are. The mod it edits keeps its own files; a new mod gets
        /// copies. Their keys leave the options they were in, converting in place.
        /// </summary>
        private JsonObject SourceEmoteFiles(List<Provider> providers, string option)
        {
            var files = new JsonObject();
            foreach (var provider in providers)
            {
                if (files.ContainsKey(provider.Path.GamePath) || Local(provider.FullPath) is not { } bytes) continue;
                var local = GamePath.ToLocal(provider.Local);
                if (!_request.Mode.EditsSourceMod())
                    local = GamePath.ToLocal(CopyUnchanged(provider.FullPath, "kept for the emote it was made for"));
                files[provider.Path.GamePath] = local;
                _placedVersions.Add((provider.Container.Address, GamePath.Normalize(provider.Key)));
                _plan.Outputs.Add(new AnimationOutput(option, provider.Path.GamePath, local, AnimationConversionPlan.Hash(bytes)));
            }
            if (files.Count > 0)
            {
                _plan.Changes.Add(new GearPlanChange("Option", option, $"{files.Count} file(s)", "kept as they are"));
                _followerChanges++; // nothing written for the destinations
            }
            return files;
        }

        /// <summary>A file, or with <paramref name="Swap"/> a file swap, of the mod's that the animation may load.</summary>
        private sealed record Companion(ModContainer From, string Path, string Target, bool Swap);

        private List<Companion>? _companions;

        private CustomizationOutput.FileReferences? _loads;

        /// <summary>What the mod's files load, each read once however many options are asked about.</summary>
        private CustomizationOutput.FileReferences Loads => _loads ??= new CustomizationOutput.FileReferences(_root, Game);

        /// <summary>
        /// Everything the animation's files may load from the mod, in any of its containers: the
        /// sounds and effects their timelines name, the textures those use in turn, and so on (see
        /// <see cref="CustomizationOutput.WithDependencies"/>).
        /// </summary>
        private List<Companion> Companions
        {
            get
            {
                if (_companions != null) return _companions;
                var own = _providers.Select(p => GamePath.Normalize(p.Key)).ToHashSet(StringComparer.Ordinal);
                var loaded = CustomizationOutput.WithDependencies(Loads, _mod, own);
                loaded.ExceptWith(own);
                return _companions = loaded.Count == 0 ? [] :
                [
                    .. _mod.Containers.SelectMany(Redirects).Where(c => loaded.Contains(c.Path)),
                ];
            }
        }

        private static IEnumerable<Companion> Redirects(ModContainer container)
            => container.FileEntries().Select(e => new Companion(container, GamePath.Normalize(e.Key), e.Local, false))
                .Concat(container.SwapEntries().Select(e => new Companion(container, GamePath.Normalize(e.Key), e.Target, true)));

        /// <summary>
        /// Puts what the files of new options (<paramref name="playing"/>) load from the containers
        /// they were taken from (<paramref name="from"/>, the first winning) into each of the
        /// <paramref name="options"/>: the option they came from may be off, or on another version,
        /// while a new one is chosen. The mod a swap edits keeps the files where they are, a new mod
        /// gets one copy of each. What Default or a group without a version supplies stays there
        /// alone, as does a file such a group replaces with its own (a sound switched off), which new
        /// options that <paramref name="outranks">outrank</paramref> it would take out of its hands.
        /// One exception: a file of Default's that another option of the version's own single-select
        /// group replaces. That option was never on with the version, but may be on while a new option
        /// is chosen, so the options hold Default's, which also stays where it is.
        /// Where the animation <paramref name="moves"/> out of its containers, what the options took
        /// goes too (see <see cref="RemoveMovedCompanions"/>).
        /// </summary>
        private void AddOptionCompanions(List<Provider> playing, List<ModContainer> from, IEnumerable<JsonNode?> options, string scope,
            bool moves, bool outranks = true)
        {
            if (Companions.Count == 0) return;
            var switches = Companions.Where(c => from.Contains(c.From)).Select(c => (Companion: c, By: outranks ? SwitchedBy(c) : null)).ToList();
            var own = new Dictionary<string, Companion>(StringComparer.Ordinal);
            foreach (var container in from)
            foreach (var (companion, by) in switches)
                if (by == null && companion.From == container) own.TryAdd(companion.Path, companion);
            var others = Companions.Where(c => !from.Contains(c.From) && from.Any(f => NeverTogether(f, c.From))).ToList();
            foreach (var companion in Companions.Where(c => c.From.Address.IsDefault))
                if (switches.All(s => s.Companion.Path != companion.Path) &&
                    others.Any(o => o.Path == companion.Path && !SameFile(o, companion)) && SwitchedBy(companion) == null)
                    own.TryAdd(companion.Path, companion);

            var loaded = LoadedWith(playing.Select(p => new Companion(p.Container, GamePath.Normalize(p.Key), p.Local, false)), own.Values);
            foreach (var (companion, by) in switches)
                if (by != null && loaded.Contains(companion.Path))
                    Note("companion_switched", $"'{by.Label}' has its own {companion.Path}, which wins over the one in '{companion.From.Label}', so the " +
                                               $"new options leave that file to them: '{companion.From.Label}' plays its own only while it is on.");
            _loadedElsewhere.Add((loaded.Where(path => !own.ContainsKey(path)).ToHashSet(StringComparer.Ordinal), from));

            var held = own.Values.Where(c => loaded.Contains(c.Path)).ToList();
            var added = 0;
            foreach (var companion in held)
            {
                if ((companion.Swap ? companion.Target : OutputLocal(companion)) is not { } target) continue;
                added++;
                foreach (var option in options.OfType<JsonObject>().Where(o => Json.GetString(o["Name"]) != ModGroup.OffOptionName))
                    if (option[companion.Swap ? "FileSwaps" : "Files"] is JsonObject redirects && GamePath.FindKey(redirects, companion.Path) == null)
                        redirects[companion.Path] = target;
                if (moves && !companion.From.Address.IsDefault) _movedCompanions.Add(companion);
            }
            if (added == 0) return;
            _plan.Changes.Add(new GearPlanChange("Reference", scope,
                $"{added} file(s) of {string.Join(", ", held.Select(c => $"'{c.From.Label}'").Distinct())}",
                "kept beside the animation in each option: it plays them"));
            _followerChanges++; // nothing written for the destinations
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
        /// The option without a version of the animation whose own file at a companion's path wins over
        /// it while both are on, if there is one. An option that has the file for another animation of
        /// its own (a second dance to the same song) switches nothing, nor does one that has the very
        /// same file.
        /// </summary>
        private ModContainer? SwitchedBy(Companion companion)
        {
            return Companions.FirstOrDefault(c => c.Path == companion.Path && Outranks(c.From, companion.From) &&
                _providers.All(p => p.Container != c.From) &&
                !SameFile(c, companion) &&
                !LoadedByOthers(c.From, onlyAnimations: true).Contains(c.Path))?.From;
        }

        private static bool SameFile(Companion a, Companion b)
            => a.Swap == b.Swap && GamePath.NormalizeLocal(a.Target) == GamePath.NormalizeLocal(b.Target);

        /// <summary>
        /// Whether <paramref name="other"/>'s files win over <paramref name="container"/>'s while both are
        /// on, which two options of a single-select group never are. Every option wins over Default. Of two
        /// groups of one priority the later wins, of two options of a multi-select group the earlier.
        /// </summary>
        private static bool Outranks(ModContainer other, ModContainer container)
        {
            static int Priority(JsonObject node) => Json.GetInt(node["Priority"], 0);
            if (other.Group is not { } group) return false;
            if (container.Group is not { } own) return true;
            return group == own
                ? !NeverTogether(other, container) &&
                  (Priority(other.Node), -other.Address.Index).CompareTo((Priority(container.Node), -container.Address.Index)) > 0
                : (Priority(group.Node), group.Index).CompareTo((Priority(own.Node), own.Index)) > 0;
        }

        /// <summary>Whether two containers belong to one group that has only one of them on at a time.</summary>
        private static bool NeverTogether(ModContainer a, ModContainer b)
            => a != b && a.Group != null && a.Group == b.Group && !a.Group.Type.Equals("Multi", StringComparison.OrdinalIgnoreCase);

        private readonly Dictionary<(ContainerAddress, bool), HashSet<string>> _loadedByOthers = [];

        /// <summary>
        /// The game paths of <see cref="Companions"/> that a container's files and swaps load without the
        /// animation, or with <paramref name="onlyAnimations"/> what its other animations do.
        /// </summary>
        private HashSet<string> LoadedByOthers(ModContainer container, bool onlyAnimations = false)
        {
            if (_loadedByOthers.TryGetValue((container.Address, onlyAnimations), out var loaded)) return loaded;
            var animation = _providers.Where(p => p.Container == container).Select(p => GamePath.Normalize(p.Key)).ToHashSet(StringComparer.Ordinal);
            var companions = Companions.Where(c => c.From == container).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            var others = Redirects(container).Where(c => !animation.Contains(c.Path))
                .ToLookup(c => onlyAnimations ? c.Path.EndsWith(".pap", StringComparison.Ordinal) : !companions.Contains(c.Path));
            return _loadedByOthers[(container.Address, onlyAnimations)] = others[true].Any() ? LoadedWith(others[true], others[false]) : [];
        }

        /// <summary>
        /// Whether another container that can be on with <paramref name="holder"/> has files, other than
        /// the animation, that load a path it has no file for itself: they play the holder's.
        /// </summary>
        private bool PlayedBeside(ModContainer holder, string path)
            => _mod.Containers.Any(c => c != holder &&
                (c.Group == null || c.Group != holder.Group || c.Group.Type.Equals("Multi", StringComparison.OrdinalIgnoreCase)) &&
                LoadedByOthers(c).Contains(path) && !Companions.Exists(o => o.From == c && o.Path == path));

        /// <summary>
        /// The game paths of <see cref="Companions"/> that <paramref name="playing"/> load where
        /// <paramref name="own"/> are at hand: any other path may be any container's.
        /// </summary>
        private HashSet<string> LoadedWith(IEnumerable<Companion> playing, IEnumerable<Companion> own)
        {
            var keys = playing.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            var atHand = own.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            // A container holds one file per path, so the n-th file of each path goes into the n-th option.
            var others = Companions.Where(c => !atHand.Contains(c.Path)).GroupBy(c => c.Path)
                .SelectMany(g => g.DistinctBy(c => (c.Target, c.Swap)).Select((c, i) => (Companion: c, Option: i)))
                .GroupBy(c => c.Option, c => c.Companion);
            var mod = PenumbraMod.FromJson(new JsonObject
            {
                ["FileVersion"] = PenumbraMod.UnifiedFileVersion,
                ["DefaultData"] = Data(own.Concat(playing)),
                ["Groups"] = new JsonArray(new JsonObject { ["Options"] = new JsonArray([.. others.Select(Data)]) }),
            });
            var loaded = CustomizationOutput.WithDependencies(Loads, mod, keys);
            loaded.ExceptWith(keys);
            return loaded;

            static JsonNode Data(IEnumerable<Companion> companions)
            {
                var (files, swaps) = (new JsonObject(), new JsonObject());
                foreach (var companion in companions) (companion.Swap ? swaps : files)[companion.Path] = companion.Target;
                return new JsonObject { ["Files"] = files, ["FileSwaps"] = swaps };
            }
        }

        /// <summary>
        /// What the options of each new group load without holding it, and the containers they were
        /// taken from: a new mod keeps it where it is (see <see cref="AddCompanions"/>).
        /// </summary>
        private readonly List<(HashSet<string> Paths, List<ModContainer> From)> _loadedElsewhere = [];

        /// <summary>
        /// What an animation that moved into option groups took along from its containers (see
        /// <see cref="AddOptionCompanions"/>).
        /// </summary>
        private readonly List<Companion> _movedCompanions = [];

        /// <summary>
        /// Takes <see cref="_movedCompanions"/> out of their containers; what the rest of a container still loads stays there, as
        /// does what files beside it play (see <see cref="PlayedBeside"/>) and what other new options load from it.
        /// </summary>
        private void RemoveMovedCompanions()
        {
            foreach (var moved in _movedCompanions.GroupBy(c => c.From))
            {
                var leaves = moved.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
                var gone = _providers.Where(p => p.Container == moved.Key).Select(p => GamePath.Normalize(p.Key)).Concat(leaves)
                    .ToHashSet(StringComparer.Ordinal);
                var option = PenumbraMod.FromJson(new JsonObject
                {
                    ["FileVersion"] = PenumbraMod.UnifiedFileVersion,
                    ["DefaultData"] = moved.Key.Node.DeepClone(),
                });
                var rest = option.Default.FileEntries().Select(e => e.Key).Concat(option.Default.SwapEntries().Select(e => e.Key))
                    .Select(GamePath.Normalize).Where(k => !gone.Contains(k)).ToList();
                leaves.ExceptWith(CustomizationOutput.WithDependencies(Loads, option, rest));
                leaves.ExceptWith(LoadedByOthers(moved.Key));
                leaves.RemoveWhere(path => PlayedBeside(moved.Key, path) || NewOptionsLoad(moved.Key, path));

                var container = Result.GetContainer(moved.Key.Address);
                foreach (var key in leaves)
                {
                    if (container.Files is { } files && GamePath.FindKey(files, key) is { } file) files.Remove(file);
                    if (container.FileSwaps is { } swaps && GamePath.FindKey(swaps, key) is { } swap) swaps.Remove(swap);
                }
            }
        }

        /// <summary>
        /// The options with a version of the animation of their own, in the mod's order, of one
        /// group or several; null, with a blocker, when there are none to choose between.
        /// </summary>
        private List<ModContainer>? Versions(List<Provider> sources)
        {
            var versions = sources.Where(p => !p.Container.Address.IsDefault).Select(p => p.Container)
                .DistinctBy(c => c.Address).OrderBy(c => c.Address.Group).ThenBy(c => c.Address.Index).ToList();
            if (versions.Count == 0)
            {
                Block("no_versions", "No option of this mod has its own version of this animation, so there is nothing to choose " +
                                     "between. Swap it without \"every version\".");
                return null;
            }
            return versions;
        }

        /// <summary>Says how much the version groups wrote: the files planned after the first <paramref name="written"/>.</summary>
        private void NoteVersionCopies(int written, string what)
        {
            var copies = _plan.Files.Skip(written).Where(f => f.Content != null).ToList();
            if (copies.Count > 0)
                Note("version_copies", $"{what}: {copies.Count} files, about {copies.Sum(f => (long)f.Content!.Length) / (1024 * 1024)} MB.");
        }

        /// <summary>
        /// Once the run has planned, what becomes of the groups the versions came from. A group per
        /// version took each version, for the source emote too, so converting in place each group
        /// goes where that left it empty, or else stays as it is, never renamed; a group that took
        /// the emotes itself (<paramref name="extended"/>) is left alone. A group per emote keeps
        /// the versions where they are: one group they came from is named as the source emote's own
        /// choice (see <see cref="NameAsSourceChoice"/>), among the groups the run
        /// <paramref name="added"/>, unless it chooses other body animations too, which that name would
        /// hide; several, or one where the run added none, stay as they are. A new mod holds only the new groups:
        /// the source groups, left empty, are pruned.
        /// </summary>
        private void FinishVersionSource(List<ModContainer> versions, List<JsonObject> added, ISet<int>? extended = null)
        {
            if (!_request.Mode.EditsSourceMod()) return;
            var sources = versions.Select(v => v.Address.Group).Distinct().Where(g => extended?.Contains(g) != true)
                .Select(g => Result.Groups[g].Node).ToList();
            if (_request.GroupPerVersion)
            {
                if (Keeps) return;
                foreach (var source in sources)
                    _context.AddFinalizer(mod =>
                    {
                        if (ModGroupPruning.RemoveEmptied(mod, source) is { } removed)
                            _plan.Changes.Add(new GearPlanChange("Group", removed, "option group", "removed (every version moved to the new groups)"));
                        else if (mod.Groups.FirstOrDefault(g => ReferenceEquals(g.Node, source)) is { } stays)
                            _plan.Changes.Add(new GearPlanChange("Group", stays.Name, "option group",
                                "stays as it is: it holds more than the versions that moved"));
                    });
                return;
            }
            // With no group added, the source group has nothing to be named among.
            if (sources.Count != 1 || added.Count == 0) return;
            var holdsMore = versions[0].Group!.Containers
                .SelectMany(c => c.FileEntries().Select(e => e.Key).Concat(c.SwapEntries().Select(e => e.Key)))
                .Any(key => PapPath.TryParse(key, out var path) && !path.IsFacial && !_sources.Contains(path.Location));
            var wanted = holdsMore ? null : SourceEmoteOption;
            _context.AddFinalizer(mod =>
            {
                if (NameAsSourceChoice(mod, sources[0], wanted, added) is { } changed)
                    _plan.Changes.Add(new GearPlanChange("Group", changed.From, "option group", changed.Change));
            });
        }

        /// <summary>The description of a version group: <paramref name="emote"/> names the emote its versions play as.</summary>
        private static string VersionGroupDescription(string emote)
            => $"Choose the version played as {emote}. Created by Universal Mod Converter.";

        /// <summary>
        /// The group the versions came from, where it stays, plays them for the emote they were
        /// made for, among the new groups (<paramref name="added"/>): it is named and described like
        /// them, after that emote (<paramref name="wanted"/>), and a single-select one gets an empty
        /// "-" first, which keeps its default on the option it was. It moves into the run of new
        /// groups, before the first whose name sorts after its own, or after the last, unless that
        /// passes another group of the mod's with the same priority, which it would then outrank or
        /// be outranked by the other way round: it stays where it is. Moved, it keeps its
        /// <see cref="ModGroup.Index"/>, as the groups it passes keep theirs: like a group pruned, a
        /// move changes where a group is saved, not the addresses the run's plans hold. Each
        /// collection keeps its choice in it: groups that moved, were renamed or got an option
        /// before the others have their choices put back by group GUID and option name once the mod
        /// is reloaded (see <see cref="ModGroupLayout"/>), so the "-" shifts nothing. A group that chooses
        /// more than that emote (<paramref name="wanted"/> is null) only gets the "-". Returns the old
        /// name and what changed, or null when nothing did.
        /// </summary>
        private static (string From, string Change)? NameAsSourceChoice(PenumbraMod mod, JsonObject node, string? wanted,
            IReadOnlyList<JsonObject> added)
        {
            var index = mod.Groups.FindIndex(g => ReferenceEquals(g.Node, node));
            if (index < 0) return null;
            var group = mod.Groups[index];
            var from = group.Name;
            var to = from;
            var described = false;
            if (wanted != null)
            {
                if (!string.Equals(from, wanted, StringComparison.OrdinalIgnoreCase)) node["Name"] = to = ModGroupBuilder.UniqueName(mod, wanted);
                var description = VersionGroupDescription(wanted);
                described = Json.GetString(node["Description"]) != description;
                node["Description"] = description;
            }
            var off = false;
            if (group.Type.Equals("Single", StringComparison.OrdinalIgnoreCase) && node["Options"] is JsonArray options &&
                !(options.FirstOrDefault() is JsonObject first && Json.GetString(first["Name"]) == ModGroup.OffOptionName))
            {
                options.Insert(0, ModGroupBuilder.Option(ModGroup.OffOptionName, string.Empty, new JsonObject()));
                node["DefaultSettings"] = Json.GetInt(node["DefaultSettings"], 0) + 1;
                off = true;
            }

            mod.Groups.RemoveAt(index);
            var created = mod.Groups.Select((g, i) => (g.Node, g.Name, At: i)).Where(g => added.Any(a => ReferenceEquals(a, g.Node))).ToList();
            var at = created.Count == 0 || wanted == null ? index
                : created.FirstOrDefault(g => StringComparer.OrdinalIgnoreCase.Compare(g.Name, to) > 0) is { Node: not null } next ? next.At
                : created[^1].At + 1;
            // Of two groups of one priority Penumbra lets the later win: passing one of the mod's own would turn that round.
            var priority = Json.GetInt(node["Priority"], 0);
            if (mod.Groups.Skip(Math.Min(at, index)).Take(Math.Abs(at - index))
                .Any(g => !added.Any(a => ReferenceEquals(a, g.Node)) && Json.GetInt(g.Node["Priority"], 0) == priority))
                at = index;
            mod.Groups.Insert(at, new ModGroup(node, group.Index));

            var changes = new List<string>();
            if (to != from) changes.Add($"renamed {to}");
            if (described) changes.Add("described like the new groups");
            if (at != index) changes.Add("moved among the new groups");
            if (off) changes.Add("with \"-\" first so its emote can play the game's own");
            return changes.Count > 0 ? (from, string.Join(", ", changes)) : null;
        }

        /// <summary>
        /// The name each version's option gets, kept apart from "-" and from each other: its option's
        /// own. Versions in several groups are named after their group instead, "80s", or where it
        /// holds other versions too, after both, "Dances: Sway".
        /// </summary>
        private static Dictionary<ContainerAddress, string> OptionNames(IReadOnlyList<ModContainer> versions)
        {
            var names = new Dictionary<ContainerAddress, string>();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModGroup.OffOptionName };
            var several = versions.Select(v => v.Address.Group).Distinct().Count() > 1;
            foreach (var version in versions)
            {
                var option = Json.GetString(version.Node["Name"]) is { Length: > 0 } own ? own : $"#{version.Address.Index + 1}";
                var group = version.Group?.Name ?? string.Empty;
                var name = !several || group.Length == 0 ? option
                    : versions.Count(v => v.Address.Group == version.Address.Group) == 1 ? group
                    : $"{group}: {option}";
                var unique = name;
                for (var n = 2; !taken.Add(unique); n++) unique = $"{name} ({n})";
                names[version.Address] = unique;
            }
            return names;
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
                    if (PapPath.TryParse($"chara/human/c{path.Race:D4}/animation/{to}.pap", out var destination))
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
                if (chosenGroup != null && (inGroup.Count == 0 || !chosenGroup.Type.Equals("Multi", StringComparison.OrdinalIgnoreCase)) &&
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

        /// <summary>
        /// Adds a single-select group that outranks the mod's other groups, so its choice wins where
        /// they overlap. <paramref name="options"/> starts with the empty "-" that switches it off.
        /// </summary>
        private void AddSingleGroup(string name, string description, int selected, JsonArray options)
            => _plan.Changes.Add(ModGroupBuilder.Add(Result, name, description, ModGroupBuilder.TopPriority(Result) + 1,
                "Single", selected, options));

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
        /// Writes the source PAP renamed for <paramref name="destination"/>; returns its local path.
        /// One that cannot be renamed blocks the plan, or with <paramref name="skipFailed"/> is left
        /// out with a warning. For the races that followed the file (<paramref name="follower"/>, see
        /// <see cref="FollowerDestinations"/>), one that cannot be renamed or given the expression is left out with a warning.
        /// The same content as one already written from this file shares that file.
        /// </summary>
        private string? SwapContent(Provider provider, PapPath destination, bool skipFailed = false, bool follower = false)
        {
            if (_written.TryGetValue((provider.FullPath, destination.GamePath), out var known)) return known;
            if (Content(provider, destination.Race) is not { } bytes) return null;

            byte[] content;
            try
            {
                content = RenameFor(bytes, provider.Path, destination);
            }
            catch (InvalidDataException ex)
            {
                if (follower)
                    Warn("follower_skipped", $"{provider.Container.Label}: {GamePath.Normalize(provider.Key)} cannot be renamed for " +
                                             $"{RaceNames.Name(destination.Race)}'s {destination.Key} ({ex.Message}), so the races that " +
                                             "play that file keep the game's animation there.");
                else if (skipFailed)
                    Warn("version_skipped", $"{provider.Container.Label}: {GamePath.Normalize(provider.Key)} cannot be renamed for " +
                                            $"{_destinationLabel ?? destination.Key} ({ex.Message}), so it is left out there." +
                                            (_request.GroupPerVersion ? " Its group still plays it as the emote it was made for."
                                                : _request.Mode.EditsSourceMod() ? " It stays in its option." : string.Empty));
                else Block("swap_failed", $"{GamePath.Normalize(provider.Key)}: {ex.Message}");
                return null;
            }
            if (WithExpression(content, destination, follower) is not { } expressed) return null;
            content = expressed;

            var hash = AnimationConversionPlan.Hash(content);
            var wanted = SwapLocal(provider, destination, follower);
            string local;
            if (provider.RetargetedFrom == null && _request.Mode.EditsSourceMod() && content.AsSpan().SequenceEqual(bytes) &&
                string.Equals(GamePath.NormalizeLocal(wanted), GamePath.NormalizeLocal(provider.Local), StringComparison.Ordinal))
                local = GamePath.ToLocal(provider.Local); // The slot keeps its own, unchanged file.
            else if (_contentLocals.TryGetValue((provider.FullPath, hash), out var same))
                local = same; // Usually so for races that play one file: every race's file names the animations alike.
            else
                local = Write(content, wanted, provider, provider.RetargetedFrom == null
                    ? $"renamed for {destination.Key}"
                    : $"{RebuiltReason(provider, destination.Race)}, renamed for {destination.Key}");
            _contentLocals.TryAdd((provider.FullPath, hash), local);
            _written[(provider.FullPath, destination.GamePath)] = local;
            _plan.Outputs.Add(new AnimationOutput(provider.Container.Label, destination.GamePath, local, hash));
            return local;
        }

        /// <summary>The file written for each content of a source file, which every race and place that gets it shares.</summary>
        private readonly Dictionary<(string File, string Hash), string> _contentLocals = new();

        /// <summary>
        /// Where a swapped file goes. A mod that lays its files out like the game paths
        /// (<c>…/chara/human/c0101/animation/…/emote/pose03_loop.pap</c>) gets the destination's
        /// game path under the same prefix; otherwise the file stays next to the source, named
        /// after the destination, in a race folder when several races would share that name: when
        /// the mod has several, or for a race that followed the file (<paramref name="follower"/>).
        /// </summary>
        private string SwapLocal(Provider provider, PapPath destination, bool follower = false)
        {
            // Where it already is (a slot group's option for its own slot), it keeps its own name.
            if (provider.RetargetedFrom == null && destination.GamePath == provider.Path.GamePath) return GamePath.ToLocal(provider.Local);
            // A target race's file is named after the source race's, which it is made from.
            var origin = provider.RetargetedFrom is { } from ? provider.Path.WithRace(from) : provider.Path;
            if (Mirrored(provider.Local, origin.GamePath, destination.GamePath) is { } mirrored) return mirrored;

            var folder = Path.GetDirectoryName(GamePath.ToLocal(provider.Local)) ?? string.Empty;
            // A folder named like the game's (emote\ for an emote's file) becomes the destination's
            // (resident\ for the idle), as for a file laid out like its game path.
            var sourceFolder = Path.GetDirectoryName(GamePath.ToLocal(origin.Key));
            var destinationFolder = Path.GetDirectoryName(GamePath.ToLocal(destination.Key));
            if (!string.IsNullOrEmpty(sourceFolder) && !string.IsNullOrEmpty(destinationFolder) &&
                !string.Equals(sourceFolder, destinationFolder, StringComparison.OrdinalIgnoreCase) &&
                folder.EndsWith(sourceFolder, StringComparison.OrdinalIgnoreCase) &&
                (folder.Length == sourceFolder.Length || folder[folder.Length - sourceFolder.Length - 1] == '\\'))
                folder = folder[..^sourceFolder.Length] + destinationFolder;
            if (_races > 1 || destination.IsFacial || follower) folder = Path.Combine(folder, $"c{destination.Race:D4}");
            // A race has a pack per face animation set, all named after the pose.
            if (destination.IsFacial) folder = Path.Combine(folder, destination.Set);
            return Path.Combine(folder, Path.GetFileName(destination.Key) + ".pap");
        }

        /// <summary>
        /// Renames the animations the source location plays to the names the destination
        /// location plays. Which entry a location plays is named by its action timeline
        /// (<c>chara/action/{key}.tmb</c>); a PAP may hold more, such as the hit reaction
        /// <c>resident/idle.pap</c> carries next to the idle. Those are left alone.
        /// </summary>
        private byte[] RenameFor(byte[] bytes, PapPath source, PapPath destination)
        {
            if (source.IsFacial) return RenameFace(bytes, source, destination);
            var pap = new PapFile(bytes);
            var body = pap.BodyEntries.ToList();
            if (body.Count == 0) throw new InvalidDataException("The file has no body animation to move.");

            // Swaps only write where the game has a file of its own (see GameHas), which names the animations.
            if (Game(destination.GamePath) is not { } game)
                throw new InvalidDataException(
                    $"The game has no animation at {destination.GamePath}, so there is no name to give the converted animation.");
            var destinationBody = new PapFile(game).BodyEntries.ToList();

            var from = Played(source, body);
            var to = Played(destination, destinationBody);
            if (from.Count != to.Count)
                throw new InvalidDataException($"It plays {from.Count} body animation(s) but {destination.Key} plays {to.Count}; " +
                                               "the animations cannot be paired.");
            if (from.Count > 1)
                Warn("multiple_animations", $"{source.Key} plays {from.Count} body animations; they are paired with {destination.Key}'s in order.");

            var entries = new Dictionary<int, string>();
            var motions = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < from.Count; i++)
            {
                if (from[i].Entry.Name == to[i].Entry.Name) continue;
                entries[from[i].Index] = to[i].Entry.Name;
                if (motions.TryGetValue(from[i].Entry.Name, out var previous) && previous != to[i].Entry.Name)
                    throw new InvalidDataException($"The animation name '{from[i].Entry.Name}' is used twice with different destinations.");
                motions[from[i].Entry.Name] = to[i].Entry.Name;
            }
            if (entries.Count == 0) return bytes;
            var names = pap.Entries.Select((e, i) => entries.GetValueOrDefault(i, e.Name)).ToList();
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
                throw new InvalidDataException($"Renaming would give two animations in the file the same name ({string.Join(", ", names)}).");

            var renamed = new PapFile(bytes).WithEntryNames(entries);
            // Timelines that do not reference their own animation are left as they are.
            var referenced = PapTimeline.ReadStrings(renamed).Where(s => s.IsMotion).Select(s => s.Value).ToHashSet(StringComparer.Ordinal);
            var applicable = motions.Where(m => referenced.Contains(m.Key)).ToDictionary(m => m.Key, m => m.Value, StringComparer.Ordinal);
            return applicable.Count == 0 ? renamed : PapTimeline.RenameMotions(renamed, applicable);
        }

        /// <summary>
        /// A facial expression's pack moved to another pose: the game plays <c>cfxf_{pose}</c> from
        /// <c>nonresident/{pose}.pap</c>, so the face and its timeline are renamed to the
        /// destination pose. Other faces the pack holds are left alone. A pose the game keeps in
        /// the shared resident pack cannot be a destination: that pack holds every face at once.
        /// </summary>
        private byte[] RenameFace(byte[] bytes, PapPath source, PapPath destination)
        {
            var from = GameExpressions.EntryName(source.Key);
            var to = GameExpressions.EntryName(destination.Key);
            var pap = new PapFile(bytes);
            var index = pap.Entries.ToList().FindIndex(e => e.Name == from);
            if (index < 0)
                throw new InvalidDataException($"It holds no {from}, the face the game plays for {source.Key}, so there is no face to move.");

            if (Game(destination.GamePath) == null)
            {
                var resident = Game(GameExpressions.ResidentPack(destination.Race, destination.Set));
                var shared = false;
                try { shared = resident != null && new PapFile(resident).Entries.Any(e => e.Name == to); }
                catch (InvalidDataException) { /* unreadable: not known to be shared */ }
                if (shared)
                    throw new InvalidDataException(
                        $"{_destinationLabel ?? destination.Key} is kept in {RaceNames.Describe(destination.Race)}'s shared face pack " +
                        $"({destination.Set}/resident/face.pap) with every other face, so it cannot be replaced on its own.");
                Note("no_game_face",
                    $"The game has no {_destinationLabel ?? destination.Key} of its own for {RaceNames.Describe(destination.Race)} " +
                    $"in {destination.Set}; the face is placed there anyway.");
            }

            if (from == to) return bytes;
            if (pap.Entries.Any(e => e.Name == to))
                throw new InvalidDataException($"It already holds {to} beside {from}, so renaming would give both the same name.");
            var renamed = pap.WithEntryNames(new Dictionary<int, string> { [index] = to });
            return PapTimeline.ReadStrings(renamed).Any(s => s.IsMotion && s.Value == from)
                ? PapTimeline.RenameMotions(renamed, new Dictionary<string, string> { [from] = to })
                : renamed;
        }

        /// <summary>
        /// <paramref name="local"/> moved along with its file: when it spells out the game path it
        /// replaces, as whole folders (<c>mymod\chara\...</c>), that part becomes <paramref name="to"/>.
        /// Null when it does not, and the caller picks a name of its own.
        /// </summary>
        private static string? Mirrored(string local, string from, string to)
        {
            local = GamePath.ToLocal(local);
            var suffix = GamePath.ToLocal(from);
            return local.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                   (local.Length == suffix.Length || local[local.Length - suffix.Length - 1] == '\\')
                ? local[..^suffix.Length] + GamePath.ToLocal(to)
                : null;
        }

        /// <summary>
        /// The expression's own timeline (<c>chara/action/facial/pose/{pose}.tmb</c>), which names
        /// the face's pack and sets its pace, moves with the face: in every container that has
        /// one, so options such as speed choices keep working at the new pose.
        /// </summary>
        private void SwapFaceTimelines(AnimationSwapVariant variant)
        {
            var poses = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (from, to) in variant.Locations)
                if (PapPath.TryParse($"chara/human/c0101/animation/{from}.pap", out var source) && source.IsFacial &&
                    PapPath.TryParse($"chara/human/c0101/animation/{to}.pap", out var destination) && destination.IsFacial)
                    poses.TryAdd(source.Key, destination.Key);

            foreach (var (fromPose, toPose) in poses.Where(p => p.Key != p.Value))
            {
                var sourcePath = GameExpressions.TimelinePath(fromPose);
                var destinationPath = GameExpressions.TimelinePath(toPose);
                var moved = false;
                foreach (var container in _mod.Containers)
                foreach (var (key, local) in container.FileEntries())
                {
                    if (GamePath.Normalize(key) != sourcePath) continue;
                    moved = true;
                    var full = PathSafety.ResolveRelative(_root, GamePath.ToLocal(local));
                    if (Local(full) is not { } bytes) continue;

                    byte[] content;
                    try
                    {
                        var timeline = TmbTimeline.Parse(bytes);
                        timeline.RenameMotions(new Dictionary<string, string>
                            { [GameExpressions.EntryName(fromPose)] = GameExpressions.EntryName(toPose) });
                        if (timeline.FacePack == fromPose) timeline.FacePack = toPose;
                        content = timeline.ToArray();
                    }
                    catch (InvalidDataException ex)
                    {
                        Block("timeline_swap_failed", $"{container.Label}: {sourcePath}: {ex.Message}");
                        continue;
                    }

                    var sourceLocal = GamePath.ToLocal(local);
                    var wanted = Mirrored(sourceLocal, sourcePath, destinationPath)
                                 ?? Path.Combine(Path.GetDirectoryName(sourceLocal) ?? string.Empty, toPose + ".tmb");
                    var written = _locals.Reserve(wanted, null);
                    _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, Path.GetRelativePath(_root, full), written, content,
                        $"moved to {destinationPath}"));
                    _movedTimelines.Add(sourceLocal);

                    var files = Result.GetContainer(container.Address).GetOrCreateFiles();
                    if (GamePath.FindKey(files, destinationPath) is { } stale)
                    {
                        Warn("destination_replaced", $"{container.Label}: the mod's own {destinationPath} is replaced.");
                        Replace(files, stale);
                    }
                    files[destinationPath] = GamePath.ToLocal(written);
                    if (!_request.KeepOriginal && GamePath.FindKey(files, sourcePath) is { } old) files.Remove(old);
                    _plan.Outputs.Add(new AnimationOutput(container.Label, destinationPath, written, AnimationConversionPlan.Hash(content)));
                    _plan.Changes.Add(new GearPlanChange("Game path", container.Label, sourcePath, destinationPath));
                }
                if (!moved)
                    Note("no_face_timeline",
                        $"The mod has no timeline of its own for {fromPose}, so {_destinationLabel ?? toPose} plays the face " +
                        "at the pace the game plays that expression.");
            }
        }

        /// <summary>
        /// The entries of <paramref name="body"/> the action timeline of <paramref name="path"/>
        /// plays, in file order; every body entry when the timeline is unknown or names none.
        /// </summary>
        private List<(PapFile.Entry Entry, int Index)> Played(PapPath path, List<(PapFile.Entry Entry, int Index)> body)
        {
            var timeline = $"chara/action/{AnimationKeys.TimelineKey(path.Key)}.tmb";
            var bytes = ModFile(timeline) ?? Game(timeline);
            if (bytes == null) return body;
            try
            {
                var motions = PapTimeline.ReadActionTimeline(bytes).Where(s => s.IsMotion).Select(s => s.Value).ToHashSet(StringComparer.Ordinal);
                var played = body.Where(e => motions.Contains(e.Entry.Name)).ToList();
                return played.Count > 0 ? played : body;
            }
            catch (InvalidDataException)
            {
                return body;
            }
        }

        /// <summary>A file the mod itself provides for <paramref name="gamePath"/>, default files first.</summary>
        private byte[]? ModFile(string gamePath)
        {
            foreach (var container in _mod.Containers)
            foreach (var (key, local) in container.FileEntries())
                if (GamePath.Normalize(key) == gamePath)
                    return Local(PathSafety.ResolveRelative(_root, GamePath.ToLocal(local)));
            return null;
        }

        // ── Retargets ───────────────────────────────────────────────────────

        /// <summary>
        /// The target races get the source race's animation, rebuilt for them, where it is. The
        /// source race keeps its own when adding to this mod, loses it converting in place, and
        /// comes along into a new mod when asked (see <see cref="SourceRaceStays"/>).
        /// </summary>
        private void PlanRetarget(List<Provider> providers)
        {
            var targets = TargetRaces();
            if (targets.Count == 0) { Block("no_target_race", "Choose at least one race other than the source race."); return; }
            if (Retargeter() == null) return;

            foreach (var target in targets)
            foreach (var provider in providers)
                PlaceRetargeted(RetargetedTo(provider, target), withExpression: true);
            // As for a swap: every target race may have been left out (no file of its own in the game,
            // or one in another folder), and the source race's animation would go with nothing in its place.
            if (!SourceRaceStays && _targetFiles.Count == 0 && _lentFiles.Count == 0 && !_plan.HasBlockers)
            {
                Block("nothing_written", "Nothing would be written for the chosen races, yet the source race's animation would " +
                                         "be removed. Choose a race the game has this animation for, or add it to this mod instead.");
                return;
            }
            if (!SourceRaceStays) foreach (var provider in providers) RemoveKey(provider);
            else if (_request.Mode.IsNewMod()) EditAtSource(providers);
            if (_plan.HasBlockers) return;
            DescribeInheritance([.. providers.Select(p => p.Path).DistinctBy(p => p.Location)], targets);
        }

        /// <summary>The retargeter, or null when retargeting cannot run, which blocks the plan.</summary>
        private IAnimationRetargeter? Retargeter()
        {
            if (_owner._retargeter is not { } retargeter) { Block("retarget_unavailable", "Retargeting is not available."); return null; }
            if (retargeter.UnavailableReason is { } reason) { Block("retarget_unavailable", reason); return null; }
            return retargeter;
        }

        /// <summary><paramref name="provider"/>, a source race's file, as <paramref name="target"/>'s: see <see cref="Provider.RetargetedFrom"/>.</summary>
        private static Provider RetargetedTo(Provider provider, ushort target)
            => provider with { Path = provider.Path.WithRace(target), RetargetedFrom = provider.Path.Race };

        /// <summary>
        /// The animation a provider plays: its file, or for a target race, the source race's file
        /// rebuilt for <paramref name="race"/>'s skeleton, the race of the path it goes to, once.
        /// Null when it cannot be had, which is reported.
        /// </summary>
        private byte[]? Content(Provider provider, ushort race)
        {
            if (provider.RetargetedFrom is not { } from) return Local(provider.FullPath);
            var key = (provider.FullPath, race);
            if (!_rebuilt.TryGetValue(key, out var rebuilt)) _rebuilt[key] = rebuilt = Rebuild(provider, from, race);
            return rebuilt?.Bytes;
        }

        private (byte[] Bytes, ushort Authored)? Rebuild(Provider provider, ushort from, ushort target)
        {
            if (Local(provider.FullPath) is not { } bytes) return null;
            ushort authored;
            try
            {
                // Bindings index the skeleton the file was authored for, which is not always the
                // race of the path it is placed at.
                var pap = new PapFile(bytes);
                authored = pap.ModelType == 0 && GenderRaces.Playable.Contains(pap.ModelId) ? pap.ModelId : from;
            }
            catch (InvalidDataException ex)
            {
                Block("invalid_pap", $"{GamePath.Normalize(provider.Key)}: {ex.Message}");
                return null;
            }
            if (authored != from)
                Note("authored_race", $"{GamePath.Normalize(provider.Key)} says it was made for {RaceNames.Describe(authored)}, " +
                                      "so it is rebuilt from a skeleton of that race.");
            if (authored == target) return (bytes, authored);

            if (Retargeter() is not { } retargeter) return null;
            try
            {
                var retargeted = retargeter.Retarget(new RetargetRequest(bytes, authored, target)
                {
                    ModSkeletons = ModSkeletons(),
                    ParentRace = _owner._parentRace,
                });
                if (retargeted.Source is { } source && _sourceNoted.Add(provider.FullPath))
                    Note("retarget_source", $"{GamePath.Normalize(provider.Key)} was made for {source}, which it is rebuilt from.");
                foreach (var note in retargeted.Notes)
                    Warn("retarget_note", $"{provider.Path.Key} ({RaceNames.Name(authored)} to {RaceNames.Name(target)}): {note}");
                foreach (var detail in retargeted.Details)
                    Note("retarget_detail", $"{provider.Path.Key} ({RaceNames.Name(authored)} to {RaceNames.Name(target)}): {detail}");
                return (retargeted.Bytes, authored);
            }
            // Havok saves through a temporary file, which may be refused or fail for one animation alone.
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Block("retarget_failed", $"{GamePath.Normalize(provider.Key)} → {RaceNames.Describe(target)}: {ex.Message}");
                return null;
            }
        }

        /// <summary>Source files whose skeleton was already named.</summary>
        private readonly HashSet<string> _sourceNoted = new(StringComparer.OrdinalIgnoreCase);

        private ImmutableArray<ModSkeleton>? _modSkeletons;

        /// <summary>
        /// Every race's base skeleton the mod replaces, in any of its containers, the default
        /// one first: the retargeter's first choice for the source, and the target race's
        /// skeleton wherever the mod has one. Paths that lead nowhere are left out.
        /// </summary>
        private ImmutableArray<ModSkeleton> ModSkeletons()
        {
            if (_modSkeletons is { } known) return known;
            var found = ImmutableArray.CreateBuilder<ModSkeleton>();
            foreach (var container in _mod.Containers)
            foreach (var (key, local) in container.FileEntries())
            {
                if (!PapPath.TryParseBaseSkeleton(key, out var race)) continue;
                string full;
                try { full = PathSafety.ResolveRelative(_root, GamePath.ToLocal(local)); }
                catch (InvalidDataException) { continue; }
                if (File.Exists(full) && Local(full) is { } bytes) found.Add(new ModSkeleton(race, container.Label, bytes));
            }
            _modSkeletons = found.ToImmutable();
            return _modSkeletons.Value;
        }

        /// <summary>What was done to a target race's file, built for <paramref name="race"/>, for the file list.</summary>
        private string RebuiltReason(Provider provider, ushort race)
            => _rebuilt.GetValueOrDefault((provider.FullPath, race)) is { } rebuilt && rebuilt.Authored != race
                ? $"rebuilt for {RaceNames.Name(race)} from {RaceNames.Name(rebuilt.Authored)}"
                : "copied, already made for this race";

        /// <summary>
        /// A target race's animation where the source race's is, in the same container, in the file
        /// the race loads (see <see cref="CopyPath"/>). Where the game has no file for it to load,
        /// a file written for it would never be asked for, and none is.
        /// </summary>
        private void PlaceRetargeted(Provider provider, bool withExpression)
        {
            var own = provider.Path;
            if (Game(Loaded(own).GamePath) == null)
            {
                Warn("no_race_file", LoadTable != null
                    ? $"The game has no {own.Key} for {RaceNames.Describe(own.Race)}, so none is written for it."
                    : $"{RaceNames.Describe(own.Race)} has no {own.Key} of its own in the game and plays the one of a race " +
                      "it inherits from, so none is written for it.");
                return;
            }
            if (CopyPath(provider, own) is not { } destination) return;
            if (!_written.TryGetValue((provider.FullPath, destination.GamePath), out var local))
            {
                if (Content(provider, destination.Race) is not { } content) return;
                if (withExpression)
                {
                    if (WithExpression(content, destination) is not { } expressed) return;
                    content = expressed;
                }
                local = Write(content, AtSourceLocal(provider, destination.Race), provider, RebuiltReason(provider, destination.Race));
                _written[(provider.FullPath, destination.GamePath)] = local;
                _hashes[local] = AnimationConversionPlan.Hash(content);
            }
            MapRetargeted(provider, destination, local);
        }

        /// <summary>The name of a provider's file where it is: its own, or for a target race, the source race's with the race swapped for <paramref name="race"/>.</summary>
        private static string AtSourceLocal(Provider provider, ushort race)
            => provider.RetargetedFrom is { } from
                ? RaceLocal(GamePath.ToLocal(provider.Local), from, race)
                : GamePath.ToLocal(provider.Local);

        /// <summary>
        /// Attaching a face on its own: every animation keeps its game path and its timeline gets
        /// the face. In place and in a new mod the file is edited; added to this mod, the edited
        /// animations go into an option group beside the originals.
        /// </summary>
        private void PlanExpression(List<Provider> providers)
        {
            if (_request.Expression == null) { Block("no_expression", "Choose the expression to attach."); return; }
            if (_request.Mode.KeepsSource()) PlanExpressionGroup(providers, _request.Expression.Label);
            else EditAtSource(providers);
        }

        /// <summary>
        /// The animation where it is, with the expression attached when there is one: converting
        /// in place edits its file, or a copy where another animation of the mod plays that file too,
        /// and a new mod gets its own copy in every container that plays it.
        /// </summary>
        private void EditAtSource(List<Provider> providers)
        {
            var label = _request.Expression?.Label;
            var reason = label == null ? "copied" : $"expression {label} attached";
            // One output file per distinct result. Every container, race and location that plays a
            // file with the same face shares its edited version; one that needs the file edited
            // differently (another race's face pack, another animation in it) gets its own copy,
            // since a file can only hold one of them.
            var edited = new Dictionary<(string File, string Hash), string>();
            var editedInPlace = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Files a key that was not selected plays (a walk mapped to several weapon folders) stay as they are.
            var selected = _providers.Select(p => (p.Container.Address, GamePath.Normalize(p.Key))).ToHashSet();
            var playedElsewhere = Result.Containers
                .SelectMany(c => c.FileEntries().Where(e => !selected.Contains((c.Address, GamePath.Normalize(e.Key)))))
                .Select(e => GamePath.NormalizeLocal(e.Local)).ToHashSet(StringComparer.Ordinal);
            foreach (var provider in providers)
            {
                if (Local(provider.FullPath) is not { } bytes) continue;
                if (WithExpression(bytes, provider.Path) is not { } content) continue;

                var hash = AnimationConversionPlan.Hash(content);
                var relative = GamePath.ToLocal(provider.Local);
                if (!edited.TryGetValue((provider.FullPath, hash), out var local))
                {
                    if (_request.Mode.EditsSourceMod() && !playedElsewhere.Contains(GamePath.NormalizeLocal(provider.Local)) &&
                        editedInPlace.Add(provider.FullPath))
                    {
                        // The same file, edited: the key keeps pointing at it.
                        local = _locals.Reserve(relative, relative);
                        _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, local, content, reason));
                    }
                    else local = Write(content, relative, provider, reason);
                    edited[(provider.FullPath, hash)] = local;
                }

                // A new mod's containers start out empty, so each maps its key again; in place only
                // a key whose file became a copy of its own changes.
                var files = Result.GetContainer(provider.Container.Address).GetOrCreateFiles();
                if (!_request.Mode.EditsSourceMod() ||
                    !string.Equals(GamePath.NormalizeLocal(local), GamePath.NormalizeLocal(provider.Local), StringComparison.Ordinal))
                    files[GamePath.FindKey(files, provider.Path.GamePath) ?? provider.Path.GamePath] = GamePath.ToLocal(local);

                _written[(provider.FullPath, provider.Path.GamePath)] = local;
                _plan.Outputs.Add(new AnimationOutput(provider.Container.Label, provider.Path.GamePath, local, hash));
                _plan.Changes.Add(label == null
                    ? new GearPlanChange("Game path", provider.Container.Label, GamePath.Normalize(provider.Key), provider.Path.GamePath)
                    : new GearPlanChange("Expression", provider.Container.Label, GamePath.Normalize(provider.Key), label));
            }
        }

        /// <summary>
        /// Attaching a face beside the original: a new single-select group whose option plays the
        /// edited animations, after an empty "-" that plays the originals. The group outranks the
        /// mod's other groups, so its choice wins over the containers the originals live in, which
        /// stay as they are; it starts on the face, since that is what was asked for. Target races
        /// of a retarget are in it too, with their rebuilt animation. The option also holds what the
        /// animations load from the options they were taken from (see <see cref="AddOptionCompanions"/>).
        /// </summary>
        private void PlanExpressionGroup(List<Provider> providers, string label)
        {
            var sources = OneSourcePerPath(providers);
            if (_plan.HasBlockers) return;

            var name = ModGroupBuilder.UniqueName(Result, ExpressionGroupName);
            var scope = $"{name} / {label}";
            var files = new JsonObject();
            var edited = new Dictionary<(string File, string Hash), string>();
            foreach (var provider in sources)
            {
                var destination = provider.Path;
                if (provider.RetargetedFrom != null)
                {
                    // A target race without a file to load gets none (see PlaceRetargeted).
                    if (Game(Loaded(provider.Path).GamePath) == null || CopyPath(provider, provider.Path) is not { } copy) continue;
                    destination = copy;
                    // Two target races may load the same file.
                    if (files.ContainsKey(destination.GamePath)) continue;
                }
                if (Content(provider, destination.Race) is not { } bytes) continue;
                if (WithExpression(bytes, destination) is not { } content) continue;

                var hash = AnimationConversionPlan.Hash(content);
                if (!edited.TryGetValue((provider.FullPath, hash), out var local))
                    edited[(provider.FullPath, hash)] = local = Write(content, AtSourceLocal(provider, destination.Race), provider,
                        provider.RetargetedFrom == null
                            ? $"expression {label} attached"
                            : $"{RebuiltReason(provider, destination.Race)}, expression {label} attached");
                files[destination.GamePath] = GamePath.ToLocal(local);
                _plan.Outputs.Add(new AnimationOutput(scope, destination.GamePath, local, hash));
                _plan.Changes.Add(new GearPlanChange("Expression", scope, GamePath.Normalize(provider.Key), label));
            }
            if (files.Count == 0) return;

            var options = new JsonArray
            {
                ModGroupBuilder.Option(ModGroup.OffOptionName, string.Empty, new JsonObject()),
                ModGroupBuilder.Option(label, string.Empty, files),
            };
            AddOptionCompanions(sources, TakenFrom(sources), options, scope, moves: false);
            AddSingleGroup(name, "Plays the animation with the expression; \"-\" plays it without. Created by Universal Mod Converter.",
                1, options);
        }

        private readonly Dictionary<ushort, FacialAnimation?> _faces = new();

        /// <summary>
        /// The face <paramref name="race"/> plays, found once. A game expression is looked up in
        /// that race's own face animations, or the nearest skeleton parent's when the race has
        /// none; another mod's face is played by name. Null when there is none, which blocks the
        /// plan, unless it is only wanted for races that followed a file (<paramref name="follower"/>).
        /// </summary>
        private FacialAnimation? Face(ushort race, bool follower = false)
        {
            if (!_faces.TryGetValue(race, out var face)) face = FindFace(race);
            if (face == null && !follower && _facesMissing.Add(race))
                Block("expression_missing", $"The expression {_request.Expression!.Label} could not be found for {RaceNames.Describe(race)}.");
            return face;
        }

        private readonly HashSet<ushort> _facesMissing = [];

        private FacialAnimation? FindFace(ushort race)
        {
            var expression = _request.Expression!;
            var face = expression.Face;
            if (expression.Pose is { } pose)
                face = ResolvingRace(race, r => GameExpressions.Find(r, pose, Game) != null, _owner._parentRace) is { } owner
                    ? GameExpressions.Find(owner, pose, Game)
                    : null;

            // A face with no timing of its own plays as the game plays it as an emote, if it does.
            if (face is { Timing: null } && FaceTiming.ExpressionTimeline(face.Entry) is { } emote && Game(emote) is { } tmb)
            {
                try
                {
                    face = face with { Timing = TmbTimeline.Parse(tmb).TimingOf(face.Entry) };
                }
                catch (InvalidDataException)
                {
                    // Unreadable: the face holds its first frame instead.
                }
            }

            if (face != null && expression.Pose == null)
            {
                if (_faces.Count == 0)
                    Note("expression_from_mod",
                        $"{expression.Label} plays from the face animations of the mod it comes from" +
                        (face.Pack == null ? string.Empty : $" (the face pack '{face.Pack}')") +
                        ": keep that mod enabled, or the face falls back to the game's own of that name, if there is one.");
                // Played by name from the character's own pack, or its skeleton parent's.
                var found = face;
                if (ResolvingRace(race, r => expression.PackRaces.Contains(r) || GameExpressions.Has(r, found, Game),
                        _owner._parentRace) == null)
                    Warn("expression_race_missing",
                        $"{expression.Label}: neither that mod nor the game has this face for {RaceNames.Describe(race)}, " +
                        "so that race shows no face.");
            }
            return _faces[race] = face;
        }

        /// <summary>
        /// The animation for <paramref name="path"/> with the chosen expression attached to what
        /// that path plays, or unchanged when none was chosen. Null when attaching failed, which
        /// blocks the plan; for races that only followed a file there (<paramref name="follower"/>)
        /// it is a warning, and they keep the game's animation.
        /// </summary>
        private byte[]? WithExpression(byte[] content, PapPath path, bool follower = false)
        {
            if (_request.Expression is not { } expression) return content;
            if (Face(path.Race, follower) is not { } face)
            {
                if (follower)
                    Warn("follower_skipped", $"The expression {expression.Label} could not be found for {RaceNames.Describe(path.Race)}, " +
                                             $"so the races that play its {path.Key} keep the game's animation there.");
                return null;
            }

            try
            {
                var notes = new List<string>();
                var played = Played(path, new PapFile(content).BodyEntries.ToList()).Select(e => e.Entry.Name).ToHashSet(StringComparer.Ordinal);
                var result = PapExpressions.Attach(content, face, played, notes);
                foreach (var note in notes) Note("expression_note", $"{path.Key}: {note}");
                return result;
            }
            catch (InvalidDataException ex)
            {
                if (follower)
                    Warn("follower_skipped", $"{RaceNames.Name(path.Race)}'s {path.Key}: attaching {expression.Label} failed ({ex.Message}), " +
                                             "so the races that play it keep the game's animation there.");
                else Block("expression_failed", $"{path.Key}: attaching {expression.Label} failed: {ex.Message}");
                return null;
            }
        }

        private void MapRetargeted(Provider provider, PapPath destination, string local)
        {
            // Two target races may load the same file.
            if (!_targetFiles.Add((provider.Container.Address, destination.GamePath))) return;
            var container = Result.GetContainer(provider.Container.Address);
            var files = container.GetOrCreateFiles();
            if (GamePath.FindKey(files, destination.GamePath) is { } existing)
            {
                // The source's own key gives way to its copy without a word: it would have gone anyway.
                if (destination.GamePath != GamePath.Normalize(provider.Key))
                    Warn("destination_replaced", $"{container.Label}: the mod's own {destination.GamePath} is replaced.");
                Replace(files, existing);
            }
            files[destination.GamePath] = GamePath.ToLocal(local);
            _plan.Outputs.Add(new AnimationOutput(container.Label, destination.GamePath, local, _hashes[local]));
            _plan.Changes.Add(new GearPlanChange("Retarget", container.Label, GamePath.Normalize(provider.Key), destination.GamePath));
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

        private static string RaceLocal(string local, ushort from, ushort to)
        {
            var token = $"c{from:D4}";
            var index = local.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (index >= 0) return local[..index] + $"c{to:D4}" + local[(index + token.Length)..];
            return Path.Combine(Path.GetDirectoryName(local) ?? string.Empty, $"c{to:D4}", Path.GetFileName(local));
        }

        // ── Files ───────────────────────────────────────────────────────────

        private string Write(byte[] content, string wanted, Provider provider, string reason)
        {
            var local = _locals.Reserve(wanted, null);
            _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write,
                Path.GetRelativePath(_root, provider.FullPath), local, content, reason));
            return local;
        }

        /// <summary>
        /// A new mod also gets what the animations' own timelines play from the mod: effects, the
        /// sounds and textures those use in turn, and so on. The timelines name them by game path
        /// and keep doing so wherever the animation moves, so each comes along unchanged, in the
        /// options it is in, but for what the options of new groups hold themselves (see
        /// <see cref="StaysInItsOption"/>). In place, the rest of the mod stays anyway.
        /// </summary>
        private void AddCompanions()
        {
            foreach (var companion in Companions.Where(StaysInItsOption))
            {
                var output = Result.GetContainer(companion.From.Address);
                if (GamePath.FindKey((companion.Swap ? output.FileSwaps : output.Files) ?? [], companion.Path) != null ||
                    (companion.Swap ? companion.Target : OutputLocal(companion)) is not { } target) continue;
                (companion.Swap ? output.GetOrCreateFileSwaps() : output.GetOrCreateFiles())[companion.Path] = target;
                _plan.Changes.Add(new GearPlanChange("Reference", companion.From.Label, companion.Path, "kept: the animation plays it"));
            }
        }

        /// <summary>
        /// Whether a new mod needs a companion in the option it is in. Once the animation is in option
        /// groups, only options that load it without holding it do.
        /// </summary>
        private bool StaysInItsOption(Companion companion)
            => !InSlotGroups && !_request.EveryVersion || NewOptionsLoad(companion.From, companion.Path);

        /// <summary>
        /// Whether options of new groups load <paramref name="path"/> from <paramref name="holder"/>: they don't hold it, and it
        /// can be on with the container they were taken from. Another option of a single-select group never was.
        /// </summary>
        private bool NewOptionsLoad(ModContainer holder, string path)
            => _loadedElsewhere.Any(l => l.Paths.Contains(path) &&
                (holder.Group is not { } group || group.Type.Equals("Multi", StringComparison.OrdinalIgnoreCase) ||
                 l.From.Contains(holder) || l.From.All(c => c.Group != group)));

        private readonly Dictionary<string, string> _unchangedCopies = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The one copy a new mod gets of the mod file at <paramref name="full"/>, planned when it is first asked for.</summary>
        private string CopyUnchanged(string full, string reason)
        {
            // The context finds a copy only once the result uses it, which an option still being made does not.
            if (!_unchangedCopies.TryGetValue(full, out var copy) && (copy = _context.UnchangedCopy(full)) == null)
            {
                var relative = Path.GetRelativePath(_root, full);
                copy = _locals.Reserve(relative, null);
                _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Copy, relative, copy, null, reason));
                _context.NoteUnchangedCopy(full, copy);
            }
            return _unchangedCopies[full] = copy;
        }

        /// <summary>
        /// Where the result has a companion's file: its own in the mod the conversion edits, and in a
        /// new mod the one copy every option shares, or null where there is no file to copy.
        /// </summary>
        private string? OutputLocal(Companion companion)
        {
            if (_request.Mode.EditsSourceMod()) return companion.Target;
            string full;
            try { full = PathSafety.ResolveRelative(_root, GamePath.ToLocal(companion.Target)); }
            catch (InvalidDataException) { return null; }
            if (!File.Exists(full)) return null;
            _plan.InputFiles.Add(full);
            return GamePath.ToLocal(CopyUnchanged(full, "played by the animation"));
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

        private PapPath? FromLocation(ushort race, string location)
        {
            if (PapPath.TryParse($"chara/human/c{race:D4}/animation/{location}.pap", out var path)) return path;
            Block("invalid_destination", $"'{location}' is not an animation location.");
            return null;
        }

        private byte[]? Local(string fullPath)
        {
            if (_localCache.TryGetValue(fullPath, out var cached)) return cached;
            byte[]? bytes = null;
            if (File.Exists(fullPath))
            {
                PathSafety.EnsureContained(_root, fullPath, requireExisting: true);
                bytes = File.ReadAllBytes(fullPath);
                _plan.InputFiles.Add(fullPath);
            }
            else Block("missing_local_file", $"{Path.GetRelativePath(_root, fullPath)} is referenced by the mod but does not exist.");
            _localCache[fullPath] = bytes;
            return bytes;
        }

        private byte[]? Game(string path)
        {
            if (_gameCache.TryGetValue(path, out var cached)) return cached;
            byte[]? bytes;
            try { bytes = _owner._game.ReadFile(path); }
            catch (Exception) { bytes = null; }
            return _gameCache[path] = bytes;
        }

        private void Note(string code, string message) => Warn(code, message);

        private void Warn(string code, string message) => _plan.Report(code, message, false);

        private void Block(string code, string message) => _plan.Report(code, message, true);
    }
}

/// <summary>Checks a published animation conversion: every planned output resolves to the planned bytes.</summary>
public static class AnimationConversionVerifier
{
    public static List<VerificationIssue> Verify(string modDirectory, AnimationConversionPlan plan)
    {
        var issues = new List<VerificationIssue>();
        var mod = PenumbraMod.Load(modDirectory);
        var mapped = mod.Containers.SelectMany(c => c.FileEntries().Select(e => (Path: GamePath.Normalize(e.Key), Local: GamePath.NormalizeLocal(e.Local))))
            .ToHashSet();
        foreach (var output in plan.Outputs)
        {
            if (!mapped.Contains((output.GamePath, GamePath.NormalizeLocal(output.Local))))
            {
                issues.Add(new VerificationIssue(true, $"{output.Scope}: {output.GamePath} does not point to {output.Local}."));
                continue;
            }
            var full = PathSafety.ResolveRelative(modDirectory, GamePath.ToLocal(output.Local));
            if (!File.Exists(full))
            {
                issues.Add(new VerificationIssue(true, $"{output.Local} (for {output.GamePath}) does not exist."));
                continue;
            }
            var bytes = File.ReadAllBytes(full);
            if (AnimationConversionPlan.Hash(bytes) != output.Hash)
                issues.Add(new VerificationIssue(true, $"{output.Local} differs from the previewed output."));
            try
            {
                if (output.GamePath.EndsWith(".tmb", StringComparison.Ordinal)) _ = TmbTimeline.Parse(bytes);
                else _ = new PapFile(bytes);
            }
            catch (InvalidDataException ex) { issues.Add(new VerificationIssue(true, $"{output.Local} cannot be read: {ex.Message}")); }
        }
        return issues;
    }
}
