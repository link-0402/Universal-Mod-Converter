namespace UniversalModConverter.Core;

/// <summary>
/// A group of a mod as a collection's settings for it see it. Penumbra keeps one value per group,
/// by position: an option index, or a mask. Once the mod changed, a value still means what it did
/// only when the group at its position has the same name and the options before it are where they were.
/// </summary>
/// <param name="Id">The group's GUID, which stays when the group is renamed; null when it has none.</param>
/// <param name="Options">The group's option names, in order.</param>
public sealed record ModGroupLayout(string? Id, string Name, IReadOnlyList<string> Options)
{
    /// <summary>Every group of <paramref name="mod"/>, in order.</summary>
    public static List<ModGroupLayout> Of(PenumbraMod mod)
        => [.. mod.Groups.Select(g => new ModGroupLayout(Json.GetString(g.Node["Id"]), g.Name,
            [.. g.Options.Select(o => Json.GetString(o["Name"]) ?? string.Empty)]))];

    /// <summary>
    /// Whether every value read for the groups of <paramref name="before"/> means the same for
    /// <paramref name="now"/>: each group is where it was, by the same name, with its options where
    /// they were; groups may only have been added after them, and options after theirs.
    /// </summary>
    public static bool KeepsPositions(IReadOnlyList<ModGroupLayout> before, IReadOnlyList<ModGroupLayout> now)
        => now.Count >= before.Count && before.Select((group, i) => (Before: group, Now: now[i])).All(g =>
               string.Equals(g.Now.Name, g.Before.Name, StringComparison.Ordinal) &&
               g.Now.Options.Count >= g.Before.Options.Count &&
               g.Now.Options.Take(g.Before.Options.Count).SequenceEqual(g.Before.Options, StringComparer.Ordinal));

    /// <summary>
    /// The name the group called <paramref name="name"/> in <paramref name="before"/> has in
    /// <paramref name="now"/>, found by its GUID: a group renamed keeps it. Its own name when it has
    /// no GUID or is gone.
    /// </summary>
    public static string NameNow(string name, IReadOnlyList<ModGroupLayout> before, IReadOnlyList<ModGroupLayout> now)
        => before.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase))?.Id is { Length: > 0 } id &&
           now.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase)) is { } found
            ? found.Name
            : name;
}
