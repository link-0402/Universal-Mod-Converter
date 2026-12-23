using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;

namespace UniversalModConverter.Session;

/// <summary>
/// All state and actions of the converter, independent of ImGui. The windows only read
/// from it and call its commands; everything here runs on the framework thread, and long
/// work goes through <see cref="Runner"/>.
/// </summary>
public sealed partial class ConverterSession
{
    private static readonly TimeSpan AutoPreviewDelay = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan PenumbraPollInterval = TimeSpan.FromSeconds(1);

    private readonly Plugin _plugin;
    private bool _initialized;
    private DateTime _lastPenumbraPoll = DateTime.MinValue;

    public ConverterSession(Plugin plugin)
    {
        _plugin = plugin;
        Modded  = new ModdedTargets(plugin.PenumbraIpc,
            folder => Mods.FirstOrDefault(m => string.Equals(m.Folder, folder, StringComparison.OrdinalIgnoreCase))?.Name,
            () => PenumbraModDirectory);
        Runner.CompletionFailed += (label, ex) =>
        {
            MarkPlanDirty();
            _keepResultThroughPreview = true;
            Log.Add(LogLevel.Error, $"{label}: the work was done, but what follows it failed: {ex.Message}");
            Result = new ResultBanner(BannerKind.Error, $"{label} did not finish",
                $"The work was done, but what follows it failed: {ex.Message} Check the mod in Penumbra, and copy the log for a bug report.");
        };
    }

    public BackgroundRunner Runner { get; } = new();
    public LogStore Log { get; } = new();

    /// <summary>Which targets other mods already change, for marking them in the target lists.</summary>
    public ModdedTargets Modded { get; }
    public ConversionHistoryService History => _plugin.History;
    public GameDataService GameData => _plugin.GameData;
    private Configuration Config => _plugin.Configuration;

    // ── Penumbra ─────────────────────────────────────────────────────────────

    public bool PenumbraAvailable { get; private set; }
    public IReadOnlyList<ModEntry> Mods { get; private set; } = [];

    // ── Selected mod ─────────────────────────────────────────────────────────

    public string ModDirectory { get; private set; } = string.Empty;
    public string? ModError { get; private set; }
    public IReadOnlyList<DetectedItem> DetectedItems { get; private set; } = [];
    public int SourceIndex { get; private set; } = -1;
    private bool _scanPending;

    public bool HasMod => ModDirectory.Length > 0;
    public DetectedItem? Source => SourceIndex >= 0 && SourceIndex < DetectedItems.Count ? DetectedItems[SourceIndex] : null;

    /// <summary>Penumbra display name of the selected mod, or its folder name.</summary>
    public string ModName { get; private set; } = string.Empty;

    private void UpdateModName()
    {
        var entry = Mods.FirstOrDefault(m => PathSafety.SamePath(m.Directory, ModDirectory));
        ModName = entry?.Name ?? Path.GetFileName(ModDirectory.TrimEnd('\\', '/'));
    }

    // ── Target ───────────────────────────────────────────────────────────────

    private bool _candidatesWaitForItems;

    /// <summary>
    /// Fan-out roots (textures, and face or skin materials): every further (race, ID) the source's
    /// paths are added for, e.g. a skin offered to Au Ra and Viera, or a face texture to several
    /// face IDs. The source itself is always kept and never part of this set.
    /// </summary>
    private readonly HashSet<(ushort Race, ushort Id)> _textureTargets = new();

    private bool _fixTargetId;

    // ── Output ───────────────────────────────────────────────────────────────

    private bool _newModNameIsDefault = true;

    /// <summary>A failed conversion's banner stays up through the preview its failure starts.</summary>
    private bool _keepResultThroughPreview;

    // ── Plan and result ──────────────────────────────────────────────────────

    public ConversionTask Task { get; private set; } = new();

    /// <summary>
    /// Bumped by what the plan is made of — its entries, the output mode, the mod. The From and
    /// To cards only choose what to add next, so changing them does not make a preview stale.
    /// </summary>
    private int _planVersion;
    private int _plannedVersion = -1;
    private int _autoPreviewVersion = -1;
    private DateTime _lastInputChange = DateTime.MinValue;

    /// <summary>A plan exists and was made from exactly the current inputs.</summary>
    public bool PlanIsCurrent => Task.IsPlanned && PlanIsSettled;

    /// <summary>
    /// <see cref="Task"/> is what came of previewing the current inputs, a preview that failed
    /// included; its problems and notes are about what the plan holds now.
    /// </summary>
    public bool PlanIsSettled => _plannedVersion == _planVersion;

    /// <summary>The one conversion <see cref="Task"/> was previewed from; null when it is a run of several.</summary>
    private Guid? _plannedEntry;

    public ResultBanner? Result { get; set; }

    public bool IsBusy => Runner.IsBusy;

