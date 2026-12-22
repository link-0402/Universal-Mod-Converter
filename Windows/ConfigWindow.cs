using System;
using System.IO;
using UniversalModConverter.Core;
using UniversalModConverter.Services;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace UniversalModConverter.Windows;

public sealed class ConfigWindow : LinkUi.ToolWindow, IDisposable
{
    private readonly Plugin _plugin;

    private BackupMaintenanceService.Usage? _usage;
    private string? _sweepMessage;
    private bool _measuring;

    /// <summary>Counts what makes a measurement out of date, so one still running then is not shown.</summary>
    private int _usageChanges;

    /// <summary>
    /// Where backups go (null while that is not known without Penumbra) and whether that folder
    /// exists. Working it out asks Penumbra and the disk, so it happens at most once a second
    /// rather than every frame.
    /// </summary>
    private (string? Folder, bool Exists, DateTime At)? _location;

    public ConfigWindow(Plugin plugin) : base(
        "Universal Mod Converter — Settings###UMCConfig",
        ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
    {
        _plugin = plugin;
    }

    public void Dispose() { }

    /// <summary>Backups come and go while the window is closed, so their usage is measured afresh.</summary>
    public override void OnOpen() => Invalidate();

    protected override void DrawContent()
    {
        var cfg = _plugin.Configuration;

        Widgets.SectionTitle("Safety");
        var confirm = cfg.ConfirmInPlace;
        if (ImGui.Checkbox("Ask before changing an existing mod", ref confirm))
        {
            cfg.ConfirmInPlace = confirm;
            cfg.Save();
        }
        Widgets.Tooltip("Asks before \"Convert in place\" and \"Add to this mod\", retextures added to the mod included. " +
                        "Creating a new mod never asks, since it changes nothing that exists.");

        ImGui.Spacing();
        Widgets.SectionTitle("Backups");
        DrawBackupDirectory(cfg);
        ImGui.Spacing();
        DrawRetention(cfg);

        ImGui.Spacing();
        Widgets.SectionTitle("Troubleshooting");
        var details = cfg.ShowAdvancedDetails;
        if (ImGui.Checkbox("Show technical details", ref details))
        {
            cfg.ShowAdvancedDetails = details;
            cfg.Save();
        }
        Widgets.Tooltip("Adds two tabs to the bottom of the main window: Details, with every note, game path, metadata entry " +
                        "and file operation of the plan, and the Log.");
    }

    private void DrawBackupDirectory(Configuration cfg)
    {
        using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 28f))
            Widgets.Muted("Converting a mod in place or adding to it keeps the untouched original here, and " +
                          "so does reverting, so a conversion can always be undone. Leave this blank to use " +
                          "the default location.");
        ImGui.Spacing();

