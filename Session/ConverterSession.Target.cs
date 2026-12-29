using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;

namespace UniversalModConverter.Session;

public sealed partial class ConverterSession
{
    public static readonly EquipSlot[] OutputSlots =
    [
        EquipSlot.Head, EquipSlot.Body, EquipSlot.Hands, EquipSlot.Legs, EquipSlot.Feet,
        EquipSlot.Earring, EquipSlot.Neck, EquipSlot.Wrists, EquipSlot.RingRight, EquipSlot.RingLeft,
        EquipSlot.Facewear,
    ];

    public EquipSlot TargetSlot { get; private set; } = EquipSlot.Body;
    public GameItem? TargetItem { get; private set; }
    public string TargetFilter { get; private set; } = string.Empty;
    public IReadOnlyList<GameItem> TargetCandidates { get; private set; } = [];

    /// <summary>Leave targets other mods already change (see <see cref="Modded"/>) out of the target lists.</summary>
    public bool HideModdedTargets => Config.HideModdedTargets;

    public void SetHideModdedTargets(bool hide)
    {
        if (hide == HideModdedTargets) return;
        Config.HideModdedTargets = hide;
        Config.Save();
    }

    /// <summary>
    /// Whether a target list shows a target another mod may already change (<paramref name="modded"/>
    /// says who, or is null). A <paramref name="chosen"/> target (selected, ticked, or the source
    /// itself) always shows, so it can still be seen and unticked.
    /// </summary>
    public bool ShowsTarget(string? modded, bool chosen) => chosen || modded == null || !HideModdedTargets;

    /// <summary>
    /// Gear targets: list only items of sets whose free slots are exactly the ones the mod fills
    /// (<see cref="FreeSetSlots"/>), every other slot already modded.
    /// </summary>
    public bool OnlyFreeSetTargets => Config.OnlyFreeSetTargets;

    public void SetOnlyFreeSetTargets(bool only)
    {
        if (only == OnlyFreeSetTargets) return;
        Config.OnlyFreeSetTargets = only;
        Config.Save();
    }

    /// <summary>Whether the target list is one <see cref="OnlyFreeSetTargets"/> applies to: gear or an accessory to another item.</summary>
    public bool CanFilterFreeSets
        => Source is { IsCustomization: false, Animation: null } && !IsGearRaceConversion && TargetSlot != EquipSlot.Facewear;

    /// <summary>Whether <see cref="OnlyFreeSetTargets"/> filters the target list now.</summary>
    public bool FiltersFreeSets => OnlyFreeSetTargets && CanFilterFreeSets;

    /// <summary>
    /// The slots <see cref="OnlyFreeSetTargets"/> wants free: those of the mod's gear roots of the
    /// target slot's kind, the source's own moved to the target slot.
    /// </summary>
    public IReadOnlySet<GearSlot> FreeSetSlots
        => Source is { } source
            ? FreeSets.Wanted(DetectedItems.Where(i => i is { IsCustomization: false, Animation: null }).Select(i => SlotInfo.ToGearSlot(i.Slot)),
                SlotInfo.ToGearSlot(source.Slot), SlotInfo.ToGearSlot(TargetSlot))
            : new HashSet<GearSlot>();

    private static readonly EquipSlot[] SetGearSlots = [EquipSlot.Head, EquipSlot.Body, EquipSlot.Hands, EquipSlot.Legs, EquipSlot.Feet];
    private static readonly EquipSlot[] SetAccessorySlots = [EquipSlot.Earring, EquipSlot.Neck, EquipSlot.Wrists, EquipSlot.RingRight];

    /// <summary>The ids of the sets of the target slot's kind <see cref="OnlyFreeSetTargets"/> lets through.</summary>
    private HashSet<ushort> FreeSetIds()
    {
        if (!GameData.ItemsReady) return [];
        var slots = SlotInfo.IsAccessory(TargetSlot) ? SetAccessorySlots : SetGearSlots;
        var items = slots.SelectMany(GameData.GetAllItemsForSlot)
            .Select(i => (SlotInfo.ToGearSlot(i.Slot), i.ModelId, Modded.Changes(i)));
        return FreeSets.Find(items, FreeSetSlots);
    }

    private IReadOnlyList<GameItem>? _shownFrom;
    private GameItem? _shownChosen;
    private DetectedItem? _shownSource;
    private int _shownVersion;
    private bool _shownHide;
    private bool _shownFree;
    private IReadOnlyList<GameItem> _shownCandidates = [];

