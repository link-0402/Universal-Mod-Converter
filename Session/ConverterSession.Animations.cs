using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Services;

namespace UniversalModConverter.Session;

/// <summary>
/// Target selection for animations: the slots an idle plays in, swapping emotes and expressions,
/// and retargeting between races.
/// </summary>
public sealed partial class ConverterSession
{
    /// <summary>What an emote, expression or other animation does. Idles choose with <see cref="AnimationOutputSlots"/> instead.</summary>
    public AnimationOperation AnimationOperation { get; private set; } = AnimationOperation.Swap;

    /// <summary>
    /// Idles: the slots the animation plays in once converted. Its current slot is one of them
    /// only while ticked: unticked, converting in place moves the animation away from it.
    /// </summary>
    public IReadOnlySet<int> AnimationOutputSlots => _animationOutputSlots;
    private readonly SortedSet<int> _animationOutputSlots = [];

    /// <summary>Idles: also retarget the animation to other races, in every slot it plays in.</summary>
    public bool AnimationAlsoRetargets { get; private set; }

    /// <summary>
    /// An expression added to this mod where the animation is (it goes into an option group),
    /// when several options hold their own version of the animation: the one whose version the
    /// group uses, or null until the user chooses.
    /// </summary>
    public ContainerAddress? AnimationSourceContainer { get; private set; }

    /// <summary>
    /// Whether the user has to choose <see cref="AnimationSourceContainer"/> for the selection:
    /// slot groups, or an expression's group added to this mod, can each hold only one version.
    /// </summary>
    public bool NeedsAnimationSourceContainer
        => Source?.Animation is { HasVariants: true } animation &&
           (GroupsSlots(animation) || ExpressionAtSource(animation) && EffectiveOutputMode == ConversionOutputMode.AddToMod);

    /// <summary>Whether the selected idle goes into slot groups (see <see cref="GroupsSlots"/>).</summary>
    public bool AnimationSlotGroups => Source?.Animation is { } animation && GroupsSlots(animation);

    /// <summary>
    /// Whether the plan adds an expression to this mod where the animation is. That goes into an
    /// option group beside the original (see <see cref="AnimationConversionPlanner.ExpressionGroupName"/>).
    /// </summary>
    public bool AddsExpressionGroup
        => EffectiveOutputMode == ConversionOutputMode.AddToMod &&
           (_queue.Count > 0
               ? RunEntries.Any(e => e.Task.AnimationRequest?.ExpressionAtSource == true)
               : Source?.Animation is { } animation && ExpressionAtSource(animation));

    /// <summary>Emote swap, or an idle swapped to a looped emote: the destination emote, or 0.</summary>
    public uint AnimationTargetEmote { get; private set; }

    /// <summary>
    /// Emote swap: the emotes ticked to be added to the plan at once, one entry each (see
    /// <see cref="EnqueueTickedEmotes"/>). They do not change what the cards describe.
    /// </summary>
    public IReadOnlySet<uint> AnimationTickedEmotes => _tickedEmotes;
    private readonly HashSet<uint> _tickedEmotes = [];

    /// <summary>
    /// Emote swap, where options of the mod each have their own version of the animation (see
    /// <see cref="OffersEveryVersion"/>): every version becomes an option of a group per destination
    /// emote, rather than one being chosen, or the other way round (see
    /// <see cref="AnimationGroupPerVersion"/>). On by default.
    /// </summary>
    public bool AnimationEveryVersion { get; private set; } = true;

    /// <summary>
    /// With <see cref="AnimationEveryVersion"/>: each version gets a group whose options are the
    /// destination emotes, rather than each emote a group whose options are the versions (see
    /// <see cref="AnimationConversionRequest.GroupPerVersion"/>). On by default where each version
    /// already sits alone in a group of its own.
    /// </summary>
    public bool AnimationGroupPerVersion { get; private set; }

    /// <summary>
    /// Whether the swap goes to the other kind: an idle to a looped emote (see
    /// <see cref="AnimationTargetEmote"/>) instead of its slots, or a looped emote into idle slots
    /// of <see cref="AnimationTargetFamily"/> (see <see cref="AnimationOutputSlots"/>) instead of
    /// another emote. Pairs by role (see <see cref="LoopRoles"/>).
    /// </summary>
    public bool AnimationAcrossKinds { get; private set; }

    /// <summary>
    /// The family of the idle slots the selection goes to: an idle's own family by default, or
    /// another one (a standing idle to chair sitting, say); for a looped emote, the one chosen.
    /// </summary>
    public string AnimationTargetFamily { get; private set; } = IdleSlots.Families[0].Key;

    public ushort AnimationSourceRace { get; private set; }

    /// <summary>
    /// The races the retarget writes for: the ticked ones that can be given the animation where it
    /// goes now (see <see cref="RetargetRaces"/>). A tick another slot or emote rules out counts for
    /// nothing until the race is listed again.
    /// </summary>
    public IReadOnlyList<ushort> AnimationTargetRaces
        => _animationTargetRaces.Count > 0 && Source?.Animation is { } source
            ? [.. _animationTargetRaces.Where(RetargetRaces(source).Contains)]
            : [];

    private readonly SortedSet<ushort> _animationTargetRaces = [];

    /// <summary>
    /// Retargeting into a new mod: whether it holds the source race's animation too, as the
    /// source race's tick in the race list says. Only a new mod asks (see <see cref="AnimationSourceRaceStays"/>).
    /// </summary>
    public bool AnimationIncludesSourceRace { get; private set; } = true;

    /// <summary>
    /// Whether the source race keeps its animation, which is what its tick shows: adding to this
    /// mod always keeps it, converting in place moves it to the target races (unless the idle
    /// goes into slot groups, where it keeps a group of its own), and a new mod follows
    /// <see cref="AnimationIncludesSourceRace"/>.
    /// </summary>
    public bool AnimationSourceRaceStays => PlanOutputMode.KeepsSourceRace(AnimationIncludesSourceRace, AnimationSlotGroups);

    private bool _emotesLoading;

