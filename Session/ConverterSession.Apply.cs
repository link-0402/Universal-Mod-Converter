using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Session;

/// <summary>Writing the plan, and reverting a conversion.</summary>
public sealed partial class ConverterSession
{
    public void Apply()
    {
        if (ApplyBlockReason != null) return;
        var enabledEntries = _queue.Where(e => e.Enabled).ToList();

        var task        = Task;
        var mode        = EffectiveOutputMode;
        var isNewMod    = mode.IsNewMod();
        var newModDir   = NewModPath;
        var newModName  = NewModName.Trim();
        var sourceName  = ModName;
        var description = enabledEntries.Count == 1 ? enabledEntries[0].Description : DescribeQueue();
        Result = null;
        Log.BeginOperation(isConversion: true);
        Log.Add($"Converting {description} ({OutputModeLabel(mode, newModName)})");
        if (task.MeshRemovals.Count > 0)
            Log.Add($"Removing {task.MeshRemovals.Values.Sum(r => r.Groups.Length)} mesh group(s) and " +
                    $"{task.MeshRemovals.Values.Sum(r => r.PartsOrEmpty.Length)} single part(s) from {task.MeshRemovals.Count} model(s).");

        void Post(string message) => Runner.Post(() => Log.Add(message));
        // Read before the mod changes on disk: reloading it is what loses them.
        var kept = isNewMod ? null : CaptureSettings(task.ModDirectory);

        Runner.TryRun("Converting", () =>
        {
            string? outputDir;
            if (isNewMod)
                outputDir = _plugin.Converter.CreateNewModFromAssetChain(task, newModDir!, newModName, Post);
            else
            {
                _plugin.Converter.ApplyConversion(task, Post);
                outputDir = task.IsApplied ? task.ModDirectory : null;
            }

            if (outputDir == null) return (Output: (string?)null, Issues: new List<LeftoverHit>());
            Post("Verifying the converted item");
            return (Output: outputDir, Issues: _plugin.Converter.VerifyConversion(task, isNewMod ? outputDir : null));
        }, result =>
        {
            // Written or not, the plan is spent: it stays on screen, but the bytes it held go.
            task.ReleaseContents();
            if (result.Output == null)
            {
                // Whatever went wrong, the plan it was made from is spent; preview it afresh, and
                // keep saying what went wrong while that happens.
                MarkPlanDirty();
                _keepResultThroughPreview = true;
                Result = new ResultBanner(BannerKind.Error,
                    task.ResultStatus == ConversionResultStatus.RolledBack ? "Conversion rolled back" : "Conversion failed",
                    task.ErrorMessage ?? "Something went wrong while writing the mod. Copy the log for a bug report.");
                return;
            }

            var problems = ReportVerification(result.Issues);
            if (isNewMod) FinishNewMod(task, result.Output, newModName, sourceName, description, problems);
            else FinishInPlace(task, sourceName, description, problems, kept!);
        }, ex =>
        {
            // As above: the spent plan is previewed afresh rather than offered again without its contents.
            task.ReleaseContents();
            MarkPlanDirty();
            _keepResultThroughPreview = true;
            Log.Add(LogLevel.Error, $"Conversion failed: {ex.Message}");
            Result = new ResultBanner(BannerKind.Error, "Conversion failed", ex.Message);
        }, writes: true);
    }

    private void FinishNewMod(ConversionTask task, string outputDir, string name, string sourceName, string description, int problems)
    {
        var record = History.Record(task, description, sourceName);
        var folder = Path.GetFileName(outputDir);
        // The typed name is taken now; the next conversion suggests its own.
        _newModNameIsDefault = true;
        ClearQueue();

        if (!PenumbraAvailable)
        {
            Result = new ResultBanner(BannerKind.Info, "New mod created",
                $"'{name}' was written. Use 'Rediscover Mods' in Penumbra to load it." + ProblemSuffix(problems),
                outputDir, record.Id);
            return;
        }

        ActivateNewMod(folder, name, outputDir, record.Id, problems);
    }

