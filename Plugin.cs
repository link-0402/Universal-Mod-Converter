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

    /// <summary>A recovery was asked for while a sweep ran; it runs once that one is done. Framework thread only.</summary>
    private bool _orphanSweepOwed;
    private readonly CancellationTokenSource _unloading = new();

    /// <summary>
    /// How long unloading waits for a conversion or revert that is writing. Each waits up to 30 s for
    /// a folder another program has open (<see cref="Core.FolderMove"/>), and usually takes seconds.
    /// </summary>
    private static readonly TimeSpan UnloadPatience = TimeSpan.FromSeconds(60);

    public   readonly WindowSystem WindowSystem = new("UniversalModConverter");
    private  LinkUi.LinkUiHost     Host          { get; }
    private  ConfigWindow          ConfigWindow  { get; }
    private  MainWindow            MainWindow    { get; }
    private  MergeWindow           MergeWindow   { get; }
    private  HistoryWindow         HistoryWindow { get; }
    internal PartsWindow           PartsWindow   { get; }
    private  ChangelogWindow       ChangelogWindow { get; }

    private const string CommandName    = "/umc";
    private const string CommandConfig  = "/umcconfig";

    public Plugin()
    {
        // Before any window: LinkUi windows need the host, and every draw handler runs through it.
        Host = new LinkUi.LinkUiHost(PluginInterface, Log,
            new LinkUi.LinkUiOptions(Windows.Ui.Theme.AccentColour, Dalamud.Interface.FontAwesomeIcon.ExchangeAlt));

        var saved     = PluginInterface.GetPluginConfig() as Configuration;
        Configuration = saved ?? new Configuration();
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
        ChangelogWindow = new ChangelogWindow(Configuration, freshInstall: saved == null);

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(MergeWindow);
        WindowSystem.AddWindow(HistoryWindow);
        WindowSystem.AddWindow(PartsWindow);
        WindowSystem.AddWindow(ChangelogWindow);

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
    /// overlapping calls are dropped rather than queued, but a recovery is made up for: Penumbra may
    /// appear, and with it the folder to look in, while the sweep at startup still runs.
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
        if (Interlocked.Exchange(ref _maintenanceRunning, 1) == 1)
        {
            _orphanSweepOwed |= includeOrphans;
            return false;
        }

        // Penumbra IPC is a framework-thread concern, so the root is read here, not in the task.
        var root = PenumbraIpc.IsAvailable ? PenumbraIpc.GetModDirectory() : null;
        Task.Run(() =>
        {
            BackupMaintenanceService.SweepResult? result = null;
            BackupMaintenanceService.OrphanResult? orphans = null;
            try
            {
                if (includeOrphans) orphans = BackupMaintenance.SweepOrphans(root);
                // A conversion the history learns about below is not protected before that: the next sweep will do.
                if (prune && orphans is not { Unrecorded.Count: > 0 }) result = BackupMaintenance.Sweep(root);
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
                foreach (var swap in orphans?.Restored ?? []) History.MarkRestored(swap.Backup);
                if (orphans is { Restored.Count: > 0 }) Session.ShowRestoredMods([.. orphans.Restored.Select(s => s.Mod)]);
                foreach (var swap in orphans?.Unrecorded ?? [])
                    if (History.RecordInterrupted(swap.Mod, swap.Backup, swap.WrittenUtc)) Session.ShowUnfinishedConversion(swap.Mod);
                done?.Invoke(result);
                if (!_orphanSweepOwed) return;
                _orphanSweepOwed = false;
                RunBackupMaintenance(includeOrphans: true);
            });
            // Too soon after a crash to tell its conversion from one still running: look once more.
            if (orphans is { Waiting: true })
                Task.Delay(BackupMaintenanceService.SwapGrace, _unloading.Token)
                    .ContinueWith(_ => Session.Runner.Post(() => RunBackupMaintenance(includeOrphans: true)),
                        TaskContinuationOptions.OnlyOnRanToCompletion);
        });
        return true;
    }

    /// <summary>
    /// Lets a conversion or revert that is writing finish, with everything that follows it: the
    /// reload in Penumbra, the settings put back and the history record, without which it could not
    /// be reverted and its backup would expire. A scan or a preview only reads and is left behind.
    /// </summary>
    private void FinishWriting()
    {
        var deadline = DateTime.UtcNow + UnloadPatience;
        try
        {
            bool wrote;
            do
            {
                var left = deadline - DateTime.UtcNow;
                wrote = Session.Runner.FinishWriting(left > TimeSpan.Zero ? left : TimeSpan.Zero);
                // What follows it may write again (a rollback), and belongs on the framework thread.
                if (!Framework.RunOnFrameworkThread(Session.Runner.Drain).Wait(TimeSpan.FromSeconds(10))) return;
            }
            while (wrote && DateTime.UtcNow < deadline);
            if (Session.Runner.IsWriting) Log.Warning("[UMC] Unloaded while a conversion or revert was still writing.");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[UMC] Could not finish the running operation before unloading.");
        }
    }

    public void Dispose()
    {
        _unloading.Cancel();
        FinishWriting();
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
    public void ToggleChangelogUi() => ChangelogWindow.Toggle();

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
