using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

/// <summary>
/// A new mod holding only a converted hair, face, tail or ear: a copy of its mod, converted in
/// place, with everything else taken out again.
/// </summary>
public static class CustomizationOutput
{
    /// <summary>
    /// Keeps only what loads the converted customization in the mod at <paramref name="directory"/>:
    /// the redirects of <paramref name="keys"/> (the game paths the conversion wrote) and of what
    /// their files load in turn, the metadata about <paramref name="target"/> itself, the groups
    /// and options still holding any of it, and the files those redirects load. Everything else
    /// is removed, a redirect that leads out of the mod folder included.
    /// <paramref name="game"/> reads the game's files, which swaps load.
    /// </summary>
    public static void KeepOnly(string directory, IReadOnlyCollection<string> keys, CustomizationPathEndpoint target,
        Action<string>? log = null, Func<string, byte[]?>? game = null)
    {
        var mod = PenumbraMod.Load(directory);
        var before = mod.Clone();
        var loads = new FileReferences(directory, game);
        var kept = WithDependencies(loads, mod, keys.Concat(ExtraSkeletonKeys(mod, target)).ToList());
        var removed = 0;
        foreach (var container in mod.Containers)
        {
            foreach (var (key, local) in container.FileEntries().ToList())
                if (kept.Contains(GamePath.Normalize(key)) && loads.Find(local) == null)
                {
                    container.Files!.Remove(key);
                    log?.Invoke($"Left out {key} of {container.Label}: its file, {local}, is outside the mod folder.");
                }
            removed += Filter(container.Files, kept);
            removed += Filter(container.FileSwaps, kept);
            if (container.Manipulations is { } manipulations)
                foreach (var manipulation in manipulations.ToList())
                    if (manipulation is not JsonObject obj || !IsAbout(obj, target))
                    {
                        manipulations.Remove(manipulation);
                        removed++;
                    }
            if ((container.Files?.Count ?? 1) == 0) container.Node.Remove("Files");
            if ((container.FileSwaps?.Count ?? 1) == 0) container.Node.Remove("FileSwaps");
            if ((container.Manipulations?.Count ?? 1) == 0) container.Node.Remove("Manipulations");
        }
        ModGroupPruning.Prune(mod, before, group => log?.Invoke($"Left out group '{group.Name}': nothing of the conversion is in it."),
            droppedOption: option => log?.Invoke($"Left out option '{option.Label}': nothing of the conversion is in it."));
        mod.Save(directory);
        log?.Invoke($"Left out {removed} redirect(s) and manipulation(s) that are not part of the conversion.");

        // The files the remaining redirects load, and the definition, are all the new mod holds.
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in PenumbraMod.DefinitionFiles(directory)) used.Add(Path.GetFullPath(file));
        foreach (var container in mod.Containers)
        foreach (var (_, local) in container.FileEntries())
            used.Add(Path.GetFullPath(PathSafety.ResolveRelative(directory, GamePath.ToLocal(local))));
        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToList())
        {
            if (used.Contains(Path.GetFullPath(file))) continue;
            File.Delete(file);
            deleted++;
        }
        foreach (var folder in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        if (deleted > 0) log?.Invoke($"Left out {deleted} file(s) nothing in the new mod loads.");
    }

    /// <summary>
    /// What the files of a mod folder load, each found and read once: for asking about several mods
    /// made of the same files, as every option of a big mod is. A swap loads what
    /// <paramref name="game"/> has at its path, whatever the mod has there.
    /// </summary>
    internal sealed class FileReferences(string directory, Func<string, byte[]?>? game)
    {
        private readonly Dictionary<string, string?> _paths = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyList<string>> _references = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The full path of a file as a container names it, or null for one outside the mod folder.</summary>
        public string? Find(string local)
        {
            if (_paths.TryGetValue(local, out var full)) return full;
            try { full = PathSafety.ResolveRelative(directory, GamePath.ToLocal(local)); }
            catch (InvalidDataException) { full = null; }
            return _paths[local] = full;
        }

        /// <summary>The game paths and short material names a file holds, none for one that is missing or loads nothing.</summary>
        public IReadOnlyList<string> Of(string file) => Read(file, () => File.Exists(file) ? File.ReadAllBytes(file) : null);

        /// <summary>The same for the game's own file.</summary>
        public IReadOnlyList<string> OfGame(string path) => Read(path, () => game?.Invoke(path));

        private IReadOnlyList<string> Read(string file, Func<byte[]?> bytes)
        {
            if (_references.TryGetValue(file, out var references)) return references;
            return _references[file] = StructuredPathRewriter.HoldsPaths(file) && bytes() is { } content
                ? StructuredPathRewriter.Read(file, content).Select(GamePath.Normalize).Distinct(StringComparer.Ordinal).ToList()
                : [];
        }
    }

    /// <summary>
    /// <paramref name="keys"/> and every redirect of the mod they load in turn. A file the
    /// conversion did not have to change stays where it is: a shared material keeps loading its
    /// textures from the source's paths, in every option that supplies them. A model's short
    /// material name (/mt_….mtrl) matches the redirects ending in it, unless one of them is kept
    /// already: that is the model's own, and the others are of items that use the same name.
    /// </summary>
    internal static HashSet<string> WithDependencies(FileReferences loads, PenumbraMod mod, IReadOnlyCollection<string> keys)
    {
        // Files as the mod names them: finding one looks at the disk, and only a few of a big mod's are ever asked for.
        var files = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var swaps = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var container in mod.Containers)
        {
            foreach (var (key, local) in container.FileEntries()) Add(files, GamePath.Normalize(key), local);
            foreach (var (key, swapped) in container.SwapEntries()) Add(swaps, GamePath.Normalize(key), GamePath.Normalize(swapped));
        }
        var paths = files.Keys.Union(swaps.Keys, StringComparer.Ordinal).ToList();

        var kept = keys.Select(GamePath.Normalize).ToHashSet(StringComparer.Ordinal);
        var pending = new Queue<string>(kept);
        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.Count > 0)
        {
            var key = pending.Dequeue();
            var references = swaps.GetValueOrDefault(key, []).SelectMany(loads.OfGame).ToList();
            foreach (var file in files.GetValueOrDefault(key, []).Select(loads.Find).OfType<string>())
                if (read.Add(file)) references.AddRange(loads.Of(file));
            foreach (var reference in references)
                if (reference.Contains('/'))
                {
                    if (Known(reference)) Keep(reference);
                }
                else
                {
                    var matches = paths.Where(p => p.EndsWith("/" + reference, StringComparison.Ordinal) && Known(p)).ToList();
                    if (!key.EndsWith(".mdl", StringComparison.Ordinal) || !matches.Exists(kept.Contains)) matches.ForEach(Keep);
                }
        }
        return kept;

        // A path whose files all lie outside the mod folder is none of the mod's.
        bool Known(string path)
            => swaps.ContainsKey(path) || files.TryGetValue(path, out var locals) && locals.Exists(local => loads.Find(local) != null);

        void Keep(string path)
        {
            if (kept.Add(path)) pending.Enqueue(path);
        }

        static void Add(Dictionary<string, List<string>> map, string key, string value)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(value);
        }
    }


    /// <summary>
    /// The mod's redirects into the extra skeletons that EST entries about <paramref name="target"/>
    /// name. The game loads those by ID, so no file references them.
    /// </summary>
    private static IEnumerable<string> ExtraSkeletonKeys(PenumbraMod mod, CustomizationPathEndpoint target)
    {
        var (folder, prefix) = target.Kind switch
        {
            AssetKind.Hair => ("hair", 'h'),
            AssetKind.Face => ("face", 'f'),
            _ => (null, ' '),
        };
        if (folder == null) return [];
        var skeletons = mod.Containers.SelectMany(c => c.ManipulationEntries())
            .Where(m => Json.StringEquals(m["Type"], "Est") && IsAbout(m, target))
            .Select(m => Json.TryGetInt(m["Manipulation"]?["Entry"], out var id) ? id : 0)
            .Where(id => id != 0)
            .Select(id => $"chara/human/c{target.GenderRace:D4}/skeleton/{folder}/{prefix}{id:D4}/")
            .ToHashSet(StringComparer.Ordinal);
        return mod.Containers
            .SelectMany(c => c.FileEntries().Select(e => e.Key).Concat(c.SwapEntries().Select(e => e.Key)))
            .Select(GamePath.Normalize)
            .Where(key => skeletons.Any(s => key.StartsWith(s, StringComparison.Ordinal)));
    }

    private static int Filter(JsonObject? redirects, HashSet<string> kept)
    {
        if (redirects == null) return 0;
        var removed = 0;
        foreach (var (key, _) in redirects.ToList())
        {
            if (kept.Contains(GamePath.Normalize(key))) continue;
            redirects.Remove(key);
            removed++;
        }
        return removed;
    }

    /// <summary>
    /// Whether a manipulation is about the converted customization itself: its extra skeleton
    /// (Est), or a shape or attribute switch (Shp, Atr) for its ID and race. Anything about other
    /// items, or every hair or face of a race, is not part of it. A second clan's face (101-104)
    /// loads the first clan's model and its extra skeleton, so that entry is written for the first
    /// clan's face; a switch is for the character's own face ID, which Penumbra compares it with.
    /// </summary>
    public static bool IsAbout(JsonObject manipulation, CustomizationPathEndpoint target)
    {
        if (manipulation["Manipulation"] is not JsonObject fields) return false;
        var slot = target.Kind switch { AssetKind.Hair => "Hair", AssetKind.Face => "Face", _ => null };
        if (slot == null || !string.Equals(Json.GetString(fields["Slot"]), slot, StringComparison.OrdinalIgnoreCase)) return false;
        var type = Json.GetString(manipulation["Type"]) ?? string.Empty;
        if (type.Equals("Est", StringComparison.OrdinalIgnoreCase))
        {
            var (race, gender) = GenderRaces.Names(target.GenderRace);
            return Json.TryGetInt(fields["SetId"], out var setId) && setId == CustomizationPaths.Owner(target).ModelId &&
                   string.Equals(Json.GetString(fields["Race"]), race, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(Json.GetString(fields["Gender"]), gender, StringComparison.OrdinalIgnoreCase);
        }
        if (type.Equals("Shp", StringComparison.OrdinalIgnoreCase) || type.Equals("Atr", StringComparison.OrdinalIgnoreCase))
            return Json.TryGetInt(fields["Id"], out var id) && id == target.ModelId &&
                   (!Json.TryGetInt(fields["GenderRaceCondition"], out var condition) || condition == 0 ||
                    condition == target.GenderRace);
        return false;
    }
}
