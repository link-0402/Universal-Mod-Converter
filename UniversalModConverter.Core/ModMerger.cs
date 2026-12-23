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
public static partial class ModMerger
{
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

    private sealed partial class Builder(string baseDir, PenumbraMod baseMod, string overlayDir, PenumbraMod overlay, string name)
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

        /// <summary>The groups and options taken from the top pack, whose conditions name its IDs.</summary>
        private readonly HashSet<JsonObject> _topNodes = [];

        /// <summary>Where each of the top pack's pages ends up in the merged mod.</summary>
        private readonly Dictionary<int, int> _pages = [];

        /// <summary>What the top pack put into each container.</summary>
        private readonly HashSet<(JsonObject Container, string Key)> _fromTop = [];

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

            // Every group outranks the default, so a lower-pack option that sets what the top pack sets by
            // default would still win in game. The top pack is meant to win; the same entry in both is no conflict.
            var paths = new Dictionary<string, Redirection>(StringComparer.Ordinal);
            foreach (var redirection in Redirections(incoming)) paths[redirection.Path] = redirection;
            var metadata = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var entry in (incoming["Manipulations"] as JsonArray)?.OfType<JsonObject>() ?? [])
                metadata[GearManipulations.Identity(entry)] = entry;
            if (paths.Count == 0 && metadata.Count == 0) return;

            foreach (var container in _result.Groups.SelectMany(g => g.Containers))
            {
                foreach (var redirection in Redirections(container.Node).ToList())
                {
                    if (!paths.TryGetValue(redirection.Path, out var kept)) continue;
                    RemoveRedirection(container.Node, redirection.Path);
                    if (kept.Property == redirection.Property && JsonNode.DeepEquals(kept.Value, redirection.Value)) continue;
                    _conflicts.Add(new MergeConflict(redirection.Key, $"{container.Label} ({BaseName})", OverlayName));
                }

                if (container.Manipulations is not { } manipulations) continue;
                for (var i = manipulations.Count - 1; i >= 0; i--)
                {
                    if (manipulations[i] is not JsonObject manipulation ||
                        !metadata.TryGetValue(GearManipulations.Identity(manipulation), out var kept)) continue;
                    manipulations.RemoveAt(i);
                    if (JsonNode.DeepEquals(kept, manipulation)) continue;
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

        /// <summary>What a container loads at a game path (<paramref name="Path"/>, normalized): a file, or by <paramref name="Property"/> a swap.</summary>
        private readonly record struct Redirection(string Property, string Key, string Path, JsonNode? Value);

        /// <summary>Files and file swaps share one namespace: each game path resolves to one thing.</summary>
        private static IEnumerable<Redirection> Redirections(JsonObject container)
        {
            foreach (var property in new[] { "Files", "FileSwaps" })
                if (container[property] is JsonObject entries)
                    foreach (var (key, value) in entries)
                        yield return new Redirection(property, key, GamePath.Normalize(key), value);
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
    }
}
