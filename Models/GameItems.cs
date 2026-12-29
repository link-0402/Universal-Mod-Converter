namespace UniversalModConverter.Models;

/// <summary>A face, hair, tail or ear ID a player can choose.</summary>
/// <param name="Label">Display name, e.g. "Face 101 (Keeper of the Moon)".</param>
/// <param name="Clans">The clans that have it, when not all clans of the race do; otherwise null.</param>
public sealed record CustomizationOption(ushort Id, string Label, string? Clans);

/// <summary>A searchable equipment model, including smallclothes which have no Item row.</summary>
public sealed class GameItem
{
    public uint      RowId        { get; init; }
    public string    Name         { get; init; } = string.Empty;

    /// <summary>The name Penumbra lists the item by among a collection's changed items.</summary>
    public string    ChangedItemName { get; init; } = string.Empty;

    /// <summary>Four-digit zero-padded model ID (lower 16 bits of ModelMain).</summary>
    public ushort    ModelId      { get; init; }

    /// <summary>Variant index (bits 16-31 of ModelMain, 1-based as stored by the game).</summary>
    public ushort    Variant      { get; init; }

    /// <summary>Four-digit zero-padded string for display / comparison.</summary>
    public string    ModelIdPadded => ModelId.ToString("D4");

    /// <summary>Full display ID including variant suffix, e.g. "0585-2".</summary>
    public string    ModelIdDisplay => $"{ModelIdPadded}-{Variant}";

    public EquipSlot Slot         { get; init; }
    public bool      IsAccessory  { get; init; }

    /// <summary>Game icon ID, 0 when the item has none.</summary>
    public uint      Icon         { get; init; }

    internal static string? SmallclothesName(ushort modelId) => modelId switch
    {
        0    => "Smallclothes",
        9903 => "NPC Smallclothes",
        _    => null,
    };

    // Neither set has a head model. Keep these out of the sheet cache used to equip items.
    internal static IEnumerable<GameItem> SmallclothesTargets(EquipSlot slot)
    {
        if (slot is not (EquipSlot.Body or EquipSlot.Hands or EquipSlot.Legs or EquipSlot.Feet)) yield break;

        foreach (ushort id in new ushort[] { 0, 9903 })
            yield return new GameItem
            {
                Slot            = slot,
                ModelId         = id,
                Variant         = 1,
                Name            = SmallclothesName(id)!,
                ChangedItemName = id == 0 ? "Smallclothes" : $"Smallclothes (NPC, 9903-1, {slot})",
            };
    }
}