    /// <summary>
    /// The gear targets the list shows: <see cref="TargetCandidates"/>, less the ones other mods
    /// already change when <see cref="HideModdedTargets"/> is on, and only those of free sets when
    /// <see cref="FiltersFreeSets"/>. Kept until any of them changes.
    /// </summary>
    public IReadOnlyList<GameItem> ShownTargetCandidates
    {
        get
        {
            var free = FiltersFreeSets;
            if (!HideModdedTargets && !free) return TargetCandidates;
            var version = Modded.Version;
            if (!ReferenceEquals(_shownFrom, TargetCandidates) || !ReferenceEquals(_shownChosen, TargetItem) ||
                !ReferenceEquals(_shownSource, Source) || _shownVersion != version || _shownHide != HideModdedTargets || _shownFree != free)
            {
                _shownFrom    = TargetCandidates;
                _shownChosen  = TargetItem;
                _shownSource  = Source;
                _shownVersion = version;
                _shownHide    = HideModdedTargets;
                _shownFree    = free;
                // A free set's target slot is free, so it hides nothing modded either.
                var sets = free ? FreeSetIds() : null;
                _shownCandidates = TargetCandidates
                    .Where(i => ReferenceEquals(i, TargetItem) || (sets != null ? sets.Contains(i.ModelId) : !Modded.Changes(i)))
                    .ToList();
            }
            return _shownCandidates;
        }
    }

    /// <summary>
    /// Gear only: the source item's model goes to another race (<see cref="GearTargetRace"/>)
    /// instead of to another item. It is a conversion of its own, never combined with a
    /// conversion to another item.
    /// </summary>
    public bool GearRaceMode { get; private set; }

    /// <summary>The race whose model of the item a gear race conversion takes.</summary>
    public ushort GearSourceRace { get; private set; }

    /// <summary>The race a gear race conversion gives the model to.</summary>
    public ushort GearTargetRace { get; private set; }

    /// <summary>Whether the source is head gear, facewear or an accessory the mod ships a model for.</summary>
    public bool CanConvertGearRace
        => Source is { IsCustomization: false, Animation: null, ModelRaces.Count: > 0 } source &&
           GearRaceConversion.Supports(SlotInfo.ToGearSlot(source.Slot));

    /// <summary>Whether the current selection is a gear race conversion.</summary>
    public bool IsGearRaceConversion => GearRaceMode && CanConvertGearRace;

    public IReadOnlyList<ushort> GearSourceRaces => Source?.ModelRaces ?? [];

    public IReadOnlyList<ushort> GearTargetRaces => GearRaceConversion.Targets(GearSourceRace);

    public void SetGearRaceMode(bool on)
    {
        if (on == GearRaceMode || on && !CanConvertGearRace) return;
        GearRaceMode = on;
        MarkDirty();
    }

    public void SetGearSourceRace(ushort race)
    {
        if (race == GearSourceRace || !GearSourceRaces.Contains(race)) return;
        GearSourceRace = race;
        if (!GearTargetRaces.Contains(GearTargetRace)) GearTargetRace = DefaultGearTargetRace();
        MarkDirty();
    }

    public void SetGearTargetRace(ushort race)
    {
        if (race == GearTargetRace || !GearTargetRaces.Contains(race)) return;
        GearTargetRace = race;
        MarkDirty();
    }

    /// <summary>The first race the source race's model may go to that the mod has no model of its own for.</summary>
    private ushort DefaultGearTargetRace()
        => GearTargetRaces.FirstOrDefault(r => !GearSourceRaces.Contains(r), GearTargetRaces.FirstOrDefault());

    /// <summary>Picks the races of a newly selected gear source, keeping the target race where it still fits.</summary>
    private void ResetGearRaces(DetectedItem source)
    {
        GearSourceRace = source.ModelRaces.Contains(GearSourceRace) ? GearSourceRace : source.ModelRaces.FirstOrDefault();
        if (!GearTargetRaces.Contains(GearTargetRace)) GearTargetRace = DefaultGearTargetRace();
    }

    public AssetKind TargetCustomizationKind { get; private set; } = AssetKind.Hair;
    public ushort TargetRace { get; private set; } = 101;
    public int TargetCustomizationId { get; private set; } = 1;

    /// <summary>How many targets are checked for <paramref name="race"/>.</summary>
    public int TextureTargetCount(ushort race) => _textureTargets.Count(e => e.Race == race);

    public bool IsTextureTarget(ushort race, ushort id) => _textureTargets.Contains((race, id));

    /// <summary>Whether the selected root's paths can simply be added for further races or IDs.</summary>
    public bool CanFanOutTextures => Source is { IsCustomization: true, CanFanOut: true };

    /// <summary>Whether (race, ID) is the source itself, which a fan-out always keeps.</summary>
    public bool IsTextureSource(ushort race, ushort id)
        => Source is { GenderRace: { } sourceRace } source && TargetCustomizationKind == source.Kind &&
           race == sourceRace && ushort.TryParse(source.ModelIdPadded, out var sourceId) && id == sourceId;

    public void SetTextureTarget(ushort race, ushort id, bool on)
    {
        if (!AllowedTargetRaces.Contains(race) || IsTextureSource(race, id)) return;
        var key = (race, id);
        if (on ? !_textureTargets.Add(key) : !_textureTargets.Remove(key)) return;
        MarkDirty();
    }

    /// <summary>
    /// Fan-outs with materials: give each target its own copy of every material, with the texture
    /// paths inside moved to the target (so it gets its own face or skin textures where the mod has
    /// none), instead of sharing the source's material as it is.
    /// </summary>
    public bool RetargetMaterials { get; private set; } = true;

