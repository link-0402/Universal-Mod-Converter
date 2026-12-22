using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

/// <summary>
/// Remembers published conversions and reverts them. A revert itself never deletes anything:
/// the converted output is moved into the backup folder, and for in-place conversions the
/// original is moved back from there. Backups do expire afterwards, which
/// <see cref="BackupMaintenanceService"/> handles and <see cref="RevertBlockReason"/> reports.
/// </summary>
public sealed class ConversionHistoryService(Configuration configuration)
{
    private const int MaxRecords = 30;

    public IReadOnlyList<ConversionRecord> Records => configuration.History;

    /// <summary>
    /// A copy of the records, for a worker thread: the framework thread adds and drops records
    /// while the list itself is enumerated, which would throw.
    /// </summary>
    public ConversionRecord[] Snapshot() => configuration.History.ToArray();

    /// <summary>
    /// Records a revert has begun moving but <see cref="MarkReverted"/> has not recorded yet. Their
    /// backup is already on its way back to the mod folder, which must not make the backups of the
    /// older conversions beneath them look unreachable to a sweep running in between.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _reverting = new();

    public ConversionRecord Record(ConversionTask task, string description, string sourceModName)
    {
        var record = new ConversionRecord
        {
            Entries            = task.Entries.Where(e => !e.Rejected).Select(e => e.Description).ToList(),
            Mode               = task.OutputMode,
            Description        = description,
            SourceModName      = sourceModName,
            SourceModDirectory = Normalize(task.ModDirectory),
            PublishedPath      = Normalize(task.PublishedPath ?? task.ModDirectory),
            RecoveryPath       = task.OutputMode.EditsSourceMod() ? task.RecoveryPath : null,
            ConvertedOptions   = [.. task.ConvertedPlacements],
        };
        configuration.History.Insert(0, record);
        if (configuration.History.Count > MaxRecords)
            configuration.History.RemoveRange(MaxRecords, configuration.History.Count - MaxRecords);
        configuration.Save();
        return record;
    }

    /// <summary>
    /// A conversion that ended between taking the original's place and being recorded (a crash while it
    /// was verified) gets its record now, so it can be reverted and its backup is kept for that.
    /// </summary>
    /// <returns>False when it is in the history already.</returns>
    public bool RecordInterrupted(string modDirectory, string backup, DateTime writtenUtc)
    {
        if (configuration.History.Any(r => IsBackupOf(r, backup))) return false;
        var record = new ConversionRecord
        {
            TimestampUtc       = writtenUtc,
            Mode               = ConversionOutputMode.InPlace,
            Description        = "Interrupted conversion",
            SourceModName      = Path.GetFileName(Normalize(modDirectory)),
            SourceModDirectory = Normalize(modDirectory),
            PublishedPath      = Normalize(modDirectory),
            RecoveryPath       = backup,
        };
        // Newest first, which decides what has to be reverted before what.
        var index = configuration.History.FindIndex(r => r.TimestampUtc <= writtenUtc);
        configuration.History.Insert(index < 0 ? configuration.History.Count : index, record);
        configuration.Save();
        return true;
    }

    /// <summary>The original in <paramref name="backup"/> is back in its place after an interrupted swap, so its conversion is undone.</summary>
    public void MarkRestored(string backup)
    {
        var records = configuration.History.Where(r => !r.IsReverted && IsBackupOf(r, backup)).ToList();
        foreach (var record in records) record.RevertedUtc = DateTime.UtcNow;
        if (records.Count > 0) configuration.Save();
    }

    private static bool IsBackupOf(ConversionRecord record, string backup)
        => record.RecoveryPath is { Length: > 0 } path && string.Equals(Normalize(path), Normalize(backup), StringComparison.OrdinalIgnoreCase);

    public ConversionRecord? Find(Guid id) => configuration.History.FirstOrDefault(r => r.Id == id);

    /// <summary>Returns null when <paramref name="record"/> can be reverted, otherwise why not.</summary>
    public string? RevertBlockReason(ConversionRecord record)
    {
        if (record.IsReverted) return "Already reverted.";
        if (!Directory.Exists(record.PublishedPath))
            return $"The converted mod no longer exists: {record.PublishedPath}";
        if (record.Mode.IsNewMod()) return null;

        if (string.IsNullOrEmpty(record.RecoveryPath) || !Directory.Exists(record.RecoveryPath))
            return record.BackupPrunedUtc.HasValue
                ? $"The backup of the original was cleaned up on {record.BackupPrunedUtc:yyyy-MM-dd}, " +
                  "so this conversion can no longer be undone."
                : "The backup of the original is missing, so this conversion can no longer be undone.";
        // Reverting an older conversion of this mod would silently discard every later one.
        var latest = Snapshot().FirstOrDefault(r => IsLiveInPlace(r, record.SourceModDirectory));
        return latest == record ? null : "A later in-place conversion of this mod must be reverted first.";
    }

    /// <summary>
    /// Whether <paramref name="record"/> can be reverted now, or once the later in-place
    /// conversions of the same mod have been. Its backup then still holds the way back to the
    /// original, however many conversions were stacked on top of it.
    /// </summary>
    public bool CanStillRevert(ConversionRecord record)
    {
        if (RevertBlockReason(record) == null) return true;
        if (record.IsReverted || !record.Mode.EditsSourceMod() || !HasBackup(record) ||
            !Directory.Exists(record.PublishedPath) && !IsReverting(record.PublishedPath))
            return false;

        // History is newest first: every later conversion of this mod must be revertable too.
        return Snapshot()
            .TakeWhile(r => r != record)
            .Where(r => IsLiveInPlace(r, record.SourceModDirectory))
            .All(r => HasBackup(r) || _reverting.ContainsKey(r.Id));
    }