    /// <summary>The slots the selection can go to, those of <see cref="AnimationTargetFamily"/>, in slot order.</summary>
    public IReadOnlyList<IdleSlot> AnimationSlots
        => Source?.Animation is { } source && SlotFamily(source) is { } family
            ? GameData.Animations.IdleSlots(family)
            : [];

    private string? SlotFamily(AnimationSource source)
        => source.Kind is AnimationSourceKind.Idle or AnimationSourceKind.Emote ? AnimationTargetFamily : null;

    /// <summary>
    /// The index of the idle's own slot among <see cref="AnimationSlots"/>, or -1: a looped emote
    /// has none, and neither has an idle going to another family's slots.
    /// </summary>
    private int OwnSlotIndex(AnimationSource source)
        => source.Kind == AnimationSourceKind.Idle && source.Family == AnimationTargetFamily ? source.SlotIndex : -1;

    /// <summary>Whether the slot is where the idle plays now.</summary>
    public bool IsCurrentSlot(AnimationSource source, IdleSlot slot) => slot.Index == OwnSlotIndex(source);

    /// <summary>Whether the swap can go to the other kind: any idle can, an emote only when it loops.</summary>
    public bool CanSwapAcrossKinds(AnimationSource source) => source.Kind switch
    {
        AnimationSourceKind.Idle  => true,
        AnimationSourceKind.Emote => GameData.Animations.EmotesReady && GameData.Animations.FindEmote(source.EmoteId) is { IsLooped: true },
        _                         => false,
    };

    /// <summary>Whether the selection goes to idle slots: an idle not swapped to an emote, or a looped emote swapped into slots.</summary>
    private bool TargetsSlots(AnimationSource source) => source.Kind switch
    {
        AnimationSourceKind.Idle  => !AnimationAcrossKinds,
        AnimationSourceKind.Emote => AnimationAcrossKinds && AnimationOperation == AnimationOperation.Swap,
        _                         => false,
    };

    /// <summary>Whether the selection is an idle swapped to a looped emote.</summary>
    private bool IdleToEmote(AnimationSource source) => source.Kind == AnimationSourceKind.Idle && AnimationAcrossKinds;

    /// <summary>Whether the selection is a looped emote swapped into idle slots.</summary>
    private bool EmoteToSlots(AnimationSource source) => source.Kind == AnimationSourceKind.Emote && TargetsSlots(source);

    /// <summary>All emotes with body animations, or null while they are being read.</summary>
    public IReadOnlyList<EmoteInfo>? AnimationEmotes
    {
        get
        {
            if (GameData.Animations.EmotesReady) return GameData.Animations.Emotes;
            if (!_emotesLoading)
            {
                _emotesLoading = true;
                System.Threading.Tasks.Task.Run(() => _ = GameData.Animations.Emotes);
            }
            return null;
        }
    }

    /// <summary>The game's Expressions list, or null while it is being read (with the emotes).</summary>
    public IReadOnlyList<ExpressionInfo>? AnimationExpressions
        => AnimationEmotes == null ? null : GameData.Animations.Expressions;

    public bool CanSwapAnimation
        => Source?.Animation is { Kind: AnimationSourceKind.Idle or AnimationSourceKind.Emote or AnimationSourceKind.Expression };

    /// <summary>A facial expression: it can only be swapped to another expression.</summary>
    public bool IsFacialAnimation => Source?.Animation is { Kind: AnimationSourceKind.Expression };

    // ── What the selection does ─────────────────────────────────────────────

    /// <summary>Whether the idle stays in its current slot.</summary>
    private bool StaysInSlot(AnimationSource source) => TargetsSlots(source) && _animationOutputSlots.Contains(OwnSlotIndex(source));

    /// <summary>The ticked slots other than the idle's current one (see <see cref="OwnSlotIndex"/>), in slot order.</summary>
    private List<IdleSlot> OtherOutputSlots(AnimationSource source)
        => TargetsSlots(source) ? [.. AnimationSlots.Where(s => s.Index != OwnSlotIndex(source) && _animationOutputSlots.Contains(s.Index))] : [];

    /// <summary>
    /// The slots the animation plays in once converted, in slot order: the ticked ones, and an
    /// idle's current one also while adding to this mod, which always keeps it there (see
    /// <see cref="AnimationConversionRequest.PlayedSlots"/>).
    /// </summary>
    private List<IdleSlot> PlayedSlots(AnimationSource source)
        => TargetsSlots(source)
            ? [.. AnimationSlots.Where(s => _animationOutputSlots.Contains(s.Index) ||
                                           s.Index == OwnSlotIndex(source) && PlanOutputMode.KeepsSource())]
            : [];

    /// <summary>
    /// Whether the animation goes into a single-select option group per race, with an option per
    /// slot it plays in (see <see cref="PlayedSlots"/>) after a "-" every group starts on, rather
    /// than into every ticked slot at once: whenever it plays in more than one slot.
    /// </summary>
    private bool GroupsSlots(AnimationSource source) => PlayedSlots(source).Count > 1;

    /// <summary>The name slot groups start with: the slots' family's, "Standing idle".</summary>
    public string SlotGroupName(AnimationSource source)
        => SlotFamily(source) is { } family && IdleSlots.GetFamily(family) is { } descriptor ? descriptor.Label : "Idle";

    /// <summary>Whether the animation goes somewhere else: an idle to another slot or an emote, or any other swap.</summary>
    private bool Moves(AnimationSource source)
        => source.Kind == AnimationSourceKind.Idle
            ? IdleToEmote(source) || OtherOutputSlots(source).Count > 0
            : AnimationOperation == AnimationOperation.Swap;

    private bool Retargets(AnimationSource source)
        => source.Kind == AnimationSourceKind.Idle ? AnimationAlsoRetargets : AnimationOperation == AnimationOperation.Retarget;

    /// <summary>
    /// Whether the expression is attached where the animation already is: "Only add an
    /// expression", or an idle that stays in its current slot. Added to this mod, that goes into
    /// an option group. Slot groups carry the expression in every option instead.
    /// </summary>
    private bool ExpressionAtSource(AnimationSource source)
        => source.Kind == AnimationSourceKind.Idle
            ? AttachExpression && StaysInSlot(source) && !GroupsSlots(source)
            : AnimationOperation == AnimationOperation.Expression;

