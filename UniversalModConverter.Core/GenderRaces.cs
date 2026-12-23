using System.Collections.Immutable;

namespace UniversalModConverter.Core;

/// <summary>
/// Playable gender/race codes and the spellings Penumbra writes into mod JSON. For names to
/// show a user, see <see cref="RaceNames"/>; the two differ on purpose.
/// </summary>
public static class GenderRaces
{
    private static readonly string[] Races =
        ["Midlander", "Highlander", "Elezen", "Miqote", "Roegadyn", "Lalafell", "AuRa", "Hrothgar", "Viera"];

    public static ImmutableArray<ushort> Playable { get; } =
        Enumerable.Range(1, 18).Select(i => (ushort)(i * 100 + 1)).ToImmutableArray();

    public static (string Race, string Gender) Names(ushort code)
    {
        var index = code / 100;
        if (code % 100 != 1 || index is < 1 or > 18)
            throw new ArgumentOutOfRangeException(nameof(code), code, "Not a playable gender/race code.");
        return (Races[(index - 1) / 2], index % 2 == 1 ? "Male" : "Female");
    }

    /// <summary>
    /// The race whose gear model the game shows when an item has none for <paramref name="code"/>
    /// (its EQDP entry has no model bit), or null for Midlander men, who have nothing to fall
    /// back to. Men fall back to Midlander men and women to Midlander women, except Lalafell
    /// women (Lalafell men) and Hrothgar men (Roegadyn men). This is Penumbra's GenderRace.Fallback.
    /// </summary>
    public static ushort? ModelFallback(ushort code) => code switch
    {
        101 => null,
        1201 => 1101,
        1501 => 901,
        _ when code / 100 % 2 == 0 && code != 201 => 201,
        _ => 101,
    };

    public static bool TryParse(string? race, string? gender, out ushort code)
    {
        code = 0;
        var raceIndex = Array.FindIndex(Races, r => r.Equals(race, StringComparison.OrdinalIgnoreCase));
        if (raceIndex < 0) return false;
        var offset = "Male".Equals(gender, StringComparison.OrdinalIgnoreCase) ? 1
            : "Female".Equals(gender, StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        if (offset == 0) return false;
        code = (ushort)((raceIndex * 2 + offset) * 100 + 1);
        return true;
    }
}
