using System.Globalization;
using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

/// <summary>One thing both modpacks change, and which of them the merged mod takes it from.</summary>
/// <param name="What">The game path or metadata entry.</param>
/// <param name="Where">The option it lives in, e.g. "Default" or "Colour / Red".</param>
/// <param name="Kept">Display name of the modpack whose version is kept.</param>
public sealed record MergeConflict(string What, string Where, string Kept);

/// <summary>A file the merged mod needs, copied from one of the two modpacks.</summary>
public sealed record MergeCopy(string SourceDirectory, string SourceLocal, string Destination);

/// <summary>What merging two modpacks produces: a definition, the files it needs, and what overlapped.</summary>
public sealed class ModMergePlan
{
    public required PenumbraMod Result { get; init; }
    public required IReadOnlyList<MergeCopy> Copies { get; init; }
    public required IReadOnlyList<MergeConflict> Conflicts { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>Files an option points at that are not in the modpack's folder.</summary>
    public required IReadOnlyList<string> MissingFiles { get; init; }

    /// <summary>The modpack whose content gives way on a conflict.</summary>
    public required string BaseName { get; init; }

    /// <summary>The modpack whose content is kept on a conflict.</summary>
    public required string OverlayName { get; init; }

    /// <summary>Both modpacks as they were when this was planned (see <see cref="ModFingerprint.SourceState"/>).</summary>
    public required IReadOnlyList<(string Directory, string Name, string State)> Sources { get; init; }

    public int GroupsMerged { get; init; }
    public int GroupsAdded { get; init; }
    public int SharedFiles { get; init; }
    public int RenamedFiles { get; init; }
}

/// <summary>A modpack is no longer what the merge was planned from, so the plan has to be made again.</summary>
public sealed class MergeSourceChangedException(string modName)
    : IOException($"'{modName}' has changed since the merge was planned.");

/// <summary>
/// Merges two modpacks into one. Some authors split a mod across packs — a base with the
/// materials and textures, and a second pack with only upscaled models — and each is broken on
/// its own. The merged mod holds both; where they change the same thing, the pack the user put
/// on top wins everywhere:
/// <list type="bullet">
/// <item>Options of the same group (matched by name and type) are merged, same-named options
/// into one container; the rest of the options and groups are appended.</item>
/// <item>A path or metadata entry the top pack sets by default is removed from the lower pack's
/// options, which would otherwise override it, since groups outrank the default.</item>
/// <item>Groups taken from the top pack are raised above the lower pack's groups, so when an
/// option of each is on, the top pack's wins in Penumbra too. A merged group is raised with them
/// where the top pack's content in it would lose otherwise, and the options of a merged
/// multi-select group are ordered the same way (see <c>RaiseTopLayers</c>).</item>
/// </list>
/// </summary>
public static class ModMerger
{
    /// <summary>Penumbra's limit for a multi-selection group.</summary>
    private const int MaxMultiOptions = 32;

