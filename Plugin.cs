using System;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Interface.Windowing;
using UniversalModConverter.Services;
using UniversalModConverter.Services.Animations;
using UniversalModConverter.Session;
using UniversalModConverter.Windows;

namespace UniversalModConverter;

public sealed class Plugin : IDalamudPlugin
{
    // ── Dalamud services ──────────────────────────────────────────────────────
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager         CommandManager  { get; private set; } = null!;
    [PluginService] internal static IPluginLog              Log             { get; private set; } = null!;
    [PluginService] internal static IDataManager            DataManager     { get; private set; } = null!;
    [PluginService] internal static IFramework              Framework       { get; private set; } = null!;
    [PluginService] internal static ITextureProvider        TextureProvider { get; private set; } = null!;
    [PluginService] internal static ISigScanner             SigScanner      { get; private set; } = null!;
    [PluginService] internal static IObjectTable            ObjectTable     { get; private set; } = null!;

    // ── Plugin internals ──────────────────────────────────────────────────────
    internal Configuration            Configuration  { get; }
    internal PenumbraIpcService       PenumbraIpc    { get; }
    internal ModConverterService      Converter      { get; }
    internal GameDataService          GameData       { get; }
    internal ConversionHistoryService History        { get; }
    internal BackupMaintenanceService BackupMaintenance { get; }
    internal ConverterSession         Session        { get; }
    internal MergeSession             Merge          { get; }
    internal PartPreviewService       PartPreview    { get; }
    internal GlamourerIpcService      Glamourer      { get; }
    internal WornGearService          WornGear       { get; }

    private int _maintenanceRunning;

    public   readonly WindowSystem WindowSystem = new("UniversalModConverter");
    private  LinkUi.LinkUiHost     Host          { get; }
    private  ConfigWindow          ConfigWindow  { get; }
    private  MainWindow            MainWindow    { get; }
    private  MergeWindow           MergeWindow   { get; }
    private  HistoryWindow         HistoryWindow { get; }
    internal PartsWindow           PartsWindow   { get; }

    private const string CommandName    = "/umc";
    private const string CommandConfig  = "/umcconfig";

    public Plugin()
    {
        // Before any window: LinkUi windows need the host, and every draw handler runs through it.
        Host = new LinkUi.LinkUiHost(PluginInterface, Log,
            new LinkUi.LinkUiOptions(Windows.Ui.Theme.AccentColour, Dalamud.Interface.FontAwesomeIcon.ExchangeAlt));

        Configuration =PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Migrate();

        PenumbraIpc = new PenumbraIpcService(PluginInterface, Log);
        GameData    = new GameDataService(DataManager, Log);
        Converter   = new ModConverterService(Log, GameData, Framework,
            new HavokAnimationRetargeter(new HavokAnimation(SigScanner), new SkeletonLibrary(PenumbraIpc, GameData, Framework, Log),
                Framework), Configuration);
        History     = new ConversionHistoryService(Configuration);
        BackupMaintenance = new BackupMaintenanceService(Configuration, History, Log);
        Session     = new ConverterSession(this);
        Merge       = new MergeSession(this);
        PartPreview = new PartPreviewService(PenumbraIpc, Log);
        Glamourer   = new GlamourerIpcService(PluginInterface, Log);
        WornGear    = new WornGearService(ObjectTable);

        // ── Windows ───────────────────────────────────────────────────────────
        ConfigWindow = new ConfigWindow(this);
        PartsWindow  = new PartsWindow(this); // Before the main window, whose plan rows open it.
        MainWindow   = new MainWindow(this);
        MergeWindow  = new MergeWindow(this);
        HistoryWindow = new HistoryWindow(this);

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(MergeWindow);
        WindowSystem.AddWindow(HistoryWindow);
        WindowSystem.AddWindow(PartsWindow);

        // ── Commands ──────────────────────────────────────────────────────────
        CommandManager.AddHandler(CommandName, new CommandInfo(OnMainCommand)
        {
            HelpMessage = "Open the Universal Mod Converter window."
        });
        CommandManager.AddHandler(CommandConfig, new CommandInfo(OnConfigCommand)
        {
            HelpMessage = "Open the Universal Mod Converter configuration."
        });

        // ── UI hooks ──────────────────────────────────────────────────────────
        Host.Draw                               += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi  += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi    += ToggleMainUi;

        // Background results are applied on the framework thread even while the window is closed.
        Framework.Update += OnFrameworkUpdate;

        // ── Penumbra lifecycle ────────────────────────────────────────────────
        PenumbraIpc.PenumbraInitialized += OnPenumbraStateChanged;
        PenumbraIpc.PenumbraDisposed    += OnPenumbraStateChanged;
        PenumbraIpc.ModMoved            += OnModMoved;

        // Anything a previous session left behind is cleaned up once, at startup.
        RunBackupMaintenance(includeOrphans: true);

        Log.Information("[UMC] Universal Mod Converter loaded.");
    }

