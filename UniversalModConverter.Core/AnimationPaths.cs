using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace UniversalModConverter.Core;

/// <summary>
/// A player animation pack path:
/// <c>chara/human/c{race}/animation/{set}/{directory}/{key}.pap</c>, for example
/// <c>chara/human/c0101/animation/a0001/bt_common/emote/pose01_loop.pap</c>. The race is the
/// only race-specific part; <see cref="Location"/> identifies the animation for every race.
/// <para>
/// Besides body animations (<c>a####</c>), a facial expression's own pack parses too:
/// <c>chara/human/c0801/animation/f0002/nonresident/smile.pap</c>, one per race and face
/// animation set, holding <c>cfxf_smile</c>. These play on the face skeleton, so only swapping
/// applies to them (see <see cref="IsFacial"/>). The shared <c>resident</c> face packs hold every
/// face at once and never parse.
/// </para>
/// </summary>
public sealed partial record PapPath(ushort Race, string Set, string Directory, string Key)
{
    [GeneratedRegex(@"^chara/human/c(?<race>\d{4})/animation/(?:(?<set>a\d{4})/(?<dir>[a-z0-9_]+)/(?<key>[a-z0-9_./-]+)|(?<set>f\d{4})/(?<dir>nonresident)/(?<key>[a-z0-9_.-]+))\.pap$",
        RegexOptions.CultureInvariant)]
    private static partial Regex PathRegex();

    /// <summary>A facial expression's pack; <see cref="Key"/> is then its pose, e.g. <c>smile</c>.</summary>
    public bool IsFacial => Set.StartsWith('f');

    public string GamePath => PathAt(Race, Location);

    /// <summary>The race-independent part, e.g. <c>a0001/bt_common/emote/pose01_loop</c>.</summary>
    public string Location => $"{Set}/{Directory}/{Key}";

    public PapPath WithRace(ushort race) => this with { Race = race };

    /// <summary>The game path of an animation's <paramref name="location"/> (see <see cref="Location"/>) for a race.</summary>
    public static string PathAt(ushort race, string location) => $"chara/human/c{race:D4}/animation/{location}.pap";

    /// <summary><see cref="PathAt"/>, taken apart; false when <paramref name="location"/> is no animation's.</summary>
    public static bool TryAt(ushort race, string location, out PapPath path) => TryParse(PathAt(race, location), out path);

    public static bool TryParse(string gamePath, out PapPath path)
    {
        path = null!;
        var match = PathRegex().Match(Core.GamePath.Normalize(gamePath));
        if (!match.Success || match.Groups["key"].Value.Split('/').Any(s => s is "" or "." or "..")) return false;
        // \d also matches digits of other scripts, which no race code is written in.
        if (!ushort.TryParse(match.Groups["race"].Value, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var race)) return false;
        path = new PapPath(race, match.Groups["set"].Value, match.Groups["dir"].Value, match.Groups["key"].Value);
        return true;
    }

    /// <summary>The standard location of an ActionTimeline key's body animation.</summary>
    public static PapPath ForTimelineKey(ushort race, string timelineKey)
        => new(race, "a0001", "bt_common", AnimationKeys.PapKey(timelineKey));

    public static string BaseSkeletonPath(ushort race)
        => $"chara/human/c{race:D4}/skeleton/base/b0001/skl_c{race:D4}b0001.sklb";

