namespace UniversalModConverter.Core;

/// <summary>The races a gear race conversion moves the item's model between.</summary>
public readonly record struct GearRaceChange(ushort Source, ushort Target);

/// <summary>Which gear can be converted to another race, and to which races.</summary>
public static class GearRaceConversion
{
    /// <summary>
    /// Head gear, facewear and accessories. The other slots are shaped to the body, whose skin
    /// and body parts a reshaped model cannot bring along.
    /// </summary>
    public static bool Supports(GearSlot slot) => !slot.IsBodyShaped();

    /// <summary>Races the model of <paramref name="source"/> may become: any other, Lalafell only among Lalafell.</summary>
    public static IReadOnlyList<ushort> Targets(ushort source)
        => GenderRaces.Playable.Where(r => r != source && CustomizationTargets.IsLalafell(r) == CustomizationTargets.IsLalafell(source))
            .ToArray();

    /// <summary>Why the request cannot convert between its races, or null.</summary>
    public static string? BlockReason(GearItem source, GearItem target, GearRaceChange race)
    {
        if (!Supports(source.Slot))
            return $"Only head gear, facewear and accessories can be converted to another race, not {source.Slot.Label()} gear.";
        if (source.Slot != target.Slot || source.SetId != target.SetId)
            return "A race conversion keeps the item. Convert it to another item separately.";
        if (!GenderRaces.Playable.Contains(race.Source) || !GenderRaces.Playable.Contains(race.Target))
            return "Both races must be playable races.";
        if (race.Source == race.Target) return "Source and target are the same race.";
        if (!Targets(race.Source).Contains(race.Target))
            return "Lalafell can only be converted to and from other Lalafell.";
        return null;
    }

    /// <summary>The race code in a model's file name, as in <c>c0101e6001_met.mdl</c>, replaced.</summary>
    public static string RenameModel(string fileName, GearItem item, GearRaceChange race)
    {
        var token = $"{item.PathEndpoint.Token}_{item.Slot.Suffix()}";
        return fileName.Replace($"c{race.Source:D4}{token}", $"c{race.Target:D4}{token}", StringComparison.OrdinalIgnoreCase);
    }
}
