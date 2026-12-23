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