    [GeneratedRegex(@"^chara/human/c(?<race>\d{4})/skeleton/base/b0001/skl_c\k<race>b0001\.sklb$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BaseSkeletonRegex();

    /// <summary>Whether <paramref name="gamePath"/> is a race's base skeleton (see <see cref="BaseSkeletonPath"/>), and whose.</summary>
    public static bool TryParseBaseSkeleton(string gamePath, out ushort race)
    {
        race = 0;
        var match = BaseSkeletonRegex().Match(Core.GamePath.Normalize(gamePath));
        return match.Success && ushort.TryParse(match.Groups["race"].Value, out race);
    }

    public override string ToString() => GamePath;
}

public static class AnimationKeys
{
    /// <summary>
    /// ActionTimeline keys and PAP keys differ for the resident idle: timeline
    /// <c>normal/idle</c> plays <c>resident/idle.pap</c>. Every other key is its own path.
    /// </summary>
    public static string PapKey(string timelineKey) => timelineKey switch
    {
        "normal/idle" => "resident/idle",
        _ => timelineKey,
    };

    /// <summary>The ActionTimeline key that plays a PAP key; the inverse of <see cref="PapKey"/>.</summary>
    public static string TimelineKey(string papKey) => papKey switch
    {
        "resident/idle" => "normal/idle",
        _ => papKey,
    };
}

/// <summary>A member of an idle family: the loop, and the start that plays before it if there is one.</summary>
public sealed record IdleSlot(string Family, int Index, string LoopKey, string? StartKey)
{
    public string Label => IdleSlots.SlotLabel(Family, Index);
}

/// <summary>
/// Idle families the player switches between with /cpose. Each family has numbered members
/// under <c>emote/</c> (<c>pose03_loop.pap</c> with an optional <c>pose03_start.pap</c>) and one
/// unnumbered base member elsewhere: <c>resident/idle.pap</c> for standing, <c>sit</c> for
/// chair sitting, <c>jmn</c> for ground sitting and /Sleep's <c>bed_liedown_loop</c> (with its
/// <c>bed_liedown_start</c>) for lying in bed. The base member is slot 0 and swaps like
/// any other. An idle goes to slots of its own family or of another (a standing idle to a sitting
/// one), and an idle of any family and a looped emote swap into each other, all paired by role
/// (see <see cref="LoopRoles"/>).
/// </summary>
public static partial class IdleSlots
{
    /// <param name="BaseStartName">The base member's start, when it has one (only lying does).</param>
    public sealed record Family(string Key, string Label, string Prefix, string BaseName, string? BaseStartName = null);

    public static ImmutableArray<Family> Families { get; } =
    [
        new("standing", "Standing idle", "pose", "idle"),
        new("chair", "Chair sitting idle", "s_pose", "sit"),
        new("ground", "Ground sitting idle", "j_pose", "jmn"),
        new("lying", "Lying idle", "l_pose", "bed_liedown_loop", "bed_liedown_start"),
    ];

    /// <summary>Numbered members are probed up to here.</summary>
    public const int MaxIndex = 30;

    [GeneratedRegex(@"^emote/(?<prefix>[sjl]_pose|pose)(?<slot>\d{2})_(?<state>loop|start)$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedKeyRegex();

    public static Family? GetFamily(string key) => Families.FirstOrDefault(f => f.Key == key);

    /// <summary>The family and slot a PAP key belongs to, if it is an idle.</summary>
    public static bool TryDescribe(string key, out string family, out int index, out bool isStart)
    {
        family = string.Empty;
        index = 0;
        isStart = false;
        if (NumberedKeyRegex().Match(key) is { Success: true } numbered)
        {
            family = Families.First(f => f.Prefix == numbered.Groups["prefix"].Value).Key;
            index = int.Parse(numbered.Groups["slot"].Value);
            isStart = numbered.Groups["state"].Value == "start";
            return index is > 0 and <= MaxIndex;
        }
        foreach (var candidate in Families)
        {
            isStart = BaseStartKeys(candidate).Contains(key);
            if (isStart || BaseKeys(candidate).Contains(key))
            {
                family = candidate.Key;
                return true;
            }
        }
        return false;
    }

    /// <summary>Where a family's base member may live; the game data decides which one exists.</summary>
    public static IEnumerable<string> BaseKeys(Family family)
        => [$"resident/{family.BaseName}", $"emote/{family.BaseName}"];

    /// <summary>Where a family's base member's start may live, next to the base member.</summary>
    private static IEnumerable<string> BaseStartKeys(Family family)
        => family.BaseStartName is { } name ? [$"resident/{name}", $"emote/{name}"] : [];

    public static string NumberedKey(Family family, int index, bool start)
        => $"emote/{family.Prefix}{index:D2}_{(start ? "start" : "loop")}";

    /// <summary>
    /// Every slot of a family that exists for <paramref name="exists"/> (a key test, normally the
    /// game data of one race). A start is only paired when it exists too.
    /// </summary>
    public static ImmutableArray<IdleSlot> Discover(Family family, Func<string, bool> exists)
    {
        var slots = ImmutableArray.CreateBuilder<IdleSlot>();
        if (BaseKeys(family).FirstOrDefault(exists) is { } baseKey)
        {
            var baseStart = family.BaseStartName == null ? null : $"{baseKey[..(baseKey.IndexOf('/') + 1)]}{family.BaseStartName}";
            slots.Add(new IdleSlot(family.Key, 0, baseKey, baseStart != null && exists(baseStart) ? baseStart : null));
        }
        for (var index = 1; index <= MaxIndex; index++)
        {
            var loop = NumberedKey(family, index, false);
            if (!exists(loop)) continue;
            var start = NumberedKey(family, index, true);
            slots.Add(new IdleSlot(family.Key, index, loop, exists(start) ? start : null));
        }
        return slots.ToImmutable();
    }

    public static string SlotLabel(string family, int index)
    {
        var label = GetFamily(family)?.Label ?? family;
        return index == 0 ? $"{label} (default)" : $"{label} {index}";
    }
}

/// <summary>
/// Swaps into an idle slot, and between idles and looped emotes, pair by role: a loop goes to the
/// destination's loop and a start to its start. An idle's role comes from its slot key (the
/// unnumbered base member is a loop); a looped emote's from its key, <c>…_loop</c> or <c>…_start</c>
/// (the game's looped emotes have one of each, in any position of Emote.ActionTimeline).
/// </summary>
public static class LoopRoles
{
    /// <summary>Where every idle and emote body animation lives.</summary>
    public const string BodyPrefix = "a0001/bt_common/";

    /// <summary>Whether a body location is a start (true) or a loop (false); null when it is neither.</summary>
    public static bool? IsStart(string location)
    {
        if (!location.StartsWith(BodyPrefix, StringComparison.Ordinal)) return null;
        var key = location[BodyPrefix.Length..];
        if (IdleSlots.TryDescribe(key, out _, out _, out var start)) return start;
        if (key.EndsWith("_loop", StringComparison.Ordinal)) return false;
        if (key.EndsWith("_start", StringComparison.Ordinal)) return true;
        return null;
    }

    /// <summary>
    /// The source's loop goes to <paramref name="loop"/> and its start to <paramref name="start"/>.
    /// A start with no start to go to, or a part with no role, has no counterpart, which the
    /// planner explains (see <see cref="AnimationSwapVariant.SourceRoles"/>).
    /// </summary>
    public static AnimationSwapVariant Variant(string label, IEnumerable<string> sources, string loop, string? start)
    {
        var map   = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var roles = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var location in sources)
        {
            if (IsStart(location) is not { } isStart) continue;
            roles[location] = isStart ? "start" : "looping";
            if (!isStart) map[location] = loop;
            else if (start != null) map[location] = start;
        }
        return new AnimationSwapVariant(label, map.ToImmutable()) { SourceRoles = roles.ToImmutable() };
    }
}
