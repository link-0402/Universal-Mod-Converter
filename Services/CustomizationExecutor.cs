using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

/// <summary>
/// Writes what the <see cref="CustomizationPlanner"/> planned into a mod folder, and checks the
/// result. Needs neither the game nor Dalamud, so the offline tests run it as the plugin does.
/// </summary>
internal static class CustomizationExecutor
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

    private static void ApplyJsonChange(PlannedJsonChange jc, Action<string> log)
    {
        if (jc.Changes.Count == 0) return;

        var node = ApplyJsonChanges(File.ReadAllText(jc.FilePath), jc.Changes, out var applied)
                   ?? throw new InvalidDataException($"JSON document is empty: {jc.FilePath}");
        if (applied != jc.Changes.Count)
            throw new InvalidDataException($"Only {applied} of {jc.Changes.Count} planned JSON changes applied in {jc.FilePath}.");
        var opts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(jc.FilePath, node.ToJsonString(opts), Encoding.UTF8);
        log($"Updated JSON: {Path.GetFileName(jc.FilePath)} ({applied} changes)");
    }

    /// <summary>
    /// The JSON document <paramref name="raw"/> with <paramref name="changes"/> made to it, or null
    /// when it is empty; <paramref name="applied"/> counts the changes that could be made. The
    /// preview of a customization plan makes them in memory to see what they add up to.
    /// </summary>
    /// <param name="onConvertedOption">Told where each converted item's own option went.</param>
    internal static JsonNode? ApplyJsonChanges(string raw, IReadOnlyList<JsonFieldChange> changes, out int applied,
        Action<JsonFieldChange, ConvertedOptionOutcome>? onConvertedOption = null)
    {
        applied = 0;
        var node = ParseJson(raw);
        if (node == null) return null;
        // Key renames and copies go last so value edits can still find their original key, and the
        // converted item's own option after everything, since it moves what the others added.
        foreach (var change in changes.OrderBy(c => c.ChangeType switch
                 {
                     "path_key" or "path_key_copy" or "path_key_remove" => 1,
                     ConvertedOptionChange => 2,
                     _ => 0,
                 }))
        {
            if (change.ChangeType != ConvertedOptionChange)
            {
                if (ApplyJsonChangeAtPath(node!, change)) applied++;
                continue;
            }
            if (ApplyConvertedOption(raw, ref node, change) is not { } outcome) continue;
            applied++;
            onConvertedOption?.Invoke(change, outcome);
        }
        return node;
    }

    private static JsonNode? ParseJson(string raw)
        => JsonNode.Parse(raw, new JsonNodeOptions { PropertyNameCaseInsensitive = false },
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

    /// <summary>The change that gives the converted item's new files an option of their own.</summary>
    internal const string ConvertedOptionChange = "converted_option";

    /// <summary>What <see cref="ConvertedOptionChange"/> needs: the option, and the files the conversion makes, mod-relative.</summary>
    internal sealed record ConvertedOptionData(string Name, string Description, string[] Files);

    /// <summary>
    /// Moves what the other changes added and made new into the converted item's own option. It
    /// is worked out again from the definition before (<paramref name="raw"/>) and after them, which
    /// the source's fingerprint holds to what the preview saw. Null when nothing moved.
    /// </summary>
    private static ConvertedOptionOutcome? ApplyConvertedOption(string raw, ref JsonNode? node, JsonFieldChange change)
    {
        if (node is not JsonObject json || change.Data == null ||
            JsonSerializer.Deserialize<ConvertedOptionData>(change.Data) is not { } data ||
            ParseJson(raw) is not JsonObject original) return null;
        var after = PenumbraMod.FromJson((JsonObject)json.DeepClone());
        var outcome = ConvertedOption.Move(PenumbraMod.FromJson(original), after,
            data.Files.ToHashSet(StringComparer.Ordinal), data.Name, data.Description);
        if (!outcome.Moved) return null;
        node = after.ToJson();
        return outcome;
    }

    private static bool ApplyJsonChangeAtPath(JsonNode root, JsonFieldChange change)
    {
        try
        {
            if (change.ChangeType == "manipulation_insert")
            {
                if (Container(root, change.JsonPath) is not { } target) return false;
                if (target["Manipulations"] is not JsonArray manipulations)
                    target["Manipulations"] = manipulations = new JsonArray();
                var manipulation = (JsonObject)JsonNode.Parse(change.NewValue)!;
                var identity = GearManipulations.Identity(manipulation);
                if (!manipulations.OfType<JsonObject>().Any(m => GearManipulations.Identity(m) == identity))
                    manipulations.Add(manipulation);
                return true;
            }

            if (change.ChangeType is "dependency_files" or "dependency_swaps")
            {
                // This insertion is scoped to the exact option containing the model, or to Default.
                if (Container(root, change.JsonPath) is not { } obj) return false;
                var dictionary = change.ChangeType == "dependency_swaps" ? "FileSwaps" : "Files";
                var files = obj[dictionary] as JsonObject;
                if (files == null) obj[dictionary] = files = new JsonObject();
                foreach (var (key, value) in JsonNode.Parse(change.NewValue)!.AsObject())
                {
                    if (files.ContainsKey(key)) return false;
                    files[key] = value?.DeepClone();
                }
                return true;
            }

            var path = change.JsonPath;
            if (!path.StartsWith("<root>")) return false;
            path = path[6..]; // strip "<root>"

            bool isKeyChange = path.EndsWith("[key]");
            if (isKeyChange) path = path[..^5];

            var segments = ParseJsonPath(path);
            if (segments.Count == 0) return false;

            // Navigate to the parent
            JsonNode? current = root;
            for (int i = 0; i < segments.Count - 1; i++)
            {
                var seg = segments[i];
                current = seg.Kind switch
                {
                    PathSegKind.Property => (current as JsonObject)?[seg.Name],
                    PathSegKind.Index    => (current as JsonArray)?[seg.Index],
                    PathSegKind.Key      => (current as JsonObject)?[seg.Name],
                    _ => null,
                };
                if (current == null) return false;
            }

            var last = segments[^1];

            if (isKeyChange)
            {
                // Navigate into the last property to find the dict
                var dictNode = (current as JsonObject)?[last.Name] as JsonObject;
                if (dictNode == null) return false;
                // Find the key that equals old value
                foreach (var kv in dictNode.ToList())
                {
                    if (string.Equals(kv.Key, change.OldValue, StringComparison.OrdinalIgnoreCase))
                    {
                        // Keys nothing loads once the conversion is done go.
                        if (change.ChangeType == "path_key_remove")
                        {
                            dictNode.Remove(kv.Key);
                            return true;
                        }
                        var val = dictNode[kv.Key];
                        // Keys under shared material roots are copied: other customizations still load them.
                        if (change.ChangeType == "path_key_copy")
                        {
                            dictNode[change.NewValue] = val?.DeepClone();
                            return true;
                        }
                        dictNode.Remove(kv.Key);
                        dictNode[change.NewValue] = val;
                        return true;
                    }
                }
                return false;
            }

            switch (last.Kind)
            {
                case PathSegKind.Property:
                {
                    var obj = current as JsonObject;
                    if (obj == null) return false;
                    var val = obj[last.Name];
                    if (val == null) return false;
                    if (change.ChangeType == "numeric_id")
                    {
                        var intVal = val.GetValue<int>();
                        if (intVal == int.Parse(change.OldValue))
                        {
                            obj[last.Name] = int.Parse(change.NewValue);
                            return true;
                        }
                    }
                    else if (change.ChangeType == "numeric_id_string")
                    {
                        // SetId/PrimaryId serialised as a quoted string — preserve that format.
                        var strVal = val.GetValue<string>();
                        if (int.TryParse(strVal, out var intVal) && intVal == int.Parse(change.OldValue))
                        {
                            obj[last.Name] = change.NewValue;
                            return true;
                        }
                    }
                    else
                    {
                        var strVal = val.GetValue<string>();
                        var replaced = strVal.Replace(change.OldValue, change.NewValue, StringComparison.OrdinalIgnoreCase);
                        if (replaced != strVal) { obj[last.Name] = replaced; return true; }
                    }
                    return false;
                }
                case PathSegKind.Key:
                {
                    var obj = current as JsonObject;
                    if (obj == null) return false;
                    var val = obj[last.Name];
                    if (val == null) return false;
                    var strVal = val.GetValue<string>();
                    var replaced = strVal.Replace(change.OldValue, change.NewValue, StringComparison.OrdinalIgnoreCase);
                    if (replaced != strVal) { obj[last.Name] = replaced; return true; }
                    return false;
                }
                default:
                    return false;
            }
        }
        catch { return false; }

        // The container a change adds to, created if needed (Penumbra 1.7 omits DefaultData when the
        // default option is empty).
        static JsonObject? Container(JsonNode root, string path)
        {
            JsonNode? container = root;
            foreach (var segment in ParseJsonPath(path[6..]))
            {
                if (segment.Kind == PathSegKind.Property && container is JsonObject parent)
                {
                    // Only a missing container is created; Groups is an array on the way to an option.
                    var child = parent[segment.Name];
                    if (child == null) parent[segment.Name] = child = new JsonObject();
                    container = child;
                }
                else container = segment.Kind == PathSegKind.Index ? (container as JsonArray)?[segment.Index] : null;
            }
            return container as JsonObject;
        }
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
        _ = MdlFile.Read(output);
        File.WriteAllBytes(change.FilePath, output);
        log($"Deformed MDL geometry: {Path.GetFileName(change.FilePath)} " +
            $"({report.VertexCount} vertices, {report.ShapeVertexCount} shape vertices)");
    }

    private enum PathSegKind { Property, Index, Key }

    private record PathSeg(PathSegKind Kind, string Name, int Index);

    private static List<PathSeg> ParseJsonPath(string path)
    {
        var segs = new List<PathSeg>();
        int i    = 0;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                i++;
                int start = i;
                while (i < path.Length && path[i] != '.' && path[i] != '[') i++;
                if (i > start)
                    segs.Add(new PathSeg(PathSegKind.Property, path[start..i], 0));
            }
            else if (path[i] == '[')
            {
                i++;
                int start = i;
                while (i < path.Length && path[i] != ']') i++;
                var inner = path[start..i];
                i++; // skip ']'
                if (int.TryParse(inner, out int idx))
                    segs.Add(new PathSeg(PathSegKind.Index, string.Empty, idx));
                else
                    segs.Add(new PathSeg(PathSegKind.Key, inner, 0));
            }
            else i++;
        }
        return segs;
    }

    /// <summary>
    /// Whether a customization conversion moves the paths a value names away (see
    /// <see cref="CustomizationPaths.Moves"/>), or null when the task does not name its source
    /// and target.
    /// </summary>
    private static Func<string, bool>? MovedCustomizationPaths(ConversionTask task)
    {
        if (task.SourceGenderRace is not { } race || !ushort.TryParse(task.OldIdPadded, out var modelId) ||
            task.TargetGenderRace is not { } targetRace || !ushort.TryParse(task.NewIdPadded, out var targetId))
            return null;
        var source = new CustomizationPathEndpoint(task.Kind, race, modelId);
        var target = new CustomizationPathEndpoint(task.TargetCustomizationKind ?? task.Kind, targetRace, targetId);
        return value => CustomizationPaths.Moves(value, source, target);
    }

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
            var file = PathSafety.ResolveRelative(modDirectory, GamePath.ToLocal(local));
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
        bool OfOthers(string key) => !Moved(key) && !CustomizationPaths.Owns(key, target) && !CustomizationPaths.Owns(key, materials);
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

        // Left out of what is read: the names of such files, and what swaps name, which is the game's own.
        foreach (var container in mod.Containers)
        {
            foreach (var (key, local) in container.FileEntries().ToList())
                if (uses.Loading(Path.Combine(task.ModDirectory, GamePath.ToLocal(local)), OfOthers).Count > 0)
                    container.Files![key] = string.Empty;
            foreach (var (key, _) in container.SwapEntries().ToList()) container.FileSwaps![key] = string.Empty;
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

        var structuredExtensions = new HashSet<string>(
            [".mdl", ".mtrl", ".avfx", ".atex", ".sklb", ".pap", ".tmb"],
            StringComparer.OrdinalIgnoreCase);
        foreach (var binaryFile in Directory.EnumerateFiles(task.ModDirectory, "*", SearchOption.AllDirectories)
                     .Where(file => structuredExtensions.Contains(Path.GetExtension(file))))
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

    private static string RelativePath(string basePath, string fullPath) => Path.GetRelativePath(basePath, fullPath).Replace('\\', '/');
}