    // ─────────────────────────────────────────────────────────────────────────
    // Lifecycle
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>Restores the last mod the first time the window opens.</summary>
    public void EnsureInitialized()
    {
        if (_initialized) return;
        _initialized = true;
        RefreshPenumbraState();
        if (!string.IsNullOrEmpty(Config.LastModDirectory) && Directory.Exists(Config.LastModDirectory))
            SelectMod(Config.LastModDirectory);
    }

    /// <summary>Called every framework tick, whether the window is open or not.</summary>
    public void Tick()
    {
        Runner.Drain();
        if (_checkedFor != Runner.Finished)
        {
            // An operation of ours finished, so what the window remembered about the disk may be stale.
            _checkedFor = Runner.Finished;
            _checkedPaths.Clear();
            _checkedReverts.Clear();
            Modded.Invalidate();
        }
        if (!Runner.IsBusy)
            while (_renames.TryDequeue(out var rename)) FollowRename(rename.From, rename.To);
        if (!_initialized) return;

        if (DateTime.UtcNow - _lastPenumbraPoll > PenumbraPollInterval)
        {
            _lastPenumbraPoll = DateTime.UtcNow;
            if (_plugin.PenumbraIpc.IsAvailable != PenumbraAvailable) RefreshPenumbraState();
        }

        if (_candidatesWaitForItems && GameData.ItemsReady) ReloadCandidates();
        if (_fixTargetId) FixCustomizationTargetId();

        if (Runner.IsBusy) return;
        if (_scanPending)
        {
            StartScan();
            return;
        }

        // The preview follows the plan: only adding, removing or switching entries, the output
        // mode and the mod change it, so even a slow retarget is not redone on every click.
        if (!PlanIsCurrent && _autoPreviewVersion != _planVersion &&
            DateTime.UtcNow - _lastInputChange > AutoPreviewDelay && PreviewBlockReason == null)
        {
            _autoPreviewVersion = _planVersion;
            Preview();
        }
    }

    public void RefreshPenumbraState()
    {
        Modded.Invalidate();
        PenumbraAvailable = _plugin.PenumbraIpc.IsAvailable;
        if (PenumbraAvailable) RefreshMods();
        else
        {
            Mods = [];
            PenumbraModDirectory = null;
        }
    }

    /// <summary>
    /// Penumbra's mod folder as of the last refresh of its mod list, or null. The windows ask
    /// for it every frame, and asking Penumbra each time is an IPC call.
    /// </summary>
    public string? PenumbraModDirectory { get; private set; }

    /// <summary>Mods an interrupted conversion had moved away are back in their folders: Penumbra lists them again.</summary>
    public void ShowRestoredMods(IReadOnlyList<string> directories)
    {
        foreach (var directory in directories)
            Log.Add(LogLevel.Warning, $"A conversion was interrupted; the original of '{ModFolder(directory)}' is back in its place.");
        if (!_plugin.PenumbraIpc.IsAvailable) return;
        var root = _plugin.PenumbraIpc.GetModDirectory();
        foreach (var directory in directories.Where(d => PathSafety.IsDirectChild(root, d)))
            _plugin.PenumbraIpc.AddMod(ModFolder(directory));
        RefreshMods();
    }

    /// <summary>A conversion was in place before it was cut off; the history has it now.</summary>
    public void ShowUnfinishedConversion(string directory)
        => Log.Add(LogLevel.Warning, $"A conversion of '{ModFolder(directory)}' was interrupted after it was written. " +
                                     "It can be reverted from the history.");