    /// <summary>What the selected animation's conversion would do, for the output options (see <see cref="AnimationContents"/>).</summary>
    private PlanContents SelectionContents(AnimationSource source)
    {
        if (UsesEveryVersion(source))
            return AnimationGroupPerVersion ? PlanContents.AnimationEmotesPerVersion : PlanContents.AnimationVersionsPerEmote;
        var contents = PlanContents.None;
        if (Moves(source)) contents |= PlanContents.AnimationSwap;
        if (GroupsSlots(source)) contents |= PlanContents.AnimationSlotGroups;
        if (Retargets(source)) contents |= PlanContents.AnimationRetarget;
        if (ExpressionAtSource(source)) contents |= PlanContents.AnimationExpression;
        return contents == PlanContents.None ? PlanContents.AnimationSwap : contents;
    }

    /// <summary>What an animation conversion does in the current output mode, for the output options' sentences.</summary>
    private PlanContents AnimationContents(AnimationConversionRequest? request)
    {
        if (request == null) return PlanContents.AnimationSwap;
        request = request.ForMode(PlanOutputMode);
        // An emote's groups say themselves where the animation goes and whether it stays where it was.
        if (request.EveryVersion)
            return request.GroupPerVersion ? PlanContents.AnimationEmotesPerVersion : PlanContents.AnimationVersionsPerEmote;
        if (request.ChoosesEmote) return PlanContents.AnimationEmoteChoice;
        var contents = PlanContents.None;
        if (request.Operation == AnimationOperation.Swap && !request.Variants.IsDefault &&
            request.Variants.Any(v => !AnimationConversionRequest.IsOwnSlot(v)))
            contents |= PlanContents.AnimationSwap;
        if (request.InSlotGroups) contents |= PlanContents.AnimationSlotGroups;
        if (!request.TargetRaces.IsDefaultOrEmpty) contents |= PlanContents.AnimationRetarget;
        if (request.ExpressionAtSource) contents |= PlanContents.AnimationExpression;
        return contents == PlanContents.None ? PlanContents.AnimationSwap : contents;
    }

    // ── Choices ─────────────────────────────────────────────────────────────

    private void ResetAnimationTarget(AnimationSource source)
    {
        AnimationOperation = source.Kind == AnimationSourceKind.Other ? AnimationOperation.Retarget : AnimationOperation.Swap;
        AnimationAlsoRetargets = false;
        AnimationTargetEmote = 0;
        _tickedEmotes.Clear();
        AnimationEveryVersion = true;
        AnimationGroupPerVersion = VersionsInOwnGroups(source);
        AnimationAcrossKinds = false;
        AnimationTargetFamily = source.Kind == AnimationSourceKind.Idle && IdleSlots.GetFamily(source.Family ?? string.Empty) != null
            ? source.Family!
            : IdleSlots.Families[0].Key;
        AnimationSourceContainer = null;
        AttachExpression = false;
        AnimationIncludesSourceRace = true;
        _animationOutputSlots.Clear();
        _animationTargetRaces.Clear();
        AnimationSourceRace = source.Races.Contains((ushort)101) ? (ushort)101 : source.Races.FirstOrDefault();
    }

    public void SetAnimationOperation(AnimationOperation operation)
    {
        if (operation == AnimationOperation || operation == AnimationOperation.Swap && !CanSwapAnimation) return;
        if (IsFacialAnimation && operation != AnimationOperation.Swap) return;
        AnimationOperation = operation;
        MarkDirty();
    }

    /// <summary>Ticks or unticks one of the idle's slots: its current one, or one a swap writes something for.</summary>
    public void SetAnimationOutputSlot(int index, bool ticked)
    {
        if (ticked && (Source?.Animation is not { } source || AnimationSlots.FirstOrDefault(s => s.Index == index) is not { } slot ||
                       index != OwnSlotIndex(source) && !CanSwapToIdleSlot(source, slot))) return;
        if (ticked ? !_animationOutputSlots.Add(index) : !_animationOutputSlots.Remove(index)) return;
        MarkDirty();
    }

    /// <summary>
    /// Swaps an idle to a looped emote or back to its slots, or a looped emote into idle slots or
    /// back to another emote. Ticked slots are kept for switching back; the chosen emote is cleared,
    /// since the two lists differ (an idle goes only to looped emotes).
    /// </summary>
    public void SetAnimationAcrossKinds(bool across)
    {
        if (across == AnimationAcrossKinds || across && (Source?.Animation is not { } source || !CanSwapAcrossKinds(source))) return;
        AnimationAcrossKinds = across;
        AnimationTargetEmote = 0;
        MarkDirty();
    }

    /// <summary>An idle, or a looped emote swapped into idle slots: the family to choose the slots from. Its ticks are cleared.</summary>
    public void SetAnimationTargetFamily(string family)
    {
        if (family == AnimationTargetFamily || IdleSlots.GetFamily(family) == null) return;
        AnimationTargetFamily = family;
        _animationOutputSlots.Clear();
        MarkDirty();
    }

    public void SetAnimationAlsoRetargets(bool retargets)
    {
        if (retargets == AnimationAlsoRetargets) return;
        AnimationAlsoRetargets = retargets;
        MarkDirty();
    }

    public void SetAnimationSourceContainer(ContainerAddress? address)
    {
        if (address == AnimationSourceContainer) return;
        AnimationSourceContainer = address;
        MarkDirty();
    }

    public void SetAnimationTargetEmote(uint id)
    {
        if (id == AnimationTargetEmote) return;
        // Shared with expression swaps, which place the face either way. An idle goes only to a looped emote.
        if (Source?.Animation is { Kind: AnimationSourceKind.Emote or AnimationSourceKind.Idle } source && GameData.Animations.EmotesReady &&
            GameData.Animations.FindEmote(id) is { } emote &&
            (!CanSwapToEmote(source, emote) || source.Kind == AnimationSourceKind.Idle && !emote.IsLooped)) return;
        AnimationTargetEmote = id;
        MarkDirty();
    }

