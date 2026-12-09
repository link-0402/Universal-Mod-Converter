namespace UniversalModConverter.Core;

/// <summary>
/// Plain swaps of one animation to different places, planned together in a run: rather than
/// overlapping (both convert the same animation), they become one swap whose destinations are
/// the options of a single-select group (see
/// <see cref="AnimationConversionRequest.ChoosesEmote"/>), so the player picks which one plays it.
/// </summary>
public static class AnimationSwapChoices
{
    /// <summary>
    /// Whether a request can join such a group: a body animation swapped to one other place,
    /// neither kept converted where it is nor already in slot groups. A face can only move, to one
    /// place, so it never joins.
    /// </summary>
    public static bool CanJoin(AnimationConversionRequest? request)
        => request is { Operation: AnimationOperation.Swap, SlotGroupName: null, StaysAtSource: false } &&
           !request.Variants.IsDefault && request.Variants.Length == 1 &&
           !AnimationConversionRequest.IsOwnSlot(request.Variants[0]) &&
           !request.SourceLocations.IsDefaultOrEmpty &&
           !request.SourceLocations.Any(location => location.StartsWith('f'));

    /// <summary>
    /// Whether two joinable requests convert the same animation the same way, but for where it
    /// goes. A version chosen for one (see <see cref="AnimationConversionRequest.SourceContainer"/>)
    /// serves the other when it has none, as does every version, laid out either way (see
    /// <see cref="AnimationConversionRequest.GroupPerVersion"/>); the two layouts never meet.
    /// </summary>
    public static bool SameConversion(AnimationConversionRequest a, AnimationConversionRequest b)
        => a.SourceLocations.Order(StringComparer.Ordinal).SequenceEqual(b.SourceLocations.Order(StringComparer.Ordinal)) &&
           a.Mode == b.Mode && a.KeepOriginal == b.KeepOriginal && Equals(a.Expression, b.Expression) &&
           a.SourceRace == b.SourceRace && a.IncludeSourceRace == b.IncludeSourceRace &&
           Races(a).SequenceEqual(Races(b)) &&
           (Unchosen(a) || Unchosen(b) ||
            a.SourceContainer == b.SourceContainer && a.EveryVersion == b.EveryVersion && a.GroupPerVersion == b.GroupPerVersion);

    /// <summary>
    /// Whether an animation held by <paramref name="holders"/> has versions to offer as options (see
    /// <see cref="AnimationConversionRequest.EveryVersion"/>): two options of the mod at least, of
    /// one group or several. A single option beside Default is a plain swap.
    /// </summary>
    public static bool HasVersions(IEnumerable<ContainerAddress> holders) => holders.Count(a => !a.IsDefault) >= 2;

    /// <summary>
    /// Whether the mod is laid out a group per version already for <paramref name="emote"/>: every
    /// option holding the animation sits alone in its group and is named after the emote (its
    /// <see cref="ModContainer.Label"/> ends in "/ {emote}"). A group per version then extends
    /// those groups (see <see cref="AnimationConversionRequest.GroupPerVersion"/>).
    /// </summary>
    public static bool InGroupsPerVersion(IEnumerable<(ContainerAddress Address, string Label)> holders, string emote)
        => holders.Where(h => !h.Address.IsDefault).GroupBy(h => h.Address.Group).ToList() is { Count: > 0 } groups &&
           groups.All(g => g.Count() == 1 && g.First().Label.EndsWith($" / {emote}", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether neither a version nor every version was chosen for the request.</summary>
    private static bool Unchosen(AnimationConversionRequest request) => request is { SourceContainer: null, EveryVersion: false };

    private static IEnumerable<ushort> Races(AnimationConversionRequest request)
        => request.TargetRaces.IsDefault ? [] : request.TargetRaces.Distinct().Order();

    /// <summary>
    /// The requests of a run in groups, each listed by position: those that go into one choice
    /// together, and every other on its own. Two going to the same place would be two options of
    /// one name, so they stay apart. Groups keep the run's order, by their first member.
    /// <paramref name="requests"/> are taken as planned in <paramref name="mode"/>; null stands for
    /// a conversion that is no animation.
    /// </summary>
    public static List<List<int>> Group(IReadOnlyList<AnimationConversionRequest?> requests, ConversionOutputMode mode)
    {
        var planned = requests.Select(r => r?.ForMode(mode)).ToList();
        var groups = new List<List<int>>();
        for (var i = 0; i < planned.Count; i++)
        {
            var group = CanJoin(planned[i])
                ? groups.FirstOrDefault(g => CanJoin(planned[g[0]]) && g.All(j => SameConversion(planned[i]!, planned[j]!) &&
                      planned[i]!.Variants[0].Label != planned[j]!.Variants[0].Label))
                : null;
            if (group != null) group.Add(i);
            else groups.Add([i]);
        }
        return groups;
    }

    /// <summary>
    /// One swap to every destination of <paramref name="requests"/> (a group from <see cref="Group"/>),
    /// in their order, each an option of one group named after <paramref name="groupName"/>.
    /// With every version chosen, each destination gets a group of its own instead, whose options are
    /// the versions (see <see cref="AnimationConversionRequest.EveryVersion"/>), or each version a
    /// group whose options are the destinations (see <see cref="AnimationConversionRequest.GroupPerVersion"/>).
    /// </summary>
    public static AnimationConversionRequest Combine(IReadOnlyList<AnimationConversionRequest> requests,
        ConversionOutputMode mode, string groupName)
    {
        var first = requests[0].ForMode(mode);
        return first with
        {
            Variants        = [.. requests.Select(r => r.Variants[0])],
            SlotGroupName   = groupName,
            ChoosesEmote    = true,
            SourceContainer = requests.Select(r => r.SourceContainer).FirstOrDefault(c => c != null),
            EveryVersion    = requests.Any(r => r.EveryVersion),
            GroupPerVersion = requests.Any(r => r.EveryVersion && r.GroupPerVersion),
            Description     = string.Join(" + ", requests.Select(r => r.Description)),
        };
    }
}
