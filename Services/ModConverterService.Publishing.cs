using System;
using System.IO;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

public sealed partial class ModConverterService
{
    /// <param name="newMod">
    /// Which of the two write paths is about to run. The plan must agree both on the exact mode
    /// and on which path it was built for, so a plan made for one cannot be written by the other.
    /// A new mod that keeps the whole mod is planned like converting in place (see
    /// <see cref="ConversionTask.PlanMode"/>), and only the new-mod path writes it.
    /// </param>
    private static void EnsurePlanIsCurrent(ConversionTask task, bool newMod)
    {
        if (!task.IsPlanned) throw new InvalidOperationException("Wait for the preview of the plan before applying it.");
        if (task.HasBlockers) throw new InvalidOperationException(task.ErrorMessage ?? "The conversion plan has blockers.");
        var planned = task.FilePlan?.Mode ?? task.PlanMode;
        if (planned != task.PlanMode || task.OutputMode.IsNewMod() != newMod)
            throw new InvalidOperationException("The output mode changed after the preview. Wait for the preview to update, then try again.");
        if (!string.Equals(SourceFingerprint(task), task.SourceFingerprint, StringComparison.Ordinal))
            throw new InvalidOperationException("The mod changed on disk after the preview. The preview is updated now; try again once it is ready.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Applying in place
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Applies the plan to a shadow copy of the mod, then swaps the copy in. The original
    /// is kept in the backup folder until Penumbra confirms the reload.
    /// </summary>
    public void ApplyConversion(ConversionTask task, Action<string>? onLog = null)
    {
        task.IsApplied = false;
        task.ResultStatus = ConversionResultStatus.NotStarted;
        task.ErrorMessage = null;

        void Log(string msg) { onLog?.Invoke(msg); _log.Information("[UMC] {0}", msg); }

        string? stageDir = null;
        string? backupDir = null;
        bool sourceMoved = false;
        try
        {
            EnsurePlanIsCurrent(task, newMod: false);

            var sourceDir = PathSafety.FullPath(task.ModDirectory);
            var parent = Path.GetDirectoryName(sourceDir) ?? throw new InvalidOperationException("The mod has no parent directory.");
            var name = Path.GetFileName(sourceDir);
            var id = Guid.NewGuid().ToString("N");
            stageDir = RecoveryJournal.StageFolder(parent, name, id);
            var backupRoot = BackupFolders.Root(parent, _configuration.BackupDirectory);
            // The swap moves whole folders, which cannot cross drives: say so now, not after copying the mod.
            if (!BackupFolders.SameVolume(backupRoot, parent)) throw new InvalidOperationException(BackupFolders.OnOtherDrive(backupRoot));
            backupDir = Path.Combine(backupRoot, BackupRetention.FolderName(name, DateTime.UtcNow, id));
            task.JournalPath = RecoveryJournal.PathFor(parent, name, id);

            Log($"Staging complete mod shadow: {stageDir}");
            CopyDirectory(sourceDir, stageDir);
            if (task.FilePlan is { } plan)
                GearConversionExecutor.ApplyInPlace(plan, stageDir, Log);
            else if (task.IsQueue)
                // A customization run: each conversion added in turn, as its plan was checked.
                foreach (var entry in task.Entries.Where(e => e.Enabled && !e.Rejected))
                {
                    Log($"Adding {entry.Description}");
                    ApplyConversionCore(entry.Task.InFolder(stageDir), Log);
                }
            else
                ApplyConversionCore(task.InFolder(stageDir), Log);
            // Gear and customization models can lose parts; anything else has no removals.
            GearOutputModels.ApplyRemovals(stageDir, task.MeshRemovals, Log);
            ValidateModDefinition(stageDir);

            // Files just written may still be open (a virus scanner): wait until the stage can move
            // before the original is touched, so the mod is never gone for long.
            var ready = RecoveryJournal.ReadyFolder(stageDir);
            FolderMove.Move(stageDir, ready, Log);
            stageDir = ready;

            RecoveryJournal.Write(task.JournalPath, sourceDir, backupDir);

            FolderMove.Move(sourceDir, backupDir, Log);
            sourceMoved = true;
            FolderMove.Move(stageDir, sourceDir, Log);
            stageDir = null;
            task.RecoveryPath = backupDir;
            task.PublishedPath = sourceDir;
            task.ResultStatus = ConversionResultStatus.PublishedButNotActivated;
            task.IsApplied = true;
            Log($"Conversion published atomically. Recovery backup: {backupDir}");
        }
        catch (Exception ex)
        {
            task.ErrorMessage = ex.Message;
            _log.Error(ex, "[UMC] ApplyConversion failed");
            if (sourceMoved && backupDir != null && Directory.Exists(backupDir) && !Directory.Exists(task.ModDirectory))
            {
                try
                {
                    FolderMove.Move(backupDir, task.ModDirectory, onLog);
                    task.ResultStatus = ConversionResultStatus.RolledBack;
                }
                catch (Exception rollback)
                {
                    // The mod folder is empty and the original is whole in the backup: say where it is.
                    task.ResultStatus = ConversionResultStatus.Failed;
                    task.ErrorMessage = $"{ex.Message} Putting the original back failed too ({rollback.Message}). " +
                                        $"The original mod is safe in {backupDir}.";
                    _log.Error(rollback, "[UMC] Rolling back ApplyConversion failed");
                }
            }
            else
                task.ResultStatus = ConversionResultStatus.Failed;
            if (stageDir != null && Directory.Exists(stageDir))
                try { WritableFiles.DeleteFolder(stageDir); } catch { }
            // With the mod in its place the journal has nothing left to say; without it, it is what
            // brings the original back at the next start.
            if (Directory.Exists(task.ModDirectory)) RecoveryJournal.Delete(task.JournalPath, onLog);
            onLog?.Invoke($"Error: {task.ErrorMessage}");
        }
    }

    /// <summary>Applies a customization plan (hair, face, tail, ear) to a staged directory.</summary>
    private void ApplyConversionCore(ConversionTask task, Action<string> log)
        => CustomizationExecutor.Apply(task, log, (ex, message) => _log.Warning(ex, "[UMC] {0}", message));

    /// <summary>A published mod must load: readable definition files and a non-empty name.</summary>
    private static void ValidateModDefinition(string directory)
    {
        var mod = PenumbraMod.Load(directory);
        if (string.IsNullOrWhiteSpace(mod.Name))
            throw new InvalidDataException("The mod definition has no name; Penumbra would reject it.");
        var folder = new ModFolder(directory);
        foreach (var container in mod.Containers)
        foreach (var (_, local) in container.FileEntries())
            _ = folder.Resolve(GamePath.ToLocal(local));
    }

    /// <param name="reloaded">Whether Penumbra reloaded the mod; a folder it does not manage has nothing to confirm.</param>
    public void ConfirmInPlace(ConversionTask task, Action<string>? onLog = null, bool reloaded = true)
    {
        if (task.ResultStatus != ConversionResultStatus.PublishedButNotActivated) return;
        RecoveryJournal.Delete(task.JournalPath, onLog);
        task.ResultStatus = ConversionResultStatus.Succeeded;
        onLog?.Invoke(reloaded
            ? "Penumbra activation confirmed; recovery journal cleared."
            : "Conversion finished; recovery journal cleared.");
    }

    /// <summary>
    /// Puts the original back in place of a converted mod Penumbra could not load. A folder that is
    /// still in use is waited for, so this belongs off the framework thread. When the original cannot
    /// be moved, the converted copy goes back where it was: the mod is never left missing for it.
    /// </summary>
    public bool RollbackInPlace(ConversionTask task, Action<string>? onLog = null)
    {
        var current = PathSafety.FullPath(task.ModDirectory);
        // Named like the staging folders: hidden beside the mods, where Penumbra never takes it
        // for one, and where the leftover sweep finds it if it cannot be deleted right away.
        var failed = RecoveryJournal.FailedFolder(Path.GetDirectoryName(current) ?? current, Path.GetFileName(current), Guid.NewGuid().ToString("N"));
        try
        {
            if (task.RecoveryPath is not { } backup || !Directory.Exists(backup))
                throw new DirectoryNotFoundException("The backup of the original is missing.");
            if (Directory.Exists(current)) FolderMove.Move(current, failed, onLog);
            FolderMove.Move(backup, current, onLog);
            if (Directory.Exists(failed))
                try { WritableFiles.DeleteFolder(failed); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    onLog?.Invoke($"The converted copy could not be deleted yet ({ex.Message}); it is cleaned up later.");
                }
            RecoveryJournal.Delete(task.JournalPath, onLog);
            task.ResultStatus = ConversionResultStatus.RolledBack;
            task.IsApplied = false;
            onLog?.Invoke("Penumbra activation failed; the original mod was restored.");
            return true;
        }
        catch (Exception ex)
        {
            task.ErrorMessage = $"Automatic rollback failed: {ex.Message}";
            onLog?.Invoke(task.ErrorMessage);
            if (!Directory.Exists(current) && Directory.Exists(failed))
                try { FolderMove.Move(failed, current, onLog); }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException)
                {
                    // The journal stays: it brings the original back at the next start.
                    onLog?.Invoke($"The converted copy could not be put back either ({back.Message}); it is in {failed}.");
                }
            if (Directory.Exists(current)) RecoveryJournal.Delete(task.JournalPath, onLog);
            return false;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // New mods
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a new mod next to the source mod. It contains only the converted item (with the
    /// source's option structure) unless the task keeps the whole mod; texture fan-outs always
    /// copy the mod. The source mod is never modified.
    /// </summary>
    public string? CreateNewModFromAssetChain(
        ConversionTask task, string newModDir, string modDisplayName, Action<string>? onLog = null)
    {
        task.IsApplied = false;
        task.ResultStatus = ConversionResultStatus.NotStarted;
        task.ErrorMessage = null;
        void Log(string msg) { onLog?.Invoke(msg); _log.Information("[UMC] {0}", msg); }
        try
        {
            EnsurePlanIsCurrent(task, newMod: true);

            var finalDir = PublishStaged(newModDir, Fill, Log);
            task.PublishedPath = finalDir;
            task.ResultStatus = ConversionResultStatus.PublishedButNotActivated;
            task.IsApplied = true;
            Log($"New mod published atomically: {finalDir}");
            return finalDir;
        }
        catch (Exception ex)
        {
            task.ResultStatus = ConversionResultStatus.Failed;
            task.ErrorMessage = ex.Message;
            onLog?.Invoke($"Error: {ex.Message}");
            _log.Error(ex, "[UMC] Atomic new-mod publication failed");
            return null;
        }

        void Fill(string stageDir)
        {
            if (task.FilePlan is { } copied && (task.TexturePlan != null || task.KeepsWholeMod))
            {
                // A fan-out keeps its source, so the new mod is all of this one plus the added
                // paths; a new mod keeping the whole mod is this one converted as in place.
                CopyDirectory(task.ModDirectory, stageDir);
                GearConversionExecutor.ApplyInPlace(copied, stageDir, Log);
                UpdateMetaJsonName(stageDir, modDisplayName, Log);
            }
            else if (task.FilePlan is { } plan)
                GearConversionExecutor.WriteNewMod(plan, task.ModDirectory, stageDir, modDisplayName, Log);
            else if (task.IsQueue)
                throw new InvalidOperationException("Several hair, face, tail, ear and skin conversions can only be added to this mod.");
            else
            {
                // A customization patches the files of its mod, so it is converted in a copy of
                // it, and then the rest of the mod is taken out unless the new mod keeps it.
                CopyDirectory(task.ModDirectory, stageDir);
                ApplyConversionCore(task.InFolder(stageDir), Log);
                if (!task.KeepsWholeMod)
                    CustomizationOutput.KeepOnly(stageDir, task.CustomizationOutputKeys, CustomizationExecutor.Target(task), Log, _gameFiles.ReadFile);
                UpdateMetaJsonName(stageDir, modDisplayName, Log);
            }
            // The copy of a customization's mod keeps its layout, so its models are where the plan says.
            GearOutputModels.ApplyRemovals(stageDir, task.MeshRemovals, Log);
        }
    }

    /// <summary>Writes a merged modpack to <paramref name="newModDir"/>.</summary>
    public string PublishMerge(ModMergePlan plan, string newModDir, Action<string>? onLog = null)
    {
        void Log(string msg) { onLog?.Invoke(msg); _log.Information("[UMC] {0}", msg); }

        var finalDir = PublishStaged(newModDir, stageDir => ModMerger.Write(plan, stageDir, Log), Log);
        Log($"Merged mod published: {finalDir}");
        return finalDir;
    }

    /// <summary>
    /// Makes a new mod at <paramref name="newModDir"/>, which must not exist yet. <paramref name="fill"/> writes it to a
    /// staging folder beside its final place, and it is moved there whole, so a failure never leaves half a mod.
    /// </summary>
    /// <returns>The new mod's folder.</returns>
    private static string PublishStaged(string newModDir, Action<string> fill, Action<string> log)
    {
        var finalDir = PathSafety.FullPath(newModDir);
        if (Directory.Exists(finalDir) || File.Exists(finalDir))
            throw new IOException($"The output path already exists: {finalDir}");
        var parent = Path.GetDirectoryName(finalDir) ?? throw new InvalidOperationException("The output path has no parent.");
        var stageDir = RecoveryJournal.StageFolder(parent, Path.GetFileName(finalDir), Guid.NewGuid().ToString("N"));
        try
        {
            fill(stageDir);
            ValidateModDefinition(stageDir);
            FolderMove.Move(stageDir, finalDir, log);
            return finalDir;
        }
        catch
        {
            if (Directory.Exists(stageDir))
                try { WritableFiles.DeleteFolder(stageDir); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Sets the display name of a copied mod. A copy also needs its own stable identifier;
    /// two mods must not claim the same one.
    /// </summary>
    private void UpdateMetaJsonName(string modDir, string displayName, Action<string> log)
    {
        var mod = PenumbraMod.Load(modDir);
        mod.Meta["Name"] = displayName;
        mod.Meta["Identifier"] = Guid.NewGuid().ToString();
        mod.Save(modDir);
        log($"Set mod display name to: {displayName}");
    }
}