    /// <summary>Whether the emote can be ticked for adding to the plan: one the selection could be swapped to.</summary>
    public bool CanTickEmote(AnimationSource source, EmoteInfo emote)
        => source.Kind == AnimationSourceKind.Emote && emote.Id != source.EmoteId && CanSwapToEmote(source, emote);

    public void SetAnimationEmoteTicked(uint id, bool ticked)
    {
        if (ticked && (Source?.Animation is not { } source || !GameData.Animations.EmotesReady ||
                       GameData.Animations.FindEmote(id) is not { } emote || !CanTickEmote(source, emote))) return;
        if (ticked) _tickedEmotes.Add(id);
        else _tickedEmotes.Remove(id);
    }

    /// <summary>Ticks every emote of <paramref name="emotes"/> that can be ticked.</summary>
    public void TickEmotes(IEnumerable<EmoteInfo> emotes)
    {
        foreach (var emote in emotes) SetAnimationEmoteTicked(emote.Id, true);
    }

    public void ClearTickedEmotes() => _tickedEmotes.Clear();

    /// <summary>
    /// Whether the selection can turn every version of the animation into an option (see
    /// <see cref="AnimationConversionRequest.EveryVersion"/>): an emote swapped to another emote,
    /// whose options, two at least, of one group or several, have versions of their own.
    /// </summary>
    public bool OffersEveryVersion(AnimationSource source)
        => source is { Kind: AnimationSourceKind.Emote, HasVariants: true } &&
           AnimationOperation == AnimationOperation.Swap && !EmoteToSlots(source) &&
           AnimationSwapChoices.HasVersions(source.Providers.Select(p => p.Address));

    /// <summary>
    /// Whether the selection's swap turns every version into an option: whenever it can and the
    /// box is ticked, for one emote added as for several. Unticked, a swap to one emote converts each
    /// version where it is, and a swap to several needs one version chosen.
    /// </summary>
    private bool UsesEveryVersion(AnimationSource source) => AnimationEveryVersion && OffersEveryVersion(source);

    /// <summary>
    /// Whether the source's versions each sit alone in a group of their own, in an option named after
    /// the emote, the mod being laid out a group per version already: then a group per version is
    /// what fits it (see <see cref="AnimationSwapChoices.InGroupsPerVersion"/>).
    /// </summary>
    private bool VersionsInOwnGroups(AnimationSource source)
        => source.Kind == AnimationSourceKind.Emote && AnimationSwapChoices.InGroupsPerVersion(
            source.Providers.Select(p => (p.Address, p.Label)), SourceEmoteLabel(source));

    /// <summary>The source emote's own name, as a swap to it names its option, without what it shares its animations with.</summary>
    private string SourceEmoteLabel(AnimationSource source)
        => (GameData.Animations.EmotesReady ? GameData.Animations.FindEmote(source.EmoteId)?.Name : null) ?? source.Label;

    public void SetAnimationEveryVersion(bool every)
    {
        if (every == AnimationEveryVersion) return;
        AnimationEveryVersion = every;
        MarkDirty();
    }

    public void SetAnimationGroupPerVersion(bool perVersion)
    {
        if (perVersion == AnimationGroupPerVersion) return;
        AnimationGroupPerVersion = perVersion;
        MarkDirty();
    }

    private AnimationSource? _swapTargetsFor;
    private readonly Dictionary<object, bool> _swapTargets = new();

    /// <summary>
    /// Whether a swap to the emote writes anything: the game has a file to load, the race's own or a
    /// race's it borrows from, at one of the destinations for one of the source's races at least.
    /// </summary>
    public bool CanSwapToEmote(AnimationSource source, EmoteInfo emote)
        => GameHasForSourceRaces(source, emote, () => EmoteVariant(source, emote).AllDestinations);

    /// <summary>Whether a swap into the idle slot writes anything; see <see cref="CanSwapToEmote"/>.</summary>
    public bool CanSwapToIdleSlot(AnimationSource source, IdleSlot slot)
        => GameHasForSourceRaces(source, slot, () => SlotVariant(source, slot).Locations.Values);

    private bool GameHasForSourceRaces(AnimationSource source, object target, Func<IEnumerable<string>> destinations)
    {
        if (!ReferenceEquals(source, _swapTargetsFor))
        {
            _swapTargetsFor = source;
            _swapTargets.Clear();
        }
        if (_swapTargets.TryGetValue(target, out var known)) return known;
        var locations = destinations().Distinct(StringComparer.Ordinal).ToList();
        return _swapTargets[target] = source.Races.Any(race =>
            locations.Any(location => GameData.Animations.FileExists(LoadedPapPath(race, location))));
    }

    public void SetAnimationSourceRace(ushort race)
    {
        if (race == AnimationSourceRace || Source?.Animation is not { } source || !source.Races.Contains(race)) return;
        AnimationSourceRace = race;
        _animationTargetRaces.Remove(race);
        MarkDirty();
    }

    private AnimationSource? _idleOutputsFor;
    private string _idleOutputsKey = string.Empty;
    private IReadOnlyList<string> _idleOutputs = [];

    /// <summary>
    /// The locations an idle conversion writes, for any race: those of every slot it plays in (see
    /// <see cref="PlayedSlots"/>), the current one's being the idle's own, or the looped emote's
    /// it goes to.
    /// </summary>
    private IReadOnlyList<string> IdleOutputLocations(AnimationSource source)
    {
        var key = $"{AnimationTargetFamily}/{string.Join(",", _animationOutputSlots)}/{PlanOutputMode}/{AnimationAcrossKinds}/{AnimationTargetEmote}";
        if (!ReferenceEquals(source, _idleOutputsFor) || key != _idleOutputsKey)
        {
            _idleOutputsFor = source;
            _idleOutputsKey = key;
            _idleOutputs = IdleToEmote(source)
                ? AnimationTargetEmote == 0 ? [] : EmoteVariant(source).AllDestinations.Distinct(StringComparer.Ordinal).ToList()
                : PlayedSlots(source)
                    .SelectMany(s => s.Index == OwnSlotIndex(source) ? source.Locations : SlotVariant(source, s).Locations.Values)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
        }
        return _idleOutputs;
    }

