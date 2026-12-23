using System.Collections.Generic;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

/// <summary>An equipment/accessory item ID + slot detected inside a mod directory.</summary>
public sealed class DetectedItem
{
    public AssetKind Kind         { get; init; } = AssetKind.Gear;
    /// <summary>The equipment slot this item occupies.</summary>
    public EquipSlot Slot         { get; init; }

    /// <summary>Four-digit zero-padded model ID found in the mod paths (e.g. "0164").</summary>
    public string ModelIdPadded   { get; init; } = string.Empty;

    /// <summary>Variant index resolved from the Item sheet (bits 16-31 of ModelMain).</summary>
    public ushort Variant         { get; init; }

    /// <summary>
    /// Every variant this root stands for, lowest (<see cref="Variant"/>) first: variants the mod
    /// gives the same look are one root. Empty when no game item has the model.
    /// </summary>
    public IReadOnlyList<ushort> Variants { get; init; } = [];

    /// <summary>Full display ID including the variant suffix, e.g. "0585-2", or "0585-1/2" for a root of several.</summary>
    public string ModelIdDisplay  => Variants.Count > 1 ? $"{ModelIdPadded}-{string.Join("/", Variants)}" : $"{ModelIdPadded}-{Variant}";

    /// <summary>Whether this is an accessory (prefix 'a') rather than equipment (prefix 'e').</summary>
    public bool   IsAccessory     { get; init; }

    public ushort? GenderRace     { get; init; }

    public bool IsCustomization => CustomizationKinds.IsCustomization(Kind);

    public bool IsAmbiguous      { get; init; }

    /// <summary>Animations only: what the mod replaces and for which races.</summary>
    public AnimationSource? Animation { get; init; }

    /// <summary>
    /// Game item name resolved from the Item sheet; "Smallclothes" for equipment model 0, which the
    /// game shows when nothing is equipped; otherwise "Unknown (ID {n})" if not found.
    /// </summary>
    public string ItemName        { get; init; } = string.Empty;

    /// <summary>Game icon of the resolved item, 0 when unknown or for customization roots.</summary>
    public uint   Icon            { get; init; }

    /// <summary>
    /// Customization roots only: the mod replaces nothing but textures here (or textures and
    /// materials, for faces and skins), so the same files can simply be offered to further races
    /// or IDs (see <see cref="CustomizationDetection.CanFanOut"/>).
    /// </summary>
    public bool   CanFanOut       { get; init; }

    /// <summary>What kinds of files the mod replaces for this root; none for animations.</summary>
    public AssetContents Contents { get; init; }

    /// <summary>Gear only: the races the mod ships a model of its own for, in race-code order.</summary>
    public IReadOnlyList<ushort> ModelRaces { get; init; } = [];
}
