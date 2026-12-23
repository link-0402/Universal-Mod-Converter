using System.Collections.Immutable;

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