    /// <summary>
    /// Where a retarget writes the animation: an idle's ticked slots (its own until one is
    /// ticked) or the looped emote it goes to, or where the animation is.
    /// </summary>
    private IReadOnlyList<string> RetargetLocations(AnimationSource source)
        => source.Kind == AnimationSourceKind.Idle && IdleOutputLocations(source) is { Count: > 0 } outputs ? outputs : source.Locations;

    private AnimationSource? _retargetRacesFor;
    private string _retargetRacesKey = string.Empty;
    private IReadOnlyList<ushort> _retargetRaces = [];

    /// <summary>
    /// The races a retarget can give the source's animation: those that load a file at their own
    /// path, at one of the locations it writes at least (see <see cref="RetargetLocations"/>).
    /// A race that borrows another race's file plays whatever that race's copy becomes, so it is
    /// not listed; the plan names it among the races each new file covers.
    /// </summary>
    public IReadOnlyList<ushort> RetargetRaces(AnimationSource source)
    {
        var locations = RetargetLocations(source);
        var key = string.Join("|", locations);
        if (!ReferenceEquals(source, _retargetRacesFor) || key != _retargetRacesKey)
        {
            _retargetRacesFor = source;
            _retargetRacesKey = key;
            var own = new List<ushort>();
            var borrowers = new Dictionary<ushort, SortedSet<ushort>>();
            foreach (var race in GenderRaces.Playable)
            foreach (var location in locations)
            {
                var loaded = LoadedPapPath(race, location);
                if (!GameData.Animations.FileExists(loaded) || !PapPath.TryParse(loaded, out var path)) continue;
                if (path.Race == race)
                {
                    if (own.LastOrDefault() != race) own.Add(race);
                }
                else if (borrowers.TryGetValue(path.Race, out var set)) set.Add(race);
                else borrowers[path.Race] = [race];
            }
            _retargetRaces = own;
            _retargetBorrowers = borrowers.ToDictionary(p => p.Key, p => (IReadOnlyList<ushort>)[.. p.Value]);
        }
        return _retargetRaces;
    }

    private Dictionary<ushort, IReadOnlyList<ushort>> _retargetBorrowers = new();

    /// <summary>
    /// The races that play <paramref name="lender"/>'s file where a retarget writes, and so get its
    /// copy: they borrow it, and are not listed themselves (see <see cref="RetargetRaces"/>).
    /// </summary>
    public IReadOnlyList<ushort> RetargetBorrowers(AnimationSource source, ushort lender)
    {
        RetargetRaces(source);
        return _retargetBorrowers.TryGetValue(lender, out var races) ? races : [];
    }

    public void SetAnimationTargetRace(ushort race, bool included)
    {
        if (race == AnimationSourceRace && included) return;
        if (included && (Source?.Animation is not { } source || !RetargetRaces(source).Contains(race))) return;
        if (included ? !_animationTargetRaces.Add(race) : !_animationTargetRaces.Remove(race)) return;
        MarkDirty();
    }

    /// <summary>Ticks or unticks the source race; only a new mod leaves that choice to the user.</summary>
    public void SetAnimationIncludesSourceRace(bool include)
    {
        if (include == AnimationIncludesSourceRace || !PlanOutputMode.IsNewMod()) return;
        AnimationIncludesSourceRace = include;
        MarkDirty();
    }

    // ── Readiness and the request ───────────────────────────────────────────

    /// <summary>Why the animation inputs are incomplete, or null.</summary>
    private string? AnimationBlockReason(AnimationSource source) => source.Kind switch
    {
        AnimationSourceKind.Idle       => IdleBlockReason(source) ?? ExpressionBlockReason(),
        AnimationSourceKind.Expression => OperationBlockReason(source),
        _                              => OperationBlockReason(source) ?? ExpressionBlockReason(),
    };

    private string? IdleBlockReason(AnimationSource source)
    {
        if (IdleToEmote(source))
        {
            if (AnimationEmotes == null) return "Reading the emote list";
            if (GameData.Animations.FindEmote(AnimationTargetEmote) is not { IsLooped: true })
                return "Choose the looped emote the animation moves to.";
            return AnimationAlsoRetargets ? RetargetBlockReason(source) : null;
        }
        if (_animationOutputSlots.Count == 0)
            return OwnSlotIndex(source) < 0
                ? "Tick the slots the animation should play in."
                : "Tick the slots the animation should play in (its current one to keep or convert it there).";
        if (_animationOutputSlots.All(index => index == OwnSlotIndex(source)) && !AnimationAlsoRetargets && !AttachExpression)
            return "It already plays in its current slot. Tick another slot, or retarget it or attach an expression.";
        if (AnimationAlsoRetargets && RetargetBlockReason(source) is { } reason) return reason;
        return SourceContainerBlockReason(source);
    }

    /// <summary>Why the version a new option group uses still has to be chosen, or null.</summary>
    private string? SourceContainerBlockReason(AnimationSource source)
        => NeedsAnimationSourceContainer && source.Providers.All(p => p.Address != AnimationSourceContainer)
            ? "Several options have their own version of this animation; choose the one " +
              (GroupsSlots(source) ? "the slot groups use." : "the expression's option group uses.")
            : null;

    private string? RetargetBlockReason(AnimationSource source)
    {
        if (!source.Races.Contains(AnimationSourceRace)) return "Choose the race to retarget from.";
        return AnimationTargetRaces.Count == 0 ? "Choose at least one race to retarget to." : null;
    }