    public void RefreshMods()
    {
        var root = _plugin.PenumbraIpc.GetModDirectory()?.TrimEnd('/', '\\') ?? string.Empty;
        PenumbraModDirectory = root.Length > 0 ? root : null;
        var mods = _plugin.PenumbraIpc.GetModList();
        if (mods == null || mods.Count == 0)
        {
            Mods = [];
            UpdateModName();
            return;
        }

        Mods = mods
            .Select(kv => new ModEntry(kv.Value, string.IsNullOrEmpty(root) ? kv.Key : Path.Combine(root, kv.Key), kv.Key))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        UpdateModName();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Readiness
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Why Preview cannot run right now, or null. Once conversions have been queued they are
    /// what gets previewed, so the cards only have to be complete when the queue is empty.
    /// </summary>
    public string? PreviewBlockReason
    {
        get
        {
            if (Runner.IsBusy) return BackgroundRunner.BusyReason;
            if (!HasMod) return "Select a mod.";
            if (ModError != null) return ModError;
            if (_queue.Count == 0) return "Add a conversion to the plan first.";
            return _queue.Any(e => e.Enabled) ? null : "Enable at least one conversion in the plan.";
        }
    }

    /// <summary>Why the source and target chosen in the cards are not a complete conversion, or null.</summary>
    public string? SelectionBlockReason
    {
        get
        {
            if (Runner.IsBusy) return BackgroundRunner.BusyReason;
            if (!HasMod) return "Select a mod.";
            if (ModError != null) return ModError;
            if (Source is not { } source) return DetectedItems.Count == 0 ? "No convertible item was found in this mod." : "Select a source item.";
            if (source.Animation is { } animation) return AnimationBlockReason(animation);
            if (IsGearRaceConversion)
            {
                var item = new GearItem(SlotInfo.ToGearSlot(source.Slot), 0, 0);
                if (GearRaceConversion.BlockReason(item, item, new GearRaceChange(GearSourceRace, GearTargetRace)) is { } invalid)
                    return invalid;
                return GearSourceRaces.Contains(GearTargetRace)
                    ? $"The mod already has a {RaceLabel(GearTargetRace)} model of its own for this item. Choose another race."
                    : null;
            }
            if (!source.IsCustomization) return TargetItem == null ? "Select a target item." : null;
            if (source.CanFanOut) return _textureTargets.Count == 0 ? "Tick at least one race or ID to add the paths for." : null;
            if (TargetCustomizationId is < 1 or > 9999) return "Customization IDs must be between 1 and 9999.";
            if (CustomizationTargets.BlockReason(source.Kind, source.GenderRace ?? 0, TargetCustomizationKind, TargetRace) is { } blocked)
                return blocked;
            var options = GameData.TryGetCustomizationOptions(TargetCustomizationKind, TargetRace);
            if (options == null) return "Loading the options players can choose";
            if (options.Count > 0 && options.All(o => o.Id != TargetCustomizationId))
                return $"{GameDataService.OptionLabel(TargetCustomizationKind, (ushort)TargetCustomizationId)} is not available to {RaceLabel(TargetRace)} players.";
            return null;
        }
    }

    /// <summary>Why Apply cannot run right now, or null.</summary>
    public string? ApplyBlockReason
    {
        get
        {
            if (PreviewBlockReason is { } reason) return reason;
            if (!PlanIsSettled) return "Updating the preview";
            if (Task.HasBlockers || !Task.IsPlanned) return "Fix what stops this conversion first; it is listed above this button.";
            if (Task.IsApplied) return "This plan was already applied.";
            if (EffectiveOutputMode.IsNewMod())
            {
                if (string.IsNullOrWhiteSpace(NewModName)) return "Enter a name for the new mod.";
                if (NewModPath is not { } path) return "Cannot determine where to create the new mod.";
                if (PathExists(path))
                    return $"A folder named '{Path.GetFileName(path)}' already exists.";
            }
            return null;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Mod selection and scan
    // ─────────────────────────────────────────────────────────────────────────

    public void SelectMod(string directory)
    {
        directory = directory.Trim().Trim('"');
        // Use Penumbra's spelling of the path so the browser can highlight it.
        if (Mods.FirstOrDefault(m => PathSafety.SamePath(m.Directory, directory)) is { } known) directory = known.Directory;
        if (PathSafety.SamePath(directory, ModDirectory) && ModError == null && DetectedItems.Count > 0) return;

        ModDirectory  = directory;
        UpdateModName();
        ModError      = null;
        DetectedItems = [];
        SourceIndex   = -1;
        ClearGearTarget();
        _queue.Clear();
        Task          = new ConversionTask();
        Result        = null;
        _keepResultThroughPreview = false;
        // A name typed for the last mod is not this one's.
        _newModNameIsDefault = true;
        MarkPlanDirty();

        Config.LastModDirectory = directory;
        Config.Save();
        Rescan();
    }

    private readonly Queue<(string From, string To)> _renames = new();

    /// <summary>
    /// Penumbra renamed a mod's folder: its conversions and, if it is the one selected, the selection go with it, once
    /// what runs now is done. A conversion only enters the history then.
    /// </summary>
    public void QueueRename(string oldFolder, string newFolder)
    {
        if (_plugin.PenumbraIpc.GetModDirectory() is { Length: > 0 } root)
            _renames.Enqueue((Path.Combine(root, oldFolder), Path.Combine(root, newFolder)));
    }

    private void FollowRename(string from, string to)
    {
        RefreshMods();
        if (History.FollowRename(from, to) is > 0 and var followed)
            Log.Add($"'{ModFolder(from)}' is now '{ModFolder(to)}' in Penumbra; {followed} conversion(s) in the history follow it.");
        if (PathSafety.SamePath(from, ModDirectory)) SelectMod(to);
        else if (PathSafety.SamePath(from, Config.LastModDirectory))
        {
            // Not opened yet: the mod to start with.
            Config.LastModDirectory = to;
            Config.Save();
        }
    }

    public void Rescan()
    {
        if (!HasMod) return;
        _scanPending = true;
        if (!Runner.IsBusy) StartScan();
    }

    private void StartScan()
    {
        _scanPending = false;
        var directory = ModDirectory;
        Runner.TryRun("Scanning mod", () =>
        {
            var (ok, error) = _plugin.Converter.ValidateModDirectory(directory);
            if (!ok) return (Error: error, Items: new List<DetectedItem>());
            return (Error: (string?)null, Items: GameData.ScanModForItems(directory));
        }, result =>
        {
            if (!PathSafety.SamePath(directory, ModDirectory)) return; // another mod was selected meanwhile
            ModError      = result.Error;
            DetectedItems = result.Items;
            SourceIndex   = -1;
            ClearGearTarget();
            MarkDirty();
            if (result.Error != null)
            {
                Log.Add(LogLevel.Error, result.Error);
                return;
            }

            Log.Add(result.Items.Count > 0
                ? $"Scan found {result.Items.Count} asset root(s) in {ModName}."
                : $"Scan found no gear, facewear, hair, face, tail, Viera ear, skin or animation in {ModName}.");
            if (result.Items.Count == 1) SelectSource(0);
        }, ex =>
        {
            if (!PathSafety.SamePath(directory, ModDirectory)) return;
            ModError = $"The mod could not be scanned: {ex.Message}";
            Log.Add(LogLevel.Error, ModError);
        });
    }

    public void SelectSource(int index)
    {
        if (index == SourceIndex || index < 0 || index >= DetectedItems.Count) return;
        SourceIndex = index;
        var source  = DetectedItems[index];
        TargetSlot  = source.Slot;
        ClearGearTarget();
        ClearFanOut();
        if (source.Animation is { } animation)
            ResetAnimationTarget(animation);
        else if (source.IsCustomization)
        {
            TargetCustomizationKind = source.Kind;
            TargetCustomizationId   = int.TryParse(source.ModelIdPadded, out var id) ? id : 1;
            var races = AllowedTargetRaces;
            TargetRace = source.GenderRace is { } race && races.Contains(race) ? race : races.FirstOrDefault();
            _fixTargetId = true;
        }
        else
        {
            ResetGearRaces(source);
            ReloadCandidates();
        }
        MarkDirty();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Disk checks for drawing
    // ─────────────────────────────────────────────────────────────────────────

    // The windows ask these every frame. The answers only change when something is written:
    // they are forgotten when an operation of ours finishes, and otherwise rechecked after a
    // second, which is soon enough for changes made outside the game.
    private static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(1);
    private readonly Dictionary<string, (DateTime At, bool Exists)> _checkedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, (DateTime At, string? Reason)> _checkedReverts = new();
    private int _checkedFor;

    /// <summary>Whether a folder or file exists at <paramref name="path"/>, for drawing.</summary>
    public bool PathExists(string path)
    {
        var now = DateTime.UtcNow;
        if (!_checkedPaths.TryGetValue(path, out var known) || now - known.At >= RecheckAfter)
            _checkedPaths[path] = known = (now, Directory.Exists(path) || File.Exists(path));
        return known.Exists;
    }

    /// <summary><see cref="RevertBlockReason"/> for drawing; reverting itself always checks afresh.</summary>
    public string? DisplayedRevertBlockReason(ConversionRecord record)
    {
        if (Runner.IsBusy) return BackgroundRunner.BusyReason;
        var now = DateTime.UtcNow;
        if (!_checkedReverts.TryGetValue(record.Id, out var known) || now - known.At >= RecheckAfter)
            _checkedReverts[record.Id] = known = (now, History.RevertBlockReason(record));
        return known.Reason;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────────

    public static string RaceLabel(ushort genderRace) => RaceNames.Name(genderRace);

    /// <summary>A mod's folder name, as Penumbra names the mod.</summary>
    private static string ModFolder(string directory) => Path.GetFileName(directory.TrimEnd('\\', '/'));

    /// <summary>What tells a source from others of its name: its race or races, or for gear its model ID.</summary>
    public static string IdLabel(DetectedItem item) => item switch
    {
        { Animation: { } animation } => animation.Races.Length == 1 ? RaceLabel(animation.Races[0]) : $"{animation.Races.Length} races",
        { IsCustomization: true } => RaceLabel(item.GenderRace ?? 0),
        _ => $"{(item.IsAccessory ? 'a' : 'e')}{item.ModelIdDisplay}",
    };

    /// <summary>How a conversion describes its destination in the log.</summary>
    public static string OutputModeLabel(ConversionOutputMode mode, string newModName) => mode switch
    {
        ConversionOutputMode.NewMod   => $"new mod '{newModName}'",
        ConversionOutputMode.AddToMod => "added to this mod",
        _                             => "in place",
    };

    public static void OpenFolder(string path)
    {
        try
        {
            if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[UMC] Could not open {0}", path);
        }
    }
}
