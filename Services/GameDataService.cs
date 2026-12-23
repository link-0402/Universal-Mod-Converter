using System;
using System.Collections.Generic;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace UniversalModConverter.Services;

/// <summary>
/// Provides two capabilities:
/// <list type="bullet">
/// <item>Scan a Penumbra mod directory and detect which game items (slot + model ID) it
///       already replaces, resolved to human-readable names from game data.</item>
/// <item>List the game's items of a slot to let the user pick a target item.</item>
/// </list>
/// </summary>
public sealed partial class GameDataService : IGameFileProvider
{
    private readonly IDataManager _data;
    private readonly IPluginLog   _log;

    // Lazily-built searchable list of equipment/accessory items. Built once, possibly
    // off the framework thread (see WarmUp), then only read.
    private List<GameItem>? _itemCache;
    private readonly object _itemCacheLock = new();

    public GameDataService(IDataManager data, IPluginLog log)
    {
        _data = data;
        _log  = log;
        Animations = new AnimationCatalog(data, log);
    }

    /// <summary>Emotes, idle slots and the animations a mod replaces.</summary>
    public AnimationCatalog Animations { get; }

    public byte[]? GetHumanPbdBytes() => GetRawFileBytes("chara/xls/boneDeformer/human.pbd");

    public byte[]? GetRawFileBytes(string gamePath)
    {
        try { return _data.GetFile(gamePath)?.Data; }
        catch (Exception ex)
        {
            _log.Warning(ex, "[UMC] Could not read game file {0}", gamePath);
            return null;
        }
    }

    byte[]? IGameFileProvider.ReadFile(string gamePath) => GetRawFileBytes(gamePath);

    bool IGameFileProvider.FileExists(string gamePath)
    {
        try { return _data.FileExists(gamePath); }
        catch (Exception) { return false; }
    }

    /// <summary>Builds the item cache in the background so the first target list opens instantly.</summary>
    public void WarmUp() => Task.Run(() => _ = GetItemCache());

    /// <summary>True once the item list has been built; until then target lists are empty.</summary>
    public bool ItemsReady => Volatile.Read(ref _itemCache) != null;

    // ─────────────────────────────────────────────────────────────────────────
    // Item search
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns all equipment/accessory items for <paramref name="slot"/>, sorted by name.
    /// This is the full unfiltered list used to populate the target item picker.
    /// </summary>
    public IReadOnlyList<GameItem> GetAllItemsForSlot(EquipSlot slot)
        => _slotItems.GetOrAdd(slot, s => GetItemCache()
            .Where(i => FitsSlot(i, s))
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList());

    /// <summary>The item cache by slot, in name order: every target click asks for each slot of a set.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EquipSlot, List<GameItem>> _slotItems = new();

    /// <summary>
    /// Whether <paramref name="item"/> can be worn in <paramref name="slot"/>. Rings fit either
    /// finger: the game files one ring model with a <c>_rir</c> and a <c>_ril</c> version, and its
    /// items allow both hands, though the item list records them under the right ring.
    /// </summary>
    public static bool FitsSlot(GameItem item, EquipSlot slot)
        => item.Slot == slot || IsRing(item.Slot) && IsRing(slot);

    private static bool FitsSlot(GameItem item, GearSlot slot)
        => SlotInfo.ToGearSlot(item.Slot) == slot ||
           IsRing(item.Slot) && slot is GearSlot.RFinger or GearSlot.LFinger;

    private static bool IsRing(EquipSlot slot) => slot is EquipSlot.RingRight or EquipSlot.RingLeft;

