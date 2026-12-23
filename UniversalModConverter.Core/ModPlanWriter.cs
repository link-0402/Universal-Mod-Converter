namespace UniversalModConverter.Core;

/// <summary>Writes a <see cref="GearConversionPlan"/> (or any <see cref="IModFilePlan"/>) to disk.</summary>
public static class GearConversionExecutor
{
    /// <summary>
    /// Some mods come split into packs, the models in one and their materials and textures in
    /// another; a file missing from both the mod and the game usually means exactly that.
    /// </summary>
    public const string MergeHint =
        " If a separate modpack supplies it (a base mod this one builds on, for example), combine the two with Merge modpacks first.";

    /// <summary>Creates the converted mod in <paramref name="outputDirectory"/> (which must be empty or absent).</summary>
    public static void WriteNewMod(IModFilePlan plan, string sourceDirectory, string outputDirectory,
        string displayName, Action<string>? log = null)
    {
        if (plan.HasBlockers) throw new InvalidOperationException("The conversion plan has blockers.");
        Directory.CreateDirectory(outputDirectory);
        if (Directory.EnumerateFileSystemEntries(outputDirectory).Any())
            throw new IOException($"The output directory is not empty: {outputDirectory}");

        foreach (var operation in plan.Files)
        {
            var destination = PathSafety.ResolveRelative(outputDirectory, operation.Destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            switch (operation.Operation)
            {
                case LocalFileOperation.Copy:
                    WritableFiles.Copy(PathSafety.ResolveRelative(sourceDirectory, operation.Source!), destination);
                    break;
                case LocalFileOperation.Write:
                    using (var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
                        stream.Write(operation.Content);
                    break;
                default:
                    throw new InvalidOperationException($"{operation.Operation} is not valid when creating a new mod.");
            }
        }

        plan.Result.Meta["Name"] = displayName;
        plan.Result.Save(outputDirectory);
        log?.Invoke($"Wrote {plan.Files.Count} file(s) and the mod definition.");
    }

    /// <summary>Applies the plan to <paramref name="modDirectory"/> (normally a staged copy of the mod).</summary>
    public static void ApplyInPlace(IModFilePlan plan, string modDirectory, Action<string>? log = null)
    {
        if (plan.HasBlockers) throw new InvalidOperationException("The conversion plan has blockers.");
        var vacated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var operation in plan.Files)
        {
            var destination = PathSafety.ResolveRelative(modDirectory, operation.Destination);
            switch (operation.Operation)
            {
                case LocalFileOperation.Move:
                    var source = PathSafety.ResolveRelative(modDirectory, operation.Source!);
                    if (File.Exists(destination)) throw new IOException($"Planned destination already exists: {operation.Destination}");
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Move(source, destination);
                    vacated.Add(Path.GetDirectoryName(source)!);
                    log?.Invoke($"Moved {operation.Source} → {operation.Destination}");
                    break;
                case LocalFileOperation.Write:
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.WriteAllBytes(destination, operation.Content!);
                    log?.Invoke($"Wrote {operation.Destination} ({operation.Reason})");
                    break;
                case LocalFileOperation.Delete:
                    // The mod may name a file it does not have, in a folder that is not there either, which Delete fails on.
                    if (File.Exists(destination)) File.Delete(destination);
                    log?.Invoke($"Removed {operation.Destination} ({operation.Reason})");
                    vacated.Add(Path.GetDirectoryName(destination)!);
                    break;
                default:
                    throw new InvalidOperationException($"{operation.Operation} is not valid for an in-place conversion.");
            }
        }

        plan.Result.Save(modDirectory);
        var root = Path.GetFullPath(modDirectory).TrimEnd(Path.DirectorySeparatorChar);
        foreach (var directory in vacated.OrderByDescending(d => d.Length))
        {
            var current = directory;
            while (current.Length > root.Length && Directory.Exists(current) &&
                   !Directory.EnumerateFileSystemEntries(current).Any())
            {
                Directory.Delete(current);
                current = Path.GetDirectoryName(current)!;
            }
        }
    }
}
