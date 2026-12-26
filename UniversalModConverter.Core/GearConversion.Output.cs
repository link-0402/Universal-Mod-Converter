using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public sealed partial class GearConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>Whether <paramref name="container"/> of the output redirects the normalized game path.</summary>
        private static bool Redirects(ModContainer container, string path)
            => container.FileEntries().Any(e => GamePath.Normalize(e.Key) == path) ||
               container.SwapEntries().Any(e => GamePath.Normalize(e.Key) == path);

        /// <summary>
        /// Adds a redirect or swap for <paramref name="target"/> to a container's list and returns the key it has there. The
        /// same one there already (from another slot of the set converted earlier in the run, say) is no conflict; a
        /// different one blocks, whether the mod's own or another source path's that comes to the same target.
        /// </summary>
        private string? Place(JsonObject entries, string target, string value, Func<string, string> normalize, string label)
        {
            if (GamePath.FindKey(entries, target) is { } existing)
            {
                if (normalize(Json.GetString(entries[existing]) ?? string.Empty) != normalize(value))
                {
                    var normalized = GamePath.Normalize(target);
                    Block("target_conflict", _map.Values.Count(t => t == normalized) > 1
                        ? $"{label}: two different files map to {target}."
                        : $"{label} already redirects {target}.");
                    return null;
                }
                target = existing;
            }
            entries[target] = value;
            return target;
        }

        // ── Output: in place ────────────────────────────────────────────────

        private const string KeptNote = " (the source path stays as well: another file of the mod or the game loads it)";

        private void BuildInPlace(Dictionary<string, byte[]> rewritten)
        {
            var result = _plan.Result;
            // Additive mode moves nothing, so the (expensive) question of what may move is moot.
            var exclusive = KeepsSource ? [] : ExclusiveSourcePaths(_map.Keys, new HashSet<string> { _src.Slot.Suffix() });
            var locals = _context.Locals;

            // Which (container, key) pairs reference each local file, and whether each pair moves.
            var usage = new Dictionary<string, List<bool>>(StringComparer.OrdinalIgnoreCase);
            foreach (var container in _mod.Containers)
            foreach (var (key, local) in container.FileEntries())
            {
                var path = GamePath.Normalize(key);
                var moves = !KeepsSource && _map.TryGetValue(path, out var target) && target != path && exclusive.Contains(path);
                if (!usage.TryGetValue(GamePath.NormalizeLocal(local), out var list))
                    usage[GamePath.NormalizeLocal(local)] = list = [];
                list.Add(moves);
            }

            var localTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var original in _mod.Containers)
            {
                var container = result.GetContainer(original.Address);
                // Paths that stay go first, so that one coming to the same target finds them settled,
                // and what moves away makes room before anything is added.
                var files = original.FileEntries()
                    .Select(e => (e.Key, e.Local, Path: GamePath.Normalize(e.Key)))
                    .Where(e => _map.ContainsKey(e.Path))
                    .Select(e => (e.Key, e.Local, e.Path, Provider: Provider(e.Path, original, e.Key)))
                    .Where(e => e.Provider != null).OrderBy(e => _map[e.Path] != e.Path).ToList();
                var swaps = original.SwapEntries()
                    .Select(e => (e.Key, e.Target, Path: GamePath.Normalize(e.Key)))
                    .Where(e => _map.ContainsKey(e.Path)).ToList();
                bool Moves(string path) => !KeepsSource && _map[path] != path && exclusive.Contains(path);
                foreach (var file in files.Where(f => Moves(f.Path))) container.Files?.Remove(file.Key);
                foreach (var swap in swaps.Where(s => Moves(s.Path))) container.FileSwaps?.Remove(swap.Key);

                foreach (var (key, local, path, found) in files)
                {
                    var target = _map[path];
                    var provider = found!;
                    if (target == path)
                    {
                        // Same root (cross-slot within one set): the key stays, only references change.
                        // There is no second key to add here, and rewriting the file would retarget
                        // the original's own references, so additive mode leaves it alone and says so.
                        if (KeepsSource)
                        {
                            if (rewritten.ContainsKey(provider.FullPath))
                                Warn("additive_shared_path",
                                    $"{path} is loaded under the same game path by both items, so it keeps the " +
                                    "original's references and the converted item reuses them.");
                            continue;
                        }

                        if (rewritten.TryGetValue(provider.FullPath, out var updated) && localTargets.TryAdd(provider.FullPath, local))
                            _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null,
                                Path.GetRelativePath(_root, provider.FullPath), updated, "references retargeted"));
                        continue;
                    }

                    var newLocal = InPlaceLocal(provider, usage, rewritten, locals, localTargets);
                    if (Place(container.GetOrCreateFiles(), target, GamePath.ToLocal(newLocal), GamePath.NormalizeLocal, original.Label)
                        is not { } placed) continue;
                    _plan.Changes.Add(new PlanChange("Game path", original.Label, key,
                        Moves(path) ? placed
                        : KeepsSource ? $"{placed} (added; the original stays)"
                        : placed + KeptNote));
                }

                foreach (var (key, value, path) in swaps)
                {
                    var target = _map[path];
                    // The original goes on using a key both items have.
                    if (target == path && KeepsSource) continue;
                    var copy = SwapCopy(path, new SwapProvider(original, key, value), target, rewritten);
                    if (target == path)
                    {
                        if (copy == null) continue;
                        container.FileSwaps?.Remove(key);
                    }
                    var placed = copy != null
                        ? Place(container.GetOrCreateFiles(), target, copy, GamePath.NormalizeLocal, original.Label)
                        : Place(container.GetOrCreateFileSwaps(), target, value, GamePath.Normalize, original.Label);
                    if (placed != null) _plan.Changes.Add(new PlanChange("File swap", original.Label, key, placed));
                }
            }

            AddGeneratedFiles(result.Default, rewritten, locals);
            if (_race != null) RaceManipulations(result, keepUnrelated: true);
            else RetargetManipulations(result, keepUnrelated: true, keepSource: KeepsSource);
            InjectDefaults(result);
            RetargetImcGroups(result);
            var moved = MoveIntoConvertedOption(result);
            if (!KeepsSource && _race == null)
            {
                _context.MovedGear.Add(new MovedGear(_srcRoot, _src.Slot.Suffix(), _map, _plan));
                _context.AddFinalizerOnce("gear-shared|" + _srcRoot, DropSharedSources);
            }

            // Game files the target needs but the mod does not ship land in the default container,
            // so they apply even when the option holding the converted item is switched off.
            if (KeepsSource && !moved && _generated.Count > 0)
                Warn("additive_default_dependency",
                    $"{_generated.Count} file(s) the game provides were added to the mod's default files so the " +
                    "converted item is complete. They apply whenever the mod is enabled, not only when the " +
                    "option holding the converted item is on.");
        }

        /// <summary>
        /// Slots of one set converted in one run each leave behind what the other still loaded in the
        /// original. Once all have planned, what only they loaded goes, with the files nothing uses then.
        /// </summary>
        private void DropSharedSources(PenumbraMod result)
        {
            var moved = _context.MovedGear.Where(g => g.Root == _srcRoot &&
                g.Map.Values.Any(target => result.Containers.Any(c => Redirects(c, target)))).ToList();
            if (moved.Count < 2) return;
            var unused = ExclusiveSourcePaths(moved.SelectMany(g => g.Map.Keys).ToHashSet(StringComparer.Ordinal),
                moved.Select(g => g.Slot).ToHashSet(StringComparer.Ordinal));
            unused.ExceptWith(_context.MovedGear.SelectMany(g => g.Map.Values));

            var locals = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var container in result.Containers)
            {
                foreach (var (key, local) in container.FileEntries().ToList())
                    if (GamePath.Normalize(key) is var path && unused.Contains(path) &&
                        _files.TryGetValue(path, out var files) && files.Any(f => f.Local == local))
                    {
                        container.Files!.Remove(key);
                        locals[GamePath.NormalizeLocal(local)] = GamePath.ToLocal(local);
                    }
                foreach (var (key, _) in container.SwapEntries().ToList())
                    if (unused.Contains(GamePath.Normalize(key))) container.FileSwaps!.Remove(key);
            }

            foreach (var (_, local) in result.Containers.SelectMany(c => c.FileEntries())) locals.Remove(GamePath.NormalizeLocal(local));
            foreach (var local in locals.Values)
                moved[^1].Plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Delete, local, local, null, "no longer used"));
            foreach (var changes in moved.Select(g => g.Plan.Changes))
                for (var i = 0; i < changes.Count; i++)
                    if (changes[i].To.EndsWith(KeptNote, StringComparison.Ordinal) && unused.Contains(GamePath.Normalize(changes[i].From)))
                        changes[i] = changes[i] with { To = changes[i].To[..^KeptNote.Length] };
        }

        /// <summary>
        /// Moves the files this conversion wrote, and the metadata it added, out of the options they
        /// were added beside and into the converted item's own option, when it is to have one.
        /// </summary>
        private bool MoveIntoConvertedOption(PenumbraMod result)
        {
            if (_before == null || _request.ConvertedOption is not { } request) return false;
            // Adding to the mod writes only new files: converted copies and files taken from the game.
            // A copy an earlier conversion of the run made is as new to this one as its own.
            var written = _plan.Files.Where(f => f.Operation is LocalFileOperation.Write or LocalFileOperation.Copy)
                .Select(f => GamePath.NormalizeLocal(f.Destination))
                .Concat(_reusedCopies.Select(GamePath.NormalizeLocal))
                .ToHashSet(StringComparer.Ordinal);
            var outcome = Core.ConvertedOption.Move(_before, result, written, request.Name, request.Description, _dependencies);
            if (outcome.Refusal is { } reason)
                Warn("converted_option_refused", $"The converted item gets no option of its own: {reason} Everything is added beside the original's.");
            if (outcome.Kept is { } kept) Warn("converted_option_kept", kept);
            if (!outcome.Moved) return false;

            foreach (var (from, path) in outcome.MovedFiles)
                if (_plan.ModelSources.Remove((from, path), out var model))
                    _plan.ModelSources.TryAdd((outcome.Option, path), model);
            _plan.ConvertedPlacement = outcome.Placement;
            _plan.Changes.Add(new PlanChange("Group", outcome.Label!,
                $"{Plural(outcome.MovedFiles.Select(f => f.GamePath).Distinct().Count(), "new file")}" +
                (outcome.Manipulations > 0 ? $", {Plural(outcome.Manipulations, "metadata entry", "metadata entries")}" : string.Empty),
                "in the converted item's own option, switched on" +
                (outcome.Placement?.TurnedMulti == true ? "; the group becomes multi-select" : string.Empty)));
            return true;

            static string Plural(int count, string one, string? many = null)
                => count == 1 ? $"1 {one}" : $"{count} {many ?? one + "s"}";
        }

        private string InPlaceLocal(FileProvider provider, Dictionary<string, List<bool>> usage,
            Dictionary<string, byte[]> rewritten, LocalAllocator locals, Dictionary<string, string> assigned)
        {
            if (assigned.TryGetValue(provider.FullPath, out var known)) return known;
            var relative = Path.GetRelativePath(_root, provider.FullPath);
            var allMove = !KeepsSource &&
                          usage.TryGetValue(GamePath.NormalizeLocal(provider.Local), out var uses) && uses.All(u => u);
            var content = rewritten.GetValueOrDefault(provider.FullPath);
            var renamed = RewriteLocal(relative);
            string destination;

            if (allMove)
            {
                // Nothing else uses the file: move it to a target-named path and edit it there.
                destination = string.Equals(renamed, relative, StringComparison.OrdinalIgnoreCase)
                    ? relative
                    : locals.Reserve(renamed, relative);
                if (!string.Equals(destination, relative, StringComparison.OrdinalIgnoreCase))
                {
                    _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Move, relative, destination, null,
                        "renamed with its converted game path"));
                    locals.Release(relative);
                }
                if (content != null)
                    _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, destination, content,
                        "references retargeted"));
            }
            else if (content != null && SharesAcrossRun(provider.FullPath) && _context.CopyOf(provider.FullPath, content) is { } shared)
            {
                // An earlier conversion of the run made this very copy (a material two slots share).
                destination = shared;
                _reusedCopies.Add(shared);
            }
            else if (content != null)
            {
                // Still used unchanged elsewhere: the converted copy gets its own file.
                destination = locals.Reserve(string.Equals(renamed, relative, StringComparison.OrdinalIgnoreCase)
                    ? AppendSuffix(relative, CopySuffix) : renamed, null);
                _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, destination, content,
                    "converted copy of a shared file"));
                _context.NoteCopy(provider.FullPath, content, destination);
            }
            else destination = relative;

            _plan.InputFiles.Add(provider.FullPath);
            assigned[provider.FullPath] = destination;
            return destination;
        }

        /// <summary>
        /// Source paths an in-place conversion may move away. Anything a file outside the
        /// conversion loads (one of the mod's, or the game's for the set's other slots) stays in
        /// place so the rest of the mod and the set keep working. File names decide nothing.
        /// </summary>
        /// <param name="mapped">The source paths the conversion maps, or those of every conversion of the set in a run.</param>
        /// <param name="slots">The slots, by suffix, those conversions move.</param>
        private HashSet<string> ExclusiveSourcePaths(IReadOnlyCollection<string> mapped, IReadOnlySet<string> slots)
        {
            var external = SharedRaceSkeletonFiles();
            foreach (var path in _files.Keys.Union(_swaps.Keys))
            {
                if (mapped.Contains(path)) continue;
                foreach (var reference in Loads(path))
                {
                    if (path.EndsWith(".mdl", StringComparison.Ordinal) && ResourceReferences.IsShortName(reference))
                    {
                        var root = path[..Math.Max(0, path.IndexOf("/model/", StringComparison.Ordinal))];
                        if (root == _srcRoot)
                            foreach (var candidate in mapped.Where(k =>
                                         k.EndsWith("/" + GamePath.Normalize(reference), StringComparison.Ordinal)))
                                external.Add(candidate);
                    }
                    else external.Add(GamePath.Normalize(reference));
                }
            }

            foreach (var path in OtherSlotLoads(slots)) external.Add(path);

            // A file that stays keeps its old references, so what it loads stays too.
            var pending = new Queue<string>(external);
            while (pending.Count > 0)
            {
                var path = pending.Dequeue();
                if (!IsOwned(path) || path.EndsWith(".mdl", StringComparison.Ordinal)) continue;
                foreach (var load in Loads(path))
                    if (external.Add(GamePath.Normalize(load))) pending.Enqueue(GamePath.Normalize(load));
            }

            return mapped.Where(p => !external.Contains(p)).ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>
        /// What is referenced by whatever the mod could load at a path (see <see cref="ContentSources"/>),
        /// or by the game's file where it has nothing there.
        /// </summary>
        private IEnumerable<string> Loads(string path)
        {
            if (!ResourceReferences.CanContainReferences(path)) return [];
            var inMod = _files.TryGetValue(path, out var files);
            if (!_swaps.TryGetValue(path, out var swaps) && !inMod) return PlanFiles.ReferencesIn(Game(path), path);
            return (files ?? []).Select(f => f.FullPath).Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(file => _contents.References(file, path))
                .Concat(PlanFiles.ReferencesIn(_generated.GetValueOrDefault(path), path))
                .Concat((swaps ?? []).SelectMany(s => PlanFiles.ReferencesIn(Game(s.Target), path)));
        }

        /// <summary>
        /// A race conversion takes the source race's extra skeleton along. Another item's EST entry,
        /// the mod's or the game's, may name the same skeleton for that race: then its files stay too.
        /// </summary>
        private HashSet<string> SharedRaceSkeletonFiles()
        {
            var files = new HashSet<string>(StringComparer.Ordinal);
            if (_race is not { } race || _src.Slot.EstFile() is not { } estFile) return files;
            var skeletons = new HashSet<int>();
            foreach (var manipulation in _mod.Containers.SelectMany(c => c.ManipulationEntries()))
                if (Json.StringEquals(manipulation["Type"], "Est") && manipulation["Manipulation"] is JsonObject m &&
                    Json.StringEquals(m["Slot"], _src.Slot.EstType()!) && !GearManipulations.IsEstFor(manipulation, _src) &&
                    GenderRaces.TryParse(Json.GetString(m["Race"]), Json.GetString(m["Gender"]), out var own) && own == race.Source &&
                    Json.TryGetInt(m["Entry"], out var skeleton))
                    skeletons.Add(skeleton);
            if (Game(estFile) is { } est)
                try
                {
                    skeletons.UnionWith(ExtraSkeletonTable.Entries(est)
                        .Where(e => e.Race == race.Source && e.SetId != _src.SetId).Select(e => (int)e.Skeleton));
                }
                catch (InvalidDataException) { /* PlanRaceSkeletons reports it. */ }
            foreach (var folder in skeletons.Select(s => GearSlots.ExtraSkeletonFolder(_src.Slot, race.Source, s)!))
                files.UnionWith(_map.Keys.Where(p => p.StartsWith(folder, StringComparison.Ordinal)));
            return files;
        }

        /// <summary>
        /// What the set's other slots load from its folder: the materials their models (the mod's
        /// or the game's) name in the material folders their IMC entries use, and their effects.
        /// The game files of the converted <paramref name="slots"/> are left out: moving their files
        /// is the point, and the source item falls back to the game's look.
        /// </summary>
        private HashSet<string> OtherSlotLoads(IReadOnlySet<string> slots)
        {
            var loads = new HashSet<string>(StringComparer.Ordinal);
            // Head gear and facewear share their model paths, so they count as one slot.
            var others = Enum.GetValues<GearSlot>()
                .Where(s => s.IsAccessory() == _src.IsAccessory && !slots.Contains(s.Suffix()))
                .DistinctBy(s => s.Suffix())
                .Select(s => new GearItem(s, _src.SetId, 0));
            foreach (var item in others)
            {
                var entries = ReadImc(item).Values.ToList();
                foreach (var container in _mod.Containers)
                foreach (var manipulation in container.ManipulationEntries())
                    if (GearManipulations.ImcEntryFor(manipulation, item, null) is { } entry)
                        entries.Add(entry);
                var folders = entries.Select(e => (int)e.MaterialId).Where(id => id > 0).Distinct().ToList();
                foreach (var vfxId in entries.Select(e => (int)e.VfxId).Where(id => id != 0).Distinct())
                    loads.Add(GamePath.Normalize(GearSlots.VfxPath(item, vfxId)));

                foreach (var race in GenderRaces.Playable)
                {
                    var model = GamePath.Normalize(GearSlots.ModelPath(item, race));
                    foreach (var material in Loads(model).Where(m => !ResourceReferences.IsSkinMaterial(m)))
                    {
                        if (!ResourceReferences.IsShortName(material))
                            loads.Add(GamePath.Normalize(material));
                        else
                            foreach (var folder in folders)
                                loads.Add($"{GearSlots.MaterialFolder(item, folder)}/{GamePath.Normalize(material)}");
                    }
                }
            }
            return loads;
        }

        // ── Output: new mod ─────────────────────────────────────────────────

        private void BuildNewMod(Dictionary<string, byte[]> rewritten)
        {
            var result = _plan.Result;
            var locals = _context.Locals;
            var assigned = new Dictionary<(string, bool), string>();

            foreach (var original in _mod.Containers)
            {
                var container = result.GetContainer(original.Address);
                foreach (var (key, _) in original.FileEntries())
                {
                    var path = GamePath.Normalize(key);
                    var owned = _map.TryGetValue(path, out var target);
                    var converted = owned && target != path;
                    if (!owned && !_dependencies.Contains(path)) continue;
                    if (Provider(path, original, key) is not { } provider) continue;

                    var newKey = converted ? target! : path;
                    var newLocal = NewModLocal(provider, rename: converted, useRewritten: owned);
                    if (Place(container.GetOrCreateFiles(), newKey, GamePath.ToLocal(newLocal), GamePath.NormalizeLocal, original.Label)
                        is { } placed && converted)
                        _plan.Changes.Add(new PlanChange("Game path", original.Label, key, placed));
                }

                foreach (var (key, value) in original.SwapEntries())
                {
                    var path = GamePath.Normalize(key);
                    var owned = _map.TryGetValue(path, out var target);
                    if (!owned && !_dependencies.Contains(path)) continue;
                    var newKey = owned ? target! : path;
                    var placed = owned && SwapCopy(path, new SwapProvider(original, key, value), newKey, rewritten) is { } copy
                        ? Place(container.GetOrCreateFiles(), newKey, copy, GamePath.NormalizeLocal, original.Label)
                        : Place(container.GetOrCreateFileSwaps(), newKey, value, GamePath.Normalize, original.Label);
                    if (placed != null && newKey != path) _plan.Changes.Add(new PlanChange("File swap", original.Label, key, placed));
                }
            }

            AddGeneratedFiles(result.Default, rewritten, locals);
            if (_race != null) RaceManipulations(result, keepUnrelated: false);
            else RetargetManipulations(result, keepUnrelated: false);
            InjectDefaults(result);
            // IMC groups about other items are dropped once the whole run has planned.
            RetargetImcGroups(result);
            _context.AddFinalizerOnce("new-mod", mod =>
            {
                PruneGroups(mod);
                mod.Meta.Remove("DefaultPreferredItems");
                mod.Meta["Identifier"] = Guid.NewGuid().ToString();
            });
            return;

            string NewModLocal(FileProvider provider, bool rename, bool useRewritten)
            {
                var content = useRewritten ? rewritten.GetValueOrDefault(provider.FullPath) : null;
                var slot = (provider.FullPath, content != null);
                if (assigned.TryGetValue(slot, out var known)) return known;
                _plan.InputFiles.Add(provider.FullPath);
                // One copy per file and content for the whole run: slots of one set going to one
                // target set map a file they share to the same game path.
                if ((!rename && content == null || SharesAcrossRun(provider.FullPath)) &&
                    _context.CopyOf(provider.FullPath, content) is { } shared)
                    return assigned[slot] = shared;

                var relative = Path.GetRelativePath(_root, provider.FullPath);
                var destination = locals.Reserve(rename || content != null ? RewriteLocal(relative) : relative, null);
                _plan.Files.Add(content != null
                    ? new PlannedFileOperation(LocalFileOperation.Write, relative, destination, content, "references retargeted")
                    : new PlannedFileOperation(LocalFileOperation.Copy, relative, destination, null,
                        rename ? "converted resource" : "shared dependency"));
                _context.NoteCopy(provider.FullPath, content, destination);
                assigned[slot] = destination;
                return destination;
            }
        }

        private void AddGeneratedFiles(ModContainer defaults, Dictionary<string, byte[]> rewritten, LocalAllocator locals)
        {
            foreach (var (source, bytes) in _generated)
            {
                var target = _map[source];
                var content = rewritten.GetValueOrDefault(source, bytes);
                var files = defaults.GetOrCreateFiles();
                // Another slot of the set, converted earlier in the run, may have brought this very file.
                var local = SharesAcrossRun(source) ? _context.CopyOf(source, content) : null;
                if (GamePath.FindKey(files, target) is { } existing)
                {
                    if (local != null && GamePath.NormalizeLocal(Json.GetString(files[existing]) ?? string.Empty) == GamePath.NormalizeLocal(local))
                        _reusedCopies.Add(local);
                    else if (EditsSourceMod)
                        Block("target_conflict", $"The default option already redirects {target}.");
                    continue;
                }

                if (local != null) _reusedCopies.Add(local);
                else
                {
                    local = locals.Reserve(GamePath.ToLocal(target), null);
                    _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, local, content, $"game file {source}"));
                    _context.NoteCopy(source, content, local);
                }
                files[target] = local;
            }
        }

        private string RewriteLocal(string relative)
        {
            var slashed = relative.Replace('\\', '/');
            var rewritten = _race is { } race
                ? RaceSkeletonPath(GearRaceConversion.RenameModel(slashed, _src, race), race.Source, race.Target)
                : GearPaths.RewriteGamePath(slashed, _srcEp, _tgtEp);
            return GamePath.ToLocal(rewritten);
        }

        /// <summary>Copies of shared files this conversion takes from an earlier conversion of the run.</summary>
        private readonly HashSet<string> _reusedCopies = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Whether a converted copy may serve several conversions of a run. A model's may not: the
        /// Parts window edits each conversion's own model.
        /// </summary>
        private static bool SharesAcrossRun(string fullPath) => !fullPath.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase);

        /// <summary>What a converted copy kept beside its original is told apart by.</summary>
        private string CopySuffix => _race is { } race ? $"_c{race.Target:D4}" : "_" + _tgtEp.Token;

        private static string AppendSuffix(string relative, string suffix)
            => Path.Combine(Path.GetDirectoryName(relative) ?? string.Empty,
                Path.GetFileNameWithoutExtension(relative) + suffix + Path.GetExtension(relative));

        /// <summary>The provider of one Files entry, or null when its local file is missing (Penumbra ignores those too).</summary>
        private FileProvider? Provider(string path, ModContainer container, string key)
        {
            var provider = _files.TryGetValue(path, out var list)
                ? list.FirstOrDefault(f => f.Container == container && f.Key == key)
                : null;
            if (provider == null || File.Exists(provider.FullPath)) return provider;
            Warn("missing_local_file",
                $"{container.Label}: {provider.Local} (for {key}) does not exist and is skipped.");
            return null;
        }

        private void PruneGroups(PenumbraMod result)
            => ModGroupPruning.Prune(result, _mod, group => _plan.Changes.Add(
                new PlanChange("Group", group.Name, "option group", "not included (no converted content)")), _context.KeptGroups(),
                option => _plan.Changes.Add(new PlanChange("Group", option.Label, "option", "not included (no converted content)")));
    }
}
