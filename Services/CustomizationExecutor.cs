using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

/// <summary>
/// Writes what the <see cref="CustomizationPlanner"/> planned into a mod folder, and checks the
/// result. Needs neither the game nor Dalamud, so the offline tests run it as the plugin does.
/// </summary>
internal static partial class CustomizationExecutor
{
    /// <summary>Applies a customization plan (hair, face, tail, ear) to the folder its task names, a staged copy of the mod.</summary>
    /// <param name="warn">Told of a problem that leaves the result right (an empty folder that could not be removed).</param>
    public static void Apply(ConversionTask task, Action<string> log, Action<Exception, string>? warn = null)
    {
        // A copy is what the patches change, so it is made first; a file that moves is changed
        // where it is, then moved.
        foreach (var copy in task.PlannedRenames.Where(r => r.KeepsOriginal)) ApplyRename(copy, log);
        foreach (var mdl in task.PlannedMdlChanges) ApplyMdlChange(mdl, log);
        foreach (var bp in task.PlannedBinaryPatches) ApplyBinaryPatch(bp, log);
        foreach (var jc in task.PlannedJsonChanges) ApplyJsonChange(jc, log);
        foreach (var rename in task.PlannedRenames.Where(r => !r.KeepsOriginal).OrderByDescending(r => r.OldPath.Length))
            ApplyRename(rename, log);

        foreach (var generated in task.PlannedGeneratedFiles)
        {
            // A plan that was written lets go of its bytes (ReleaseContents): never write it a second time.
            if (generated.Data.Length == 0)
                throw new InvalidOperationException("This plan was already written. Wait for the preview to update, then try again.");
            PathSafety.EnsureContained(task.ModDirectory, generated.FilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(generated.FilePath)!);
            using var stream = new FileStream(generated.FilePath, FileMode.CreateNew, FileAccess.Write);
            stream.Write(generated.Data.AsSpan());
            log($"Included material dependency: {generated.GamePath}");
        }
        PruneEmptyCustomizationDirs(task, log, warn);
    }

    private static void PruneEmptyCustomizationDirs(ConversionTask task, Action<string> log, Action<Exception, string>? warn)
    {
        var moved = MovedCustomizationPaths(task) ?? (_ => false);
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rename in task.PlannedRenames.Where(r => !r.KeepsOriginal))
        {
            var directory = Path.GetDirectoryName(rename.OldPath);
            while (directory != null && moved(directory))
            {
                candidates.Add(directory);
                directory = Path.GetDirectoryName(directory);
            }
        }

        foreach (var directory in candidates.OrderByDescending(path => path.Length))
        {
            if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any()) continue;
            try
            {
                Directory.Delete(directory);
                log($"Removed empty dir: {RelativePath(task.ModDirectory, directory)}");
            }
            catch (Exception ex)
            {
                warn?.Invoke(ex, $"Could not remove empty customization dir {directory}");
            }
        }
    }

    private static void ApplyRename(PlannedRename rename, Action<string> log)
    {
        if (!File.Exists(rename.OldPath))
            throw new FileNotFoundException("Planned rename source is missing.", rename.OldPath);
        if (File.Exists(rename.NewPath))
            throw new IOException($"Planned rename destination exists: {rename.NewPath}");
        var destDir = Path.GetDirectoryName(rename.NewPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);
        var sameDir = string.Equals(
            Path.GetDirectoryName(rename.OldPath),
            Path.GetDirectoryName(rename.NewPath),
            StringComparison.OrdinalIgnoreCase);
        if (rename.KeepsOriginal)
        {
            WritableFiles.Copy(rename.OldPath, rename.NewPath);
            log($"Copied:  {rename.OldPath} → {rename.NewPath}");
            return;
        }
        File.Move(rename.OldPath, rename.NewPath);
        log(sameDir
            ? $"Renamed: {Path.GetFileName(rename.OldPath)} → {Path.GetFileName(rename.NewPath)}"
            : $"Moved:   {rename.OldPath} → {rename.NewPath}");
    }

    /// <summary>Rewrites the resource paths inside a model or material, rebuilding its string table.</summary>
    private static void ApplyBinaryPatch(PlannedBinaryPatch bp, Action<string> log)
    {
        if (bp.Patches.Count == 0) return;

        var bytes = File.ReadAllBytes(bp.FilePath);
        var replacements = bp.Patches.ToDictionary(p => p.OldString, p => p.NewString, StringComparer.Ordinal);
        var rewritten = StructuredPathRewriter.Rewrite(bp.FilePath, bytes, replacements);
        if (rewritten.AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException($"No planned structured paths were found in {bp.FilePath}.");
        File.WriteAllBytes(bp.FilePath, rewritten);
        log($"Rewrote structured binary paths: {Path.GetFileName(bp.FilePath)} ({bp.Patches.Count})");
    }

    private static void ApplyMdlChange(PlannedMdlChange change, Action<string> log)
    {
        var input = File.ReadAllBytes(change.FilePath);
        var inputHash = MdlRaceConverter.Hash(input);
        if (!string.Equals(inputHash, change.InputHash, StringComparison.Ordinal))
            throw new InvalidOperationException($"MDL changed after preview: {change.FilePath}");
        var model = MdlFile.Read(input);
        var replacements = change.PathReplacements
            .ToDictionary(p => p.OldString, p => p.NewString, StringComparer.Ordinal);
        if (replacements.Count > 0) model.ReplacePaths(replacements);
        var deformationPlan = change.DeformationPlan
            ?? throw new InvalidOperationException("The previewed MDL deformation plan is missing.");
        var report = MdlRaceConverter.Convert(model, deformationPlan, change.Neck);
        var output = model.Write();
        var outputHash = MdlRaceConverter.Hash(output);
        if (!string.Equals(outputHash, change.OutputHash, StringComparison.Ordinal))
            throw new InvalidDataException($"MDL conversion output changed since preview: {change.FilePath}");
        File.WriteAllBytes(change.FilePath, output);
        log($"Deformed MDL geometry: {Path.GetFileName(change.FilePath)} " +
            $"({report.VertexCount} vertices, {report.ShapeVertexCount} shape vertices)");
    }

    /// <summary>
    /// Whether a customization conversion moves the paths a value names away (see
    /// <see cref="CustomizationPaths.Moves"/>), or null when the task does not name its source
    /// and target.
    /// </summary>
    private static Func<string, bool>? MovedCustomizationPaths(ConversionTask task)
    {
        if (Source(task) is not { } source ||
            task.TargetGenderRace is not { } targetRace || !ushort.TryParse(task.NewIdPadded, out var targetId))
            return null;
        var target = new CustomizationPathEndpoint(task.TargetCustomizationKind ?? task.Kind, targetRace, targetId);
        return value => CustomizationPaths.Moves(value, source, target);
    }

    /// <summary>The customization a task converts, or null when it does not name one.</summary>
    private static CustomizationPathEndpoint? Source(ConversionTask task)
        => task.SourceGenderRace is { } race && ushort.TryParse(task.OldIdPadded, out var modelId)
            ? new CustomizationPathEndpoint(task.Kind, race, modelId)
            : null;

    private static string RelativePath(string basePath, string fullPath) => Path.GetRelativePath(basePath, fullPath).Replace('\\', '/');
}
