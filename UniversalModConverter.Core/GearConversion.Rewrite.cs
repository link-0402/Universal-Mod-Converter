namespace UniversalModConverter.Core;

public sealed partial class GearConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>Part tags past <c>_a</c> that a gear model brings to an accessory, which only Penumbra switches.</summary>
        private readonly SortedSet<string> _accessoryTags = new(StringComparer.Ordinal);

        /// <summary>Rewritten bytes per source (absolute local path, game path of a vanilla copy, or <see cref="SwapSource"/>).</summary>
        private Dictionary<string, byte[]> RewriteContents()
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, target) in _map)
            {
                if (!ResourceReferences.CanContainReferences(path)) continue;
                if (_files.TryGetValue(path, out var files))
                    foreach (var file in files)
                        if (!result.ContainsKey(file.FullPath) && Local(file.FullPath) is { } bytes)
                            Rewrite(file.FullPath, $"{file.Container.Label}: {file.Local}", path, bytes);
                if (_generated.TryGetValue(path, out var generated))
                    Rewrite(path, $"game file {path}", path, generated);
                // A race conversion renames nothing a swapped file could name.
                if (_race == null && _swaps.TryGetValue(path, out var swaps))
                    foreach (var swap in swaps.DistinctBy(s => GamePath.Normalize(s.Target)))
                        if (Game(swap.Target) is { } swapped)
                            Rewrite(SwapSource(path, swap), $"game file {GamePath.Normalize(swap.Target)}", path, swapped);
            }

            if (_accessoryTags.Count > 0)
                Warn("accessory_part_tags",
                    $"The converted model has parts tagged {string.Join(", ", _accessoryTags)}. On an accessory the game " +
                    "itself only switches parts tagged _a; the others are switched by Penumbra through its \"Enable Custom " +
                    "Shape and Attribute Support\" setting (under Advanced in its settings, on by default).");
            return result;

            void Rewrite(string id, string origin, string path, byte[] bytes)
            {
                try
                {
                    var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var reference in ResourceReferences.Read(path, bytes))
                    {
                        var replacement = RewriteReference(path, reference);
                        if (!string.Equals(replacement, reference, StringComparison.Ordinal))
                            replacements[reference] = replacement;
                    }
                    var output = replacements.Count > 0 ? ResourceReferences.Rewrite(path, bytes, replacements) : bytes;
                    foreach (var (from, to) in replacements)
                        _plan.Changes.Add(new PlanChange("Reference", origin, from, to));
                    if (path.EndsWith(".mdl", StringComparison.Ordinal) && _race != null)
                        output = Reshape(origin, output);
                    else if (path.EndsWith(".mdl", StringComparison.Ordinal))
                    {
                        output = RetagParts(origin, output);
                        if (_tgt.IsAccessory) output = ForAccessory(origin, path, output);
                    }
                    if (!ReferenceEquals(output, bytes)) result[id] = output;
                }
                catch (Exception ex)
                {
                    Block("rewrite_failed", $"{origin} cannot be rewritten: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// The game shows or hides a model's parts by tags named for the slot it is worn in
        /// (<c>atr_tv_a</c> on a top, <c>atr_nv_a</c> on a necklace), from the same bit of that slot's
        /// IMC attribute mask. A model that changes slots keeps its toggles only when its tags change
        /// family with it, as Penumbra's item swap does; the suffix stays, so the IMC entries and
        /// groups carried over bit for bit still line up.
        /// </summary>
        private byte[] RetagParts(string origin, byte[] data)
        {
            var strings = ResourceReferences.ReadMdlStrings(data);
            var renames = PartTags.Renames(strings, _src.Slot, _tgt.Slot);
            if (renames.Count == 0) return data;

            // Both names are equally long, so the string table is edited in place, in a model of any
            // version. Only a model that already has the new name too needs rebuilding, to merge them.
            var clashes = renames.Where(r => strings.Contains(r.Value)).Select(r => r.Key).ToList();
            IReadOnlyList<string> merged = [];
            byte[] output;
            if (clashes.Count == 0) output = ResourceReferences.RewriteMdlStrings(data, renames);
            else
            {
                try
                {
                    var model = MdlFile.Read(data);
                    merged = model.RenameAttributes(renames);
                    output = model.WriteRebuilt();
                }
                catch (Exception ex) when (ex is UnsupportedMdlVersionException or InvalidDataException)
                {
                    var reason = ex is UnsupportedMdlVersionException { Version: MdlFile.Version5 }
                        ? "as an MDL version 5 model it cannot be edited here"
                        : $"it cannot be rebuilt ({ex.Message})";
                    Warn("part_tags_not_merged",
                        $"{origin} has parts tagged {string.Join(", ", clashes)} as well as parts tagged " +
                        $"{string.Join(", ", clashes.Select(c => renames[c]))}. Those would have to be merged, but {reason}, " +
                        $"so the parts tagged {string.Join(", ", clashes)} keep their old tags and the {_tgt.Slot.Label()} cannot " +
                        "switch them. Re-export the model with a current tool, then convert it again.");
                    foreach (var clash in clashes) renames.Remove(clash);
                    if (renames.Count == 0) return data;
                    output = ResourceReferences.RewriteMdlStrings(data, renames);
                }
            }

            foreach (var (from, to) in renames)
                _plan.Changes.Add(new PlanChange("Part tag", origin, from,
                    merged.Contains(to) ? $"{to} (merged with the {to} the model already had)" : to));
            if (_tgt.IsAccessory && !_src.IsAccessory)
                _accessoryTags.UnionWith(renames.Values.Where(t => !t.EndsWith("_a", StringComparison.Ordinal)));
            return output;
        }

        /// <summary>
        /// An accessory slot looks every material up in the item's own folder; only equipment
        /// slots send body materials (skin, bibo, pubes, piercings) to the character's body. So
        /// such a material in a model moved to an accessory is never found. Unused ones are
        /// dropped here; mesh groups with geometry still using one are switched off by the
        /// session, which leaves the parts in place so the Parts window lines up with the
        /// source model. Groups without vertices are left alone: working accessory mods carry
        /// them (a ring with empty bibo groups still shows).
        /// </summary>
        private byte[] ForAccessory(string origin, string path, byte[] data)
        {
            MdlFile model;
            try { model = MdlFile.Read(data); }
            catch (InvalidDataException) { return data; }
            catch (UnsupportedMdlVersionException)
            {
                // An old model cannot be taken apart, but what it lists can still be read.
                var listed = ResourceReferences.Read(path, data).Where(ResourceReferences.IsSkinMaterial).Distinct().ToList();
                if (listed.Count > 0)
                    Warn("accessory_skin_material",
                        $"{origin} has parts with body materials ({string.Join(", ", listed)}), which an accessory cannot " +
                        "load, so the game would not show the model. As an MDL version 5 model it cannot be edited here: " +
                        "re-export it with a current tool, then leave those parts out with the plan row's Parts button.");
                return data;
            }

            // Parts without vertices draw nothing, whatever their material (see GearOutputModel.IsForcedOff).
            var skin = model.Meshes.Where(m => m.VertexCount > 0)
                .Select(m => m.MaterialIndex < model.Materials.Length ? model.Materials[m.MaterialIndex] : null)
                .OfType<string>().Where(ResourceReferences.IsSkinMaterial).Distinct().ToList();
            if (skin.Count > 0)
                Warn("accessory_skin_left_out",
                    $"{origin} has parts with body materials ({string.Join(", ", skin)}): skin, bibo, pubes or piercings. " +
                    "An accessory looks for its materials in its own folder and cannot load these, so those mesh groups " +
                    "are left out.");

            var unused = model.RemoveUnusedMaterials();
            if (unused.Count == 0) return data;
            try
            {
                var rebuilt = model.WriteRebuilt();
                _plan.Changes.Add(new PlanChange("Model", origin, string.Join(", ", unused), "unused material dropped"));
                return rebuilt;
            }
            catch (InvalidDataException ex)
            {
                Warn("unused_material_kept",
                    $"{origin} lists materials no part uses ({string.Join(", ", unused)}), which may keep it from showing, " +
                    $"but it cannot be rebuilt without them: {ex.Message}");
                return data;
            }
        }

        private string RewriteReference(string filePath, string reference)
        {
            var isShortMaterial = filePath.EndsWith(".mdl", StringComparison.Ordinal) && ResourceReferences.IsShortName(reference);
            // The game loads an equipment model's material under the name the model gives it, and a
            // race conversion keeps the item and its materials, so the names stay as they are.
            if (isShortMaterial)
                return _race != null || ResourceReferences.IsSkinMaterial(reference)
                    ? reference
                    : GearPaths.RewriteOwnedReference(reference, _srcEp, _tgtEp);
            return _map.TryGetValue(GamePath.Normalize(reference), out var mapped) ? mapped : reference;
        }

        /// <summary>What <see cref="RewriteContents"/> files a swapped game file under.</summary>
        private static string SwapSource(string path, SwapProvider swap) => $"{path}>{GamePath.Normalize(swap.Target)}";

        /// <summary>Converted copies of swapped game files, by <see cref="SwapSource"/>.</summary>
        private readonly Dictionary<string, string> _swapCopies = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The game's file a swap loads names things under their old names. Where the conversion
        /// renames one of them, the target gets a converted copy of that file in place of the swap;
        /// null when the swap still does.
        /// </summary>
        private string? SwapCopy(string path, SwapProvider swap, string target, Dictionary<string, byte[]> rewritten)
        {
            var source = SwapSource(path, swap);
            if (!rewritten.TryGetValue(source, out var content)) return null;
            // A file of the same option wins over its swap, which then never loads.
            if (_files.TryGetValue(path, out var files) && files.Any(f => f.Container == swap.Container)) return null;
            if (_swapCopies.TryGetValue(source, out var known)) return known;
            if (SharesAcrossRun(path) && _context.CopyOf(source, content) is { } shared)
            {
                _reusedCopies.Add(shared);
                return _swapCopies[source] = shared;
            }

            var destination = _context.Locals.Reserve(target, null);
            _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, destination, content,
                $"game file {GamePath.Normalize(swap.Target)}, references retargeted"));
            _context.NoteCopy(source, content, destination);
            return _swapCopies[source] = destination;
        }
    }
}
