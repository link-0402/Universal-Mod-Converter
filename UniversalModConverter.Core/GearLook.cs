using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

/// <summary>
/// What converting one variant of a mod's gear item takes from it: the IMC entry the variant
/// shows (the mod's own in place of the game's), the entries the mod's options give it, and the
/// IMC groups that apply to it. Variants with the same look convert to the same thing, so the mod
/// scan lists them as one root.
/// </summary>
/// <param name="Entry">The variant's IMC entry, or null when neither the game nor the mod has one.</param>
/// <param name="Options">The entries the mod's options give the variant, by option.</param>
/// <param name="Groups">
/// The indices of the mod's IMC groups that apply to the variant, with the entry each gives it: one that only sets
/// attributes takes the rest from the game's own entry of the variant, whatever the mod's default option says.
/// </param>
public sealed record GearLook(ImcEntry? Entry, IReadOnlyList<(ContainerAddress Option, ImcEntry Entry)> Options,
    IReadOnlyList<(int Group, ImcEntry? Entry)> Groups)
{
    /// <summary>
    /// Whether converting either variant makes the same: the same entry but for its sound, which a
    /// conversion takes from the target, the same option entries and the same from the same IMC groups.
    /// </summary>
    public bool SameAs(GearLook other)
        => Silent(Entry) == Silent(other.Entry) && Options.SequenceEqual(other.Options) &&
           Groups.Select(g => (g.Group, Silent(g.Entry))).SequenceEqual(other.Groups.Select(g => (g.Group, Silent(g.Entry))));

    private static ImcEntry? Silent(ImcEntry? entry) => entry is { } e ? e with { SoundId = 0 } : null;

    /// <summary>
    /// The look of <paramref name="item"/>'s variant (variant 0 counts as 1), which a conversion
    /// of the variant takes as the source's; <paramref name="vanilla"/> are the game's IMC rows of
    /// the item's set and slot.
    /// </summary>
    public static GearLook Of(PenumbraMod mod, IReadOnlyDictionary<ushort, ImcEntry> vanilla, GearItem item)
    {
        var variant = item.Variant > 0 ? item.Variant : (ushort)1;
        ImcEntry? game = vanilla.TryGetValue(variant, out var row) ? row : null;
        var entry = game;

        var overridden = false;
        foreach (var manipulation in mod.Default.ManipulationEntries())
            if (GearManipulations.ImcEntryFor(manipulation, item, variant) is { } own)
            {
                entry = own;
                overridden = true;
            }

        var groups = Enumerable.Range(0, mod.Groups.Count)
            .Where(i => mod.Groups[i].IsImc && GearManipulations.ImcGroupMatches(mod.Groups[i].Node, item, variant))
            .ToList();
        // Without an entry of the mod's own, the first IMC group that sets a material sets the look.
        if (!overridden)
            foreach (var group in groups.Select(i => mod.Groups[i]))
                if (!(Json.TryGetBool(group.Node["OnlyAttributes"], out var only) && only) &&
                    ImcEntry.FromJson(group.Node["DefaultEntry"]) is { MaterialId: > 0 } groupEntry)
                {
                    entry = groupEntry;
                    break;
                }
        if (entry is { MaterialId: 0 } unset) entry = unset with { MaterialId = 1 };

        var options = new List<(ContainerAddress, ImcEntry)>();
        foreach (var container in mod.Containers.Where(c => !c.Address.IsDefault))
        foreach (var manipulation in container.ManipulationEntries())
            if (GearManipulations.ImcEntryFor(manipulation, item, variant) is { } optionEntry)
                options.Add((container.Address, optionEntry));

        return new GearLook(entry, options, [.. groups.Select(i => (i, GroupEntry(mod.Groups[i].Node, game)))]);
    }

    /// <summary>
    /// What an IMC group shows a variant with, whatever the mod's default option says;
    /// <paramref name="vanilla"/> is the game's entry of the variant, null when it has none.
    /// </summary>
    internal static ImcEntry? GroupEntry(JsonObject group, ImcEntry? vanilla)
        => GearManipulations.ImcGroupEntry(group, vanilla) is { } entry
            ? entry.MaterialId == 0 ? entry with { MaterialId = 1 } : entry
            : null;
}