    private string? OperationBlockReason(AnimationSource source)
    {
        if (AnimationOperation == AnimationOperation.Expression) return SourceContainerBlockReason(source);
        if (AnimationOperation == AnimationOperation.Retarget) return RetargetBlockReason(source);

        switch (source.Kind)
        {
            case AnimationSourceKind.Expression:
                if (AnimationExpressions == null) return "Reading the expression list";
                if (GameData.Animations.FindExpression(AnimationTargetEmote) is not { } target) return "Choose the expression the face moves to.";
                if (target.Id == source.EmoteId || FacePose(source) == target.Pose) return "Choose a different expression than the current one.";
                return target.OwnPack ? null : $"{target.Name} is kept in the shared face pack with every other face, so it cannot be replaced.";
            case AnimationSourceKind.Emote when EmoteToSlots(source):
                if (_animationOutputSlots.Count == 0) return "Tick the idle slots the emote should play in.";
                return SourceContainerBlockReason(source);
            case AnimationSourceKind.Emote:
                if (AnimationEmotes == null) return "Reading the emote list";
                if (AnimationTargetEmote == 0) return "Choose the emote the animation moves to.";
                return AnimationTargetEmote == source.EmoteId ? "Choose a different emote than the current one." : null;
            default:
                return "Only idles and emotes can be swapped. Retarget this animation instead.";
        }
    }

    /// <summary>Builds the planner request from the current inputs; null when they are incomplete.</summary>
    private AnimationConversionRequest? BuildAnimationRequest(AnimationSource source)
    {
        if (AnimationBlockReason(source) != null) return null;
        var request = new AnimationConversionRequest(source.Locations, AnimationOperation, OutputMode, DescribeAnimation(source))
        {
            Expression      = source.Kind == AnimationSourceKind.Expression ? null : CurrentExpression(source),
            SourceContainer = NeedsAnimationSourceContainer ? AnimationSourceContainer : null,
        };
        // An idle goes to every ticked slot at once, and is retargeted wherever it goes. Playing in
        // several, every slot becomes an option, in slot order. Its own slot is always among the
        // variants, leaving it where it is: whether it counts is decided when the plan is made,
        // in the output mode it is made in (see AnimationConversionRequest.PlayedSlots).
        // Swapped to a looped emote instead, it goes there alone, retargeted on the way all the same.
        // Going to another family's slots, it has no slot of its own among them, like a looped emote.
        if (source.Kind == AnimationSourceKind.Idle)
            return request with
            {
                Variants          = IdleToEmote(source)
                                        ? [EmoteVariant(source)]
                                        : [.. AnimationSlots.Where(s => s.Index == OwnSlotIndex(source) || _animationOutputSlots.Contains(s.Index))
                                            .Select(slot => SlotVariant(source, slot))],
                StaysAtSource     = StaysInSlot(source),
                SlotGroupName     = IdleToEmote(source) ? null : SlotGroupName(source),
                SourceRace        = AnimationAlsoRetargets ? AnimationSourceRace : (ushort)0,
                TargetRaces       = AnimationAlsoRetargets ? [.. AnimationTargetRaces] : [],
                IncludeSourceRace = AnimationIncludesSourceRace,
            };
        if (AnimationOperation == AnimationOperation.Expression) return request;
        // A looped emote goes to every ticked slot, or into slot groups when there are several. It
        // has no slot of its own among them.
        if (EmoteToSlots(source))
            return request with
            {
                Variants      = [.. AnimationSlots.Where(s => _animationOutputSlots.Contains(s.Index)).Select(slot => SlotVariant(source, slot))],
                SlotGroupName = SlotGroupName(source),
            };
        if (AnimationOperation == AnimationOperation.Retarget)
            return request with
            {
                SourceRace        = AnimationSourceRace,
                TargetRaces       = [.. AnimationTargetRaces],
                IncludeSourceRace = AnimationIncludesSourceRace,
            };

        if (source.Kind == AnimationSourceKind.Emote)
            return request with
            {
                Variants         = [EmoteVariant(source)],
                EveryVersion     = UsesEveryVersion(source),
                GroupPerVersion  = UsesEveryVersion(source) && AnimationGroupPerVersion,
                SourceEmoteLabel = SourceEmoteLabel(source),
            };
        return GameData.Animations.FindExpression(AnimationTargetEmote) is { } expression
            ? request with { Variants = [FaceVariant(source, expression)] }
            : null;
    }

    /// <summary>
    /// The source idle's or looped emote's loop moves to the slot's loop, and its start to the
    /// slot's start when both have one.
    /// </summary>
    private static AnimationSwapVariant SlotVariant(AnimationSource source, IdleSlot slot)
        => LoopRoles.Variant(slot.Label, source.Locations, LoopRoles.BodyPrefix + slot.LoopKey,
            slot.StartKey == null ? null : LoopRoles.BodyPrefix + slot.StartKey);

    /// <summary>The pose a facial expression source's packs hold, e.g. <c>smile</c>.</summary>
    private static string FacePose(AnimationSource source)
        => source.Locations.Select(l => l[(l.LastIndexOf('/') + 1)..]).FirstOrDefault() ?? string.Empty;