        var buttonWidth = ImGui.GetFrameHeight();
        var backupDir   = cfg.BackupDirectory;
        var location    = Location();
        // A fixed width: the window sizes itself to its content, so a field that fills the
        // available width would make it grow a little every frame.
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 28f - buttonWidth * 2 - ImGui.GetStyle().ItemSpacing.X * 2);
        if (ImGui.InputTextWithHint("##BackupDirectory", "Default: a hidden .umc-backups folder next to the mods", ref backupDir, 512))
        {
            cfg.BackupDirectory = backupDir;
            cfg.Save();
            Invalidate();
        }

        ImGui.SameLine();
        var folder     = location.Folder;
        var openReason = folder == null ? "Penumbra is not available." : location.Exists ? null : "This folder does not exist yet.";
        if (Widgets.IconButton("##OpenBackupDir", FontAwesomeIcon.FolderOpen, "Open this folder", openReason))
            ConverterSession.OpenFolder(folder!);

        ImGui.SameLine();
        var resetReason = string.IsNullOrEmpty(cfg.BackupDirectory) ? "Already using the default." : null;
        if (Widgets.IconButton("##ResetBackupDir", FontAwesomeIcon.Undo, "Reset to the default location", resetReason))
        {
            cfg.BackupDirectory = string.Empty;
            cfg.Save();
            Invalidate();
        }

        if (string.IsNullOrEmpty(cfg.BackupDirectory) && location.Folder is { } resolved)
            Widgets.Muted(resolved);
    }

    private void DrawRetention(Configuration cfg)
    {
        var prune = cfg.PruneBackupsAutomatically;
        if (ImGui.Checkbox("Delete old backups automatically", ref prune))
        {
            cfg.PruneBackupsAutomatically = prune;
            cfg.Save();
        }
        Widgets.Tooltip("Runs when the plugin starts and after each conversion or revert that keeps a backup. " +
                        "A backup you could still revert to is never deleted, however old it is. What an " +
                        "interrupted conversion left behind is recovered at startup either way.");

        using (ImRaii.Disabled(!prune))
        {
            var width = ImGui.GetFontSize() * 6f;
            var days  = cfg.BackupRetentionDays;
            ImGui.SetNextItemWidth(width);
            if (ImGui.InputInt("Delete backups older than (days)", ref days))
            {
                cfg.BackupRetentionDays = Math.Clamp(days, 1, 3650);
                cfg.Save();
            }

            var count = cfg.BackupRetentionCount;
            ImGui.SetNextItemWidth(width);
            if (ImGui.InputInt("Keep at most", ref count))
            {
                cfg.BackupRetentionCount = Math.Clamp(count, 1, 500);
                cfg.Save();
            }
            Widgets.Tooltip("Both limits apply: a backup goes when it is too old, and also when " +
                            "newer conversions have pushed it past this count.");
        }

        ImGui.Spacing();
        EnsureMeasured();
        Widgets.Muted(_usage is { } usage
            ? usage.Folders == 0
                ? "No backups are stored right now."
                : $"{usage.Folders} backup(s) using {BackupMaintenanceService.Describe(usage.Bytes)}."
            : "Measuring");

        ImGui.SameLine();
        if (Widgets.IconTextButton(FontAwesomeIcon.Broom, "Clean up now"))
            CleanUpNow();

        if (_sweepMessage is { } message)
        {
            ImGui.SameLine();
            Widgets.Muted(message);
        }
    }

    // ── Backup folder state ──────────────────────────────────────────────────

    private void Invalidate()
    {
        ForgetUsage();
        _sweepMessage = null;
        _location = null;
    }

    private void ForgetUsage()
    {
        _usage = null;
        _usageChanges++;
    }

    private (string? Folder, bool Exists) Location()
    {
        var now = DateTime.UtcNow;
        if (_location is { } known && now - known.At < TimeSpan.FromSeconds(1)) return (known.Folder, known.Exists);

        var custom = _plugin.Configuration.BackupDirectory;
        var folder = !string.IsNullOrWhiteSpace(custom) ? custom
            : PenumbraRoot() is { Length: > 0 } root ? ModConverterService.BackupRoot(root, create: false)
            : null;
        _location = (folder, folder != null && Directory.Exists(folder), now);
        return (folder, _location.Value.Exists);
    }

    /// <summary>
    /// Penumbra's mod folder: as the main window last read it, or from Penumbra itself when that
    /// window has not been opened yet. Asked for at most once a second (see <see cref="Location"/>).
    /// </summary>
    private string? PenumbraRoot()
        => _plugin.Session.PenumbraAvailable && _plugin.Session.PenumbraModDirectory is { } known ? known
            : _plugin.PenumbraIpc.IsAvailable ? _plugin.PenumbraIpc.GetModDirectory()
            : null;

    private void EnsureMeasured()
    {
        if (_usage != null || _measuring) return;
        _measuring = true;
        var root = PenumbraRoot();
        var changes = _usageChanges;
        System.Threading.Tasks.Task.Run(() =>
        {
            BackupMaintenanceService.Usage? measured = null;
            try { measured = _plugin.BackupMaintenance.Measure(root); }
            catch (Exception ex) { Plugin.Log.Warning(ex, "[UMC] Could not measure the backups."); }
            _plugin.Session.Runner.Post(() =>
            {
                _measuring = false;
                if (changes == _usageChanges) _usage = measured ?? new BackupMaintenanceService.Usage(0, 0);
            });
        });
    }

    /// <summary>Runs the same sweep as the automatic one, so the two never run at once.</summary>
    private void CleanUpNow()
    {
        var started = _plugin.RunBackupMaintenance(manual: true, done: result =>
        {
            _sweepMessage = result == null ? "Cleaning up failed; /xllog says why."
                : result.Folders == 0 ? "Nothing to clean up."
                : $"Removed {result.Folders} backup(s), freeing {BackupMaintenanceService.Describe(result.Bytes)}.";
            ForgetUsage();
            _location = null;
        });
        _sweepMessage = started ? "Cleaning up" : "A cleanup is already running.";
    }
}