    private void ActivateNewMod(string folder, string name, string outputDir, Guid recordId, int problems)
    {
        var added    = _plugin.PenumbraIpc.AddMod(folder);
        var reloaded = added && ReloadInPenumbra(folder);
        RefreshMods();
        if (reloaded)
        {
            Task.ResultStatus = ConversionResultStatus.Succeeded;
            Log.Add(LogLevel.Success, $"New mod '{name}' is now available in Penumbra.");
            Result = new ResultBanner(problems > 0 ? BannerKind.Warning : BannerKind.Success, "New mod created",
                $"'{name}' is now available in Penumbra." + ProblemSuffix(problems), outputDir, recordId);
        }
        else
        {
            Log.Add(LogLevel.Warning, $"'{name}' was created but Penumbra did not load it{(added ? " (reload failed)" : string.Empty)}.");
            Result = new ResultBanner(BannerKind.Warning, "Created, but not loaded by Penumbra",
                $"'{name}' was written but Penumbra did not pick it up. Retry, or use 'Rediscover Mods' in Penumbra." + ProblemSuffix(problems),
                outputDir, recordId, folder, name, problems);
        }
    }

    public void RetryActivation()
    {
        if (Result is not { RetryActivationFolder: { } folder, RetryActivationName: { } name, Path: { } path, RecordId: { } record } banner ||
            !PenumbraAvailable) return;
        ActivateNewMod(folder, name, path, record, banner.Problems);
    }

    private void FinishInPlace(ConversionTask task, string sourceName, string description, int problems, KeptSettings kept)
    {
        // A folder Penumbra does not manage (opened through "Other folder") has nothing to reload,
        // and Penumbra failing to reload it says nothing about the conversion.
        var managed = PenumbraAvailable && Mods.Any(m => PathSafety.SamePath(m.Directory, task.ModDirectory));
        // Renamed in Penumbra since it was written: it goes on under its new folder.
        foreach (var (from, to) in _renames)
            if (PathSafety.SamePath(from, task.ModDirectory)) task.ModDirectory = to;
        var folder = kept.Folder = ModFolder(task.ModDirectory);
        if (managed)
        {
            if (!ReloadKeepingSettings(task.ModDirectory, kept))
            {
                Log.Add(LogLevel.Error, $"Penumbra could not reload '{folder}'. Rolling back.");
                RollBack(task, sourceName, description, kept);
                return;
            }
            PutSettingsBack(kept, AddOptions(task.ConvertedPlacements));
        }

        _plugin.Converter.ConfirmInPlace(task, Log.Add, managed);
        var record = History.Record(task, description, sourceName);
        _plugin.RunBackupMaintenance();
        ClearQueue();
        // Adding to the mod keeps everything it had, so nothing was converted in place.
        var added = task.OutputMode == ConversionOutputMode.AddToMod;
        Log.Add(LogLevel.Success, added ? $"Added {description} to this mod." : $"Converted {description} in place.");
        Result = new ResultBanner(problems > 0 ? BannerKind.Warning : BannerKind.Success,
            added ? "Added to this mod" : "Mod converted in place",
            (managed ? "The mod was reloaded in Penumbra." : "Reload the mod in Penumbra to see the change.") +
            ProblemSuffix(problems), task.ModDirectory, record.Id);
        Rescan(); // What the mod holds has changed.
    }

    /// <summary>
    /// Puts the original back after Penumbra could not load the converted mod, off the framework
    /// thread: whatever kept Penumbra from reading it may keep its folder from moving for a while.
    /// </summary>
    private void RollBack(ConversionTask task, string sourceName, string description, KeptSettings kept)
    {
        Runner.TryRun("Restoring the original", () => _plugin.Converter.RollbackInPlace(task, m => Runner.Post(() => Log.Add(m))),
            Finish, ex =>
            {
                task.ErrorMessage = ex.Message;
                Finish(false);
            }, writes: true);

        void Finish(bool restored)
        {
            if (Directory.Exists(task.ModDirectory)) ReloadKeepingSettings(task.ModDirectory, kept);
            PutSettingsBack(kept, (_, _) => null);
            if (restored)
                Result = new ResultBanner(BannerKind.Error, "Conversion rolled back",
                    "Penumbra could not load the converted mod, so the original was restored.", task.ModDirectory);
            else
            {
                // The converted mod is what is there now. In the history it can be reverted once nothing
                // holds its files, and the backup of the original is kept for that.
                var record = History.Record(task, description, sourceName);
                Result = new ResultBanner(BannerKind.Error, "Rollback failed",
                    $"Penumbra could not load the converted mod, and the original could not be put back: {task.ErrorMessage} " +
                    $"Close whatever has the mod open and revert the conversion. The original is safe in {task.RecoveryPath}.",
                    task.RecoveryPath, record.Id);
            }
            // As for any failed apply: the plan is spent (its bytes are released), so it is
            // previewed afresh rather than offered again, and the banner stays meanwhile.
            MarkPlanDirty();
            _keepResultThroughPreview = true;
            Rescan();
        }
    }

