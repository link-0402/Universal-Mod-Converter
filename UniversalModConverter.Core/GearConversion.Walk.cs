using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UniversalModConverter.Core;

public sealed partial class GearConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>Material paths a model of the source loads (the rest are retextures of its own models).</summary>
        private readonly HashSet<string> _modelMaterials = new(StringComparer.Ordinal);

        private readonly HashSet<string> _visited = new(StringComparer.Ordinal);
        private readonly Queue<string> _queue = new();

        /// <summary>Material file name → material folders (vNNNN) the mod supplies under the source root.</summary>
        private readonly Dictionary<string, SortedSet<int>> _materialFolders = new(StringComparer.Ordinal);

        // ── Indexing ────────────────────────────────────────────────────────

        private void IndexContainers()
        {
            foreach (var container in _mod.Containers)
            {
                foreach (var (key, local) in container.FileEntries())
                {
                    string full;
                    try
                    {
                        full = _context.Folder.Resolve(GamePath.ToLocal(local));
                    }
                    catch (Exception ex)
                    {
                        Warn("unsafe_local_path", $"{container.Label}: '{local}' is not a valid mod-local path ({ex.Message}).");
                        continue;
                    }

                    // Penumbra ignores redirects to missing files and the game loads vanilla,
                    // so such entries do not provide anything and are left untouched.
                    if (!File.Exists(full))
                    {
                        Warn("missing_local_file", $"{container.Label}: {local} (for {key}) does not exist and is ignored.");
                        continue;
                    }

                    var path = GamePath.Normalize(key);
                    Add(_files, path, new FileProvider(container, key, local, full));
                    AddMaterialFolder(path);
                }

                foreach (var (key, target) in container.SwapEntries())
                {
                    var path = GamePath.Normalize(key);
                    Add(_swaps, path, new SwapProvider(container, key, target));
                    AddMaterialFolder(path);
                }
            }

            static void Add<T>(Dictionary<string, List<T>> index, string key, T value)
            {
                if (!index.TryGetValue(key, out var list)) index[key] = list = [];
                list.Add(value);
            }
        }

        /// <summary>Also in a race conversion, whose materials stay where they are: the item's other variants load theirs.</summary>
        private void AddMaterialFolder(string path)
        {
            if (!path.StartsWith(_srcRoot + "/material/", StringComparison.Ordinal) ||
                MaterialPathRegex().Match(path) is not { Success: true } match) return;
            if (!_materialFolders.TryGetValue(match.Groups["name"].Value, out var folders))
                _materialFolders[match.Groups["name"].Value] = folders = [];
            folders.Add(int.Parse(match.Groups["variant"].Value));
        }

        // ── Dependency walk ─────────────────────────────────────────────────

        private void SeedAndWalk()
        {
            if (_race != null)
            {
                // Only the model changes: it is the only path named for its race. Its materials and
                // textures stay where they are, loaded by both races' models, and so do the effects
                // and decals of the item's IMC entries, which every race and variant shares.
                Enqueue(RaceSourceModel);
                foreach (var entry in ItemEntries())
                {
                    if (entry.VfxId != 0) Enqueue(GamePath.Normalize(GearSlots.VfxPath(_src, entry.VfxId)));
                    if (entry.DecalId != 0) Enqueue(GamePath.Normalize(GearSlots.DecalPath(entry.DecalId)));
                }
                PlanRaceSkeletons();
                while (_queue.Count > 0) Visit(_queue.Dequeue());
                return;
            }

            foreach (var race in GenderRaces.Playable)
            {
                // Only the models the mod ships are converted. A race it has no model for keeps
                // seeing the target's own model, rather than a vanilla copy of the source's.
                var model = GamePath.Normalize(GearSlots.ModelPath(_src, race));
                if (_files.ContainsKey(model) || _swaps.ContainsKey(model))
                    Enqueue(model);
            }

            // TexTools-style catch-all: anything under the source root that carries this slot's
            // item token belongs to the item even when nothing references it.
            var slotToken = $"{_srcEp.Token}_{_src.Slot.Suffix()}";
            foreach (var path in _files.Keys.Concat(_swaps.Keys))
                if (IsOwned(path) && ContainsToken(Path.GetFileName(path), slotToken))
                    Enqueue(path);
            // A left ring has no material of its own: every one of the game's left ring models
            // loads the right ring's, so a left ring retexture is a _rir material.
            if (_src.Slot == GearSlot.LFinger)
            {
                var rightToken = $"{_srcEp.Token}_{GearSlot.RFinger.Suffix()}";
                foreach (var path in _files.Keys.Concat(_swaps.Keys))
                    if (path.StartsWith(_srcRoot + "/material/", StringComparison.Ordinal) &&
                        path.EndsWith(".mtrl", StringComparison.Ordinal) && ContainsToken(Path.GetFileName(path), rightToken))
                        Enqueue(path);
            }

            // The item's metadata loads files by ID, not by a reference in another file: the VFX
            // and decal of every look its entries give it, and the extra skeletons its EST entries
            // name. Those the mod supplies come along (a VFX colour option, say).
            if (_sourceEntry.VfxId != 0)
            {
                var vfx = GamePath.Normalize(GearSlots.VfxPath(_src, _sourceEntry.VfxId));
                if (!ProvidedIn(vfx, _mod.Default) && Game(vfx) is { } vanilla) Generate(vfx, vanilla);
                Enqueue(vfx);
            }
            foreach (var vfxId in _optionEntries.Select(e => e.VfxId).Where(id => id != 0 && id != _sourceEntry.VfxId).Distinct())
            {
                // Like an option's material folder: the game's copy only when no container supplies it.
                var vfx = GamePath.Normalize(GearSlots.VfxPath(_src, vfxId));
                if (!_files.ContainsKey(vfx) && !_swaps.ContainsKey(vfx) && !_generated.ContainsKey(vfx) &&
                    Game(vfx) is { } vanilla)
                    Generate(vfx, vanilla);
                Enqueue(vfx);
            }
            foreach (var decalId in _optionEntries.Append(_sourceEntry).Select(e => e.DecalId).Where(id => id != 0).Distinct())
                Enqueue(GamePath.Normalize(GearSlots.DecalPath(decalId)));
            foreach (var folder in ExtraSkeletonFolders())
            foreach (var path in _files.Keys.Concat(_swaps.Keys))
                if (path.StartsWith(folder, StringComparison.Ordinal))
                    Enqueue(path);

            while (_queue.Count > 0) Visit(_queue.Dequeue());
        }

        /// <summary>Every IMC entry the source item has, whatever the variant: the game's, those of the mod's options and those of its IMC groups.</summary>
        private IEnumerable<ImcEntry> ItemEntries()
            => ReadImc(_src).Values
                .Concat(_mod.Containers.SelectMany(c => c.ManipulationEntries())
                    .Select(m => GearManipulations.ImcEntryFor(m, _src, null)).OfType<ImcEntry>())
                .Concat(_mod.Groups.Where(g => g.IsImc && GearManipulations.ImcGroupMatches(g.Node, _src, null))
                    .Select(g => GearManipulations.ImcGroupEntry(g.Node, _sourceVanilla)).OfType<ImcEntry>());

        /// <summary>
        /// The folders of the extra skeletons the converted item uses: those the mod's EST entries
        /// give the source, and the game's own, which <see cref="InjectDefaults"/> carries over.
        /// None when the target slot cannot load the source's.
        /// </summary>
        private HashSet<string> ExtraSkeletonFolders()
        {
            var folders = new HashSet<string>(StringComparer.Ordinal);
            if (_src.Slot.EstType() is null || _tgt.Slot.EstType() != _src.Slot.EstType()) return folders;

            foreach (var container in _mod.Containers)
            foreach (var manipulation in container.ManipulationEntries())
                if (GearManipulations.IsEstFor(manipulation, _src) &&
                    manipulation["Manipulation"] is JsonObject m &&
                    Json.TryGetInt(m["Entry"], out var skeleton) && skeleton != 0 &&
                    GenderRaces.TryParse(Json.GetString(m["Race"]), Json.GetString(m["Gender"]), out var race))
                    folders.Add(GearSlots.ExtraSkeletonFolder(_src.Slot, race, skeleton)!);

            if (_src.Slot.EstFile() is { } estFile && Game(estFile) is { } est)
                foreach (var race in GenderRaces.Playable)
                {
                    ushort skeleton;
                    try { ExtraSkeletonTable.TryGet(est, race, _src.SetId, out skeleton); }
                    catch (InvalidDataException) { break; }
                    if (skeleton != 0) folders.Add(GearSlots.ExtraSkeletonFolder(_src.Slot, race, skeleton)!);
                }
            return folders;
        }

        /// <summary>
        /// The game's left ring models load the right ring's material (every one names
        /// <c>mt_..._rir_a.mtrl</c>; no <c>_ril</c> material exists). A converted model names its
        /// own material, but a material none of them loads retextures the target's own left ring,
        /// so it takes the right ring's name, which that ring shares.
        /// </summary>
        private void RenameLeftRingRetextures()
        {
            if (_tgt.Slot != GearSlot.LFinger) return;
            var right = _tgtEp with { Slot = GearSlot.RFinger.Suffix() };
            var renamed = false;
            foreach (var path in _map.Keys.ToList())
            {
                if (_modelMaterials.Contains(path) || !path.StartsWith(_srcRoot + "/material/", StringComparison.Ordinal) ||
                    MaterialPathRegex().Match(path) is not { Success: true } match ||
                    !match.Groups["name"].Value.EndsWith(".mtrl", StringComparison.Ordinal))
                    continue;
                var target = $"{_tgt.Root}/material/v{match.Groups["variant"].Value}/" +
                             GamePath.Normalize(GearPaths.RewriteOwnedReference(match.Groups["name"].Value, _srcEp, right));
                renamed |= target != _map[path];
                _map[path] = target;
            }
            if (renamed)
                Warn("left_ring_shared_material",
                    $"The game's left ring {_tgt.PathEndpoint.Token} loads the right ring's material, so the converted material " +
                    $"is named for the right ring and changes the right ring {_tgt.PathEndpoint.Token} too.");
        }

        private static bool ContainsToken(string fileName, string token)
        {
            var index = fileName.IndexOf(token, StringComparison.Ordinal);
            return index >= 0 && (index + token.Length == fileName.Length || !char.IsLetterOrDigit(fileName[index + token.Length]));
        }

        private void Enqueue(string path)
        {
            if (_visited.Add(path)) _queue.Enqueue(path);
        }

        private void Visit(string path)
        {
            var owned = IsOwned(path);
            var provided = _files.ContainsKey(path) || _swaps.ContainsKey(path);
            if (owned && (provided || _generated.ContainsKey(path))) _map[path] = TargetPath(path);
            else if (!owned && provided) _dependencies.Add(path);
            else return; // Vanilla file the target can keep referencing unchanged.

            foreach (var (origin, bytes, containers) in ContentSources(path))
            {
                IReadOnlyList<string> references;
                try
                {
                    references = ResourceReferences.Read(path, bytes);
                }
                catch (Exception ex)
                {
                    Block("unreadable_resource", $"{origin} ({path}) cannot be parsed: {ex.Message}");
                    continue;
                }

                if (path.EndsWith(".mdl", StringComparison.Ordinal))
                    foreach (var material in references)
                        VisitMaterial(path, material, origin, containers);
                else
                    foreach (var reference in references)
                        Enqueue(GamePath.Normalize(reference));
            }
        }

        /// <param name="containers">Every container shipping this file as the model, none for the game's own.</param>
        private void VisitMaterial(string modelPath, string material, string origin, IReadOnlyList<ModContainer> containers)
        {
            if (ResourceReferences.IsSkinMaterial(material)) return;
            if (!ResourceReferences.IsShortName(material))
            {
                _modelMaterials.Add(GamePath.Normalize(material));
                Enqueue(GamePath.Normalize(material));
                return;
            }

            // A short material name is looked up beside the model; a model outside a model folder
            // (a swap to a background part, say) has no item folder to look in.
            var at = modelPath.IndexOf("/model/", StringComparison.Ordinal);
            if (at < 0 || !string.Equals(modelPath[..at], _srcRoot, StringComparison.Ordinal)) return;
            var name = GamePath.Normalize(material);
            var folders = new SortedSet<int> { _sourceEntry.MaterialId };
            folders.UnionWith(_optionMaterialIds);
            if (_materialFolders.TryGetValue(name, out var supplied)) folders.UnionWith(supplied);

            // Options that share the file must agree: one without an IMC entry shows the default folder.
            var ownFolder = containers.Select(OwnMaterialFolder).Distinct().ToList() is [var shared] ? shared : null;
            foreach (var folder in folders)
            {
                var path = $"{GearSlots.MaterialFolder(_src, folder)}/{name}";
                // The default folder must work whatever the options say, unless the model comes with
                // an option that switches away from it; one an option switches to only needs the
                // game's copy when no container of the mod supplies it.
                var needed = folder == _sourceEntry.MaterialId
                    ? ownFolder == null && !ProvidedIn(path, _mod.Default)
                    : _optionMaterialIds.Contains(folder) && !_files.ContainsKey(path) && !_swaps.ContainsKey(path);
                if (needed && !_generated.ContainsKey(path))
                {
                    // A race conversion keeps the item, whose game files stay where the model finds them.
                    if (Game(path) is { } vanilla)
                    {
                        if (_race == null) Generate(path, vanilla);
                    }
                    else if (!_files.ContainsKey(path) && !_swaps.ContainsKey(path))
                        Warn("missing_material",
                            $"{origin} uses '{material}', but {path} exists neither in the mod nor in the game." + PlanDiagnostic.MergeHint);
                }
                _modelMaterials.Add(path);
                Enqueue(path);
            }
        }

        /// <summary>
        /// The material folder a model <paramref name="container"/> ships is always shown with: an
        /// option that also gives the source variant an IMC entry with a folder other than the
        /// default one, which no other option and no IMC group sets differently. Null otherwise.
        /// </summary>
        private int? OwnMaterialFolder(ModContainer container)
        {
            if (container.Address.IsDefault) return null;
            if (_mod.Groups.Any(g => g.IsImc && GearManipulations.ImcGroupMatches(g.Node, _src, _sourceVariant))) return null;
            int[] Folders(ModContainer c) => c.ManipulationEntries()
                .Select(m => GearManipulations.ImcEntryFor(m, _src, _sourceVariant)).OfType<ImcEntry>()
                .Select(e => (int)e.MaterialId).Distinct().ToArray();
            if (Folders(container) is not [var own] || own <= 0 || own == _sourceEntry.MaterialId) return null;
            return _mod.Containers.Where(c => !c.Address.IsDefault).All(c => Folders(c).All(f => f == own)) ? own : null;
        }

        /// <summary>
        /// Every byte source the game could load for a path (all options, swaps, vanilla copies), with the containers that
        /// ship it. A swap loads the game's file at its target, never the mod's own one there.
        /// </summary>
        private IEnumerable<(string Origin, byte[] Bytes, IReadOnlyList<ModContainer> Containers)> ContentSources(string path)
        {
            if (!ResourceReferences.CanContainReferences(path)) yield break;
            if (_files.TryGetValue(path, out var files))
                foreach (var same in files.GroupBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase))
                    if (Local(same.Key) is { } bytes)
                        yield return ($"{same.First().Container.Label}: {same.First().Local}", bytes, [.. same.Select(f => f.Container)]);
            if (_generated.TryGetValue(path, out var generated))
                yield return ($"game file {path}", generated, []);
            if (_swaps.TryGetValue(path, out var swaps))
                foreach (var swap in swaps)
                    if (Game(swap.Target) is { } vanilla)
                        yield return ($"{swap.Container.Label}: swap to game file {GamePath.Normalize(swap.Target)}", vanilla, [swap.Container]);
        }

        private void Generate(string path, byte[] bytes)
        {
            _generated[path] = bytes;
            _plan.Changes.Add(new PlanChange("Game dependency", "Default", path, "copied from the game"));
            // A path visited before its vanilla copy existed must be traced again.
            _visited.Remove(path);
            Enqueue(path);
        }

        private bool ProvidedIn(string path, ModContainer container)
            => (_files.TryGetValue(path, out var files) && files.Any(f => f.Container == container)) ||
               (_swaps.TryGetValue(path, out var swaps) && swaps.Any(s => s.Container == container));

        private bool IsOwned(string path)
            => _race != null ? path == RaceSourceModel : path.StartsWith(_srcRoot + "/", StringComparison.Ordinal);

        private string TargetPath(string path)
        {
            if (_race != null) return RaceTargetModel;
            var match = MaterialPathRegex().Match(path);
            if (match.Success && path.StartsWith(_srcRoot + "/material/", StringComparison.Ordinal))
                return $"{_tgt.Root}/material/v{match.Groups["variant"].Value}/" +
                       GamePath.Normalize(GearPaths.RewriteOwnedReference(match.Groups["name"].Value, _srcEp, _tgtEp));
            // The game names an item's effects by its category (ve0001 for gear, va0001 for an
            // accessory), so one that changes category is renamed to what the target loads.
            if (VfxPathRegex().Match(path) is { Success: true } vfx)
            {
                var vfxId = int.Parse(vfx.Groups["id"].Value);
                if (path == GamePath.Normalize(GearSlots.VfxPath(_src, vfxId)))
                    return GamePath.Normalize(GearSlots.VfxPath(_tgt, vfxId));
            }
            return GamePath.Normalize(GearPaths.RewriteGamePath(path, _srcEp, _tgtEp));
        }
    }
}
