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
                     JsonChangeTypes.PathKey or JsonChangeTypes.PathKeyCopy or JsonChangeTypes.PathKeyRemove => 1,
                     JsonChangeTypes.ConvertedOption => 2,
                     _ => 0,
                 }))
        {
            if (change.ChangeType != JsonChangeTypes.ConvertedOption)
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

    /// <summary>A definition file's JSON, or null for one that holds only <c>null</c>.</summary>
    internal static JsonNode? ParseJson(string raw)
        => JsonNode.Parse(raw, new JsonNodeOptions { PropertyNameCaseInsensitive = false },
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

    /// <summary>What <see cref="JsonChangeTypes.ConvertedOption"/> needs: the option, and the files the conversion makes, mod-relative.</summary>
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

    /// <summary>Makes one change; false when what it is about is not there, or not as planned.</summary>
    private static bool ApplyJsonChangeAtPath(JsonNode root, JsonFieldChange change)
    {
        try
        {
            switch (change.ChangeType)
            {
                case JsonChangeTypes.ManipulationInsert: return InsertManipulation(root, change);
                case JsonChangeTypes.DependencyFiles:    return AddRedirects(root, change, "Files");
                case JsonChangeTypes.DependencySwaps:    return AddRedirects(root, change, "FileSwaps");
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
            // A text in a list, such as one of the mod's tags.
            if (last.Kind == PathSegKind.Index)
            {
                if (current is not JsonArray list || Replaced(list[last.Index]!, change) is not { } text) return false;
                list[last.Index] = text;
                return true;
            }
            if (current is not JsonObject parent) return false;
            if (isKeyChange) return parent[last.Name] is JsonObject redirects && ChangeKey(redirects, change);
            if (parent[last.Name] is not { } value) return false;
            switch (change.ChangeType)
            {
                case JsonChangeTypes.NumericId when last.Kind == PathSegKind.Property:       return ReplaceId(parent, last.Name, value, change);
                case JsonChangeTypes.NumericIdString when last.Kind == PathSegKind.Property: return ReplaceIdText(parent, last.Name, value, change);
            }
            if (Replaced(value, change) is not { } replaced) return false;
            parent[last.Name] = replaced;
            return true;
        }
        catch { return false; }
    }

    private static bool InsertManipulation(JsonNode root, JsonFieldChange change)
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

    /// <summary>Adds to the exact option containing the model, or to Default, and never over a redirect that is there.</summary>
    /// <param name="dictionary">What they are added to: the option's Files or FileSwaps.</param>
    private static bool AddRedirects(JsonNode root, JsonFieldChange change, string dictionary)
    {
        if (Container(root, change.JsonPath) is not { } container) return false;
        if (container[dictionary] is not JsonObject redirects) container[dictionary] = redirects = new JsonObject();
        foreach (var (key, value) in JsonNode.Parse(change.NewValue)!.AsObject())
        {
            if (redirects.ContainsKey(key)) return false;
            redirects[key] = value?.DeepClone();
        }
        return true;
    }

    private static bool ChangeKey(JsonObject redirects, JsonFieldChange change)
    {
        if (redirects.Select(r => r.Key).FirstOrDefault(k => string.Equals(k, change.OldValue, StringComparison.OrdinalIgnoreCase))
            is not { } key) return false;
        var value = redirects[key];
        // Keys under shared material roots are copied: other customizations still load them.
        if (change.ChangeType == JsonChangeTypes.PathKeyCopy)
        {
            redirects[change.NewValue] = value?.DeepClone();
            return true;
        }
        redirects.Remove(key);
        // Keys nothing loads once the conversion is done go.
        if (change.ChangeType != JsonChangeTypes.PathKeyRemove) redirects[change.NewValue] = value;
        return true;
    }

    private static bool ReplaceId(JsonObject parent, string name, JsonNode value, JsonFieldChange change)
    {
        if (value.GetValue<int>() != int.Parse(change.OldValue)) return false;
        parent[name] = int.Parse(change.NewValue);
        return true;
    }

    /// <summary>SetId/PrimaryId serialised as a quoted string keeps that format.</summary>
    private static bool ReplaceIdText(JsonObject parent, string name, JsonNode value, JsonFieldChange change)
    {
        if (!int.TryParse(value.GetValue<string>(), out var id) || id != int.Parse(change.OldValue)) return false;
        parent[name] = change.NewValue;
        return true;
    }

    /// <summary>A text with the change made, or null when it does not hold what the change replaces.</summary>
    private static string? Replaced(JsonNode value, JsonFieldChange change)
    {
        var text = value.GetValue<string>();
        var replaced = text.Replace(change.OldValue, change.NewValue, StringComparison.OrdinalIgnoreCase);
        return replaced == text ? null : replaced;
    }

    /// <summary>
    /// The container a change adds to, created if needed (Penumbra 1.7 omits DefaultData when the
    /// default option is empty).
    /// </summary>
    private static JsonObject? Container(JsonNode root, string path)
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
                // A redirect's game path comes last, and may hold any sign, brackets too.
                var isGamePath = segs is [.., { Kind: PathSegKind.Property, Name: "Files" or "FileSwaps" }];
                i = isGamePath ? path.LastIndexOf(']') : path.IndexOf(']', i);
                if (i < start) i = path.Length;
                var inner = path[start..i];
                i++; // skip ']'
                if (!isGamePath && int.TryParse(inner, out int idx))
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

    private static string RelativePath(string basePath, string fullPath) => Path.GetRelativePath(basePath, fullPath).Replace('\\', '/');
}

/// <summary>What a <see cref="JsonFieldChange"/> does at its JSON path, by its <see cref="JsonFieldChange.ChangeType"/>.</summary>
internal static class JsonChangeTypes
{
    /// <summary>Moves a redirect to another game path.</summary>
    public const string PathKey = "path_key";

    /// <summary>Adds a redirect at another game path, and leaves it at its own.</summary>
    public const string PathKeyCopy = "path_key_copy";

    public const string PathKeyRemove = "path_key_remove";

    /// <summary>Names another file for a redirect to load.</summary>
    public const string PathValue = "path_value";

    /// <summary>Replaces the old text wherever it stands in any other value.</summary>
    public const string PathString = "path_string";

    public const string NumericId = "numeric_id";

    /// <summary>An ID the mod writes as text, which it stays.</summary>
    public const string NumericIdString = "numeric_id_string";

    /// <summary>Adds redirects to files.</summary>
    public const string DependencyFiles = "dependency_files";

    /// <summary>Adds redirects to other game paths.</summary>
    public const string DependencySwaps = "dependency_swaps";

    public const string ManipulationInsert = "manipulation_insert";

    /// <summary>Gives the converted item's new files an option of their own.</summary>
    public const string ConvertedOption = "converted_option";
}