    public void SetRetargetMaterials(bool on)
    {
        if (on == RetargetMaterials) return;
        RetargetMaterials = on;
        MarkDirty();
    }

    private void ClearFanOut() => _textureTargets.Clear();

    // ─────────────────────────────────────────────────────────────────────────
    // Target selection
    // ─────────────────────────────────────────────────────────────────────────

    public void SetTargetSlot(EquipSlot slot)
    {
        if (slot == TargetSlot) return;
        TargetSlot = slot;
        ClearGearTarget();
        ReloadCandidates();
        MarkDirty();
    }

    public void SetTargetFilter(string filter)
    {
        TargetFilter = filter;
        ApplyTargetFilter();
    }

    public void SelectTarget(GameItem item)
    {
        if (TargetItem == item) return;
        TargetItem = item;
        MarkDirty();
    }

    /// <summary>Tails and Viera ears may convert into each other; other kinds stay the same.</summary>
    public IReadOnlyList<AssetKind> AllowedTargetKinds
        => Source is { Kind: AssetKind.Tail or AssetKind.VieraEar }
            ? [AssetKind.Tail, AssetKind.VieraEar]
            : Source is { IsCustomization: true } source ? [source.Kind] : [];

    /// <summary>Races the current source may be converted to (Lalafell only among Lalafell; faces keep their gender).</summary>
    public IReadOnlyList<ushort> AllowedTargetRaces
        => Source is { IsCustomization: true, GenderRace: { } race } source
            ? CustomizationTargets.AllowedRaces(source.Kind, race, TargetCustomizationKind)
            : [];

    public void SetCustomizationKind(AssetKind kind)
    {
        if (kind == TargetCustomizationKind || !AllowedTargetKinds.Contains(kind)) return;
        TargetCustomizationKind = kind;
        TargetRace = AllowedTargetRaces.FirstOrDefault();
        _fixTargetId = true;
        // A tail's and a Viera ear's IDs are unrelated numbering, so nothing here still applies.
        _textureTargets.Clear();
        MarkDirty();
    }

    public void SetTargetRace(ushort race)
    {
        if (race == TargetRace || !AllowedTargetRaces.Contains(race)) return;
        TargetRace = race;
        _fixTargetId = true;
        MarkDirty();
    }

    public void SetCustomizationId(int id)
    {
        id = Math.Clamp(id, 1, 9999);
        if (id == TargetCustomizationId) return;
        TargetCustomizationId = id;
        MarkDirty();
    }

    /// <summary>Label of the chosen target, e.g. "Face 101 (Keeper of the Moon)".</summary>
    public string TargetOptionLabel
        => GameData.TryGetCustomizationOptions(TargetCustomizationKind, TargetRace)?
               .FirstOrDefault(o => o.Id == TargetCustomizationId)?.Label
           ?? GameDataService.OptionLabel(TargetCustomizationKind, (ushort)TargetCustomizationId);

    /// <summary>
    /// After the source, kind or race changes, keep the same ID when players of the target
    /// race can choose it, otherwise pick the first one they can.
    /// </summary>
    private void FixCustomizationTargetId()
    {
        if (Source is not { IsCustomization: true }) { _fixTargetId = false; return; }
        var options = GameData.TryGetCustomizationOptions(TargetCustomizationKind, TargetRace);
        if (options == null) return; // still loading
        _fixTargetId = false;
        if (options.Count == 0 || options.Any(o => o.Id == TargetCustomizationId)) return;
        TargetCustomizationId = options[0].Id;
        MarkDirty();
    }

    private void ClearGearTarget()
    {
        TargetItem       = null;
        TargetFilter     = string.Empty;
        TargetCandidates = [];
    }

    private IReadOnlyList<GameItem> _slotItems = [];

    private void ReloadCandidates()
    {
        if (!GameData.ItemsReady)
        {
            // Never build the item cache on the framework thread; Tick retries once it is ready.
            _candidatesWaitForItems = true;
            GameData.WarmUp();
            _slotItems = [];
            TargetCandidates = [];
            return;
        }

        _candidatesWaitForItems = false;
        _slotItems = GameData.GetAllItemsForSlot(TargetSlot);
        ApplyTargetFilter();
    }

    private void ApplyTargetFilter()
    {
        var q = TargetFilter.Trim();
        if (q.Length == 0)
        {
            TargetCandidates = _slotItems;
            return;
        }

        bool Matches(GameItem i, Func<string, bool> test)
            => test(i.Name) || test(i.ModelIdPadded) || test(i.ModelIdDisplay) || i.ModelId == 0 && test("Nothing");
        bool Starts(GameItem i) => Matches(i, s => s.StartsWith(q, StringComparison.OrdinalIgnoreCase));
        bool Contains(GameItem i) => Matches(i, s => s.Contains(q, StringComparison.OrdinalIgnoreCase));

        // A single zero also matches every padded ID below 1000.
        var prefix = _slotItems.Where(Starts);
        if (q == "0") prefix = prefix.OrderByDescending(i => i.ModelId == 0);
        TargetCandidates = prefix
            .Concat(_slotItems.Where(i => !Starts(i) && Contains(i)))
            .ToList();
    }
}
