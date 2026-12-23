using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

internal sealed partial class CustomizationPlanner
{
    /// <param name="moves">Whether the conversion moves a path (see <see cref="CustomizationPaths.Moves"/>).</param>
    private static HashSet<string> DiscoverAssets(string root,
        IReadOnlyDictionary<string, string> mappings, IReadOnlyList<(string GamePath, string Local)> optionFiles,
        Func<string, bool> moves, PlanReads reads, ICollection<string> missing)
    {
        var assets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        foreach (var (gamePath, localPath) in mappings)
            if (Moves(gamePath)) Add(localPath);
        // Another option may redirect the same game path to a file of its own.
        foreach (var (gamePath, localPath) in optionFiles)
            if (Moves(gamePath) && File.Exists(localPath)) Add(localPath);

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (Moves(file)) Add(file);
            if (!StructuredPathRewriter.HoldsPaths(file)) continue;
            if (reads.Of(file).Any(Moves)) Add(file);
        }

        while (queue.Count > 0)
        {
            var file = queue.Dequeue();
            if (!StructuredPathRewriter.HoldsPaths(file)) continue;
            foreach (var dependency in reads.Of(file))
                foreach (var local in ResolveMappedDependencies(mappings, dependency)) Add(local);
        }
        return assets;

        void Add(string path)
        {
            var full = Path.GetFullPath(path);
            if (assets.Contains(full)) return;
            PathSafety.EnsureContained(root, full);
            // A game path the mod redirects to a file it does not have is said, not a reason to refuse the plan.
            if (!File.Exists(full)) { missing.Add(full); return; }
            assets.Add(full);
            queue.Enqueue(full);
        }

        bool Moves(string path) => moves(path);
    }

    /// <summary>
    /// What planning reads of a mod folder over and over, looked at once: where its redirects lead, and the
    /// resource paths inside each structured file. Discovery scans the whole folder for those, and the assets
    /// it finds are asked again for their dependencies and again for the paths to rewrite. One instance
    /// serves one plan, or the plans of one run: nothing is written before they are all made.
    /// </summary>
    internal sealed class PlanReads(string modDirectory)
    {
        private readonly Dictionary<string, IReadOnlyList<string>> _paths = new(StringComparer.OrdinalIgnoreCase);

        public ModFolder Folder { get; } = new(Path.GetFullPath(modDirectory));

        /// <summary>The resource paths inside a structured file.</summary>
        public IReadOnlyList<string> Of(string file)
        {
            if (!_paths.TryGetValue(file, out var paths))
                _paths[file] = paths = StructuredPathRewriter.Read(file, File.ReadAllBytes(file));
            return paths;
        }
    }

    private static IEnumerable<string> ResolveMappedDependencies(
        IReadOnlyDictionary<string, string> mappings, string dependency)
    {
        var normalized = Normalize(dependency);
        if (mappings.TryGetValue(normalized, out var exact)) yield return exact;

        // MDL material references are usually short names (/mt_....mtrl), while
        // Penumbra Files keys contain the complete game path. TexTools resolves
        // those names against the model root; matching the path suffix gives us
        // the same dependency edge without assuming that local filenames mirror it.
        var suffix = "/" + normalized.TrimStart('/');
        foreach (var (gamePath, local) in mappings)
            if (!gamePath.Equals(normalized, StringComparison.OrdinalIgnoreCase) &&
                gamePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                yield return local;
    }

    private static ModResourceIndex ReadResources(ModFolder folder)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var swaps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var estOverrides = new Dictionary<EstOverrideKey, ushort>();
        // Every container lives in meta.json; other JSON files inside option folders are not data.
        foreach (var jsonFile in PenumbraMod.DefinitionFiles(folder.Root).Where(File.Exists))
        {
            JsonNode? node;
            try { node = CustomizationExecutor.ParseJson(File.ReadAllText(jsonFile)); } catch { continue; }
            Walk(node);
        }
        return new ModResourceIndex(files, swaps, estOverrides);

        void Walk(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                if (obj["Files"] is JsonObject filesObject)
                    foreach (var (gamePath, value) in filesObject)
                    {
                        if (value is not JsonValue v || !v.TryGetValue<string>(out var local) || Path.IsPathRooted(local)) continue;
                        try { files[Normalize(gamePath)] = folder.Resolve(local.Replace('/', Path.DirectorySeparatorChar)); }
                        catch (InvalidDataException) { /* a path outside the mod folder is no file of the mod's */ }
                    }
                if (obj["FileSwaps"] is JsonObject fileSwaps)
                    foreach (var (gamePath, value) in fileSwaps)
                        if (value is JsonValue v && v.TryGetValue<string>(out var target))
                            swaps[Normalize(gamePath)] = Normalize(target);
                if (string.Equals(Json.GetString(obj["Type"]), "Est", StringComparison.OrdinalIgnoreCase) &&
                    obj["Manipulation"] is JsonObject est)
                    AddEstOverride(est);
                foreach (var (_, child) in obj) Walk(child);
            }
            else if (node is JsonArray array)
                foreach (var child in array) Walk(child);
        }

        void AddEstOverride(JsonObject est)
        {
            if (!Json.TryGetInt(est["SetId"], out var setId) || setId is < 0 or > ushort.MaxValue ||
                !Json.TryGetInt(est["Entry"], out var skeletonId) || skeletonId is < 0 or > ushort.MaxValue ||
                !TryEstKind(Json.GetString(est["Slot"]), out var kind) ||
                !GenderRaces.TryParse(Json.GetString(est["Race"]), Json.GetString(est["Gender"]), out var race))
                return;
            estOverrides[new EstOverrideKey(kind, race, (ushort)setId)] = (ushort)skeletonId;
        }
    }

    private static bool TryEstKind(string? slot, out AssetKind kind)
    {
        if (string.Equals(slot, "Hair", StringComparison.OrdinalIgnoreCase))
        {
            kind = AssetKind.Hair;
            return true;
        }
        if (string.Equals(slot, "Face", StringComparison.OrdinalIgnoreCase))
        {
            kind = AssetKind.Face;
            return true;
        }
        kind = default;
        return false;
    }
}