    /// <summary>Every pack of the face moves to the destination pose, in the same face animation set.</summary>
    private static AnimationSwapVariant FaceVariant(AnimationSource source, ExpressionInfo target)
    {
        var map = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var location in source.Locations)
            map[location] = location[..(location.LastIndexOf('/') + 1)] + target.Pose;
        return new AnimationSwapVariant(target.Name, map.ToImmutable());
    }

    private AnimationSwapVariant EmoteVariant(AnimationSource source)
        => EmoteVariant(source, GameData.Animations.FindEmote(AnimationTargetEmote));

    /// <summary>
    /// An emote's animations pair with the destination's by their positions in the emote (see
    /// <see cref="EmotePairing"/>); an idle's go to a looped emote's by role (see <see cref="LoopRoles"/>).
    /// </summary>
    private AnimationSwapVariant EmoteVariant(AnimationSource source, EmoteInfo? to)
    {
        if (source.Kind == AnimationSourceKind.Idle)
            return to?.Loop is { } loop
                ? LoopRoles.Variant(to.Name, source.Locations, loop.Location, to.Start?.Location)
                : new AnimationSwapVariant(to == null ? "Emote" : to.Name, ImmutableDictionary<string, string>.Empty);
        var from = GameData.Animations.FindEmote(source.EmoteId);
        if (from == null || to == null) return new AnimationSwapVariant(to == null ? "Emote" : to.Name, ImmutableDictionary<string, string>.Empty);
        var provided = from.Timelines.Where(t => source.Locations.Contains(t.Location)).ToList();
        var (map, alsoTo) = EmotePairing.Pair([.. provided.Select(t => t.ForPairing)], [.. to.Timelines.Select(t => t.ForPairing)]);
        return new AnimationSwapVariant(to.Name, map)
        {
            SourceRoles = provided.ToImmutableDictionary(t => t.Location, t => t.Label, StringComparer.Ordinal),
            AlsoTo = alsoTo,
        };
    }

    // ── Descriptions ────────────────────────────────────────────────────────

    private string DescribeAnimation(AnimationSource source)
        => source.Kind == AnimationSourceKind.Idle
            ? DescribeIdle(source)
            : DescribeOperation(source) + (AttachExpression && AnimationOperation != AnimationOperation.Expression
                ? $", with the {ExpressionLabel}"
                : string.Empty);

    /// <summary>
    /// How an expression's description names the version its option group uses. It goes last, so
    /// a version chosen later on the plan row reads the same as one chosen on the card.
    /// </summary>
    private static string VersionSuffix(string label) => $" (the version in '{label}')";

    /// <summary><see cref="VersionSuffix"/> for the version chosen on the card, when one has to be.</summary>
    private string ChosenVersionSuffix(AnimationSource source)
        => NeedsAnimationSourceContainer && source.Providers.FirstOrDefault(p => p.Address == AnimationSourceContainer) is { } chosen
            ? VersionSuffix(chosen.Label)
            : string.Empty;

    /// <summary>
    /// "Standing idle 3 → Standing idle 5 and its own slot, retargeted (races), with the /Smile",
    /// or "Standing idle 3 → a slot choice per race: Standing idle 3, Standing idle 5" in slot groups.
    /// </summary>
    private string DescribeIdle(AnimationSource source)
    {
        var others = OtherOutputSlots(source);
        var moves = others.Count > 0 || IdleToEmote(source);
        var text = DescribeSlots(source);
        if (IdleToEmote(source))
            text += $" → /{GameData.Animations.FindEmote(AnimationTargetEmote)?.Name ?? "?"}";
        if (AnimationAlsoRetargets)
            text += (moves ? ", retargeted " : ": ") + DescribeRetarget();
        if (AttachExpression)
            text += moves || AnimationAlsoRetargets ? $", with the {ExpressionLabel}" : $" + {ExpressionLabel}";
        return text + ChosenVersionSuffix(source);
    }

    /// <summary>The source and the slots it goes to: "Standing idle 3 → Standing idle 5 and its own slot", or a slot choice.</summary>
    private string DescribeSlots(AnimationSource source)
    {
        var others = OtherOutputSlots(source);
        if (GroupsSlots(source))
            return $"{source.Label} → a slot choice per race: " + string.Join(", ", PlayedSlots(source).Select(s => s.Label));
        if (others.Count > 0)
            return $"{source.Label} → " + string.Join(", ", others.Select(s => s.Label)) + (StaysInSlot(source) ? " and its own slot" : string.Empty);
        return source.Label;
    }

    private string DescribeOperation(AnimationSource source)
    {
        if (AnimationOperation == AnimationOperation.Expression)
            return $"{source.Label} + {ExpressionLabel}" + ChosenVersionSuffix(source);
        if (AnimationOperation == AnimationOperation.Retarget)
            return $"{source.Label}: {DescribeRetarget()}";
        if (EmoteToSlots(source))
            return DescribeSlots(source);
        if (source.Kind == AnimationSourceKind.Emote)
            return $"{source.Label} → /{GameData.Animations.FindEmote(AnimationTargetEmote)?.Name ?? "?"}" +
                   (UsesEveryVersion(source) ? " (every version)" : string.Empty);
        return $"{source.Label} → /{GameData.Animations.FindExpression(AnimationTargetEmote)?.Name ?? "?"}";
    }

    /// <summary>"Miqo'te Female → Midlander Female", saying when a new mod leaves the source race out.</summary>
    private string DescribeRetarget()
        => $"{RaceLabel(AnimationSourceRace)} → {string.Join(", ", AnimationTargetRaces.Select(RaceLabel))}" +
           (AnimationIncludesSourceRace ? string.Empty : $" (without {RaceLabel(AnimationSourceRace)} in a new mod)");

    /// <summary>What the selection does, as the plan's summary names it: "Animation swap + expression".</summary>
    private string AnimationTargetDetail(AnimationSource source)
    {
        var moves = Moves(source);
        var retargets = Retargets(source);
        return (moves ? GroupsSlots(source) ? "Slot choice" : "Animation swap" : retargets ? "Race retarget" : "Expression added") +
               (moves && retargets ? " + retarget" : string.Empty) +
               (WantsExpression && (moves || retargets) ? " + expression" : string.Empty);
    }

    // ── Targets other mods already change ───────────────────────────────────
    // A swap writes the target's animations for every race the source has, and a retarget the
    // source's for the target race. What is looked up is what those races play there: their own
    // file where the game has one, or else the one of the race they inherit it from.
    // An idle's slot and race lists mark a target for everything the conversion writes, but
    // "Hide modded" hides it only for what the source fixes, never for a tick in the other list:
    // otherwise ticking a race could hide a slot and ticking a slot a race, and what can be
    // ticked would depend on the order of the clicks.

    /// <summary>
    /// Who already changes the slot as the races the conversion writes for play it, or null. Its
    /// loop and its start both count, the loop the most, so the note says which is changed.
    /// </summary>
    public string? ModdedIdleSlot(AnimationSource source, IdleSlot slot) => ModdedIdleSlot(source, slot, IdleRaces(source));

    /// <summary>
    /// Whether "Hide modded" leaves the slot out of the list: another mod changes it for the races
    /// the conversion writes for whichever races are ticked (see <see cref="OwnIdleRaces"/>).
    /// </summary>
    public bool HidesIdleSlot(AnimationSource source, IdleSlot slot, bool ticked)
        => HideModdedTargets && !ShowsTarget(ModdedIdleSlot(source, slot, OwnIdleRaces(source)), ticked);

    private string? ModdedIdleSlot(AnimationSource source, IdleSlot slot, IReadOnlyList<ushort> races)
    {
        var scope = (source, string.Join(",", races));
        IReadOnlyList<string> Part(string? key)
            => key == null ? [] : Modded.PathMods(scope, key, () => PlayedPaths(races, [$"a0001/bt_common/{key}"]));
        var loop  = Part(slot.LoopKey);
        var start = Part(slot.StartKey);
        if (loop.Count == 0 && start.Count == 0) return null;
        var what = slot.StartKey == null ? "Already"
            : start.Count == 0 ? "Its loop is already"
            : loop.Count == 0 ? "Only its start is already"
            : "Its loop and start are already";
        return Modded.DescribeMods([.. loop.Union(start, StringComparer.OrdinalIgnoreCase)], what);
    }

    /// <summary>The races an idle conversion writes for: the mod's (see <see cref="OwnIdleRaces"/>) and those it retargets to.</summary>
    private IReadOnlyList<ushort> IdleRaces(AnimationSource source)
        => AnimationAlsoRetargets ? [.. OwnIdleRaces(source).Union(AnimationTargetRaces).Order()] : source.Races;

    /// <summary>
    /// The races an idle conversion writes for whichever races are ticked: the mod's, the source
    /// race only while it stays.
    /// </summary>
    private IReadOnlyList<ushort> OwnIdleRaces(AnimationSource source)
        => AnimationAlsoRetargets
            ? [.. source.Races.Where(r => r != AnimationSourceRace || AnimationSourceRaceStays)]
            : source.Races;

    /// <summary>Who already changes any of the emote's animations, as the source's races play them, or null.</summary>
    public string? ModdedEmote(AnimationSource source, EmoteInfo emote)
        => Modded.Paths(source, emote, () => PlayedPaths(source.Races, [.. emote.Timelines.Select(t => t.Location)]));

    /// <summary>Who already changes the expression's face packs the source's faces would move to, or null.</summary>
    public string? ModdedExpression(AnimationSource source, ExpressionInfo expression)
        => expression.OwnPack
            ? Modded.Paths(source, expression, () =>
            {
                var locations = FaceVariant(source, expression).Locations.Values.ToList();
                return source.Races.SelectMany(race => locations.Select(location => PapGamePath(race, location)));
            })
            : null;

    /// <summary>Who already changes the animation for <paramref name="race"/> where a retarget writes it, or null.</summary>
    public string? ModdedRetargetRace(AnimationSource source, ushort race) => ModdedRace(source, RetargetLocations(source), race);

    /// <summary>
    /// Whether "Hide modded" leaves the race out of the list: another mod changes the race's
    /// animation where the source's is now, whichever idle slots are ticked.
    /// </summary>
    public bool HidesRetargetRace(AnimationSource source, ushort race, bool ticked)
        => HideModdedTargets && !ShowsTarget(ModdedRace(source, source.Locations, race), ticked);

    private string? ModdedRace(AnimationSource source, IReadOnlyList<string> locations, ushort race)
        => Modded.Paths((source, string.Join("|", locations)), race, () => locations
            .Select(location => LoadedPapPath(race, location))
            .Where(GameData.Animations.FileExists));

    /// <summary>
    /// What <paramref name="races"/> play at <paramref name="locations"/>: the file the load table
    /// gives each, or without one the race's own where the game has it, or else the one of the first
    /// race up its skeleton parents that has.
    /// </summary>
    private IEnumerable<string> PlayedPaths(IReadOnlyList<ushort> races, IReadOnlyList<string> locations)
        => races.SelectMany(race => locations.Select(location =>
            {
                if (_plugin.Converter.LoadTable != null)
                    return LoadedPapPath(race, location) is var loaded && GameData.Animations.FileExists(loaded) ? loaded : null;
                return AnimationConversionPlanner.ResolvingRace(race, r => GameData.Animations.FileExists(PapGamePath(r, location)),
                    _plugin.Converter.ParentRace) is { } owner
                    ? PapGamePath(owner, location)
                    : null;
            }))
            .OfType<string>();

    private static string PapGamePath(ushort race, string location) => $"chara/human/c{race:D4}/animation/{location}.pap";

    /// <summary>The file the game loads when <paramref name="race"/> plays <paramref name="location"/>.</summary>
    private string LoadedPapPath(ushort race, string location)
        => _plugin.Converter.LoadTable is { } table && PapPath.TryParse(PapGamePath(race, location), out var path)
            ? table.Resolve(path).GamePath
            : PapGamePath(race, location);

    /// <summary>Short label for the default new mod name.</summary>
    private string AnimationNameLabel(AnimationSource source)
    {
        if (source.Kind == AnimationSourceKind.Idle || EmoteToSlots(source))
        {
            var others = OtherOutputSlots(source);
            if (GroupsSlots(source)) return "Slot choice";
            if (others.Count > 0) return others.Count == 1 ? others[0].Label : $"{others.Count} slots";
            if (IdleToEmote(source))
                return GameData.Animations.EmotesReady && GameData.Animations.FindEmote(AnimationTargetEmote) is { } target
                    ? $"as /{target.Name}"
                    : "Swapped";
            if (AnimationAlsoRetargets) return RetargetNameLabel();
            return AttachExpression ? $"with {ExpressionLabel}" : "Swapped";
        }
        if (AnimationOperation == AnimationOperation.Expression) return $"with {ExpressionLabel}";
        if (AnimationOperation == AnimationOperation.Retarget) return RetargetNameLabel();
        if (source.Kind == AnimationSourceKind.Emote)
            return GameData.Animations.EmotesReady && GameData.Animations.FindEmote(AnimationTargetEmote) is { } emote
                ? $"as /{emote.Name}"
                : "Swapped";
        return GameData.Animations.EmotesReady && GameData.Animations.FindExpression(AnimationTargetEmote) is { } face
            ? $"as /{face.Name}"
            : "Swapped";
    }

    private string RetargetNameLabel()
        => AnimationTargetRaces is [var race] ? RaceLabel(race) : "Retargeted";
}
