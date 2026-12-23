using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

internal static partial class CustomizationExecutor
{
    /// <summary>The converted customization's own target, as its task names it.</summary>
    public static CustomizationPathEndpoint Target(ConversionTask task)
        => task.TargetGenderRace is { } race && ushort.TryParse(task.NewIdPadded, out var id)
            ? new CustomizationPathEndpoint(task.TargetCustomizationKind ?? task.Kind, race, id)
            : throw new InvalidDataException("The conversion does not name its target.");

    /// <summary>Checks a conversion added beside its source, whose own paths stay: every path the conversion wrote loads a file.</summary>
    public static List<LeftoverHit> VerifyAdded(ConversionTask task, string modDirectory, List<LeftoverHit> hits)
        => VerifyFiles(PenumbraMod.Load(modDirectory), modDirectory, task, hits);

    private static List<LeftoverHit> VerifyFiles(PenumbraMod mod, string modDirectory, ConversionTask task, List<LeftoverHit> hits)
    {
        foreach (var container in mod.Containers)
        foreach (var (key, local) in container.FileEntries())
        {
            if (!task.CustomizationOutputKeys.Contains(GamePath.Normalize(key)) ||
                task.MissingLocalFiles.Contains(GamePath.NormalizeLocal(local))) continue;
            string file;
            try { file = PathSafety.ResolveRelative(modDirectory, GamePath.ToLocal(local)); }
            catch (InvalidDataException)
            {
                hits.Add(new LeftoverHit
                {
                    FilePath = modDirectory,
                    HitType = "missing",
                    Detail = $"{container.Label}: {key} loads {local}, which is outside the mod folder.",
                });
                continue;
            }
            if (File.Exists(file)) continue;
            hits.Add(new LeftoverHit
            {
                FilePath = file,
                HitType = "missing",
                Detail = $"{container.Label}: {key} loads {local}, which does not exist.",
            });
        }
        return hits;
    }

    /// <summary>
    /// Checks a conversion that moved its source: every path it wrote loads a file, and nothing of
    /// the source's is left.
    /// </summary>
    /// <param name="task">The conversion, for the folder it was written to.</param>
    /// <param name="planned">The conversion as it was planned, which holds the paths it writes.</param>
    public static List<LeftoverHit> VerifyConverted(
        ConversionTask task, ConversionTask planned, List<LeftoverHit> hits)
    {
        if (MovedCustomizationPaths(task) is not { } moved) return hits;
        var flagged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A file another item loads stays as it is, whatever it is called; the converted one has a copy.
        var target = Target(task);
        var materials = CustomizationPaths.GetMaterialEndpoint(target);
        // So does a material under a root others load too: the converted one has a path of its own beside it.
        var source = Source(task);
        bool Shared(string key) => source is { } from && CustomizationPaths.IsSharedMaterial(key, from);
        bool OfOthers(string key) => Shared(key) || !Moved(key) && !CustomizationPaths.Owns(key, target) && !CustomizationPaths.Owns(key, materials);
        var mod = PenumbraMod.Load(task.ModDirectory);
        VerifyFiles(mod, task.ModDirectory, planned, hits);
        var uses = new ModFileUses(mod, new ModFolder(task.ModDirectory));
        var kept = Directory.EnumerateFiles(task.ModDirectory, "*", SearchOption.AllDirectories)
            .Where(file => uses.Loading(file, OfOthers).Count > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsKept(string entry) => kept.Contains(entry) ||
                                     kept.Any(f => f.StartsWith(entry + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

        foreach (var entry in Directory.EnumerateFileSystemEntries(task.ModDirectory, "*", SearchOption.AllDirectories))
        {
            if (!Moved(entry) || IsKept(entry)) continue;
            flagged.Add(entry);
            hits.Add(new LeftoverHit
            {
                FilePath = entry,
                HitType = "filename",
                Detail = $"Path still contains the old customization root: {RelativePath(task.ModDirectory, entry)}",
            });
        }

        // Left out of what is read: shared paths, the names of such files, and what swaps name, which is the game's own.
        foreach (var container in mod.Containers)
        {
            foreach (var (key, local) in container.FileEntries().ToList())
                if (Shared(key))
                    container.Files!.Remove(key);
                else if (uses.Loading(Path.Combine(task.ModDirectory, GamePath.ToLocal(local)), OfOthers).Count > 0)
                    container.Files![key] = string.Empty;
            foreach (var (key, _) in container.SwapEntries().ToList())
                if (Shared(key)) container.FileSwaps!.Remove(key);
                else container.FileSwaps![key] = string.Empty;
        }
        foreach (var jsonFile in PenumbraMod.DefinitionFiles(task.ModDirectory).Where(File.Exists))
        {
            if (!Moved(mod.ToJson().ToJsonString()) || !flagged.Add(jsonFile)) continue;
            hits.Add(new LeftoverHit
            {
                FilePath = jsonFile,
                HitType = "json",
                Detail = $"JSON still contains the old customization root: {RelativePath(task.ModDirectory, jsonFile)}",
            });
        }

        foreach (var binaryFile in Directory.EnumerateFiles(task.ModDirectory, "*", SearchOption.AllDirectories)
                     .Where(StructuredPathRewriter.HoldsPaths))
        {
            if (kept.Contains(binaryFile) || !StructuredPathRewriter.Read(binaryFile, File.ReadAllBytes(binaryFile))
                    .Any(Moved) || !flagged.Add(binaryFile)) continue;
            hits.Add(new LeftoverHit
            {
                FilePath = binaryFile,
                HitType = "binary",
                Detail = $"Binary resource still contains the old customization root: {RelativePath(task.ModDirectory, binaryFile)}",
            });
        }

        return hits;

        bool Moved(string value) => moved(value);
    }
}