    /// <summary>
    /// Deletes expired backups off the framework thread. Cheap to call after any conversion;
    /// overlapping calls are dropped rather than queued.
    /// </summary>
    /// <param name="includeOrphans">
    /// Also recover what a crash left beside the mods: restore a mod an interrupted conversion
    /// moved away, and clean up staging folders and recovery journals. Only safe when no
    /// conversion of ours is in flight, so this is a startup-only concern. Recovery is not a
    /// matter of how long backups are kept, so it runs even when automatic cleanup is off.
    /// </param>
    /// <param name="manual">Asked for by the user ("Clean up now"): runs even when automatic cleanup is off.</param>
    /// <param name="done">
    /// On the framework thread afterwards, with the result, or null when the sweep failed (or,
    /// with automatic cleanup off, when only the recovery ran).
    /// </param>
    /// <returns>False when a sweep is already running, or there is nothing to do: automatic cleanup is off and no recovery was asked for.</returns>
    internal bool RunBackupMaintenance(bool includeOrphans = false, bool manual = false,
        Action<BackupMaintenanceService.SweepResult?>? done = null)
    {
        var prune = manual || Configuration.PruneBackupsAutomatically;
        if (!prune && !includeOrphans) return false;
        if (Interlocked.Exchange(ref _maintenanceRunning, 1) == 1) return false;

        // Penumbra IPC is a framework-thread concern, so the root is read here, not in the task.
        var root = PenumbraIpc.IsAvailable ? PenumbraIpc.GetModDirectory() : null;
        Task.Run(() =>
        {
            BackupMaintenanceService.SweepResult? result = null;
            try
            {
                if (includeOrphans && !string.IsNullOrWhiteSpace(root)) BackupMaintenance.SweepOrphans(root!);
                if (prune) result = BackupMaintenance.Sweep(root);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[UMC] Backup maintenance failed.");
            }
            finally
            {
                Volatile.Write(ref _maintenanceRunning, 0);
            }
            Session.Runner.Post(() =>
            {
                if (result is { PrunedRecords.Count: > 0 }) History.MarkBackupsPruned(result.PrunedRecords);
                done?.Invoke(result);
            });
        });
        return true;
    }

    public void Dispose()
    {
        Framework.Update -= OnFrameworkUpdate;

        Host.Draw                              -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi   -= ToggleMainUi;

        PenumbraIpc.PenumbraInitialized -= OnPenumbraStateChanged;
        PenumbraIpc.PenumbraDisposed    -= OnPenumbraStateChanged;
        PenumbraIpc.ModMoved            -= OnModMoved;

        PartPreview.Dispose(); // Takes its temporary mod out of Penumbra, so before the IPC goes.
        PenumbraIpc.Dispose();

        WindowSystem.RemoveAllWindows();
        ConfigWindow.Dispose();
        MainWindow.Dispose();
        MergeWindow.Dispose();
        HistoryWindow.Dispose();
        PartsWindow.Dispose();

        CommandManager.RemoveHandler(CommandName);
        CommandManager.RemoveHandler(CommandConfig);

        // Last, after every draw handler and window is gone.
        Host.Dispose();
    }

    // ── Command handlers ──────────────────────────────────────────────────────

    private void OnMainCommand   (string cmd, string args) => MainWindow.Toggle();
    private void OnConfigCommand (string cmd, string args) => ConfigWindow.Toggle();

    public void ToggleMainUi()   => MainWindow.Toggle();
    public void ToggleConfigUi() => ConfigWindow.Toggle();
    public void ToggleMergeUi()  => MergeWindow.Toggle();
    public void ToggleHistoryUi() => HistoryWindow.Toggle();

    private void OnFrameworkUpdate(IFramework framework)
    {
        Session.Tick();
        if (MergeWindow.IsOpen) Merge.Tick();
        PartPreview.Tick();
    }

    // ── Penumbra lifecycle callbacks ──────────────────────────────────────────

    private void OnModMoved(string oldFolder, string newFolder)
        => Session.Runner.Post(() => Session.QueueRename(oldFolder, newFolder));

    private void OnPenumbraStateChanged()
    {
        Log.Information("[UMC] Penumbra availability changed.");
        Session.Runner.Post(() =>
        {
            Session.RefreshPenumbraState();
            // The mod root is only knowable once Penumbra is up, and startup may have missed it.
            RunBackupMaintenance(includeOrphans: true);
        });
    }
}