    /// <param name="baseDirectory">The modpack that gives way on a conflict.</param>
    /// <param name="overlayDirectory">The modpack that is kept on a conflict.</param>
    /// <param name="name">Display name of the merged mod.</param>
    public static ModMergePlan Plan(string baseDirectory, string overlayDirectory, string name)
    {
        if (string.Equals(PathSafety.FullPath(baseDirectory), PathSafety.FullPath(overlayDirectory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose two different modpacks.");
        return new Builder(baseDirectory, PenumbraMod.Load(baseDirectory),
            overlayDirectory, PenumbraMod.Load(overlayDirectory), name).Build();
    }

    /// <summary>
    /// Writes the merged mod into <paramref name="outputDirectory"/>, which must be empty or absent.
    /// Which files are shared, renamed or missing was decided from the modpacks as they were, so
    /// nothing is written when one of them has changed (<see cref="MergeSourceChangedException"/>).
    /// </summary>
    public static void Write(ModMergePlan plan, string outputDirectory, Action<string>? log = null)
    {
        foreach (var (directory, name, state) in plan.Sources)
            if (ModFingerprint.SourceState(directory, PenumbraMod.Load(directory)) != state)
                throw new MergeSourceChangedException(name);

        Directory.CreateDirectory(outputDirectory);
        if (Directory.EnumerateFileSystemEntries(outputDirectory).Any())
            throw new IOException($"The output directory is not empty: {outputDirectory}");

        PathSafety.ValidateNoCaseCollisions(plan.Copies.Select(c => Path.Combine(outputDirectory, c.Destination)));
        foreach (var copy in plan.Copies)
        {
            var destination = PathSafety.ResolveRelative(outputDirectory, copy.Destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            WritableFiles.Copy(PathSafety.ResolveRelative(copy.SourceDirectory, copy.SourceLocal), destination);
        }

        plan.Result.Save(outputDirectory);
        log?.Invoke($"Copied {plan.Copies.Count} file(s) and wrote the merged mod definition.");
    }

    private sealed class Builder(string baseDir, PenumbraMod baseMod, string overlayDir, PenumbraMod overlay, string name)
    {
        private readonly PenumbraMod _result = baseMod.Clone();
        private readonly List<MergeCopy> _copies = [];
        private readonly List<MergeConflict> _conflicts = [];
        private readonly List<string> _notes = [];
        private readonly List<string> _missing = [];

        /// <summary>
        /// Destination local paths taken so far, by normalized path: which pack's file fills each
        /// (<c>Directory</c> and <c>Source</c>, its place in that pack) and the place it gets in the
        /// merged mod (<c>Local</c>). The two differ for a renamed file.
        /// </summary>
        private readonly Dictionary<string, (string Directory, string Source, string Local)> _taken = new(StringComparer.Ordinal);

        /// <summary>Where each of the top pack's files ends up in the merged mod.</summary>
        private readonly Dictionary<string, string> _overlayLocals = new(StringComparer.Ordinal);

        /// <summary>The top pack's group and option IDs that had to change, old → new.</summary>
        private readonly Dictionary<string, string> _idRemap = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The same for the lower pack's: options left out for one of the top pack's. Both packs may use the same IDs.</summary>
        private readonly Dictionary<string, string> _baseIdRemap = new(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The groups and options taken from the top pack, whose conditions name its IDs.</summary>
        private readonly HashSet<JsonObject> _topNodes = [];

        /// <summary>Where each of the top pack's pages ends up in the merged mod.</summary>
        private readonly Dictionary<int, int> _pages = [];

        private string BaseName => DisplayName(baseMod, baseDir);
        private string OverlayName => DisplayName(overlay, overlayDir);

        private int _groupsMerged, _groupsAdded, _shared, _renamed;

        public ModMergePlan Build()
        {
            // Before anything is decided from the files, so a change made meanwhile is noticed too.
            var sources = new[]
            {
                (baseDir, BaseName, ModFingerprint.SourceState(baseDir, baseMod)),
                (overlayDir, OverlayName, ModFingerprint.SourceState(overlayDir, overlay)),
            };
            RegisterBaseFiles();
            CollectIds();
            MergeMeta();
            MergeDefault();
            MergeGroups();
            NoteHiddenImcEntries();
            RemapReferences();
            CopyBaseFiles();

            return new ModMergePlan
            {
                Result       = _result,
                Copies       = _copies,
                Conflicts    = _conflicts,
                Notes        = _notes,
                MissingFiles = _missing,
                BaseName     = BaseName,
                OverlayName  = OverlayName,
                Sources      = sources,
                GroupsMerged = _groupsMerged,
                GroupsAdded  = _groupsAdded,
                SharedFiles  = _shared,
                RenamedFiles = _renamed,
            };
        }

        private static string DisplayName(PenumbraMod mod, string directory)
            => mod.Name.Length > 0 ? mod.Name : Path.GetFileName(directory.TrimEnd('\\', '/'));

        // ── Files ───────────────────────────────────────────────────────────

        /// <summary>The lower pack's files keep their place; the top pack's are fitted around them.</summary>
        private void RegisterBaseFiles()
        {
            foreach (var container in _result.Containers)
            foreach (var (_, local) in container.FileEntries())
                _taken.TryAdd(GamePath.NormalizeLocal(local), (baseDir, local, local));
        }

        /// <summary>
        /// Copies the lower pack's files the merged mod still loads. Those the top pack replaced
        /// everywhere are left behind, so this runs once every entry has its final file.
        /// </summary>
        private void CopyBaseFiles()
        {
            var copies = new List<MergeCopy>();
            var missing = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var container in _result.Containers)
            foreach (var (_, local) in container.FileEntries())
            {
                var key = GamePath.NormalizeLocal(local);
                if (!seen.Add(key) || !_taken.TryGetValue(key, out var file) || file.Directory != baseDir) continue;
                if (File.Exists(Path.Combine(baseDir, GamePath.ToLocal(file.Source))))
                    copies.Add(new MergeCopy(baseDir, GamePath.ToLocal(file.Source), GamePath.ToLocal(file.Local)));
                else missing.Add($"{BaseName}: {file.Source}");
            }
            _copies.InsertRange(0, copies);
            _missing.InsertRange(0, missing);
        }

        /// <summary>
        /// Where a file of the top pack goes. The same file at the same place is shared; a
        /// different file at a place the lower pack already uses is renamed, which is safe
        /// because game files refer to each other by game path, never by their place in the mod.
        /// </summary>
        private string OverlayLocal(string local)
        {
            var key = GamePath.NormalizeLocal(local);
            if (_overlayLocals.TryGetValue(key, out var mapped)) return mapped;

            var source = Path.Combine(overlayDir, GamePath.ToLocal(local));
            if (!File.Exists(source))
            {
                _missing.Add($"{OverlayName}: {local}");
                return _overlayLocals[key] = local;
            }

            if (_taken.TryGetValue(key, out var existing))
            {
                if (SameContent(Path.Combine(existing.Directory, GamePath.ToLocal(existing.Source)), source))
                {
                    _shared++;
                    return _overlayLocals[key] = existing.Local;
                }

                var renamed = Unique(GamePath.ToLocal(local));
                // A lower pack that lists the file without shipping it has nothing to clash with; the
                // top pack's file still gets its own name, so the lower pack's entry keeps pointing at nothing.
                if (File.Exists(Path.Combine(existing.Directory, GamePath.ToLocal(existing.Source)))) _renamed++;
                // The bytes still come from the file's own place in the top pack: a file of that
                // pack that really has the new name must be compared with these, not with itself.
                _taken[GamePath.NormalizeLocal(renamed)] = (overlayDir, local, renamed);
                _copies.Add(new MergeCopy(overlayDir, GamePath.ToLocal(local), renamed));
                return _overlayLocals[key] = renamed;
            }

            _taken[key] = (overlayDir, local, local);
            _copies.Add(new MergeCopy(overlayDir, GamePath.ToLocal(local), GamePath.ToLocal(local)));
            return _overlayLocals[key] = local;
        }

        private string Unique(string local)
        {
            var directory = Path.GetDirectoryName(local) ?? string.Empty;
            var stem = Path.GetFileNameWithoutExtension(local);
            var extension = Path.GetExtension(local);
            for (var i = 2; ; i++)
            {
                var candidate = Path.Combine(directory, $"{stem}_{i}{extension}");
                if (!_taken.ContainsKey(GamePath.NormalizeLocal(candidate))) return candidate;
            }
        }

        /// <summary>One block of each of the two files being compared.</summary>
        private readonly byte[] _blockA = new byte[1 << 20], _blockB = new byte[1 << 20];

        /// <summary>Whether both files hold the same bytes, read block by block: two packs can share gigabytes.</summary>
        private bool SameContent(string a, string b)
        {
            if (!File.Exists(a)) return false;
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            using var streamA = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
            using var streamB = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
            while (true)
            {
                var readA = streamA.ReadAtLeast(_blockA, _blockA.Length, throwOnEndOfStream: false);
                var readB = streamB.ReadAtLeast(_blockB, _blockB.Length, throwOnEndOfStream: false);
                if (!_blockA.AsSpan(0, readA).SequenceEqual(_blockB.AsSpan(0, readB))) return false;
                if (readA < _blockA.Length) return true;
            }
        }

        /// <summary>A copy of one of the top pack's containers with its files pointing at their merged place.</summary>
        private JsonObject Remapped(JsonObject container)
        {
            var clone = (JsonObject)container.DeepClone();
            if (clone["Files"] is JsonObject files)
                foreach (var key in files.Select(p => p.Key).ToList())
                    if (Json.GetString(files[key]) is { Length: > 0 } local)
                        files[key] = OverlayLocal(local);
            return clone;
        }

        // ── Meta ────────────────────────────────────────────────────────────

        private void MergeMeta()
        {
            var meta = _result.Meta;
            meta["Name"] = name;
            meta["Identifier"] = Guid.NewGuid().ToString();

            var authors = new[] { Json.GetString(baseMod.Meta["Author"]), Json.GetString(overlay.Meta["Author"]) }
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (authors.Count > 0) meta["Author"] = string.Join(", ", authors);

            var baseDescription = Json.GetString(baseMod.Meta["Description"]) ?? string.Empty;
            var overlayDescription = Json.GetString(overlay.Meta["Description"]) ?? string.Empty;
            if (overlayDescription.Length > 0 && !string.Equals(baseDescription, overlayDescription, StringComparison.Ordinal))
                meta["Description"] = baseDescription.Length == 0
                    ? overlayDescription
                    : $"{baseDescription}\n\n{OverlayName}:\n{overlayDescription}";

            foreach (var list in new[] { "ModTags", "DefaultPreferredItems", "RequiredFeatures" })
                UnionArray(meta, overlay.Meta, list);
        }

        private static void UnionArray(JsonObject target, JsonObject other, string property)
        {
            if (other[property] is not JsonArray additions || additions.Count == 0) return;
            if (target[property] is not JsonArray existing)
            {
                target[property] = additions.DeepClone();
                return;
            }
            var seen = existing.Select(n => n?.ToJsonString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in additions)
                if (seen.Add(item?.ToJsonString()))
                    existing.Add(item?.DeepClone());
        }

        /// <summary>The name a pack gives one of its pages; null for the plain "Page 1".</summary>
        private static string? PageName(PenumbraMod mod, int page)
            => (mod.Meta["PageNames"] as JsonObject)?[page.ToString(CultureInfo.InvariantCulture)] is { } name ? Json.GetString(name) : null;

        private static int Page(ModGroup group) => Json.GetInt(group.Node["Page"], 0);

        /// <summary>
        /// The page a group added from the top pack goes on. A page the top pack names keeps its name: it is
        /// the lower pack's page of that name, or a page of its own where the lower pack uses that number.
        /// </summary>
        private int MergedPage(int page)
        {
            if (_pages.TryGetValue(page, out var known)) return known;
            if (PageName(overlay, page) is not { Length: > 0 } name) return _pages[page] = page;

            var basePages = NamedPages(baseMod).Concat(baseMod.Groups.Select(Page)).ToHashSet();
            foreach (var same in basePages)
                if (string.Equals(PageName(baseMod, same), name, StringComparison.OrdinalIgnoreCase))
                    return _pages[page] = same;

            var merged = basePages.Contains(page)
                ? basePages.Concat(NamedPages(overlay)).Concat(overlay.Groups.Select(Page)).Concat(_pages.Values).Max() + 1
                : page;
            if (_result.Meta["PageNames"] is not JsonObject names) _result.Meta["PageNames"] = names = new JsonObject();
            names[merged.ToString(CultureInfo.InvariantCulture)] = name;
            return _pages[page] = merged;

            static IEnumerable<int> NamedPages(PenumbraMod mod)
                => ((mod.Meta["PageNames"] as JsonObject)?.Select(p => p.Key) ?? [])
                    .Select(key => int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1)
                    .Where(number => number >= 0);
        }

        // ── Containers ──────────────────────────────────────────────────────

        private void MergeDefault()
        {
            var incoming = Remapped(overlay.Default.Node);
            MergeContainer(_result.Default, incoming);

            // Every group outranks the default, so a lower-pack option that sets what the top
            // pack sets by default would still win in game. The top pack is meant to win.
            var paths = Redirections(incoming).Select(r => r.Normalized).ToHashSet(StringComparer.Ordinal);
            var metadata = (incoming["Manipulations"] as JsonArray)?.OfType<JsonObject>()
                .Select(GearManipulations.Identity).ToHashSet(StringComparer.Ordinal) ?? [];
            if (paths.Count == 0 && metadata.Count == 0) return;

            foreach (var container in _result.Groups.SelectMany(g => g.Containers))
            {
                foreach (var (key, normalized) in Redirections(container.Node).ToList())
                {
                    if (!paths.Contains(normalized)) continue;
                    RemoveRedirection(container.Node, normalized);
                    _conflicts.Add(new MergeConflict(key, $"{container.Label} ({BaseName})", OverlayName));
                }

                if (container.Manipulations is not { } manipulations) continue;
                for (var i = manipulations.Count - 1; i >= 0; i--)
                {
                    if (manipulations[i] is not JsonObject manipulation ||
                        !metadata.Contains(GearManipulations.Identity(manipulation))) continue;
                    manipulations.RemoveAt(i);
                    _conflicts.Add(new MergeConflict(GearManipulations.Describe(manipulation),
                        $"{container.Label} ({BaseName})", OverlayName));
                }
            }
        }

        /// <summary>Adds the top pack's <paramref name="incoming"/> container to <paramref name="target"/>; it wins every overlap.</summary>
        private void MergeContainer(ModContainer target, JsonObject incoming)
        {
            var where = target.Label;
            foreach (var (key, _) in Content(incoming)) _fromTop.Add((target.Node, key));
            foreach (var property in new[] { "Files", "FileSwaps" })
            {
                if (incoming[property] is not JsonObject entries) continue;
                foreach (var (key, value) in entries)
                {
                    var normalized = GamePath.Normalize(key);
                    var existing = Find(target.Node, normalized);
                    if (existing is { } found)
                    {
                        if (found.Property == property && JsonNode.DeepEquals(found.Value, value)) continue;
                        RemoveRedirection(target.Node, normalized);
                        _conflicts.Add(new MergeConflict(key, where, OverlayName));
                    }

                    var destination = property == "Files" ? target.GetOrCreateFiles() : target.GetOrCreateFileSwaps();
                    destination[key] = value?.DeepClone();
                }
            }

            if (incoming["Manipulations"] is not JsonArray additions || additions.Count == 0) return;
            var manipulations = target.GetOrCreateManipulations();
            // The entries by identity, in the list's order: an identity takes a while to work out, and packs hold thousands. An
            // addition replaces the first of its identity there is by then, so each is taken out of its queue as it is replaced.
            var existingEntries = new Dictionary<string, Queue<JsonObject>>(StringComparer.Ordinal);
            var replaced = new HashSet<JsonNode?>(ReferenceEqualityComparer.Instance);
            foreach (var entry in target.ManipulationEntries()) Entries(GearManipulations.Identity(entry)).Enqueue(entry);
            foreach (var addition in additions.OfType<JsonObject>())
            {
                var same = Entries(GearManipulations.Identity(addition));
                if (same.TryPeek(out var first))
                {
                    if (JsonNode.DeepEquals(first, addition)) continue;
                    replaced.Add(same.Dequeue());
                    _conflicts.Add(new MergeConflict(GearManipulations.Describe(addition), where, OverlayName));
                }
                var clone = (JsonObject)addition.DeepClone();
                manipulations.Add(clone);
                same.Enqueue(clone);
            }
            manipulations.RemoveAll(replaced.Contains);

            Queue<JsonObject> Entries(string identity)
                => existingEntries.TryGetValue(identity, out var entries) ? entries : existingEntries[identity] = new Queue<JsonObject>();
        }

        /// <summary>Files and file swaps share one namespace: each game path resolves to one thing.</summary>
        private static IEnumerable<(string Key, string Normalized)> Redirections(JsonObject container)
        {
            foreach (var property in new[] { "Files", "FileSwaps" })
                if (container[property] is JsonObject entries)
                    foreach (var (key, _) in entries)
                        yield return (key, GamePath.Normalize(key));
        }

        private static (string Property, JsonNode? Value)? Find(JsonObject container, string normalized)
        {
            foreach (var property in new[] { "Files", "FileSwaps" })
                if (container[property] is JsonObject entries)
                    foreach (var (key, value) in entries)
                        if (GamePath.Normalize(key) == normalized)
                            return (property, value);
            return null;
        }

        private static void RemoveRedirection(JsonObject container, string normalized)
        {
            foreach (var property in new[] { "Files", "FileSwaps" })
                if (container[property] is JsonObject entries)
                    foreach (var key in entries.Select(p => p.Key).Where(k => GamePath.Normalize(k) == normalized).ToList())
                        entries.Remove(key);
        }

        // ── Groups ──────────────────────────────────────────────────────────

        private void MergeGroups()
        {
            var baseGroups = _result.Groups.Count;
            // What the lower pack's groups change and how they rank, before merging mixes the two packs.
            var imc = ImcEntries(_result).Concat(ImcEntries(overlay)).ToList();
            var layers = _result.Groups
                .Select(g => new Layer(g.Name, g.Node, g.Index) { LowerRank = Rank(g.Node, g.Index), Held = Combined(Content(g, imc)) }).ToList();

            foreach (var group in overlay.Groups)
            {
                var match = _result.Groups.Take(baseGroups).FirstOrDefault(g =>
                    string.Equals(g.Name, group.Name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(g.Type, group.Type, StringComparison.OrdinalIgnoreCase));
                Layer layer;
                if (match != null && TryMerge(match, group))
                {
                    _groupsMerged++;
                    var merged = _result.Groups[match.Index];
                    layer = layers[match.Index];
                    layer.Node = merged.Node;
                    if (!merged.IsImc) (layer.Held, layer.Changes) = Shares(merged.Containers.Select(c => c.Node));
                    // A merged IMC group is the top pack's.
                    else (layer.Held, layer.Changes) = ([], Combined(Content(merged, imc)));
                }
                else
                {
                    var added = Append(group);
                    layers.Add(layer = new Layer(added.Name, added.Node, added.Index) { Changes = Combined(Content(added, imc)) });
                }
                layer.TopRank ??= Rank(group.Node, group.Index);
            }

            if (baseGroups > 0 && RaiseTopLayers(layers))
                _notes.Add($"Groups from '{OverlayName}' were given a higher priority than those of '{BaseName}', " +
                           "so its options win when options of both are enabled.");
        }

        /// <summary>
        /// A group of the merged mod, or an option of a multi-select group: several can be on together, and then the highest
        /// wins. Of equal priorities the larger <paramref name="place"/> does, which is the later group or the earlier option.
        /// </summary>
        private sealed class Layer(string name, JsonObject node, int place)
        {
            public string Name { get; } = name;
            public JsonObject Node { get; set; } = node;

            /// <summary>Where it stands now.</summary>
            public (int Priority, int Place) Rank => Builder.Rank(Node, place);

            /// <summary>Where it stood in the lower pack, and in the top pack; null for a pack without it.</summary>
            public (int Priority, int Place)? LowerRank { get; init; }
            public (int Priority, int Place)? TopRank { get; set; }

            /// <summary>What it still has from the lower pack, and what the top pack changes in it (see <see cref="Combined"/>).</summary>
            public Dictionary<string, string?> Held { get; set; } = [];
            public Dictionary<string, string?> Changes { get; set; } = [];
        }

        private static (int Priority, int Place) Rank(JsonObject node, int place) => (Json.GetInt(node["Priority"], 0), place);

        /// <summary>What the top pack put into each container.</summary>
        private readonly HashSet<(JsonObject Container, string Key)> _fromTop = [];

        /// <summary>Each game path and metadata entry a container changes, and what it has there.</summary>
        private static IEnumerable<(string Key, string? Value)> Content(JsonObject container)
            => new[] { "Files", "FileSwaps" }
                .SelectMany(property => (container[property] as JsonObject)?.Select(e =>
                    (GamePath.Normalize(e.Key), (string?)$"{property} {GamePath.NormalizeLocal(Json.GetString(e.Value) ?? string.Empty)}")) ?? [])
                .Concat((container["Manipulations"] as JsonArray)?.OfType<JsonObject>()
                    .Select(m => (GearManipulations.Identity(m), (string?)m.ToJsonString())) ?? []);

        /// <summary>
        /// Every game path and metadata entry an option of <paramref name="group"/> changes; an IMC group changes the entries of
        /// <paramref name="imc"/> it covers, which can be those of every variant, to what its options make of them.
        /// </summary>
        private static IEnumerable<(string Key, string? Value)> Content(ModGroup group, IEnumerable<JsonObject> imc)
            => group.IsImc
                ? imc.Where(m => GearManipulations.ImcGroupCovers(group.Node, m)).Append(GroupImc(group)).Select(m => (GearManipulations.Identity(m), (string?)null))
                : group.Containers.SelectMany(c => Content(c.Node));

        /// <summary>What is at each path and entry; null where that differs from option to option.</summary>
        private static Dictionary<string, string?> Combined(IEnumerable<(string Key, string? Value)> content)
        {
            var combined = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (key, value) in content)
                combined[key] = !combined.TryGetValue(key, out var other) || other == value ? value : null;
            return combined;
        }

        /// <summary>What merged containers still have from the lower pack, and what the top pack put into them.</summary>
        private (Dictionary<string, string?> Lower, Dictionary<string, string?> Top) Shares(IEnumerable<JsonObject> containers)
        {
            var fromTop = containers.SelectMany(c => Content(c).Select(e => (Entry: e, Top: _fromTop.Contains((c, e.Key))))).ToLookup(e => e.Top, e => e.Entry);
            return (Combined(fromTop[false]), Combined(fromTop[true]));
        }

        /// <summary>Whether it matters which of the two wins: they have something different at one path or entry.</summary>
        private static bool Clash(Dictionary<string, string?> one, Dictionary<string, string?> other)
        {
            if (one.Count > other.Count) (one, other) = (other, one);
            return one.Any(e => other.TryGetValue(e.Key, out var value) && (value == null || value != e.Value));
        }

        /// <summary>The IMC entries a mod's options and IMC groups name.</summary>
        private static IEnumerable<JsonObject> ImcEntries(PenumbraMod mod)
            => mod.Containers.SelectMany(c => c.ManipulationEntries()).Where(m => Json.StringEquals(m["Type"], "Imc"))
                .Concat(mod.Groups.Where(g => g.IsImc).Select(GroupImc));

        private static JsonObject GroupImc(ModGroup group)
            => new() { ["Type"] = "Imc", ["Manipulation"] = group.Node["Identifier"]?.DeepClone() ?? new JsonObject() };

        /// <summary>
        /// Puts what the top pack added above what the lower pack had, in the top pack's own order. One that was merged goes along
        /// only where its place there would let something else win over what the top pack changes in it: raising it takes the
        /// lower pack's content in it along, which can change which of the lower pack's own files wins. Returns whether the
        /// priorities had to go up for that.
        /// </summary>
        private bool RaiseTopLayers(List<Layer> layers)
        {
            // What each has to be above for what the top pack changes in it to win: those whose content from the lower pack
            // would hide it, and the top pack's own that it wins over there.
            var top = layers.Where(l => l.TopRank != null).ToList();
            var hiding = top.ToDictionary(t => t, t => layers.Where(l => l != t && Clash(l.Held, t.Changes)).ToHashSet());
            var below = top.ToDictionary(t => t, t => top.Where(l => t.TopRank!.Value.CompareTo(l.TopRank!.Value) > 0 &&
                                                                     Clash(l.Changes, t.Changes)).ToHashSet());
            static bool Outranks(Layer layer, Layer other) => layer.Rank.CompareTo(other.Rank) > 0;

            var raised = top.Where(t => t.LowerRank == null).ToList();
            bool Loses(Layer layer) => hiding[layer].Concat(below[layer]).Any(l => raised.Contains(l) || Outranks(l, layer));
            while (top.Find(t => !raised.Contains(t) && Loses(t)) is { } loser) raised.Add(loser);
            if (raised.Count == 0) return false;

            var kept = layers.Except(raised).ToList();
            var offset = kept.Count == 0 ? 0 : Math.Max(0, kept.Max(l => l.Rank.Priority) + 1 - raised.Min(l => l.TopRank!.Value.Priority));
            var last = (Priority: int.MinValue, Place: int.MinValue);
            foreach (var layer in LowestFirst(raised, hiding, below))
            {
                // Of equal priorities the place decides, and one that was merged has the lower pack's.
                var priority = Math.Max(layer.TopRank!.Value.Priority + offset, layer.Rank.Place > last.Place ? last.Priority : last.Priority + 1);
                layer.Node["Priority"] = priority;
                last = layer.Rank;
            }

            // One that wins over nothing more than it would where the lower pack had it goes back there.
            bool Idles(Layer layer) => layer.LowerRank is { } was && layer.Rank.CompareTo(was) > 0 &&
                !hiding[layer].Concat(below[layer]).Any(l => Outranks(layer, l) && l.Rank.CompareTo(was) > 0);
            while (raised.Find(Idles) is { } idle) idle.Node["Priority"] = idle.LowerRank!.Value.Priority;

            static string Names(IEnumerable<Layer> named) => string.Join(", ", named.Select(l => $"'{l.Name}'"));
            foreach (var layer in raised)
            {
                var winning = hiding[layer].Union(below[layer]).Where(l => Outranks(l, layer)).ToList();
                if (winning.Count > 0)
                    _notes.Add($"Where both change the same file, '{layer.Name}' loses to {Names(winning)}, the other way " +
                               $"round from '{OverlayName}' alone: no order in the merged mod suits every file they share.");

                // Where raising turned two of the lower pack's own around, over a file both still have.
                var passed = layers.Where(l => layer.LowerRank is { } was && l.LowerRank is { } above && above.CompareTo(was) > 0 &&
                                               Outranks(layer, l) && Clash(l.Held, layer.Held)).ToList();
                if (passed.Count > 0)
                    _notes.Add($"'{layer.Name}' now wins over {Names(passed)} where both change the same " +
                               $"file, the other way round from '{BaseName}', so that what '{OverlayName}' changes in it wins.");
            }
            return offset > 0;
        }

        /// <summary>
        /// The layers in the order they go above each other, by rank where nothing decides it. Where some have to be above
        /// each other in a circle, what the top pack changes stays above the lower pack's content before its own order counts.
        /// </summary>
        private static IEnumerable<Layer> LowestFirst(List<Layer> layers, Dictionary<Layer, HashSet<Layer>> hiding, Dictionary<Layer, HashSet<Layer>> below)
        {
            var left = layers.OrderBy(l => l.TopRank).ToList();
            while (left.Count > 0)
            {
                var among = left;
                bool Free(Layer layer, Dictionary<Layer, HashSet<Layer>> under) => !among.Exists(under[layer].Contains);
                var next = left.Find(l => Free(l, hiding) && Free(l, below));
                if (next == null)
                {
                    // Every one left has to be above another. Those with the fewest under them, however far down, are a circle.
                    among = left.Select(Under).MinBy(u => u.Count)!;
                    next = among.Find(l => Free(l, hiding)) ?? among[0];
                }
                left.Remove(next);
                yield return next;
            }

            List<Layer> Under(Layer layer)
            {
                var found = new HashSet<Layer>();
                var pending = new Queue<Layer>([layer]);
                while (pending.TryDequeue(out var at))
                    foreach (var other in left.Where(l => hiding[at].Contains(l) || below[at].Contains(l)))
                        if (found.Add(other)) pending.Enqueue(other);
                return left.Where(found.Contains).ToList();
            }
        }

        private bool TryMerge(ModGroup target, ModGroup group)
        {
            if (group.IsImc) return TryMergeImc(target, group);
            if (group.IsCombining) return TryMergeCombining(target, group);

            var options = target.Options.ToList();
            var incoming = group.Options.ToList();
            var unmatched = incoming.Count(o => FindOption(options, o) == null);
            if (group.IsMulti && options.Count + unmatched > MaxMultiOptions)
            {
                _notes.Add($"'{group.Name}' could not be merged: together the two would have more than " +
                           $"{MaxMultiOptions} options, so the one from '{OverlayName}' was added as its own group.");
                return false;
            }

            // In a multi-select group several options are on at once, so what the top pack adds and
            // changes goes above the lower pack's to win where both are on, and the added ones it
            // starts with on start on here too.
            var isMulti = group.IsMulti;
            Layer OptionLayer(JsonObject option, int index, (int, int)? lowerRank)
                => new($"{target.Name} / {Json.GetString(option["Name"])}", option, -index) { LowerRank = lowerRank };
            var layers = options.Select((o, i) => OptionLayer(o, i, Rank(o, -i))).ToList();
            Json.TryGetULong(target.Node["DefaultSettings"], out var defaults);
            Json.TryGetULong(group.Node["DefaultSettings"], out var incomingDefaults);
            var mergedDefaults = defaults;

            if (target.Node["Options"] is not JsonArray array) target.Node["Options"] = array = [];
            for (var i = 0; i < incoming.Count; i++)
            {
                var option = incoming[i];
                Layer layer;
                if (FindOption(options, option) is { } existing)
                {
                    var index = options.IndexOf(existing);
                    MergeContainer(target.Containers[index], Remapped(option));
                    MapId(option, existing);
                    layer = layers[index];
                }
                else
                {
                    var clone = Remapped(option);
                    FreshId(clone);
                    if (isMulti && i < 64 && (incomingDefaults >> i & 1) != 0) mergedDefaults |= 1UL << array.Count;
                    foreach (var (key, _) in Content(clone)) _fromTop.Add((clone, key));
                    layers.Add(layer = OptionLayer(clone, array.Count, null));
                    array.Add(clone);
                    _topNodes.Add(clone);
                }
                layer.TopRank ??= Rank(option, -i);
            }

            if (isMulti)
            {
                foreach (var layer in layers) (layer.Held, layer.Changes) = Shares([layer.Node]);
                RaiseTopLayers(layers);
            }
            if (mergedDefaults != defaults) target.Node["DefaultSettings"] = mergedDefaults;
            MapId(group.Node, target.Node);
            Rebuild(target);
            _notes.Add($"Merged the '{group.Name}' options of both modpacks.");
            return true;
        }

        private bool TryMergeImc(ModGroup target, ModGroup group)
        {
            if (!JsonNode.DeepEquals(target.Node["Identifier"], group.Node["Identifier"])) return false;
            if (JsonNode.DeepEquals(target.Node, group.Node)) return true;
            if (IsSet(target.Node, "AllVariants") && !IsSet(group.Node, "AllVariants"))
            {
                // Merged, the other variants would lose their options; on its own, the top pack's wins for its variant.
                _notes.Add($"'{group.Name}' is for every variant of the item in '{BaseName}' and for only one in '{OverlayName}', " +
                           $"so the one from '{OverlayName}' was added as its own group. It decides that variant, and the one from " +
                           $"'{BaseName}' the others.");
                return false;
            }

            // The top pack's attributes win, under the lower pack's IDs: those are what the lower
            // pack's conditions refer to, and references to the top pack's are mapped onto them.
            var clone = (JsonObject)group.Node.DeepClone();
            TakeId(clone, target.Node);
            // It stays on the lower pack's page, as every merged group does.
            if (target.Node["Page"] is { } page) clone["Page"] = page.DeepClone();
            else clone.Remove("Page");
            var options = (clone["Options"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            // Options pair by name, as in every other group, so a reordered or missing option does
            // not hand its ID to another one, then by the attributes they switch.
            var unmatched = target.Options.ToList();
            var pairs = new JsonObject?[options.Count];
            foreach (var find in new Func<JsonObject, JsonObject?>[]
                     {
                         o => FindOption(unmatched, o),
                         o => unmatched.Find(u => IsSet(o, "IsDisableSubMod")
                             ? IsSet(u, "IsDisableSubMod")
                             : ImcMask(o) != 0 && ImcMask(o) == ImcMask(u) && !IsSet(u, "IsDisableSubMod")),
                     })
                for (var i = 0; i < options.Count; i++)
                    if (pairs[i] == null && (pairs[i] = find(options[i])) is { } pair)
                        unmatched.Remove(pair);
            for (var i = 0; i < options.Count; i++)
            {
                TakeId(options[i], pairs[i]);
                _topNodes.Add(options[i]);
            }
            KeepImcOptions(group.Name, clone, options, unmatched);

            _result.Groups[target.Index] = new ModGroup(clone, target.Index);
            _topNodes.Add(clone);
            _conflicts.Add(new MergeConflict($"IMC attributes of '{group.Name}'", group.Name, OverlayName));
            return true;
        }

        /// <summary>
        /// Adds the lower pack's IMC options the top pack has no counterpart for to the merged group. Penumbra drops an
        /// option that switches an attribute another one does, or a second one that disables the group, and refuses the
        /// whole mod when a condition names it, so such an option is left out here and its references go to that other one.
        /// </summary>
        private void KeepImcOptions(string name, JsonObject merged, List<JsonObject> options, List<JsonObject> unmatched)
        {
            var kept = 0;
            var leftOut = new List<string>();
            foreach (var option in unmatched)
            {
                var other = options.Find(o => IsSet(o, "IsDisableSubMod") && IsSet(option, "IsDisableSubMod") ||
                                              (ImcMask(o) & ImcMask(option)) != 0);
                if (other == null)
                {
                    var clone = (JsonObject)option.DeepClone();
                    if (merged["Options"] is not JsonArray array) merged["Options"] = array = [];
                    array.Add(clone);
                    options.Add(clone);
                    kept++;
                    continue;
                }
                leftOut.Add($"'{Json.GetString(option["Name"])}'");
                if (Json.GetString(option["Id"]) is not { } id) continue;
                // The option left out no longer needs its ID.
                if (Json.GetString(other["Id"]) is { } otherId) _baseIdRemap[id] = otherId;
                else other["Id"] = id;
            }
            if (kept > 0)
                _notes.Add($"The '{name}' IMC options only '{BaseName}' has were kept in the merged group.");
            if (leftOut.Count > 0)
                _notes.Add($"'{name}' lost {string.Join(", ", leftOut)} of '{BaseName}': options of '{OverlayName}' switch the same " +
                           "attributes, and Penumbra allows only one for each.");
        }

        private static int ImcMask(JsonObject option) => Json.GetInt(option["AttributeMask"], 0) & 0x3FF;

        private static bool IsSet(JsonObject node, string property) => Json.TryGetBool(node[property], out var value) && value;

        /// <summary>
        /// Notes the lower pack's IMC groups that decide an entry the top pack sets by default. A group wins over the
        /// default, and taking the group away would take its options, so this can only be said.
        /// </summary>
        private void NoteHiddenImcEntries()
        {
            var entries = overlay.Default.ManipulationEntries()
                .Where(m => Json.StringEquals(m["Type"], "Imc") &&
                            !overlay.Groups.Any(g => g.IsImc && GearManipulations.ImcGroupCovers(g.Node, m))).ToList();
            foreach (var group in _result.Groups.Where(g => g.IsImc && !_topNodes.Contains(g.Node)))
            {
                var entry = ImcEntry.FromJson(group.Node["DefaultEntry"]);
                var variants = entries.Where(m => GearManipulations.ImcGroupCovers(group.Node, m) &&
                                                  ImcEntry.FromJson(m["Manipulation"]!["Entry"]) != entry)
                    .Select(m => Json.GetInt(m["Manipulation"]!["Variant"], 0)).Distinct().Order().ToList();
                if (variants.Count > 0)
                    _notes.Add($"'{group.Name}' from '{BaseName}' decides the item's look (IMC entry) for variant {string.Join(", ", variants)}, " +
                               $"which '{OverlayName}' sets differently by default: in Penumbra a group wins over the default.");
            }
        }

        private bool TryMergeCombining(ModGroup target, ModGroup group)
        {
            var names = target.Options.Select(o => Json.GetString(o["Name"]) ?? string.Empty).ToList();
            var incoming = group.Options.Select(o => Json.GetString(o["Name"]) ?? string.Empty).ToList();
            if (!names.SequenceEqual(incoming, StringComparer.OrdinalIgnoreCase) ||
                target.Containers.Count != group.Containers.Count)
            {
                _notes.Add($"'{group.Name}' combines different options in each modpack, so the one from " +
                           $"'{OverlayName}' was added as its own group.");
                return false;
            }

            for (var i = 0; i < group.Containers.Count; i++)
                MergeContainer(target.Containers[i], Remapped(group.Containers[i].Node));
            MapId(group.Node, target.Node);
            foreach (var (option, existing) in group.Options.Zip(target.Options)) MapId(option, existing);
            _notes.Add($"Merged the '{group.Name}' combinations of both modpacks.");
            return true;
        }

        private static JsonObject? FindOption(IEnumerable<JsonObject> options, JsonObject option)
        {
            var name = Json.GetString(option["Name"]) ?? string.Empty;
            return options.FirstOrDefault(o => string.Equals(Json.GetString(o["Name"]), name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Adds one of the top pack's groups as it is, with its files moved to their merged place, and returns the added one.</summary>
        private ModGroup Append(ModGroup group)
        {
            var node = (JsonObject)group.Node.DeepClone();
            var containers = group.IsCombining ? node["Containers"] as JsonArray
                : group.IsImc ? null
                : node["Options"] as JsonArray;
            if (containers != null)
                for (var i = 0; i < containers.Count; i++)
                    if (containers[i] is JsonObject container)
                        containers[i] = Remapped(container);

            var groupName = group.Name;
            if (_result.Groups.Any(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase)))
            {
                groupName = UniqueGroupName($"{group.Name} ({OverlayName})");
                node["Name"] = groupName;
                _notes.Add($"'{group.Name}' from '{OverlayName}' was added as '{groupName}', since '{BaseName}' " +
                           "has a different group of that name.");
            }

            // Penumbra shows a group with a parent below that parent, whatever its page.
            if (Json.GetString(node["ParentSetting"]) == null && MergedPage(Page(group)) is var page && page != Page(group))
                node["Page"] = page;

            FreshId(node);
            _topNodes.Add(node);
            if (node["Options"] is JsonArray options)
                foreach (var option in options.OfType<JsonObject>())
                {
                    FreshId(option);
                    _topNodes.Add(option);
                }

            var added = new ModGroup(node, _result.Groups.Count);
            _result.Groups.Add(added);
            _groupsAdded++;
            return added;
        }

        private string UniqueGroupName(string candidate)
        {
            var result = candidate;
            for (var i = 2; _result.Groups.Any(g => string.Equals(g.Name, result, StringComparison.OrdinalIgnoreCase)); i++)
                result = $"{candidate} {i}";
            return result;
        }

        private void Rebuild(ModGroup group) => _result.Groups[group.Index] = new ModGroup(group.Node, group.Index);

        // ── IDs ─────────────────────────────────────────────────────────────
        // Groups and options carry GUIDs that conditions and parent links refer to. Two packs
        // cut from the same mod share them, so an appended copy may need new ones, and whatever
        // referred to a merged option must now refer to the option it was merged into.

        private void CollectIds()
        {
            foreach (var group in _result.Groups)
            {
                if (Json.GetString(group.Node["Id"]) is { } id) _ids.Add(id);
                foreach (var option in group.Options)
                    if (Json.GetString(option["Id"]) is { } optionId) _ids.Add(optionId);
            }
        }

        private void FreshId(JsonObject node)
        {
            if (Json.GetString(node["Id"]) is not { } id) return;
            if (_ids.Add(id)) return;
            var fresh = Guid.NewGuid().ToString();
            _idRemap[id] = fresh;
            node["Id"] = fresh;
            _ids.Add(fresh);
        }

        /// <summary>Points references to the top pack's <paramref name="from"/> at the lower pack's <paramref name="to"/>, which gets an ID when it has none.</summary>
        private void MapId(JsonObject from, JsonObject to)
        {
            if (Json.GetString(from["Id"]) is not { } source) return;
            if (Json.GetString(to["Id"]) is not { } target)
            {
                to["Id"] = source;
                FreshId(to);
                return;
            }
            if (!string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) _idRemap[source] = target;
        }

        /// <summary>Gives a copy of a group or option of the top pack the ID of the lower pack's it replaces, or one nothing else has.</summary>
        private void TakeId(JsonObject copy, JsonObject? replaced)
        {
            if (Json.GetString(replaced?["Id"]) is not { } id)
            {
                FreshId(copy);
                return;
            }
            if (Json.GetString(copy["Id"]) is { } own && !string.Equals(own, id, StringComparison.OrdinalIgnoreCase)) _idRemap[own] = id;
            copy["Id"] = id;
        }

        private void RemapReferences()
        {
            foreach (var node in _result.Groups.SelectMany(g => g.Options.Prepend(g.Node)))
            {
                var ids = _topNodes.Contains(node) ? _idRemap : _baseIdRemap;
                if (ids.Count == 0) continue;
                Remap(node["ParentSetting"], v => node["ParentSetting"] = v, ids);
                RemapTree(node["Condition"], ids);
            }
        }

        private static void RemapTree(JsonNode? node, Dictionary<string, string> ids)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var key in obj.Select(p => p.Key).ToList())
                    {
                        if (obj[key] is JsonValue) Remap(obj[key], v => obj[key] = v, ids);
                        else RemapTree(obj[key], ids);
                    }
                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        var index = i;
                        if (array[i] is JsonValue) Remap(array[i], v => array[index] = v, ids);
                        else RemapTree(array[i], ids);
                    }
                    break;
            }
        }

        private static void Remap(JsonNode? value, Action<string> set, Dictionary<string, string> ids)
        {
            if (Json.GetString(value) is { } text && ids.TryGetValue(text, out var mapped)) set(mapped);
        }
    }
}