    /// <summary>
    /// An item that shows <paramref name="item"/>: the same slot, set and variant, or any variant
    /// of the set when none matches. Null while the item list loads or when nothing matches.
    /// </summary>
    public GameItem? FindItem(GearItem item)
    {
        if (!ItemsReady) return null;
        // The Parts window asks every frame, and the answer never changes once the items are in.
        return _foundItems.GetOrAdd(item, key =>
        {
            var candidates = GetItemCache()
                .Where(i => i.ModelId == key.SetId && FitsSlot(i, key.Slot))
                .OrderBy(i => i.RowId)
                .ToList();
            return candidates.FirstOrDefault(i => i.Variant == key.Variant) ?? candidates.FirstOrDefault();
        });
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<GearItem, GameItem?> _foundItems = new();

    // ─────────────────────────────────────────────────────────────────────────
    // Internal helpers
    // ─────────────────────────────────────────────────────────────────────────

    private List<GameItem> GetItemCache()
    {
        if (Volatile.Read(ref _itemCache) is { } ready) return ready;
        lock (_itemCacheLock)
        {
            if (_itemCache != null) return _itemCache;
            var built = BuildItemCache();
            Volatile.Write(ref _itemCache, built);
            return built;
        }
    }

    /// <summary>
    /// An item's name as Penumbra lists it among a collection's changed items: its text without
    /// soft hyphens and non-breaking spaces.
    /// </summary>
    private static string ChangedItemName(Lumina.Text.ReadOnly.ReadOnlySeString name)
        => name.ExtractText().Replace("­", string.Empty).Replace(" ", string.Empty);

    private List<GameItem> BuildItemCache()
    {
        var list = new List<GameItem>(8192);
        try
        {
            AddItems(list);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[UMC] Failed to build item name cache");
        }

        _log.Information("[UMC] Item cache built: {0} equipment/accessory items", list.Count);
        return list;
    }

    /// <summary>Adds the equipment, accessories and facewear of the game's sheets to <paramref name="list"/>.</summary>
    private void AddItems(List<GameItem> list)
    {
        var sheet = _data.GetExcelSheet<Item>();
        if (sheet == null) return;

        foreach (var row in sheet)
        {
            // Skip items with no name
            var name = row.Name.ToString();
            if (string.IsNullOrWhiteSpace(name)) continue;

            // Skip items with no model
            var modelMain = row.ModelMain;
            if (modelMain == 0) continue;

            var primaryId = (ushort)(modelMain & 0xFFFF);
            if (primaryId == 0) continue;

            // Skip if we cannot map to an equipment/accessory slot we support
            if (!TryGetEquipSlot(row, out var slot, out var isAcc)) continue;

            var variant = (ushort)((modelMain >> 16) & 0xFFFF);

            list.Add(new GameItem
            {
                RowId       = row.RowId,
                Name        = name,
                ChangedItemName = ChangedItemName(row.Name),
                ModelId     = primaryId,
                Variant     = variant,
                Slot        = slot,
                IsAccessory = isAcc,
                Icon        = row.Icon,
            });
        }

        var glassesSheet = _data.GetExcelSheet<Glasses>();
        if (glassesSheet != null)
        {
            foreach (var row in glassesSheet)
            {
                var name = row.Name.ToString();
                if (string.IsNullOrWhiteSpace(name) || row.Model == 0) continue;
                list.Add(new GameItem
                {
                    RowId       = row.RowId,
                    Name        = name,
                    ChangedItemName = ChangedItemName(row.Name),
                    ModelId     = (ushort)(row.Model & 0xFFFF),
                    Variant     = (ushort)((row.Model >> 16) & 0xFFFF),
                    Slot        = EquipSlot.Facewear,
                    Icon        = (uint)row.Icon,
                });
            }
        }
    }

    /// <summary>
    /// Inspects the item's <c>EquipSlotCategory</c> sub-row to determine which
    /// equipment slot it occupies. Returns false for weapons, offhands and anything
    /// outside the ten slots we support.
    /// </summary>
    private static bool TryGetEquipSlot(Item row, out EquipSlot slot, out bool isAcc)
    {
        slot  = EquipSlot.Body;
        isAcc = false;

        try
        {
            var catRowId = row.EquipSlotCategory.RowId;
            if (catRowId == 0) return false;

            var cat = row.EquipSlotCategory.Value;

            // 1 is the slot the item is worn in; -1 is a slot it merely blocks (a hooded robe's
            // head, a full outfit's hands, legs and feet).

            // Equipment (prefix 'e')
            if (cat.Head   > 0) { slot = EquipSlot.Head;      return true; }
            if (cat.Body   > 0) { slot = EquipSlot.Body;      return true; }
            if (cat.Gloves > 0) { slot = EquipSlot.Hands;     return true; }
            if (cat.Legs   > 0) { slot = EquipSlot.Legs;      return true; }
            if (cat.Feet   > 0) { slot = EquipSlot.Feet;      return true; }

            // Accessories (prefix 'a')
            if (cat.Ears     > 0) { slot = EquipSlot.Earring;   isAcc = true; return true; }
            if (cat.Neck     > 0) { slot = EquipSlot.Neck;      isAcc = true; return true; }
            if (cat.Wrists   > 0) { slot = EquipSlot.Wrists;    isAcc = true; return true; }
            if (cat.FingerR  > 0) { slot = EquipSlot.RingRight; isAcc = true; return true; }
            if (cat.FingerL  > 0) { slot = EquipSlot.RingLeft;  isAcc = true; return true; }
        }
        catch
        {
            // Sub-row might not resolve for some items — skip silently
        }

        return false;
    }
}
