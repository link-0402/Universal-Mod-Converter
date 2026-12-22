using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using UniversalModConverter.Core;
using Dalamud.Plugin.Services;

namespace UniversalModConverter.Services;

/// <summary>
/// Keeps the backup folder from growing without bound, and finishes conversions the plugin
/// died in the middle of.
/// <para>
/// Every in-place conversion parks a full copy of the mod, and so does every revert. Nothing
/// used to remove them, and the history list caps at thirty records, so the thirty-first
/// backup lost its only pointer and stayed on disk forever. Backups now expire by age and by
/// count, and a backup that is still the one thing standing between the user and a lost mod
/// is never touched.
/// </para>
/// </summary>
public sealed class BackupMaintenanceService(
    Configuration configuration,
    ConversionHistoryService history,
    IPluginLog log)
{
    /// <summary>
    /// A staging folder younger than this may belong to a conversion running right now, in
    /// this session or another one, so it is left alone.
    /// </summary>
    private static readonly TimeSpan OrphanGrace = TimeSpan.FromHours(1);
    /// <summary>How long a recovery journal is left alone, so a swap still being made is never undone under it.</summary>
    public static readonly TimeSpan SwapGrace = TimeSpan.FromMinutes(2);

    /// <summary>A journal written before this session began cannot belong to a conversion it is running.</summary>
    private readonly DateTime _sessionStartUtc = DateTime.UtcNow;

    public sealed record Usage(long Bytes, int Folders);

    /// <param name="PrunedRecords">Records whose backup was deleted; the caller marks them.</param>
    public sealed record SweepResult(int Folders, long Bytes, IReadOnlyList<Guid> PrunedRecords)
    {
        public static SweepResult Empty { get; } = new(0, 0, []);
    }

    /// <param name="Restored">Mods an interrupted conversion had moved away, back in their place: Penumbra has to be told.</param>
    /// <param name="Unrecorded">Conversions that took their mod's place but were cut off before the history knew of them (it may know some after all).</param>
    /// <param name="Waiting">An interrupted conversion is too recent to be told from one still running; look again after <see cref="SwapGrace"/>.</param>
    public sealed record OrphanResult(IReadOnlyList<Swap> Restored, IReadOnlyList<Swap> Unrecorded, bool Waiting);

    /// <summary>A mod's folder, and where the original it had was moved.</summary>
    public sealed record Swap(string Mod, string Backup, DateTime WrittenUtc);

    /// <summary>Every folder backups may live in: the configured root, roots history points at and the former default.</summary>
    public IReadOnlyList<string> Roots(string? penumbraRoot)
    {
        var roots = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var full = Path.GetFullPath(path).TrimEnd('\\', '/');
            if (Directory.Exists(full) && !roots.Contains(full, StringComparer.OrdinalIgnoreCase)) roots.Add(full);
        }

        if (!string.IsNullOrWhiteSpace(penumbraRoot))
            try { Add(ModConverterService.BackupRoot(penumbraRoot!, configuration.BackupDirectory, create: false)); }
            catch (Exception ex) { log.Warning(ex, "[UMC] Could not resolve the backup root."); }

        // A backup written before the root moved, or under a Penumbra directory that is not
        // the current one, is still ours to clean up.
        foreach (var record in history.Snapshot())
        {
            Add(Parent(record.RecoveryPath));
            Add(Parent(record.RevertedOutputPath));
        }
        // So is one no record points at any more in the folder that was the default up to 1.8.0.1.
        Add(ModConverterService.FormerBackupRoot);

        return roots;
    }

    public Usage Measure(string? penumbraRoot)
    {
        long bytes = 0;
        var folders = 0;
        foreach (var folder in Roots(penumbraRoot).SelectMany(Backups))
        {
            folders++;
            bytes += SizeOf(folder.Path);
        }

        return new Usage(bytes, folders);
    }

    /// <summary>
    /// Deletes backups past the age and count limits. Safe to call off the framework thread;
    /// the caller applies <see cref="SweepResult.PrunedRecords"/> and saves the configuration.
    /// </summary>
    public SweepResult Sweep(string? penumbraRoot)
    {
        // While a mod is missing because a conversion was interrupted, none of its conversions looks
        // revertable, and the journal's backup is the mod itself: nothing goes until it is back.
        var journals = ModRoots(penumbraRoot).SelectMany(Journals).ToList();
        if (journals.Any(j => j.Interrupted)) return SweepResult.Empty;

        // A backup the user could still revert to outlives every limit: losing it would lose
        // the only untouched copy of their mod. That includes one waiting behind later in-place
        // conversions of the same mod, which have to be reverted first.
        // So does the backup of a conversion that is still being finished.
        var protectedNames = journals.Select(j => FolderName(j.Backup)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var records = history.Snapshot();
        foreach (var record in records.Where(history.CanStillRevert))
            if (FolderName(record.RecoveryPath) is { } name)
                protectedNames.Add(name);

        var deleted = new List<string>();
        long bytes = 0;
        foreach (var root in Roots(penumbraRoot))
        {
            foreach (var folder in BackupRetention.Expired(Backups(root), protectedNames,
                         configuration.BackupRetentionDays, configuration.BackupRetentionCount, DateTime.UtcNow))
            {
                var size = SizeOf(folder);
                if (!TryDelete(folder)) continue;
                deleted.Add(folder);
                bytes += size;
            }
        }

        if (deleted.Count == 0) return SweepResult.Empty;
        log.Information("[UMC] Removed {0} expired backup folder(s), {1}.", deleted.Count, Describe(bytes));

        var pruned = records
            .Where(record => Matches(record.RecoveryPath, deleted) || Matches(record.RevertedOutputPath, deleted))
            .Select(record => record.Id)
            .ToList();
        return new SweepResult(deleted.Count, bytes, pruned);
    }

    /// <summary>
    /// Cleans up what a crash left beside the mods: staging copies that were never swapped in,
    /// and recovery journals. A journal whose mod folder is gone means the plugin died between
    /// the two moves of an in-place conversion, so the original is put back.
    /// </summary>
    public OrphanResult SweepOrphans(string? penumbraRoot)
    {
        var restored = new List<Swap>();
        var unrecorded = new List<Swap>();
        var waiting = false;
        var now = DateTime.UtcNow;

        foreach (var root in ModRoots(penumbraRoot))
        {
            foreach (var journal in Journals(root))
            {
                // A mod folder gone with its backup still there is a swap the plugin died in the middle of,
                // which only a swap still running could be mistaken for, and that takes seconds. So does one
                // that took its mod's place before this session. Any other journal waits out the longer
                // grace, in case its conversion is still being written.
                var published = !journal.Interrupted && Directory.Exists(journal.Source) && Directory.Exists(journal.Backup);
                var settled = journal.Interrupted || published && journal.WrittenUtc < _sessionStartUtc;
                if (now - journal.WrittenUtc < (settled ? SwapGrace : OrphanGrace))
                {
                    waiting |= settled;
                    continue;
                }
                try
                {
                    if (journal.Interrupted)
                    {
                        FolderMove.Move(journal.Backup!, journal.Source!, message => log.Information("[UMC] {0}", message));
                        restored.Add(new Swap(journal.Source!, journal.Backup!, journal.WrittenUtc));
                        log.Warning("[UMC] An interrupted conversion was rolled back: restored {0}.", journal.Source!);
                    }
                    else if (published) unrecorded.Add(new Swap(journal.Source!, journal.Backup!, journal.WrittenUtc));
                    File.Delete(journal.Path);
                }
                catch (Exception ex)
                {
                    log.Warning(ex, "[UMC] Could not process the recovery journal {0}.", journal.Path);
                }
            }

            foreach (var stage in SafeEnumerateDirectories(root, ".*.umc-stage-*")
                         .Concat(SafeEnumerateDirectories(root, ".*.umc-failed-*")))
            {
                if (now - Directory.GetLastWriteTimeUtc(stage) < OrphanGrace) continue;
                if (TryDelete(stage)) log.Information("[UMC] Removed the leftover staging folder {0}.", stage);
            }
        }

        return new OrphanResult(restored, unrecorded, waiting);
    }

    public static string Describe(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.0} KB",
        _           => $"{bytes} bytes",
    };

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Every folder mods were converted in: Penumbra's, and those of mods opened by path ("Other
    /// folder"), which the history and the last opened mod name. Staging copies and recovery
    /// journals are written beside the mod.
    /// </summary>
    private List<string> ModRoots(string? penumbraRoot)
        => history.Snapshot()
            .SelectMany(r => new[] { Parent(r.SourceModDirectory), Parent(r.PublishedPath) })
            .Append(Parent(configuration.LastModDirectory))
            .Append(string.IsNullOrWhiteSpace(penumbraRoot) ? null : Path.GetFullPath(penumbraRoot).TrimEnd('\\', '/'))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .ToList();

    /// <param name="Source">The mod's folder, and <paramref name="Backup"/> where its original went; null in a journal that cannot be read.</param>
    private sealed record Journal(string Path, DateTime WrittenUtc, string? Source, string? Backup)
    {
        /// <summary>The original was moved away and nothing took its place.</summary>
        public bool Interrupted => !string.IsNullOrEmpty(Source) && !Directory.Exists(Source) &&
                                   !string.IsNullOrEmpty(Backup) && Directory.Exists(Backup);
    }

    /// <summary>
    /// The recovery journals beside the mods in <paramref name="root"/>. One is written before the
    /// first folder moves, so one cut off while it was written has nothing to recover.
    /// </summary>
    private static IEnumerable<Journal> Journals(string root)
    {
        foreach (var path in SafeEnumerateFiles(root, ".*.umc-recovery-*.json"))
        {
            string? source = null, backup = null;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                source = document.RootElement.TryGetProperty("Source", out var s) ? s.GetString() : null;
                backup = document.RootElement.TryGetProperty("Backup", out var b) ? b.GetString() : null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { /* cut off, or not a journal */ }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            yield return new Journal(path, File.GetLastWriteTimeUtc(path), source, backup);
        }
    }

    /// <summary>
    /// The backups in <paramref name="root"/>: only folders named the way this plugin names them,
    /// each dated by its name. A custom backup directory may be shared with anything else, so
    /// every other folder in it is left alone.
    /// </summary>
    private static IEnumerable<BackupFolder> Backups(string root)
    {
        foreach (var folder in SafeEnumerateDirectories(root, "*").Select(folder => folder.TrimEnd('\\', '/')))
            if (BackupRetention.TakenUtc(Path.GetFileName(folder)) is { } taken)
                yield return new BackupFolder(folder, taken);
    }

    /// <summary>
    /// A backup's folder name, which is unique to it. A record and a sweep may spell the path to the
    /// same folder differently (an 8.3 short name, a junction), so backups are compared by name.
    /// </summary>
    private static string? FolderName(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : Path.GetFileName(path.TrimEnd('\\', '/'));

    private static bool Matches(string? path, List<string> deleted)
        => FolderName(path) is { Length: > 0 } name &&
           deleted.Any(folder => string.Equals(Path.GetFileName(folder), name, StringComparison.OrdinalIgnoreCase));

    private static string? Parent(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(Path.GetFullPath(path).TrimEnd('\\', '/'));

    private static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Sum(file => file.Length);
        }
        catch (Exception) { return 0; }
    }

    private bool TryDelete(string folder)
    {
        try
        {
            WritableFiles.DeleteFolder(folder);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[UMC] Could not delete {0}.", folder);
            return false;
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string root, string pattern)
    {
        try { return Directory.EnumerateDirectories(root, pattern, SearchOption.TopDirectoryOnly).ToList(); }
        catch (Exception) { return []; }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string root, string pattern)
    {
        try { return Directory.EnumerateFiles(root, pattern, SearchOption.TopDirectoryOnly).ToList(); }
        catch (Exception) { return []; }
    }
}
