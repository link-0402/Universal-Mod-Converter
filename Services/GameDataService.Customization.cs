using System;
using System.Collections.Generic;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using Lumina.Excel.Sheets;

namespace UniversalModConverter.Services;

public sealed partial class GameDataService
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(AssetKind, ushort), ushort[]> _customizationIds = new();

    private Dictionary<(AssetKind, ushort), CustomizationOption[]>? _playerOptions;
    private readonly object _playerOptionsLock = new();
    private int _playerOptionsStarted;

    /// <summary>"Face 101", "Hair 12", "Tail 3", "Ears 2".</summary>
    public static string OptionLabel(AssetKind kind, ushort id) => kind switch
    {
        AssetKind.VieraEar => $"Ears {id}",
        _                  => $"{CustomizationKinds.Get(kind).DisplayName} {id}",
    };

    /// <summary>
    /// Non-blocking variant of <see cref="GetCustomizationOptions"/> for the UI: returns null
    /// and builds the option table in the background when it is not ready yet.
    /// </summary>
    public IReadOnlyList<CustomizationOption>? TryGetCustomizationOptions(AssetKind kind, ushort genderRace)
    {
        if (Volatile.Read(ref _playerOptions) is { } table) return Lookup(table, kind, genderRace);
        if (Interlocked.Exchange(ref _playerOptionsStarted, 1) == 0) Task.Run(() => _ = PlayerOptions());
        return null;
    }

    /// <summary>
    /// The IDs of <paramref name="kind"/> a player can choose for <paramref name="genderRace"/>,
    /// taken from the character creation data (including unlockable hairstyles), so NPC-only
    /// faces, hairs and tails are excluded. Falls back to every model that exists when the
    /// sheets cannot be read.
    /// </summary>
    private IReadOnlyList<CustomizationOption> GetCustomizationOptions(AssetKind kind, ushort genderRace)
        => Lookup(PlayerOptions(), kind, genderRace);

    /// <summary>
    /// Label for any root, e.g. "Face 101 (Keeper of the Moon)" or "Face 91 (NPC)". A body root
    /// never has player-choosable IDs to look up (there is exactly one skin per race), so it is
    /// simply "Skin", never a numeric ID players cannot act on.
    /// </summary>
    public string DescribeCustomization(AssetKind kind, ushort genderRace, ushort id)
    {
        if (kind == AssetKind.Body)
            return id <= 1 ? CustomizationKinds.Get(kind).DisplayName : $"{CustomizationKinds.Get(kind).DisplayName} {id}";
        var option = GetCustomizationOptions(kind, genderRace).FirstOrDefault(o => o.Id == id);
        return option?.Label ?? $"{OptionLabel(kind, id)} (NPC)";
    }

    private IReadOnlyList<CustomizationOption> Lookup(Dictionary<(AssetKind, ushort), CustomizationOption[]> table,
        AssetKind kind, ushort genderRace)
    {
        if (table.Count > 0) return table.GetValueOrDefault((kind, genderRace)) ?? [];
        return GetCustomizationIds(kind, genderRace).Select(id => new CustomizationOption(id, OptionLabel(kind, id), null)).ToArray();
    }

    private Dictionary<(AssetKind, ushort), CustomizationOption[]> PlayerOptions()
    {
        if (Volatile.Read(ref _playerOptions) is { } ready) return ready;
        lock (_playerOptionsLock)
        {
            if (_playerOptions != null) return _playerOptions;
            var built = BuildPlayerOptions();
            Volatile.Write(ref _playerOptions, built);
            return built;
        }
    }

    // Character creation menus, by the customize index they edit.
    private const uint CustomizeFace = 5;
    private const uint CustomizeHair = 6;
    private const uint CustomizeTail = 22;

    private Dictionary<(AssetKind, ushort), CustomizationOption[]> BuildPlayerOptions()
    {
        var ids   = new Dictionary<(AssetKind, ushort), SortedDictionary<ushort, SortedSet<string>>>();
        var clans = new Dictionary<ushort, SortedSet<string>>();

        void Add(AssetKind kind, ushort code, ushort id, string clan)
        {
            var descriptor = CustomizationKinds.Get(kind);
            // A second clan's face or tail with a material root of its own loads the first clan's model.
            var model = CustomizationPaths.Owner(new CustomizationPathEndpoint(kind, code, id)).ModelId;
            if (id == 0 || !descriptor.SupportsRace(code) || !((IGameFileProvider)this).FileExists(descriptor.ModelPath(code, model)))
                return;
            if (!ids.TryGetValue((kind, code), out var byId)) ids[(kind, code)] = byId = new();
            if (!byId.TryGetValue(id, out var owners)) byId[id] = owners = new(StringComparer.Ordinal);
            owners.Add(clan);
        }

        try
        {
            foreach (var row in _data.GetExcelSheet<CharaMakeType>())
            {
                if (!TryRaceCode(row.Race.RowId, row.Tribe.RowId, row.Gender, out var code)) continue;
                var clan = ClanName(row.Tribe.RowId, row.Gender);
                if (!clans.TryGetValue(code, out var known)) clans[code] = known = new(StringComparer.Ordinal);
                known.Add(clan);
                var secondClan = row.Tribe.RowId % 2 == 0;

                foreach (var menu in row.CharaMakeStruct)
                {
                    var values = menu.SubMenuGraphic.Take(menu.SubMenuNum).Where(v => v != 0).Select(v => (ushort)v);
                    if (menu.Customize == CustomizeFace && menu.SubMenuType == 1)
                    {
                        // The second clan of a race uses faces 101+ (a model of their own, or materials of
                        // their own for the first clan's model) unless both clans share one set.
                        foreach (var value in values)
                        {
                            var shifted = (ushort)(value + 100);
                            var own = secondClan && (((IGameFileProvider)this).FileExists(
                                CustomizationKinds.Get(AssetKind.Face).ModelPath(code, shifted)) ||
                                CustomizationPaths.ClanMaterialEndpoint(new CustomizationPathEndpoint(AssetKind.Face, code, value)) != null);
                            Add(AssetKind.Face, code, own ? shifted : value, clan);
                        }
                    }
                    else if (menu.Customize == CustomizeTail && menu.SubMenuType == 1)
                    {
                        var kind = CustomizationKinds.Get(AssetKind.VieraEar).SupportsRace(code) ? AssetKind.VieraEar : AssetKind.Tail;
                        // Xaela tails are the Raen ones' models with materials of their own, 101+.
                        foreach (var value in values)
                            Add(kind, code, secondClan && CustomizationPaths.ClanMaterialEndpoint(
                                new CustomizationPathEndpoint(kind, code, value)) is { } xaela ? xaela.ModelId : value, clan);
                    }
                }
            }

            // Hairstyles, including unlockable ones. Lists longer than 100 continue in the
            // struct's overflow column.
            var customize = _data.GetExcelSheet<CharaMakeCustomize>();
            foreach (var row in _data.GetExcelSheet<HairMakeType>())
            {
                if (!TryRaceCode(row.Race.RowId, row.Tribe.RowId, row.Gender, out var code)) continue;
                var clan = ClanName(row.Tribe.RowId, row.Gender);
                foreach (var menu in row.CharaMakeStruct.Where(m => m.Customize == CustomizeHair))
                    foreach (var rowId in menu.SubMenuParam.Concat(menu.Unknown0).Take(menu.SubMenuNum).Where(r => r != 0))
                        if (customize.GetRowOrDefault(rowId) is { } entry)
                            Add(AssetKind.Hair, code, entry.FeatureID, clan);
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[UMC] Could not read the character creation sheets; all existing customization models are offered.");
            return new();
        }

        var table = new Dictionary<(AssetKind, ushort), CustomizationOption[]>();
        foreach (var ((kind, code), byId) in ids)
        {
            var all = clans.GetValueOrDefault(code) ?? new SortedSet<string>();
            table[(kind, code)] = byId
                .Select(entry =>
                {
                    // Name the clans only when not every clan of this race/gender has the option.
                    var owners = entry.Value.Count < all.Count ? string.Join(", ", entry.Value) : null;
                    var label  = OptionLabel(kind, entry.Key) + (owners == null ? string.Empty : $" ({owners})");
                    return new CustomizationOption(entry.Key, label, owners);
                })
                .ToArray();
        }
        _log.Information("[UMC] Player customization options: {0} race/kind combination(s).", table.Count);
        return table;
    }

    /// <summary>
    /// Maps a Race/Tribe/gender row to its model race code. Hyur clans have separate codes
    /// (Midlander c01/c02, Highlander c03/c04); the other races share one code per gender.
    /// </summary>
    private static bool TryRaceCode(uint race, uint tribe, sbyte gender, out ushort code)
    {
        code = 0;
        int? baseCode = (race, tribe) switch
        {
            (1, 1) => 1, (1, 2) => 3, (2, _) => 5, (3, _) => 11, (4, _) => 7,
            (5, _) => 9, (6, _) => 13, (7, _) => 15, (8, _) => 17, _ => null,
        };
        if (baseCode is not { } b || gender is not (0 or 1)) return false;
        code = (ushort)((b + gender) * 100 + 1);
        return true;
    }

    private string ClanName(uint tribe, sbyte gender)
    {
        try
        {
            if (_data.GetExcelSheet<Tribe>().GetRowOrDefault(tribe) is { } row)
            {
                var name = (gender == 1 ? row.Feminine : row.Masculine).ExtractText();
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
        }
        catch (Exception)
        {
            // Fall through to the numeric name.
        }
        return $"Clan {tribe}";
    }

    /// <summary>
    /// Returns the IDs of <paramref name="kind"/> that exist in the game for
    /// <paramref name="genderRace"/>, found by probing the model each ID loads. This
    /// includes NPC-only models; prefer <see cref="GetCustomizationOptions"/>.
    /// </summary>
    private IReadOnlyList<ushort> GetCustomizationIds(AssetKind kind, ushort genderRace)
    {
        if (_customizationIds.TryGetValue((kind, genderRace), out var cached)) return cached;
        var descriptor = CustomizationKinds.Get(kind);
        var ids = new List<ushort>();
        if (descriptor.SupportsRace(genderRace))
            for (ushort id = 1; id <= MaxCustomizationId; id++)
            {
                try
                {
                    if (_data.FileExists(descriptor.ModelPath(genderRace, id))) ids.Add(id);
                }
                catch (Exception)
                {
                    // Treated as missing.
                }
            }
        return _customizationIds[(kind, genderRace)] = ids.ToArray();
    }

    private const ushort MaxCustomizationId = 999;
}
