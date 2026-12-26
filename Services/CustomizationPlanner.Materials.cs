using System.Collections.Immutable;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

internal sealed partial class CustomizationPlanner
{
    /// <summary>
    /// The paths a hair loads its materials from: what its models in the mod name, or the game's
    /// when the mod has none. Empty for the other kinds, which need no telling (see <see cref="KeyRules"/>).
    /// </summary>
    private HashSet<string> LoadedMaterials(CustomizationPathEndpoint source, IReadOnlyList<(string GamePath, string Local)> files,
        PlanReads reads)
    {
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (source.Kind != AssetKind.Hair) return loaded;
        var models = files.Where(f => f.GamePath.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) &&
                                      CustomizationPaths.Owns(f.GamePath, source) && File.Exists(f.Local))
            .Select(f => reads.Of(f.Local)).ToList();
        if (models.Count == 0 && gameData?.ReadFile(CustomizationKinds.Get(source.Kind).ModelPath(source.GenderRace, source.ModelId)) is { } vanilla)
            models.Add(StructuredPathRewriter.Read(".mdl", vanilla));
        foreach (var material in models.SelectMany(m => m))
            loaded.UnionWith(CustomizationPaths.MaterialPaths(source, material).Select(Normalize));
        return loaded;
    }

    /// <summary>
    /// The models the converted customization ships, for the Parts window: every model of the
    /// source that the mod loads at a path the conversion moves, under the name it will have once
    /// converted. Converting never adds, removes or reorders meshes, so the file as it is now
    /// lists the same groups; only their material names change, as the planned patches say. The
    /// written file is the converted item's alone, whatever loads the source's: other items keep
    /// the original (see <see cref="KeepSourceFiles"/>) or are not in the new mod.
    /// </summary>
    private static List<GearOutputModel> CollectOutputModels(ConversionTask task, ModFolder folder, PenumbraMod mod, KeyRules keys)
    {
        var models = task.AllAssetFiles.Where(f => f.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = new Dictionary<string, (List<string> Keys, List<string> SourceKeys, List<string> Options)>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var container in mod.Containers)
        foreach (var (key, local) in container.FileEntries())
        {
            string full;
            try { full = folder.Resolve(GamePath.ToLocal(local)); }
            catch (InvalidDataException) { continue; }
            if (!models.Contains(full) || keys.Target(key) is not { } moved) continue;
            if (!targets.TryGetValue(full, out var entry)) targets[full] = entry = ([], [], []);
            entry.Keys.Add(GamePath.Normalize(moved));
            entry.SourceKeys.Add(GamePath.Normalize(key));
            if (!entry.Options.Contains(container.Label)) entry.Options.Add(container.Label);
        }

        var renames = task.PlannedRenames.ToDictionary(r => Path.GetFullPath(r.OldPath), r => Path.GetFullPath(r.NewPath),
            StringComparer.OrdinalIgnoreCase);
        var result = new List<GearOutputModel>();
        foreach (var (full, (gamePaths, sourcePaths, options)) in targets.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
        {
            var replacements = MaterialReplacements(task, full, renames.GetValueOrDefault(full, full));
            var (groups, error) = MdlMeshGroups.TryDescribe(() => File.ReadAllBytes(full));
            groups = groups
                .Select(g => replacements.TryGetValue(g.Material, out var material)
                    ? g with { Material = material, IsSkin = ResourceReferences.IsSkinMaterial(material) }
                    : g)
                .ToList();
            var local = Path.GetRelativePath(folder.Root, renames.GetValueOrDefault(full, full));
            result.Add(new GearOutputModel(local, [.. gamePaths.Distinct(StringComparer.Ordinal)], [.. options], null, groups,
                error, full, [.. sourcePaths.Distinct(StringComparer.Ordinal)]));
        }
        return result;
    }

    /// <summary>
    /// The planned rewrites of the paths inside the model at <paramref name="file"/>. They are
    /// planned on the file itself when it is converted in place, and on <paramref name="copy"/>
    /// when the source or another item keeps it (which may have rewrites of its own then).
    /// </summary>
    private static Dictionary<string, string> MaterialReplacements(ConversionTask task, string file, string copy)
    {
        List<BinaryStringPatch>? Planned(string path)
            => task.PlannedMdlChanges.FirstOrDefault(c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase))?.PathReplacements
               ?? task.PlannedBinaryPatches.FirstOrDefault(p => string.Equals(p.FilePath, path, StringComparison.OrdinalIgnoreCase))?.Patches;
        return (Planned(copy) ?? Planned(file) ?? []).ToDictionary(p => p.OldString, p => p.NewString, StringComparer.Ordinal);
    }

    /// <summary>
    /// What Default gets for the target where only some options supply it: with them off the source
    /// loads the game's own file, which the target cannot find under its name. In Default, any
    /// option that does supply the path wins over it.
    /// </summary>
    /// <param name="Files">Materials: a copy of the source's vanilla one, by the target's path.</param>
    /// <param name="Swaps">Textures: the source's vanilla path, by the target's.</param>
    private sealed record Fallbacks(Dictionary<string, string> Files, Dictionary<string, string> Swaps);

    /// <param name="swapCopies">
    /// Materials the mod swaps for one of the game's that names textures the mod moves: the copy the
    /// target loads instead, by the source's path and the path it is swapped for.
    /// </param>
    private Dictionary<string, Dictionary<string, string>> PlanMaterialDependencies(ConversionTask task,
        CustomizationPathEndpoint source, CustomizationPathEndpoint target, ModResourceIndex resources, KeyRules keys,
        PenumbraMod mod, ModFileUses uses, out Fallbacks fallbacks, out Dictionary<(string Key, string Swap), string> swapCopies)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var optional = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var textures = new List<(IReadOnlyList<ModContainer> Needing, string Path, string Renamed)>();
        foreach (var file in task.AllAssetFiles.Where(f => f.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)))
        {
            var additions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            result[file] = additions;
            var needing = uses.Loading(file, keys.LoadsTarget);
            // Material names are readable from MDL v5 and v6 alike.
            IReadOnlyList<string> materials;
            try { materials = ResourceReferences.ReadMdlMaterials(File.ReadAllBytes(file)); }
            catch (Exception ex) when (IsMalformed(ex))
            {
                continue; // The model's own planning step names the file and the problem.
            }
            foreach (var material in materials)
            {
                var renamed = keys.Reference(material);
                if (renamed == material) continue;
                // Each clan of the target (Au Ra tails: Raen and Xaela) loads the material from
                // its own root. The target gets what the source loads; the other clan loading the
                // same model gets it too where neither the game nor the mod has a material of its
                // own there. Both share one copy.
                var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (sourceClan, targetClan) in CustomizationPaths.MaterialClans(source, target))
                {
                    if (targetClan != target && CustomizationPaths.MaterialPaths(targetClan, renamed).Any(p =>
                            resources.Files.ContainsKey(p) || resources.FileSwaps.ContainsKey(p) || gameData?.FileExists(p) == true)) continue;
                    // Prefer the folder the source actually loads (Hrothgar tails: one of five).
                    var sourcePaths = CustomizationPaths.MaterialPaths(sourceClan, material);
                    var ordered = keys.OrderSourceMaterialPaths(sourcePaths);
                    var sourcePath = ordered.FirstOrDefault(p => resources.Files.ContainsKey(p) || resources.FileSwaps.ContainsKey(p))
                                     ?? ordered[0];
                    // A model both clans load may name a material the mod gives only one of them (Xaela
                    // horns, say) and the game neither: that clan's copy is the only one there is.
                    var otherClan = CustomizationPaths.OtherClan(source);
                    var borrowed = false;
                    if (otherClan != null && !resources.Files.ContainsKey(sourcePath) && !resources.FileSwaps.ContainsKey(sourcePath) &&
                        CustomizationPaths.MaterialPaths(otherClan.Value, material)
                            .FirstOrDefault(p => resources.Files.ContainsKey(p) || resources.FileSwaps.ContainsKey(p)) is { } other &&
                        gameData?.ReadFile(sourcePath) == null)
                    {
                        borrowed = true;
                        task.Diagnostics.Add(new PlanDiagnostic("material_from_other_clan",
                            $"'{Path.GetFileName(file)}' loads '{sourcePath}', which neither the mod nor the game has; " +
                            $"the target gets the mod's '{other}' there instead.", false));
                        sourcePath = other;
                    }
                    var targetPaths = CustomizationPaths.MaterialPaths(targetClan, renamed);
                    if (!borrowed && uses.OnlySometimes(sourcePath, needing))
                    {
                        if (!optional.TryGetValue(sourcePath, out var paths))
                            optional[sourcePath] = paths = new(StringComparer.OrdinalIgnoreCase);
                        paths.UnionWith(targetPaths);
                        continue;
                    }
                    // Modded materials are already discovered and rewritten with their textures, and a
                    // swap moves with its path (see below).
                    if (!borrowed && (resources.Files.ContainsKey(sourcePath) || resources.FileSwaps.ContainsKey(sourcePath))) continue;
                    if (!copies.TryGetValue(sourcePath, out var targetPath))
                    {
                        // Penumbra looks a swap up once and loads what it names from the game, whatever the mod has there.
                        var bytes = resources.Files.TryGetValue(sourcePath, out var local)
                            ? File.Exists(local) ? File.ReadAllBytes(local) : null
                            : gameData?.ReadFile(resources.FileSwaps.GetValueOrDefault(sourcePath, sourcePath));
                        if (bytes == null)
                        {
                            // One named after another hair is as missing for the source: a warning says so below.
                            if (source.Kind == AssetKind.Hair && !material.Contains($"h{source.ModelId:D4}", StringComparison.OrdinalIgnoreCase)) continue;
                            task.Diagnostics.Add(new PlanDiagnostic("missing_material_dependency",
                                $"Material '{sourcePath}' required by '{Path.GetFileName(file)}' could not be read." +
                                PlanDiagnostic.MergeHint, true));
                            continue;
                        }
                        // Moving only the MDL reference would silently substitute a target game's
                        // material with the same name (or leave it missing altogether).
                        bytes = Converted(sourcePath, bytes, needing);
                        if (bytes == null) continue;
                        // One copy on disk; every variant folder the target may use points at it.
                        targetPath = targetPaths[0];
                        var destination = PathSafety.ResolveRelative(task.ModDirectory, targetPath);
                        var prior = task.PlannedGeneratedFiles.FirstOrDefault(f => f.FilePath.Equals(destination, StringComparison.OrdinalIgnoreCase));
                        if (prior != null && !prior.Data.AsSpan().SequenceEqual(bytes))
                            throw new InvalidDataException($"Conflicting material dependencies for '{targetPath}'.");
                        if (prior == null)
                            task.PlannedGeneratedFiles.Add(new PlannedGeneratedFile(destination, targetPath, bytes.ToImmutableArray()));
                        copies[sourcePath] = targetPath;
                    }
                    foreach (var path in targetPaths) additions[path] = targetPath;
                }
            }
        }

        fallbacks = new Fallbacks(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
        var set = keys.OutputKeys(mod.Default).Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, additions) in result)
            if (uses.Loading(file, keys.LoadsTarget).Any(c => c.Address.IsDefault)) set.UnionWith(additions.Keys);
        foreach (var (sourcePath, targetPaths) in optional)
        {
            targetPaths.RemoveWhere(path => !set.Add(path));
            if (targetPaths.Count == 0 || gameData?.ReadFile(sourcePath) is not { } vanilla ||
                Converted(sourcePath, vanilla, [mod.Default]) is not { } bytes) continue;
            var local = Generate(targetPaths.First(), bytes);
            foreach (var path in targetPaths) fallbacks.Files[path] = local;
        }

        // A material the mod swaps for another one of the game's may name the source's textures. Where
        // the mod's own go to the target's paths, the target needs a copy naming those.
        swapCopies = new Dictionary<(string Key, string Swap), string>();
        foreach (var container in mod.Containers)
        foreach (var (key, swapped) in container.SwapEntries())
        {
            var swap = (Normalize(key), Normalize(swapped));
            if (!key.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase) || keys.Target(key) is not { } moved ||
                gameData?.ReadFile(swap.Item2) is not { } original || Converted(swap.Item2, original, [container]) is not { } bytes ||
                ReferenceEquals(bytes, original) || swapCopies.ContainsKey(swap)) continue;
            swapCopies[swap] = Generate(Normalize(moved), bytes);
        }

        // The mod's own materials name the target's textures as soon as any option supplies the source's.
        foreach (var patch in task.PlannedBinaryPatches.Where(p => p.FilePath.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)))
        {
            // In place, the other items loading the material follow the textures as well.
            var needing = uses.Loading(patch.FilePath, key => task.PlanMode == ConversionOutputMode.InPlace || keys.LoadsTarget(key));
            textures.AddRange(patch.Patches.Select(p => (needing, p.OldString, p.NewString)));
        }
        foreach (var (needing, path, renamed) in textures)
            if (uses.OnlySometimes(path, needing) && gameData is { } files && files.FileExists(Normalize(path)) &&
                set.Add(Normalize(renamed)))
                fallbacks.Swaps[Normalize(renamed)] = Normalize(path);
        return result;

        // A material of the game's for the target: the textures the mod gives the source move with it, the others stay.
        // The same bytes when none move, and null (with a diagnostic) when it cannot be rewritten.
        byte[]? Converted(string path, byte[] bytes, IReadOnlyList<ModContainer> needing)
        {
            var replacements = StructuredPathRewriter.Read(".mtrl", bytes)
                .Where(p => resources.Files.ContainsKey(Normalize(p)) || resources.FileSwaps.ContainsKey(Normalize(p)))
                .Select(p => (Old: p, New: CustomizationPaths.RewriteOwnedReference(p, source, target)))
                .Where(r => r.Old != r.New)
                .ToDictionary(r => r.Old, r => r.New, StringComparer.Ordinal);
            if (replacements.Count == 0) return bytes;
            try { bytes = MtrlFile.RewritePaths(bytes, replacements); }
            catch (Exception ex) when (IsMalformed(ex))
            {
                var problem = new PlanDiagnostic("malformed_mtrl", $"{path}: {ex.Message}", true);
                if (!task.Diagnostics.Contains(problem)) task.Diagnostics.Add(problem);
                return null;
            }
            textures.AddRange(replacements.Select(r => (needing, r.Key, r.Value)));
            return bytes;
        }

        // A file for a material of the game's, mod-relative. An option's own file may be the one that gets the
        // target's path for its name.
        string Generate(string gamePath, byte[] bytes)
        {
            var destination = PathSafety.ResolveRelative(task.ModDirectory, gamePath);
            for (var number = 1; File.Exists(destination) || Planned(destination); number++)
                destination = PathSafety.ResolveRelative(task.ModDirectory,
                    $"{gamePath[..^".mtrl".Length]}_vanilla{(number > 1 ? $"_{number}" : string.Empty)}.mtrl");
            task.PlannedGeneratedFiles.Add(new PlannedGeneratedFile(destination, gamePath, bytes.ToImmutableArray()));
            return Normalize(Path.GetRelativePath(task.ModDirectory, destination));
        }

        bool Planned(string file) => task.PlannedGeneratedFiles.Select(f => f.FilePath).Concat(task.PlannedRenames.Select(r => r.NewPath))
            .Any(path => string.Equals(Path.GetFullPath(path), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Every material the converted hair's models name has to load from somewhere: the game
    /// finds it in the folder of the target's material root (see
    /// <see cref="CustomizationPaths.MaterialPaths"/>), and either the converted mod or the game
    /// must have a file there. A model that loads no material is not drawn at all; one that loads
    /// some of them is drawn without the parts of the others (seen in game 2026-12-26), which mods
    /// use to switch a part off: an option with the material, and one without.
    /// </summary>
    /// <param name="before">What loads what in the mod as it is, before the planned changes.</param>
    private void WarnAboutUnloadedMaterials(ConversionTask task, ModFolder folder, CustomizationKindDescriptor descriptor,
        CustomizationPathEndpoint source, CustomizationPathEndpoint target, ModResourceIndex resources, IReadOnlyList<GearOutputModel> models,
        ModFileUses before)
    {
        // Verified against the game's resolver for hair only; without the game's files a vanilla
        // material cannot be told from a missing one.
        if (target.Kind != AssetKind.Hair || gameData is not { } files) return;
        // The definition as the planned changes leave it says which options load what.
        var definition = Path.Combine(folder.Root, PenumbraMod.MetaFileName);
        var changes = task.PlannedJsonChanges.FirstOrDefault(j => string.Equals(j.FilePath, definition, StringComparison.OrdinalIgnoreCase))?.Changes;
        if (CustomizationExecutor.ApplyJsonChanges(File.ReadAllText(definition), changes ?? [], out _) is not JsonObject after) return;
        var uses = new ModFileUses(PenumbraMod.FromJson(after), folder);

        foreach (var model in models)
        {
            if (model.SourceFile is not { } sourceFile) continue;
            IReadOnlyList<string> materials;
            try { materials = ResourceReferences.ReadMdlMaterials(File.ReadAllBytes(sourceFile)); }
            catch (Exception ex) when (IsMalformed(ex))
            {
                continue;
            }
            var file = Path.GetFullPath(Path.Combine(folder.Root, model.Local));
            var replacements = MaterialReplacements(task, sourceFile, file);
            // The options with this very model: another may have its own at the same path, and materials to go with it.
            // Some mods list files at paths the game never asks for ("Races/Miqote/chara/…"); those load nowhere.
            var asked = model.GamePaths.Where(p => p.StartsWith("chara/", StringComparison.OrdinalIgnoreCase)).ToList();
            if (asked.Count == 0) continue;
            var needing = uses.Loading(file, key => asked.Contains(GamePath.Normalize(key)));
            if (needing.Count == 0) needing = asked.SelectMany(uses.Supplying).Distinct().ToList();
            bool Loads(ModFileUses all, IReadOnlyList<ModContainer> loading, IEnumerable<string> paths)
                => paths.Any(p => files.FileExists(Normalize(p)) || all.InEveryChoice(p) || loading.All(c => all.Covers(p, c)));
            // Skin materials load from the character's body, not from the hair's folder.
            bool IsLoaded(string material) => replacements.GetValueOrDefault(material, material) is var name &&
                (ResourceReferences.IsSkinMaterial(name) || Loads(uses, needing, CustomizationPaths.MaterialPaths(target, name)));
            var isDrawn = materials.Any(IsLoaded);
            foreach (var material in materials)
            {
                if (IsLoaded(material)) continue;
                var name = replacements.GetValueOrDefault(material, material);
                var paths = CustomizationPaths.MaterialPaths(target, name);
                var names = $"{Path.GetFileName(model.Local)} names material '{name}', which {RaceNames.Describe(target.GenderRace)} " +
                            $"{descriptor.DisplayName.ToLowerInvariant()} #{target.ModelId} loads from {paths[0]}. ";
                var options = paths.SelectMany(uses.Supplying).Select(c => $"'{c.Label}'").Distinct().ToList();
                if (options.Count == 0 && !CustomizationPaths.MaterialPaths(source, material).Select(Normalize)
                        .Any(p => files.FileExists(p) || resources.Files.ContainsKey(p) || resources.FileSwaps.ContainsKey(p)))
                {
                    // Not the conversion's doing, and said already when it stops the plan.
                    if (task.Diagnostics.All(d => d.Code != "missing_material_dependency"))
                        task.Diagnostics.Add(new PlanDiagnostic("material_not_loaded",
                            $"{Path.GetFileName(sourceFile)} names material '{material}', which neither the mod nor the game has, so the part " +
                            "with it does not show up in game, converted or not. If another modpack supplies it (a base mod this one " +
                            "builds on, for example), combine the two with Merge modpacks first.", false));
                    continue;
                }
                // The mod's own switch for a part, which the converted hair has as well.
                if (isDrawn && options.Count > 0 && !Loads(before, before.Loading(sourceFile, _ => true), CustomizationPaths.MaterialPaths(source, material)))
                    continue;
                var hidden = isDrawn
                    ? "the part with it will not show up in game."
                    : $"the converted {descriptor.DisplayName.ToLowerInvariant()} will not show up in game (it looks bald).";
                task.Diagnostics.Add(new PlanDiagnostic("material_not_loaded", options.Count > 0
                    ? $"{names}The game has no file there, and in the converted mod only {string.Join(", ", options)} " +
                      $"{(options.Count == 1 ? "has" : "have")} one: without it, {hidden}"
                    : $"{names}Neither the converted mod nor the game has a file there, so {hidden} Pick another target, " +
                      "or tell the plugin's author which conversion this was.", false));
            }
        }
    }
}
