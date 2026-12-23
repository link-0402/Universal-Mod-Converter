// The dance list adapted from XIV Instant Edit's Services/Animations/AnimationLibrary.cs.
namespace UniversalModConverter.Core;

/// <summary>The kinds of emote the emote list can be narrowed to.</summary>
public enum EmoteFilter
{
    All,
    Dances,
    /// <summary>Every emote that is not a dance.</summary>
    Others,
    Looping,
    OneShot,
}

/// <summary>Which emotes are dances, and which of them a <see cref="EmoteFilter"/> keeps.</summary>
public static class EmoteGroups
{
    // The dances and cheers whose keys don't start with emote/dance: Little Ladies' Dance, the Cheer On, Wave, Jump,
    // Rhythm and Light emotes in every colour, and the emotes that move to a rhythm like them. By key, since the
    // sheet's names follow the client's language.
    private static readonly HashSet<string> DanceKeys = new(StringComparer.Ordinal)
    {
        "emote_sp/sp44",
        "emote_sp/sp10_loop", "emote_sp/sp11_loop", "emote_sp/sp12_loop", "emote_sp/sp47_loop", "emote_sp/sp48_loop", "emote_sp/sp49_loop",
        "emote_sp/sp73_loop", "emote_sp/sp74_loop", "emote_sp/sp78_loop", "emote_sp/sp79_loop", "emote_sp/sp80_loop",
        "emote_sp/sp86_loop", "emote_sp/sp87_loop", "emote_sp/sp88_loop", "emote_sp/sp89_loop",
        // Hum, Spirit, Songbird, Charmed, Wasshoi, Conduct; Uchiwasshoi, Twirl, Senor Sabotender (these three play once).
        "emote/loop_emot19_loop", "emote/loop_emot27_loop", "emote_sp/sp05_loop", "emote_sp/sp09_loop", "emote_sp/sp24_loop", "emote_sp/sp68_loop",
        "emote_sp/sp56", "emote/act_emot42", "emote/act_emot18",
    };

    /// <summary>
    /// Whether the emote whose main timeline (position 0 of Emote.ActionTimeline) has the sheet key
    /// <paramref name="key"/> is a dance, a cheer or another emote that moves to a rhythm.
    /// </summary>
    public static bool IsDance(string key) => key.StartsWith("emote/dance", StringComparison.Ordinal) || DanceKeys.Contains(key);

    /// <summary>Whether <paramref name="filter"/> keeps an emote that is a <paramref name="dance"/> and <paramref name="loops"/> or not.</summary>
    public static bool Matches(EmoteFilter filter, bool dance, bool loops) => filter switch
    {
        EmoteFilter.Dances  => dance,
        EmoteFilter.Others  => !dance,
        EmoteFilter.Looping => loops,
        EmoteFilter.OneShot => !loops,
        _                   => true,
    };

    /// <summary>What the emote list's filter calls <paramref name="filter"/>.</summary>
    public static string Label(EmoteFilter filter) => filter switch
    {
        EmoteFilter.Dances  => "Dances",
        EmoteFilter.Others  => "Other emotes",
        EmoteFilter.Looping => "Looping",
        EmoteFilter.OneShot => "One-shot",
        _                   => "All emotes",
    };
}