    /// <summary>Writes verification results to the log; returns the number of real problems.</summary>
    private int ReportVerification(List<LeftoverHit> hits)
    {
        var errors = hits.Where(h => h.HitType is "missing" or "error").ToList();
        var notes  = hits.Except(errors).ToList();
        if (hits.Count == 0)
            Log.Add(LogLevel.Success, "Verification passed: every converted model, material and texture resolves.");
        if (errors.Count > 0)
        {
            Log.Add(LogLevel.Warning, $"{errors.Count} problem(s) found in the converted item:");
            foreach (var hit in errors) Log.Add(LogLevel.Error, $"  [{hit.HitType.ToUpperInvariant()}] {hit.Detail}");
        }
        if (notes.Count > 0)
        {
            Log.Add($"{notes.Count} note(s) (usually intentional, e.g. resources still shared with other items):");
            foreach (var hit in notes) Log.Add($"  [{hit.HitType.ToUpperInvariant()}] {hit.Detail}");
        }
        return errors.Count;
    }

    private static string ProblemSuffix(int problems)
        => problems == 0 ? string.Empty : $" Verification found {problems} problem(s); copy the log to see them.";

    // ─────────────────────────────────────────────────────────────────────────
    // Revert
    // ─────────────────────────────────────────────────────────────────────────

    public string? RevertBlockReason(ConversionRecord record)
        => Runner.IsBusy ? BackgroundRunner.BusyReason : History.RevertBlockReason(record);

    public void Revert(Guid recordId)
    {
        if (History.Find(recordId) is not { } record) return;
        if (RevertBlockReason(record) is { } reason)
        {
            Result = new ResultBanner(BannerKind.Error, "Cannot revert", reason);
            return;
        }

        Log.BeginOperation(isConversion: false);
        Log.Add($"Reverting {record.Description}");
        Result = null;
        // Penumbra finds a mod by its folder's name alone: for a conversion outside its mod folder it would
        // reload, or delete from disk, another mod of that name.
        var managed = PenumbraAvailable && PathSafety.IsDirectChild(_plugin.PenumbraIpc.GetModDirectory(), record.PublishedPath);
        // The mod goes back to how it was, which a reload alone can get wrong (see ReloadKeepingSettings).
        var kept = record.Mode.IsNewMod() || !managed ? null : CaptureSettings(record.PublishedPath);
        Runner.TryRun("Reverting", () => History.Revert(record, msg => Runner.Post(() => Log.Add(msg))), result =>
        {
            History.MarkReverted(record, result);
            if (!result.Success)
            {
                // No clean-up either: with the mod out of its place its backups would look unneeded.
                Result = new ResultBanner(BannerKind.Error, "Revert failed", result.Message);
                return;
            }
            _plugin.RunBackupMaintenance();

            if (managed && result.PenumbraFolder is { } folder)
            {
                // The new mod's folder was already moved away, so this only unregisters it.
                // A restored in-place mod is reloaded so Penumbra picks up the original again.
                var updated = kept != null
                    ? ReloadKeepingSettings(record.PublishedPath, kept)
                    : record.Mode.IsNewMod() && !Directory.Exists(record.PublishedPath)
                        ? _plugin.PenumbraIpc.DeleteMod(folder)
                        : ReloadInPenumbra(folder);
                if (kept != null) PutSettingsBack(kept, RemoveOptions(record.ConvertedOptions));
                if (!updated)
                    Log.Add(LogLevel.Warning, $"Penumbra could not update '{folder}'. Use 'Rediscover Mods' in Penumbra.");
                RefreshMods();
            }

            Log.Add(LogLevel.Success, result.Message);

            if (record.Mode.IsNewMod() && PathSafety.SamePath(record.PublishedPath, ModDirectory))
                SelectMod(record.SourceModDirectory);
            else if (PathSafety.SamePath(record.SourceModDirectory, ModDirectory))
            {
                // The mod changed under the plan, so the plan is previewed again after the rescan.
                Task = new ConversionTask();
                MarkPlanDirty();
                Rescan();
            }
            Result = new ResultBanner(BannerKind.Success, "Conversion reverted", result.Message);
        }, ex =>
        {
            Log.Add(LogLevel.Error, $"Revert failed: {ex.Message}");
            Result = new ResultBanner(BannerKind.Error, "Revert failed", ex.Message);
        }, writes: true);
    }
}
