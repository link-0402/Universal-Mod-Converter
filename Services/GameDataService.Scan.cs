using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

public sealed partial class GameDataService
{
    // Matches tokens like e0164_top, a0123_ear — anywhere in the file name of a game path.
    // Negative lookbehind only excludes preceding *letters* (not digits) so that
    // race-coded filenames like c0201e0164_top.mdl are matched correctly.
    private static readonly Regex TokenRx = new(
        @"(?<![a-zA-Z])([ea])(\d{4})_(met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)(?![a-zA-Z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ModelRaceRx = new(
        @"/model/c(\d{4})[ea]\d{4}_[a-z]{3}\.mdl$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Finds what the mod in <paramref name="modDir"/> changes, from the game paths it redirects:
    /// each distinct (slot, model ID) named by an equipment/accessory token (e.g. <c>e0164_top</c>,
    /// <c>a0123_ear</c>), resolved to a game item name, then customization roots and animations.
    /// </summary>
    public List<DetectedItem> ScanModForItems(string modDir)
    {
        if (!Directory.Exists(modDir)) return new();

        // Key: (slot, 4-digit-id), Value: isAccessory
        var found = new Dictionary<(EquipSlot, string), bool>();
        var gearKeys = new Dictionary<(EquipSlot, string), HashSet<string>>();
        var contents = new Dictionary<(EquipSlot, string), AssetContents>();
        var custom = new HashSet<(AssetKind Kind, ushort Race, string Id, bool FanOut, AssetContents Contents)>();
        var animations = new List<AnimationSource>();
        PenumbraMod? mod = null;

        try
        {
            // Only the game paths a mod redirects decide what it changes; local file names are
            // arbitrary.
            mod = PenumbraMod.Load(modDir);
            // Every root asks about the same redirects and materials; they are gathered and read once.
            var index = new ModIndex(mod, modDir);
            FindGearTokens(index, found, gearKeys);

            foreach (var root in CustomizationDetection.FindRoots(index))
                custom.Add((root.Kind, root.GenderRace, root.ModelId.ToString("D4"),
                    CustomizationDetection.CanFanOut(index, root), CustomizationDetection.Affected(index, root)));

            foreach (var (token, keys) in gearKeys)
                contents[token] = ModContents.Of(index, keys.Contains);

            // A set the mod holds only because another item's model loads its material by complete path
            // is that item's dependency; converting the item brings it along.
            foreach (var (token, keys) in gearKeys)
                if (GearDetection.IsBorrowed(index, keys)) found.Remove(token);

            animations = Animations.Scan(mod);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[UMC] ScanModForItems failed for {0}", modDir);
        }

        var result = new List<DetectedItem>();
        AddGearItems(result, mod, found, gearKeys, contents);
        AddCustomizationItems(result, custom);
        foreach (var animation in animations)
            result.Add(new DetectedItem
            {
                Kind      = AssetKind.Animation,
                ItemName  = animation.Label,
                Icon      = animation.Icon,
                Animation = animation,
            });

        return result;
    }

    /// <summary>Records the items the mod's redirects name, and for each the game paths that name it.</summary>
    private static void FindGearTokens(ModIndex index, Dictionary<(EquipSlot, string), bool> found,
        Dictionary<(EquipSlot, string), HashSet<string>> gearKeys)
    {
        foreach (var redirect in index.Redirects)
        {
            var normalized = redirect.GamePath;
            if (normalized.StartsWith("chara/equipment/", StringComparison.Ordinal) ||
                normalized.StartsWith("chara/accessory/", StringComparison.Ordinal))
                foreach (Match m in TokenRx.Matches(Path.GetFileName(normalized)))
                    if (RecordToken(m, found) is { } token)
                    {
                        if (!gearKeys.TryGetValue(token, out var keys)) gearKeys[token] = keys = new(StringComparer.Ordinal);
                        keys.Add(normalized);
                    }
        }
    }

    /// <summary>Adds the found gear by slot and model ID, one entry per root (see <see cref="GroupByLook"/>).</summary>
    private void AddGearItems(List<DetectedItem> result, PenumbraMod? mod, Dictionary<(EquipSlot, string), bool> found,
        Dictionary<(EquipSlot, string), HashSet<string>> gearKeys, Dictionary<(EquipSlot, string), AssetContents> contents)
    {
        // Resolve names from game data
        var cache = GetItemCache();

        foreach (var ((slot, id), isAcc) in found
                     .OrderBy(k => (int)k.Key.Item1)
                     .ThenBy(k => k.Key.Item2))
        {
            if (!ushort.TryParse(id, out var modelId)) continue;
            var modelRaces = gearKeys.GetValueOrDefault((slot, id))?
                .Select(key => ModelRaceRx.Match(key))
                .Where(m => m.Success && ushort.TryParse(m.Groups[1].Value, out var race) && GenderRaces.Playable.Contains(race))
                .Select(m => ushort.Parse(m.Groups[1].Value))
                .Distinct().Order().ToArray() ?? [];

            var logicalSlots = slot == EquipSlot.Head
                ? new[] { EquipSlot.Head, EquipSlot.Facewear }
                : new[] { slot };
            foreach (var logicalSlot in logicalSlots)
            {
                var matches = cache.Where(i => i.ModelId == modelId && FitsSlot(i, logicalSlot)).ToList();
                if (logicalSlot == EquipSlot.Facewear && matches.Count == 0) continue;
                if (matches.Count == 0)
                {
                    result.Add(new DetectedItem
                    {
                        Kind          = AssetKind.Gear,
                        Slot          = logicalSlot,
                        ModelIdPadded = id,
                        IsAccessory   = isAcc,
                        Contents      = contents.GetValueOrDefault((slot, id)),
                        ModelRaces    = modelRaces,
                        // Equipment model 0 is what a slot shows with nothing equipped; no item uses it.
                        ItemName      = modelId == 0 && !isAcc ? "Smallclothes" : $"Unknown (ID {modelId})",
                    });
                    continue;
                }

                foreach (var variantGroup in GroupByLook(mod, logicalSlot, modelId, matches))
                {
                    var match = variantGroup[0];
                    var ambiguous = variantGroup.Count > 1;
                    result.Add(new DetectedItem
                    {
                        Kind          = logicalSlot == EquipSlot.Facewear ? AssetKind.Facewear : AssetKind.Gear,
                        Slot          = logicalSlot,
                        ModelIdPadded = id,
                        Variant       = match.Variant,
                        Variants      = variantGroup.Select(i => i.Variant).Distinct().Order().ToArray(),
                        IsAccessory   = match.IsAccessory,
                        IsAmbiguous   = ambiguous,
                        Contents      = contents.GetValueOrDefault((slot, id)),
                        ModelRaces    = modelRaces,
                        Icon          = match.Icon,
                        ItemName      = ambiguous ? $"{match.Name} (+{variantGroup.Count - 1} shared items)" : match.Name,
                    });
                }
            }
        }
    }

    /// <summary>Adds the found customization roots by kind, race and ID.</summary>
    private void AddCustomizationItems(List<DetectedItem> result,
        HashSet<(AssetKind Kind, ushort Race, string Id, bool FanOut, AssetContents Contents)> custom)
    {
        foreach (var entry in custom.OrderBy(c => c.Kind).ThenBy(c => c.Race).ThenBy(c => c.Id))
            result.Add(new DetectedItem
            {
                Kind          = entry.Kind,
                Slot          = EquipSlot.Head,
                ModelIdPadded = entry.Id,
                GenderRace    = entry.Race,
                CanFanOut     = entry.FanOut,
                Contents      = entry.Contents,
                ItemName      = DescribeCustomization(entry.Kind, entry.Race, ushort.Parse(entry.Id)),
            });
    }

    /// <summary>
    /// The items of one model in a slot, one list per root, lowest variant first: variants the
    /// game and the mod give the same look (<see cref="GearLook"/>) convert to the same thing, so
    /// they are one root. Variants that look different stay apart, as does facewear, and every
    /// variant when the mod could not be read.
    /// </summary>
    private List<List<GameItem>> GroupByLook(PenumbraMod? mod, EquipSlot slot, ushort modelId, List<GameItem> matches)
    {
        var byVariant = matches.GroupBy(i => i.Variant).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        if (mod == null || slot == EquipSlot.Facewear || byVariant.Count < 2) return byVariant;

        var gearSlot = SlotInfo.ToGearSlot(slot);
        var vanilla = GameMetadata.ReadImcRows(GetRawFileBytes(GearSlots.ImcFile(new GearItem(gearSlot, modelId, 1))), gearSlot);
        var roots = new List<(GearLook Look, List<GameItem> Items)>();
        foreach (var items in byVariant)
        {
            var look = GearLook.Of(mod, vanilla, new GearItem(gearSlot, modelId, items[0].Variant));
            var same = roots.FindIndex(r => r.Look.SameAs(look));
            if (same >= 0) roots[same].Items.AddRange(items);
            else roots.Add((look, items));
        }
        return roots.Select(r => r.Items).ToList();
    }

    /// <summary>Records the item a token names; returns its key, or null when the slot is unknown.</summary>
    private static (EquipSlot, string)? RecordToken(Match m, Dictionary<(EquipSlot, string), bool> found)
    {
        var prefix  = char.ToLower(m.Groups[1].Value[0]); // 'e' or 'a'
        var id      = m.Groups[2].Value;                  // "0164"
        var slotKey = m.Groups[3].Value.ToLower();        // "top" etc.

        if (!SlotInfo.ReverseMap.TryGetValue(slotKey, out var slot)) return null;

        bool isAcc = prefix == 'a';
        found.TryAdd((slot, id), isAcc);
        return (slot, id);
    }
}