    /// <summary>Whether the folder is only missing because a revert is moving it right now.</summary>
    private bool IsReverting(string publishedPath)
        => Snapshot().Any(r => _reverting.ContainsKey(r.Id) &&
                               string.Equals(r.PublishedPath, publishedPath, StringComparison.OrdinalIgnoreCase));

    private static bool IsLiveInPlace(ConversionRecord record, string sourceModDirectory)
        => record.Mode.EditsSourceMod() && !record.IsReverted &&
           string.Equals(record.SourceModDirectory, sourceModDirectory, StringComparison.OrdinalIgnoreCase);

    private static bool HasBackup(ConversionRecord record)
        => !string.IsNullOrEmpty(record.RecoveryPath) && Directory.Exists(record.RecoveryPath);

    /// <summary>
    /// Performs the file moves for a revert. Safe to call off the framework thread; the caller
    /// then calls <see cref="MarkReverted"/> and asks Penumbra to reload
    /// <see cref="RevertResult.PenumbraFolder"/> on the framework thread.
    /// </summary>
    public RevertResult Revert(ConversionRecord record, Action<string> log)
    {
        if (RevertBlockReason(record) is { } reason) return new RevertResult(false, reason, null, null);

        var published = Normalize(record.PublishedPath);
        var parent    = Path.GetDirectoryName(published);
        if (string.IsNullOrEmpty(parent)) return new RevertResult(false, "The converted mod has no parent directory.", null, null);

        var name     = Path.GetFileName(published);
        var parked   = Path.Combine(ModConverterService.BackupRoot(parent, configuration.BackupDirectory),
            BackupRetention.FolderName($"{name}-reverted", DateTime.UtcNow, Guid.NewGuid().ToString("N")));
        if (!ModConverterService.SameVolume(parked, parent))
            return new RevertResult(false, ModConverterService.BackupOnOtherDrive(Path.GetDirectoryName(parked)!), null, null);
        var moved    = false;
        // A new mod has no original to bring back.
        var journal  = record.Mode.EditsSourceMod() ? ModConverterService.JournalPath(parent, name, Guid.NewGuid().ToString("N")) : null;
        _reverting[record.Id] = 0;
        try
        {
            if (journal != null) ModConverterService.WriteJournal(journal, published, record.RecoveryPath!);
            FolderMove.Move(published, parked, log);
            moved = true;
            log($"Moved converted output to {parked}");

            if (record.Mode.EditsSourceMod())
            {
                FolderMove.Move(record.RecoveryPath!, published, log);
                log($"Restored the original mod from {record.RecoveryPath}");
            }

            var message = record.Mode.IsNewMod()
                ? $"Removed '{name}'. A copy was kept at {parked}."
                : $"Restored the original '{name}'. The converted version was kept at {parked}.";
            return new RevertResult(true, message, name, parked);
        }
        catch (Exception ex)
        {
            // Put the converted output back if the original could not take its place.
            var where = string.Empty;
            if (moved && !Directory.Exists(published))
                try { FolderMove.Move(parked, published, log); }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException)
                {
                    where = $" The converted mod could not be put back either ({back.Message}). It is in {parked}" +
                            (record.Mode.EditsSourceMod() ? $", and the original in {record.RecoveryPath}." : ".");
                }
            _reverting.TryRemove(record.Id, out _);
            log($"[ERROR] Revert failed: {ex.Message}{where}");
            return new RevertResult(false, ex.Message + where, null, null);
        }
        finally
        {
            // While the mod is missing the journal stays: it brings the original back at the next start.
            if (Directory.Exists(published)) ModConverterService.DeleteJournal(journal, log);
        }
    }

    public void MarkReverted(ConversionRecord record, RevertResult result)
    {
        _reverting.TryRemove(record.Id, out _);
        if (!result.Success) return;
        record.RevertedUtc        = DateTime.UtcNow;
        record.RevertedOutputPath = result.ParkedPath;
        configuration.Save();
    }

    /// <summary>
    /// Points the conversions of the mod in <paramref name="from"/> at its new folder <paramref name="to"/>. A record that
    /// names a folder that is gone cannot be reverted, and its backup of the original would expire.
    /// </summary>
    /// <returns>How many conversions were made in or from that mod.</returns>
    public int FollowRename(string from, string to)
    {
        from = Normalize(from);
        to   = Normalize(to);
        bool Moved(string path) => string.Equals(path, from, StringComparison.OrdinalIgnoreCase);

        var records = configuration.History.Where(r => Moved(r.SourceModDirectory) || Moved(r.PublishedPath)).ToList();
        foreach (var record in records)
        {
            if (Moved(record.SourceModDirectory)) record.SourceModDirectory = to;
            if (Moved(record.PublishedPath)) record.PublishedPath = to;
        }
        if (records.Count > 0) configuration.Save();
        return records.Count;
    }

    /// <summary>Notes that the backups of these conversions expired, so Revert explains itself.</summary>
    public void MarkBackupsPruned(IReadOnlyList<Guid> ids)
    {
        if (ids.Count == 0) return;
        var now = DateTime.UtcNow;
        foreach (var record in configuration.History.Where(r => ids.Contains(r.Id) && !r.BackupPrunedUtc.HasValue))
            record.BackupPrunedUtc = now;
        configuration.Save();
    }

    private static string Normalize(string path)
        => string.IsNullOrEmpty(path) ? path : Path.GetFullPath(path).TrimEnd('\\', '/');
}

/// <param name="PenumbraFolder">Folder name under the Penumbra root to reload, when the revert succeeded.</param>
/// <param name="ParkedPath">Where the converted output was moved to.</param>
public sealed record RevertResult(bool Success, string Message, string? PenumbraFolder, string? ParkedPath);
