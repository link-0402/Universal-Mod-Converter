using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

/// <summary>
/// Plans a hair, face, tail, Viera ear or skin conversion. Needs neither the game nor Dalamud, only
/// what reads their files, so the offline tests run it as the plugin does.
/// </summary>
/// <param name="gameData">The game's own files, or null when they are unavailable.</param>
internal sealed partial class CustomizationPlanner(IGameFileProvider? gameData, Action<string>? log = null,
    SkeletonHierarchyService? skeletons = null, IHairSkeletonFiles? hairSkeletons = null)
{
    /// <param name="reads">What the plans of a run share when each of them is of the same mod folder; one of its own by default.</param>
    public void Plan(ConversionTask task, PlanReads? reads = null)
    {
        if (!CustomizationKinds.TryGet(task.Kind, out var descriptor))
            throw new InvalidDataException($"{task.Kind} is not a customization asset kind.");
        var targetKind = task.TargetCustomizationKind ?? task.Kind;
        if (!CustomizationKinds.TryGet(targetKind, out var targetDescriptor) ||
            !CustomizationKinds.CanConvert(task.Kind, targetKind))
            throw new InvalidDataException($"Unsupported customization conversion: {task.Kind} -> {targetKind}.");
        if (task.SourceGenderRace is not { } sourceRace || task.TargetGenderRace is not { } targetRace)
            throw new InvalidDataException("Source and target playable race/gender codes are required.");
        if (!descriptor.SupportsRace(sourceRace))
            throw new InvalidDataException($"{descriptor.DisplayName} is not valid for {RaceNames.Describe(sourceRace)}.");
        if (!targetDescriptor.SupportsRace(targetRace))
            throw new InvalidDataException($"{targetDescriptor.DisplayName} is not valid for {RaceNames.Describe(targetRace)}.");
        if (CustomizationTargets.BlockReason(task.Kind, sourceRace, targetKind, targetRace) is { } blocked)
            throw new InvalidDataException(blocked);

        var oldId = ParseId(task.OldIdPadded);
        var newId = ParseId(task.NewIdPadded);
        reads ??= new PlanReads(task.ModDirectory);
        var folder = reads.Folder;
        var root = folder.Root;
        var source = new CustomizationPathEndpoint(task.Kind, sourceRace, oldId);

        // Textures (and face or skin materials) alone are offered to other races by the
        // TextureFanOutPlanner instead; anything with a model carries its race and ID inside it
        // and has exactly one target.
        var mod = PenumbraMod.Load(root);
        if (CustomizationDetection.CanFanOut(mod, source))
            throw new InvalidDataException("This root only holds textures or materials; choose where to add its paths instead.");

        if (oldId == newId && sourceRace == targetRace && task.Kind == targetKind)
            throw new InvalidDataException("Source and target customization roots are identical.");

        var target = new CustomizationPathEndpoint(targetKind, targetRace, newId);
        var resources = ReadResources(folder);
        var raceRoute = ResolveRoute(task, sourceRace, targetRace, source, resources, out var routeBlocked);
        var skeletonCopies = HairSkeletonCopies(task, mod, CustomizationPaths.Owner(source), CustomizationPaths.Owner(target), resources,
            raceRoute, folder);
        // The index keeps one file per game path, the last option's; every option's file is converted.
        var optionFiles = new List<(string GamePath, string Local)>();
        foreach (var container in mod.Containers)
        foreach (var (key, local) in container.FileEntries())
        {
            try { optionFiles.Add((Normalize(key), folder.Resolve(GamePath.ToLocal(local)))); }
            catch (InvalidDataException) { /* a path outside the mod folder is no file of the mod's */ }
        }
        var keys = new KeyRules(source, target, resources,
            path => gameData is { } files && files.FileExists(path), skeletonCopies.Keys, skeletonCopies.Built,
            LoadedMaterials(source, optionFiles, reads));
        bool Moves(string path) => CustomizationPaths.Moves(path, source, target);
        var missing = new List<string>();
        var assets = DiscoverAssets(root, resources.Files, optionFiles, Moves, reads, missing);
        task.MissingLocalFiles.Clear();
        task.MissingLocalFiles.UnionWith(optionFiles.Where(f => !File.Exists(f.Local))
            .Select(f => GamePath.NormalizeLocal(Path.GetRelativePath(root, f.Local))));
        foreach (var file in missing.Distinct(StringComparer.OrdinalIgnoreCase))
            task.Diagnostics.Add(new PlanDiagnostic("missing_local_file",
                $"The mod redirects a game path under this root to '{Path.GetRelativePath(root, file)}', which does not exist; it is skipped.",
                false));
        if (assets.Count == 0)
            throw new InvalidDataException(resources.FileSwaps.Keys.Any(Moves)
                ? $"This {descriptor.DisplayName.ToLowerInvariant()} root only holds file swaps, which cannot be converted. " +
                  "Convert the mod it swaps to instead."
                : $"No {descriptor.DisplayName.ToLowerInvariant()} root matched c{sourceRace:D4}/{descriptor.Token(oldId)}.");

        task.AllAssetFiles.Clear();
        task.AllAssetFiles.AddRange(assets);
        var keepInPlace = KeepInPlace(folder, mod, keys);
        var modFolder = Path.TrimEndingDirectorySeparator(root);
        foreach (var file in assets)
        {
            // Files behind shared material roots stay where they are; the target gets
            // additional keys pointing at them instead (see KeyRules). The mod folder itself
            // keeps its name, even one that names the source.
            var renamed = keepInPlace.Contains(file) || keys.IsSharedMaterialFile(file)
                ? file
                : modFolder + CustomizationPaths.Rewrite(file[modFolder.Length..], source, target);
            if (!string.Equals(file, renamed, StringComparison.OrdinalIgnoreCase))
                task.PlannedRenames.Add(new PlannedRename { OldPath = file, NewPath = renamed });

            if (!StructuredPathRewriter.HoldsPaths(file)) continue;
            var planned = new PlannedBinaryPatch { FilePath = file };
            foreach (var path in reads.Of(file))
            {
                var replacement = CustomizationPaths.RewriteOwnedReference(path, source, target);
                // An embedded texture is a dependency, not a destination declaration.
                // Only move it when a corresponding Files/FileSwaps mapping moves too.
                if (string.Equals(Path.GetExtension(file), ".mtrl", StringComparison.OrdinalIgnoreCase) &&
                    !resources.Files.ContainsKey(Normalize(path)) &&
                    !resources.FileSwaps.ContainsKey(Normalize(path)))
                    replacement = path;
                if (string.Equals(Path.GetExtension(file), ".mdl", StringComparison.OrdinalIgnoreCase) &&
                    sourceRace != targetRace)
                    replacement = CustomizationPaths.FixSkinMaterialReference(replacement, targetRace);
                if (!string.Equals(path, replacement, StringComparison.Ordinal))
                    planned.Patches.Add(new BinaryStringPatch { OldString = path, NewString = replacement });
            }
            if (planned.Patches.Count > 0)
            {
                // MTRL string offsets must be rebuilt when TexTools-style hair
                // ownership or fake-part suffixes make a path longer.
                if (string.Equals(Path.GetExtension(file), ".mtrl", StringComparison.OrdinalIgnoreCase))
                {
                    var replacements = planned.Patches.ToDictionary(p => p.OldString, p => p.NewString,
                        StringComparer.Ordinal);
                    try { _ = MtrlFile.RewritePaths(File.ReadAllBytes(file), replacements); }
                    catch (Exception ex) when (IsMalformed(ex))
                    {
                        task.Diagnostics.Add(new PlanDiagnostic("malformed_mtrl", $"{Path.GetFileName(file)}: {ex.Message}", true));
                    }
                }
                task.PlannedBinaryPatches.Add(planned);
            }
        }
        FreeNames(task);

        var uses = new ModFileUses(mod, folder);
        var materialDependencies = PlanMaterialDependencies(task, source, target, resources, keys, mod, uses, out var fallbacks, out var swapCopies);
        if (!routeBlocked) PlanDeformation(task, sourceRace, targetRace, source, raceRoute);
        // Adding to the mod keeps the source working: what the conversion changes is changed in
        // copies, and the target's paths are added beside the source's rather than moved. Converting
        // the mod in place keeps every other item working, one file at a time. (A new mod of only the
        // converted item leaves the others out.)
        var keepSource = task.PlanMode.KeepsSource();
        if (task.PlanMode != ConversionOutputMode.NewMod) KeepSourceFiles(task, uses, keys, target, resources, keepSource);
        new JsonPlan(task, folder, descriptor, source, target, resources, materialDependencies, fallbacks, swapCopies, keys, keepSource,
            FaceSkeletons(task, CustomizationPaths.Owner(source), CustomizationPaths.Owner(target), resources)).Run();
        // Both clans of a race load one model, and the extra skeleton with it.
        PlanExtraSkeleton(task, root, mod, descriptor, CustomizationPaths.Owner(source), CustomizationPaths.Owner(target), resources,
            skeletonCopies.Skeletons);
        var models = CollectOutputModels(task, folder, mod, keys);
        if (keepSource && task.OwnOption is { } own && PlanConvertedOption(task, root, descriptor, own) is { Moved: true } moved)
        {
            // The models now load from the converted item's own option.
            var paths = moved.MovedFiles.Select(f => f.GamePath).ToHashSet(StringComparer.Ordinal);
            models = [.. models.Select(m => m.GamePaths.Any(paths.Contains) ? m with { Options = [moved.Label!] } : m)];
        }
        WarnAboutUnloadedMaterials(task, folder, targetDescriptor, source, target, resources, models);
        task.OutputModels.AddRange(models);
    }

    /// <summary>
    /// A file whose new name another file has, one that does not move itself, gets a free name. Which
    /// game paths they load at is what can clash, and is checked on its own (target_conflict).
    /// </summary>
    private static void FreeNames(ConversionTask task)
    {
        var moving = task.PlannedRenames.Select(r => Path.GetFullPath(r.OldPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var taken = task.PlannedRenames.Select(r => Path.GetFullPath(r.NewPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var rename in task.PlannedRenames.Where(r => File.Exists(r.NewPath) && !moving.Contains(Path.GetFullPath(r.NewPath))))
        {
            var name = Path.ChangeExtension(rename.NewPath, null);
            for (var number = 2; File.Exists(rename.NewPath) || !taken.Add(Path.GetFullPath(rename.NewPath)); number++)
                rename.NewPath = $"{name}_{number}{Path.GetExtension(rename.OldPath)}";
        }
    }

    /// <summary>Whether reading or rewriting a file failed because of what is in it.</summary>
    private static bool IsMalformed(Exception ex)
        => ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or OverflowException;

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
    /// Adding to the mod with an option of the converted item's own: the files the conversion
    /// makes (the copies it changes, the materials it takes from the game) and the metadata it adds
    /// go into that option rather than beside the source's. Worked out on the definition as the
    /// other planned changes leave it, and made by a change of its own after them.
    /// </summary>
    private static ConvertedOptionOutcome PlanConvertedOption(ConversionTask task, string root,
        CustomizationKindDescriptor descriptor, ConvertedOptionRequest request)
    {
        var file = Path.Combine(root, PenumbraMod.MetaFileName);
        var newFiles = task.PlannedRenames.Where(r => r.KeepsOriginal).Select(r => r.NewPath)
            .Concat(task.PlannedGeneratedFiles.Select(g => g.FilePath))
            .Select(path => GamePath.NormalizeLocal(Path.GetRelativePath(root, path)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var planned = task.PlannedJsonChanges.FirstOrDefault(j => string.Equals(j.FilePath, file, StringComparison.OrdinalIgnoreCase));
        var raw = File.ReadAllText(file);
        if (CustomizationExecutor.ApplyJsonChanges(raw, planned?.Changes ?? [], out _) is not JsonObject after ||
            CustomizationExecutor.ParseJson(raw) is not JsonObject before)
            return ConvertedOptionOutcome.Nothing;

        var outcome = ConvertedOption.Move(PenumbraMod.FromJson(before), PenumbraMod.FromJson(after),
            newFiles.ToHashSet(StringComparer.Ordinal), request.Name, request.Description);
        if (outcome.Refusal is { } reason)
            task.Diagnostics.Add(new PlanDiagnostic("converted_option_refused",
                $"The converted {descriptor.DisplayName.ToLowerInvariant()} gets no option of its own: {reason} " +
                "Everything is added beside the original's.", false));
        if (outcome.Kept is { } kept) task.Diagnostics.Add(new PlanDiagnostic("converted_option_kept", kept, false));
        if (!outcome.Moved) return outcome;
        if (outcome.Placement is { } placement) task.ConvertedPlacements.Add(placement);

        if (planned == null) task.PlannedJsonChanges.Add(planned = new PlannedJsonChange { FilePath = file });
        var count = outcome.MovedFiles.Select(f => f.GamePath).Distinct().Count();
        planned.Changes.Add(new JsonFieldChange
        {
            JsonPath   = "<root>.Groups",
            ChangeType = JsonChangeTypes.ConvertedOption,
            OldValue   = (count == 1 ? "1 new file" : $"{count} new files") +
                         (outcome.Manipulations switch { 0 => string.Empty, 1 => ", 1 metadata entry", var n => $", {n} metadata entries" }),
            NewValue   = ConvertedOptionSummary(outcome),
            Data       = JsonSerializer.Serialize(new CustomizationExecutor.ConvertedOptionData(request.Name, request.Description, newFiles)),
        });
        return outcome;
    }

    /// <summary>What the preview says of the converted item's own option: "Converted / Miqo'te Female (new option, switched on)".</summary>
    internal static string ConvertedOptionSummary(ConvertedOptionOutcome outcome)
        => $"{outcome.Label} (new option, switched on" +
           (outcome.Placement?.TurnedMulti == true ? "; the group becomes multi-select)" : ")");

    /// <summary>
    /// Adding to the mod leaves the source's files as they are. A file the conversion changes is
    /// copied, under the name converting in place would give it, and the copy is changed; a file
    /// it leaves as it is (a texture, say) is not copied, and the target's paths load the same
    /// file. Models are always copied, so leaving out mesh groups never edits the source's.
    /// Only files the target's paths load are copied: another file the conversion would patch in
    /// place (a model of another hair loading the same material, say) stays the source's.
    /// <para>
    /// In place, that goes for the files a path that stays loads too (one tail model for two
    /// tails), and only those: they keep their name, and the change is made in a copy. What they
    /// name at paths that move away still follows, so another hair keeps the textures it borrows
    /// from the converted one; a file that needs nothing else (a material) needs no copy, since
    /// it then loads the same for both.
    /// </para>
    /// </summary>
    private static void KeepSourceFiles(ConversionTask task, ModFileUses uses, KeyRules keys, CustomizationPathEndpoint target,
        ModResourceIndex resources, bool keepSource)
    {
        bool IsLoaded(string file) => uses.Loading(file, key => keys.Target(key) != null).Count > 0;
        bool Stays(string file) => keepSource || uses.Loading(file, key => keys.Target(key) == null).Count > 0;
        bool Moves(BinaryStringPatch patch) => resources.Files.ContainsKey(Normalize(patch.OldString)) ||
                                               resources.FileSwaps.ContainsKey(Normalize(patch.OldString));

        var follow = keepSource ? [] : task.PlannedBinaryPatches.Select(p => (p.FilePath, p.Patches))
            .Concat(task.PlannedMdlChanges.Select(m => (m.FilePath, Patches: m.PathReplacements)))
            .Where(p => Stays(p.FilePath) && p.Patches.Any(Moves))
            .Select(p =>
            {
                var patch = new PlannedBinaryPatch { FilePath = p.FilePath };
                patch.Patches.AddRange(p.Patches.Where(Moves));
                return patch;
            })
            .ToList();
        bool OnlyFollows(PlannedBinaryPatch patch) => !keepSource && patch.Patches.All(Moves) &&
                                                      !patch.FilePath.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase);
        task.PlannedBinaryPatches.RemoveAll(p => Stays(p.FilePath) && (OnlyFollows(p) || !IsLoaded(p.FilePath)));
        task.PlannedMdlChanges.RemoveAll(m => Stays(m.FilePath) && !IsLoaded(m.FilePath));

        var changed = task.PlannedBinaryPatches.Select(p => p.FilePath)
            .Concat(task.PlannedMdlChanges.Select(m => m.FilePath))
            .Concat(task.AllAssetFiles.Where(f => f.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => Stays(f) && IsLoaded(f))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var renamed = task.PlannedRenames.ToDictionary(r => Path.GetFullPath(r.OldPath), r => Path.GetFullPath(r.NewPath),
            StringComparer.OrdinalIgnoreCase);
        task.PlannedRenames.RemoveAll(r => Stays(r.OldPath));

        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var taken = task.PlannedRenames.Select(r => Path.GetFullPath(r.NewPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suffix = $"_c{target.GenderRace:D4}{CustomizationKinds.Get(target.Kind).Token(target.ModelId)}";
        foreach (var file in changed)
        {
            // A file that keeps its name in place (a shared material, or one whose name holds no
            // root) needs a name of its own beside the original.
            var copy = renamed.GetValueOrDefault(file, file);
            for (var number = 1; string.Equals(copy, file, StringComparison.OrdinalIgnoreCase) || File.Exists(copy) || taken.Contains(copy); number++)
                copy = Path.Combine(Path.GetDirectoryName(file)!,
                    Path.GetFileNameWithoutExtension(file) + suffix + (number > 1 ? $"_{number}" : string.Empty) + Path.GetExtension(file));
            taken.Add(copy);
            copies[file] = copy;
            task.PlannedRenames.Add(new PlannedRename { OldPath = file, NewPath = copy, KeepsOriginal = true });
        }

        foreach (var patch in task.PlannedBinaryPatches)
            patch.FilePath = copies.GetValueOrDefault(Path.GetFullPath(patch.FilePath), patch.FilePath);
        foreach (var change in task.PlannedMdlChanges)
            change.FilePath = copies.GetValueOrDefault(Path.GetFullPath(change.FilePath), change.FilePath);
        task.PlannedBinaryPatches.AddRange(follow);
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
            IReadOnlyList<MdlMeshGroup> groups = [];
            string? error = null;
            try
            {
                groups = MdlMeshGroups.Describe(File.ReadAllBytes(full))
                    .Select(g => replacements.TryGetValue(g.Material, out var material)
                        ? g with { Material = material, IsSkin = ResourceReferences.IsSkinMaterial(material) }
                        : g)
                    .ToList();
            }
            catch (UnsupportedMdlVersionException ex) when (ex.Version == MdlFile.Version5)
            {
                error = "MDL version 5 models cannot be edited. Re-export the model with a current tool.";
            }
            catch (Exception ex)
            {
                error = $"The model cannot be read: {ex.Message}";
            }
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
                var renamed = CustomizationPaths.RewriteOwnedReference(material, source, target);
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
                                GearConversionExecutor.MergeHint, true));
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

    /// <summary>
    /// The changes a conversion makes to the mod's definition, in the order they are found in it, and the
    /// target's paths that more than one file would take.
    /// </summary>
    /// <param name="keepSource">
    /// Add the target's paths beside the source's instead of moving them, and add the target's
    /// own metadata beside the source's instead of editing it.
    /// </param>
    /// <param name="skeletonFor">The skeleton the target's EST entry names in place of the one the source's names, or null to keep it.</param>
    private sealed class JsonPlan(ConversionTask task, ModFolder folder,
        CustomizationKindDescriptor descriptor, CustomizationPathEndpoint source,
        CustomizationPathEndpoint target, ModResourceIndex resources,
        IReadOnlyDictionary<string, Dictionary<string, string>> materialDependencies, Fallbacks fallbacks,
        IReadOnlyDictionary<(string Key, string Swap), string> swapCopies, KeyRules keys, bool keepSource,
        Func<ushort, ushort?> skeletonFor)
    {
        private readonly Dictionary<string, string> _renameMap = task.PlannedRenames.ToDictionary(
            rename => Normalize(Path.GetRelativePath(folder.Root, rename.OldPath)),
            rename => Normalize(Path.GetRelativePath(folder.Root, rename.NewPath)),
            StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _copied = task.PlannedRenames.Where(rename => rename.KeepsOriginal)
            .Select(rename => Normalize(Path.GetRelativePath(folder.Root, rename.OldPath)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        private readonly (string Race, string Gender) _sourceNames = GenderRaces.Names(source.GenderRace);
        private readonly (string Race, string Gender) _targetNames = GenderRaces.Names(target.GenderRace);

        /// <summary>Paths of the target's that the mod redirects itself.</summary>
        private readonly SortedSet<string> _occupied = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Paths of the target's that different files of the source's would take.</summary>
        private readonly SortedSet<string> _clashing = new(StringComparer.OrdinalIgnoreCase);

        // Skeleton entries name the model, which both clans of a race share.
        private readonly CustomizationPathEndpoint _modelSource = CustomizationPaths.Owner(source);
        private readonly CustomizationPathEndpoint _modelTarget = CustomizationPaths.Owner(target);

        public void Run()
        {
            foreach (var jsonFile in PenumbraMod.DefinitionFiles(folder.Root).Where(File.Exists))
            {
                var node = CustomizationExecutor.ParseJson(File.ReadAllText(jsonFile));
                if (node == null) continue;
                var changes = new List<JsonFieldChange>();
                Walk(node, "<root>", changes);
                AddFallbacks(fallbacks.Files, JsonChangeTypes.DependencyFiles, changes);
                AddFallbacks(fallbacks.Swaps, JsonChangeTypes.DependencySwaps, changes);
                if (changes.Count == 0) continue;
                var file = new PlannedJsonChange { FilePath = jsonFile };
                file.Changes.AddRange(changes);
                task.PlannedJsonChanges.Add(file);
            }

            // Renaming onto a path the mod already redirects replaces the mod's own file (another
            // hair of a pack at the target ID, say), which the gear planner refuses as well.
            if (_occupied.Count > 0)
                task.Diagnostics.Add(new PlanDiagnostic("target_conflict",
                    $"The mod already redirects {_occupied.Count} of the target's path(s) itself, such as {_occupied.First()}; " +
                    "converting would replace them. Choose another target, or remove those from the mod first.", true));
            if (_clashing.Count > 0)
                task.Diagnostics.Add(new PlanDiagnostic("target_conflict",
                    $"Different files of the source would take the same path of the target, such as {_clashing.First()}; " +
                    "only one of them would be left. Remove one from the mod, or give each its own option.", true));
        }

        private bool SameContent(bool files, string? a, string? b)
        {
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (!files || a == null || b == null) return false;
            var (first, second) = (Path.Combine(folder.Root, GamePath.ToLocal(a)), Path.Combine(folder.Root, GamePath.ToLocal(b)));
            return File.Exists(first) && File.Exists(second) && File.ReadAllBytes(first).AsSpan().SequenceEqual(File.ReadAllBytes(second));
        }

        private void AddFallbacks(Dictionary<string, string> added, string changeType, List<JsonFieldChange> changes)
        {
            if (added.Count == 0) return;
            task.CustomizationOutputKeys.UnionWith(added.Keys.Select(Normalize));
            changes.Add(new JsonFieldChange { JsonPath = "<root>.DefaultData", ChangeType = changeType,
                NewValue = JsonSerializer.Serialize(added) });
        }

        private void Walk(JsonNode? node, string path, List<JsonFieldChange> changes)
        {
            if (node is JsonObject obj)
            {
                var additions = Additions(obj);
                if (additions.Count > 0)
                {
                    task.CustomizationOutputKeys.UnionWith(additions.Keys.Select(Normalize));
                    changes.Add(new JsonFieldChange { JsonPath = path, ChangeType = JsonChangeTypes.DependencyFiles,
                        NewValue = JsonSerializer.Serialize(additions) });
                }
                if (descriptor.SupportsEst &&
                    string.Equals(Json.GetString(obj["Type"]), "Est", StringComparison.OrdinalIgnoreCase) &&
                    obj["Manipulation"] is JsonObject est)
                    Retarget(obj, path, EstEdits(est), changes);
                if (Json.GetString(obj["Type"]) is { } shapeType &&
                    (shapeType.Equals("Shp", StringComparison.OrdinalIgnoreCase) || shapeType.Equals("Atr", StringComparison.OrdinalIgnoreCase)) &&
                    obj["Manipulation"] is JsonObject shape)
                    Retarget(obj, path, ShapeEdits(shape), changes);

                foreach (var (key, value) in obj.ToList())
                {
                    if (key is "Files" or "FileSwaps" && value is JsonObject dict)
                    {
                        var produced = new HashSet<string>(dict.Select(p => Normalize(p.Key)), StringComparer.OrdinalIgnoreCase);
                        // Keys this conversion leaves where they are, which a moved key must not land on.
                        // Adding beside the source leaves every key where it is.
                        var staying = dict.Where(p => keepSource || keys.Target(p.Key) == null)
                            .Select(p => Normalize(p.Key))
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        // What each converted path gets, to find two of the source's going to one (a shared hair root's).
                        var taken = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                        var added = new JsonObject();
                        var variantAdditions = new JsonObject();
                        foreach (var (dictKey, dictValue) in dict.ToList())
                        {
                            var newKey = keys.Target(dictKey);
                            if (newKey != null && !taken.TryAdd(Normalize(newKey), Json.GetString(dictValue)) &&
                                !SameContent(key == "Files", taken[Normalize(newKey)], Json.GetString(dictValue)))
                                _clashing.Add(Normalize(newKey));
                            // A copy is the target's alone: a path that stays keeps loading the original.
                            var isCopied = key == "Files" && dictValue is JsonValue original && original.TryGetValue<string>(out var originalLocal) &&
                                           _copied.Contains(Normalize(originalLocal));
                            var isAdded = keepSource || isCopied && keys.IsShared(dictKey);
                            // A hair skeleton rebuilt for the target race: its key loads the new file, beside the source's.
                            if (newKey != null && key == "Files" && dictValue is JsonValue sourceValue &&
                                sourceValue.TryGetValue<string>(out var sourceLocal) && !Path.IsPathRooted(sourceLocal) &&
                                keys.BuiltFor(dictKey, folder.Resolve(GamePath.ToLocal(sourceLocal))) is { } built)
                            {
                                produced.Add(Normalize(newKey));
                                task.CustomizationOutputKeys.Add(Normalize(newKey));
                                added[newKey] = built;
                                continue;
                            }
                            if (newKey != null)
                            {
                                if (staying.Contains(Normalize(newKey))) _occupied.Add(Normalize(newKey));
                                produced.Add(Normalize(newKey));
                                task.CustomizationOutputKeys.Add(Normalize(newKey));
                                if (key == "FileSwaps" && SwapCopy(dictKey, dictValue) != null)
                                {
                                    // The target loads the copy of the swapped material instead (see Additions).
                                    if (!keepSource && !keys.IsShared(dictKey))
                                        changes.Add(new JsonFieldChange { JsonPath = $"{path}.{key}[key]", OldValue = dictKey,
                                            ChangeType = JsonChangeTypes.PathKeyRemove });
                                    continue;
                                }
                                if (!isAdded)
                                    changes.Add(new JsonFieldChange { JsonPath = $"{path}.{key}[key]", OldValue = dictKey, NewValue = newKey,
                                        ChangeType = keys.IsShared(dictKey) ? JsonChangeTypes.PathKeyCopy : JsonChangeTypes.PathKey });
                            }

                            if (dictValue is not JsonValue dv || !dv.TryGetValue<string>(out var valueText)) continue;
                            var normalized = Normalize(valueText);
                            string replacement;
                            if (key == "Files")
                                replacement = _renameMap.TryGetValue(normalized, out var mapped) && (newKey != null || !isCopied) ? mapped : valueText;
                            else
                                // Penumbra looks a swap up once and loads what it names from the game, whatever the mod
                                // has at that path, so it stays however the mod's own file moves.
                                replacement = valueText;
                            if (isAdded)
                            {
                                if (newKey != null) added[newKey] = replacement;
                            }
                            else if (replacement != valueText)
                                changes.Add(new JsonFieldChange { JsonPath = $"{path}.{key}[{dictKey}]", OldValue = valueText, NewValue = replacement,
                                    ChangeType = JsonChangeTypes.PathValue });
                            if (newKey != null)
                                foreach (var extra in keys.ExtraTargetVariants(newKey))
                                    variantAdditions[extra] = replacement;
                        }
                        foreach (var (extra, extraValue) in variantAdditions.ToList())
                            if (produced.Contains(Normalize(extra))) variantAdditions.Remove(extra);
                            else
                            {
                                task.CustomizationOutputKeys.Add(Normalize(extra));
                                variantAdditions.Remove(extra);
                                added[extra] = extraValue;
                            }
                        if (added.Count > 0)
                            changes.Add(new JsonFieldChange { JsonPath = path,
                                ChangeType = key == "Files" ? JsonChangeTypes.DependencyFiles : JsonChangeTypes.DependencySwaps,
                                NewValue = added.ToJsonString() });
                        continue;
                    }
                    Walk(value, path + "." + key, changes);
                }
            }
            else if (node is JsonArray array)
                for (var i = 0; i < array.Count; i++) Walk(array[i], $"{path}[{i}]", changes);
            // Beside the source, every other mention of it stays the source's.
            else if (!keepSource && node is JsonValue value && value.TryGetValue<string>(out var text))
            {
                var replacement = CustomizationPaths.Rewrite(text, source, target);
                if (replacement != text)
                    changes.Add(new JsonFieldChange { JsonPath = path, OldValue = text, NewValue = replacement,
                        ChangeType = JsonChangeTypes.PathString });
            }
        }

        // The files a container gets for the target beside those it has: the game's materials its models
        // load, and the copies of those it swaps in.
        private Dictionary<string, string> Additions(JsonObject container)
        {
            var additions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var own = container["Files"] as JsonObject ?? [];
            foreach (var (modelKey, value) in own)
            {
                if (!keys.LoadsTarget(modelKey) || value is not JsonValue v || !v.TryGetValue<string>(out var local)) continue;
                var full = folder.Resolve(local.Replace('/', Path.DirectorySeparatorChar));
                if (!materialDependencies.TryGetValue(full, out var dependencies)) continue;
                foreach (var (gamePath, destination) in dependencies) additions[gamePath] = destination;
            }
            var copies = (container["FileSwaps"] as JsonObject ?? [])
                .Select(s => (Moved: keys.Target(s.Key), Copy: SwapCopy(s.Key, s.Value)))
                .Where(s => s is { Moved: not null, Copy: not null })
                .ToList();
            foreach (var (moved, copy) in copies) additions[moved!] = copy!;
            foreach (var (moved, copy) in copies)
                foreach (var extra in keys.ExtraTargetVariants(moved!))
                    if (!resources.Files.ContainsKey(Normalize(extra)) && !resources.FileSwaps.ContainsKey(Normalize(extra)))
                        additions.TryAdd(extra, copy!);
            if (additions.Count == 0) return additions;

            // The container may have a file at such a path itself. One the conversion moves there is what
            // the source loads, so it stays; one that was there already is another item's.
            foreach (var (ownKey, _) in own)
            {
                var moved = keys.Target(ownKey);
                if (moved != null)
                    foreach (var gamePath in keys.ExtraTargetVariants(moved).Prepend(moved)) additions.Remove(Normalize(gamePath));
                if ((keepSource || moved == null) && additions.Remove(Normalize(ownKey))) _occupied.Add(Normalize(ownKey));
            }
            return additions;
        }

        private string? SwapCopy(string key, JsonNode? swapped)
            => swapped is JsonValue value && value.TryGetValue<string>(out var path)
                ? swapCopies.GetValueOrDefault((Normalize(key), Normalize(path)))
                : null;

        // A manipulation of the source's becomes the target's: edited where it is when converting in
        // place, or copied and the copy added to the same option when the source keeps its own.
        private void Retarget(JsonObject manipulation, string path, List<JsonFieldChange> edits, List<JsonFieldChange> changes)
        {
            if (edits.Count == 0) return;
            if (!keepSource)
            {
                foreach (var edit in edits)
                {
                    edit.JsonPath = $"{path}.Manipulation.{edit.JsonPath}";
                    changes.Add(edit);
                }
                return;
            }

            var copy = (JsonObject)manipulation.DeepClone();
            var fields = (JsonObject)copy["Manipulation"]!;
            foreach (var edit in edits)
                fields[edit.JsonPath] = edit.ChangeType == JsonChangeTypes.NumericId
                    ? JsonValue.Create(int.Parse(edit.NewValue))
                    : JsonValue.Create(edit.NewValue);
            changes.Add(new JsonFieldChange
            {
                JsonPath   = ManipulationsEntry().Replace(path, string.Empty),
                ChangeType = JsonChangeTypes.ManipulationInsert,
                OldValue   = GearManipulations.Describe(manipulation),
                NewValue   = copy.ToJsonString(),
            });
        }

        // Shape (Shp) and attribute (Atr) switches name a hair or face by slot and ID, and the race it is
        // for by GenderRaceCondition. One for this very ID is the converted item's own and moves with it;
        // one without an ID applies to every hair or face of its race, which this conversion is not about.
        // Penumbra compares the ID with the character's own (101 for a Xaela face), not with the model's.
        // Each edit's JsonPath is the field it changes.
        private List<JsonFieldChange> ShapeEdits(JsonObject shape)
        {
            var edits = new List<JsonFieldChange>();
            var slot = source.Kind switch { AssetKind.Hair => "Hair", AssetKind.Face => "Face", _ => null };
            if (slot == null || !string.Equals(Json.GetString(shape["Slot"]), slot, StringComparison.OrdinalIgnoreCase)) return edits;
            if (!Json.TryGetInt(shape["Id"], out var id) || id != source.ModelId) return edits;
            var hasRace = Json.TryGetInt(shape["GenderRaceCondition"], out var race) && race != 0;
            if (hasRace && race != source.GenderRace) return edits;

            if (source.ModelId != target.ModelId)
                edits.Add(IdChange(shape, "Id", source.ModelId.ToString(), target.ModelId.ToString()));
            if (hasRace && source.GenderRace != target.GenderRace)
                edits.Add(IdChange(shape, "GenderRaceCondition", source.GenderRace.ToString(), target.GenderRace.ToString()));
            return edits;
        }

        private List<JsonFieldChange> EstEdits(JsonObject est)
        {
            var edits = new List<JsonFieldChange>();
            if (!Json.TryGetInt(est["SetId"], out var setId) || setId != _modelSource.ModelId) return edits;
            // Hair and face share the same identifier space; the slot tells them apart.
            if (!string.Equals(Json.GetString(est["Slot"]), source.Kind.ToString(), StringComparison.OrdinalIgnoreCase)) return edits;
            if (Json.GetString(est["Race"]) is { } race && !race.Equals(_sourceNames.Race, StringComparison.OrdinalIgnoreCase)) return edits;
            if (Json.GetString(est["Gender"]) is { } gender && !gender.Equals(_sourceNames.Gender, StringComparison.OrdinalIgnoreCase)) return edits;
            if (_modelSource.ModelId != _modelTarget.ModelId)
                edits.Add(IdChange(est, "SetId", _modelSource.ModelId.ToString("D4"), _modelTarget.ModelId.ToString("D4")));
            if (Json.TryGetInt(est["Entry"], out var entry) && skeletonFor((ushort)entry) is { } replacement && replacement != entry)
                edits.Add(IdChange(est, "Entry", entry.ToString(), replacement.ToString()));
            // Only real edits: an unchanged value would count as a failed change at apply time.
            if (est["Race"] is not null && _sourceNames.Race != _targetNames.Race)
                edits.Add(new JsonFieldChange { JsonPath = "Race", OldValue = _sourceNames.Race, NewValue = _targetNames.Race,
                    ChangeType = JsonChangeTypes.PathString });
            if (est["Gender"] is not null && _sourceNames.Gender != _targetNames.Gender)
                edits.Add(new JsonFieldChange { JsonPath = "Gender", OldValue = _sourceNames.Gender, NewValue = _targetNames.Gender,
                    ChangeType = JsonChangeTypes.PathString });
            return edits;
        }

        /// <summary>Another ID in a manipulation's field, written as a number or as text like the one there.</summary>
        private static JsonFieldChange IdChange(JsonObject fields, string field, string oldId, string newId) => new()
        {
            JsonPath   = field,
            ChangeType = fields[field]?.GetValueKind() == JsonValueKind.String ? JsonChangeTypes.NumericIdString : JsonChangeTypes.NumericId,
            OldValue   = oldId,
            NewValue   = newId,
        };
    }

    /// <summary>The end of a manipulation's JSON path that names it within its option.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\.Manipulations\[\d+\]$")]
    private static partial System.Text.RegularExpressions.Regex ManipulationsEntry();

    /// <summary>
    /// Local files that must keep their name because a key that is copied or skipped
    /// (shared material root, unused Hrothgar variant) still points at them.
    /// </summary>
    private static HashSet<string> KeepInPlace(ModFolder folder, PenumbraMod mod, KeyRules keys)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var container in mod.Containers)
        foreach (var (key, local) in container.FileEntries())
        {
            if (!keys.IsShared(key) && !keys.IsSkipped(key)) continue;
            try { result.Add(folder.Resolve(GamePath.ToLocal(local))); }
            catch (InvalidDataException) { /* reported by path validation */ }
        }
        return result;
    }

    /// <summary>
    /// Hair and face physics bones come from an extra skeleton selected by the EST table
    /// for the exact race and ID. The converted model was built for the source's skeleton,
    /// so the target must load that skeleton rather than its own vanilla one. Unless the
    /// mod's default option already sets the source entry (retargeted with the rest of the
    /// metadata), the source's effective default is written explicitly for the target.
    /// Options that override it keep doing so, because Penumbra applies option
    /// manipulations over the default ones.
    /// </summary>
    /// <param name="copied">The hair skeletons the conversion copies to the target race (see <see cref="HairSkeletonCopies"/>).</param>
    private void PlanExtraSkeleton(ConversionTask task, string root, PenumbraMod mod, CustomizationKindDescriptor descriptor,
        CustomizationPathEndpoint source, CustomizationPathEndpoint target, ModResourceIndex resources, IReadOnlySet<ushort> copied)
    {
        if (!descriptor.SupportsEst || source.Kind != target.Kind) return;
        var extra = ExtraSkeletons.Of(source.Kind)!;
        var estPath = extra.Table;

        // The skeletons the converted target loads: what options set for the source (retargeted
        // with the rest of the metadata), what the mod already sets for the target, and its default.
        var optionSkeletons = resources.EstOverrides
            .Where(o => o.Key == new EstOverrideKey(source.Kind, source.GenderRace, source.ModelId) ||
                        o.Key == new EstOverrideKey(target.Kind, target.GenderRace, target.ModelId))
            .Select(o => o.Value)
            .ToList();
        bool ExistsFor(ushort skeleton, ushort race) => extra.Skeleton(race, skeleton) is var path &&
                                                        (resources.Files.ContainsKey(path) || resources.FileSwaps.ContainsKey(path) ||
                                                         gameData is not { } files || files.FileExists(path));
        bool Exists(ushort skeleton) => copied.Contains(skeleton) || ExistsFor(skeleton, target.GenderRace);

        var defaultSource = FindEst(mod.Default, source);
        if (defaultSource == null && FindEst(mod.Default, target) is { } definedTarget)
        {
            // The mod's default option already defines the target explicitly.
            WarnAboutHairSkeletons(task, descriptor, target, [.. optionSkeletons, definedTarget], Exists);
            return;
        }

        // The source's default: the mod's default option, else the table the mod supplies,
        // else the game's table.
        ushort defaultSkeleton = 0, targetVanilla = 0;
        if (defaultSource is { } explicitDefault)
            defaultSkeleton = explicitDefault;
        else
        {
            byte[]? estBytes;
            try
            {
                estBytes = resources.Files.TryGetValue(estPath, out var local) ? File.ReadAllBytes(local) : gameData?.ReadFile(estPath);
                if (estBytes == null)
                {
                    task.Diagnostics.Add(new PlanDiagnostic("est_unavailable",
                        $"{estPath} is unavailable, so the extra skeleton of {source.Kind} c{source.GenderRace:D4} #{source.ModelId} " +
                        "could not be copied to the target; physics may not transfer.", false));
                    return;
                }
                ExtraSkeletonTable.TryGet(estBytes, source.GenderRace, source.ModelId, out defaultSkeleton);
                ExtraSkeletonTable.TryGet(estBytes, target.GenderRace, target.ModelId, out targetVanilla);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                task.Diagnostics.Add(new PlanDiagnostic("est_invalid", $"{estPath} could not be read: {ex.Message}", false));
                return;
            }
        }

        // The skeleton an option sets for the source (the last one the mod defines, should several options
        // set different ones) and the default must exist for the target race. One the source race does
        // not have either is no skeleton at all: the game's table says so with entry 1, for instance.
        var used = resources.EstOverrides
            .Where(o => o.Key == new EstOverrideKey(source.Kind, source.GenderRace, source.ModelId))
            .Select(o => o.Value)
            .Append(defaultSkeleton)
            .Where(id => id != 0 && ExistsFor(id, source.GenderRace))
            .Distinct();
        var defaultAvailable = true;
        foreach (var skeleton in used)
        {
            if (Exists(skeleton)) continue;
            var skeletonPath = extra.Skeleton(target.GenderRace, skeleton);
            if (skeleton == defaultSkeleton) defaultAvailable = false;
            // A face's option entries name the target's own skeleton instead (see FaceSkeletons).
            if (source.Kind == AssetKind.Face && skeleton != defaultSkeleton) continue;
            task.Diagnostics.Add(new PlanDiagnostic("extra_skeleton_missing",
                $"The source uses extra skeleton {extra.Letter}{skeleton:D4}, which does not exist for {RaceNames.Describe(target.GenderRace)} " +
                $"({skeletonPath}); " + (source.Kind == AssetKind.Face
                    ? "the converted face keeps the race's own face skeleton."
                    : $"physics bones of the converted {descriptor.DisplayName.ToLowerInvariant()} may not move."), false));
        }

        // An explicit default entry is retargeted with the rest of the metadata, and a target whose own
        // skeleton is the one the source loads needs no entry to say so.
        var inserts = defaultSource == null && defaultAvailable && defaultSkeleton != targetVanilla;
        WarnAboutHairSkeletons(task, descriptor, target,
            [.. optionSkeletons, defaultSource != null || inserts ? defaultSkeleton : targetVanilla], Exists);
        if (!inserts) return;

        var file = Path.Combine(root, PenumbraMod.MetaFileName);
        const string jsonPath = "<root>.DefaultData";

        var (race, gender) = GenderRaces.Names(target.GenderRace);
        var manipulation = new JsonObject
        {
            ["Type"] = "Est",
            ["Manipulation"] = new JsonObject
            {
                ["Entry"] = defaultSkeleton,
                ["Gender"] = gender,
                ["Race"] = race,
                ["SetId"] = target.ModelId,
                ["Slot"] = source.Kind.ToString(),
            },
        };
        var planned = task.PlannedJsonChanges.FirstOrDefault(j => string.Equals(j.FilePath, file, StringComparison.OrdinalIgnoreCase));
        if (planned == null) task.PlannedJsonChanges.Add(planned = new PlannedJsonChange { FilePath = file });
        planned.Changes.Add(new JsonFieldChange
        {
            JsonPath = jsonPath,
            ChangeType = JsonChangeTypes.ManipulationInsert,
            OldValue = $"Est {source.Kind} c{target.GenderRace:D4} #{target.ModelId} " +
                       $"(target vanilla {extra.Letter}{targetVanilla:D4}, source default {extra.Letter}{defaultSkeleton:D4})",
            NewValue = manipulation.ToJsonString(),
        });
    }

    /// <param name="Keys">Each source key with the target race's key it is copied to.</param>
    /// <param name="Built">The files made for the target race, by the source key they are for (see <see cref="BuiltFile"/>).</param>
    /// <param name="Skeletons">The skeletons the target race gets.</param>
    private sealed record SkeletonCopies(IReadOnlyDictionary<string, string> Keys, IReadOnlyDictionary<string, List<BuiltFile>> Built,
        IReadOnlySet<ushort> Skeletons);

    /// <summary>A file made for the target from the mod's file <paramref name="Source"/>, at <paramref name="Local"/> in the mod folder.</summary>
    private sealed record BuiltFile(string Source, string Local);

    /// <summary>
    /// A hair skeleton the mod ships for the source race and names in an EST entry (Instant Edit's
    /// custom hair skeletons, h1000-h9999), which the target race has none of: the target race gets
    /// it under keys added beside the source's, so the converted hair keeps its physics bones. The
    /// skeleton and its physics file are rebuilt for the target race (see <see cref="RebuildHairSkeleton"/>);
    /// where that cannot be done, and for the folder's other files, the source's files are loaded as they are.
    /// </summary>
    private SkeletonCopies HairSkeletonCopies(ConversionTask task, PenumbraMod mod, CustomizationPathEndpoint source,
        CustomizationPathEndpoint target, ModResourceIndex resources, RaceRoute? route, ModFolder folder)
    {
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var built = new Dictionary<string, List<BuiltFile>>(StringComparer.OrdinalIgnoreCase);
        var skeletons = new SortedSet<ushort>();
        if (source.Kind != AssetKind.Hair || target.Kind != AssetKind.Hair || source.GenderRace == target.GenderRace ||
            gameData is not { } files)
            return new(keys, built, skeletons);

        var shipped = resources.Files.Keys.Concat(resources.FileSwaps.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var skeleton in mod.Containers.Select(c => FindEst(c, source)).OfType<ushort>().Where(id => id != 0).Distinct())
        {
            var targetFile = ExtraSkeletons.Hair.Skeleton(target.GenderRace, skeleton);
            if (resources.Files.ContainsKey(targetFile) || resources.FileSwaps.ContainsKey(targetFile) || files.FileExists(targetFile)) continue;
            var moved = shipped
                .Select(key => (Key: key, Target: CustomizationPaths.HairSkeletonPathFor(key, skeleton, source.GenderRace, target.GenderRace)))
                .Where(m => m.Target != null)
                .ToList();
            // A skeleton the mod doesn't ship is the game's or nobody's (see PlanExtraSkeleton).
            if (!moved.Any(m => string.Equals(m.Target, targetFile, StringComparison.Ordinal))) continue;
            foreach (var (key, copy) in moved) keys[Normalize(key)] = copy!;
            skeletons.Add(skeleton);
            var problem = route == null
                ? "the racial deformation is unavailable"
                : RebuildHairSkeleton(task, folder, mod, skeleton, source, target, resources, route, built);
            task.Diagnostics.Add(problem == null
                ? new PlanDiagnostic("race_skeleton_rebuilt",
                    $"{RaceNames.Describe(target.GenderRace)} has no hair skeleton h{skeleton:D4}, so the mod's " +
                    $"{RaceNames.Describe(source.GenderRace)} one is rebuilt for it: the physics bones rest around the " +
                    $"{RaceNames.Describe(target.GenderRace)} head where the converted hair is. The physics file keeps the " +
                    "collision shapes made for the source race's body.", false)
                : new PlanDiagnostic("race_skeleton_copied",
                    $"{RaceNames.Describe(target.GenderRace)} has no hair skeleton h{skeleton:D4}, and the mod's " +
                    $"{RaceNames.Describe(source.GenderRace)} one could not be rebuilt for it ({problem}), so it is copied as it is: " +
                    "the parts of the hair that move with physics will sit where the source race's head is, off the " +
                    "converted hair.", false));
        }
        return new(keys, built, skeletons);
    }

    /// <summary>
    /// Makes the target race's own files of a hair skeleton the mod ships for the source race. The
    /// game binds the physics bones at the rest places the skeleton file gives them, measured from
    /// its first bone, the race's head in model space: the source race's file would bind them
    /// around the source race's head, off the reshaped model. So the skeleton takes the head bone
    /// and header of one of the target race's own hair skeletons, and each physics bone moves the
    /// way the racial deformation moves the model's vertices weighted to it. The physics file's
    /// tips, attracts and pins move the same way (see <see cref="HairPhysicsRace"/>). The mod's
    /// options may each have a skeleton or physics of their own; every one of them is rebuilt.
    /// </summary>
    /// <param name="built">Receives the rebuilt files, by the source key they are for.</param>
    /// <returns>Why the skeleton, or one an option has, cannot be rebuilt, or null when all were.</returns>
    private string? RebuildHairSkeleton(ConversionTask task, ModFolder folder, PenumbraMod mod, ushort skeleton,
        CustomizationPathEndpoint source, CustomizationPathEndpoint target, ModResourceIndex resources, RaceRoute route,
        Dictionary<string, List<BuiltFile>> built)
    {
        if (hairSkeletons == null || gameData == null) return "the game's skeleton reader is unavailable";
        var sourceKey = ExtraSkeletons.Hair.Skeleton(source.GenderRace, skeleton);
        var skeletonFiles = FilesAt(sourceKey);
        if (skeletonFiles.Count == 0) return "the mod loads it through a file swap";

        byte[] template;
        SkeletonBone head;
        try
        {
            template = HairSkeletonTemplate(target.GenderRace)
                ?? throw new InvalidDataException($"the game has no hair skeleton of {RaceNames.Describe(target.GenderRace)} to build it on");
            head = hairSkeletons.Describe(template).Bones[0];
            if (head is not { Name: HairSkeletonRace.Root, Parent: -1 })
                throw new InvalidDataException($"the game's {RaceNames.Describe(target.GenderRace)} hair skeleton starts with {head.Name}");
        }
        catch (Exception ex) when (CannotRebuild(ex)) { return ex.Message; }

        var rebuilt = new Dictionary<string, (SkeletonDescription Source, ImmutableArray<SkeletonBone> Bones, Func<string, System.Numerics.Matrix4x4> Deform)>(
            StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        var files = skeletonFiles.Select(f => f.File).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var file in files)
            try
            {
                var bytes = File.ReadAllBytes(file);
                var described = hairSkeletons.Describe(bytes);
                var deform = HairDeformation(route, described);
                var bones = HairSkeletonRace.Convert(described, head.Reference, deform);
                Build(sourceKey, file, ExtraSkeletons.Hair.Skeleton(target.GenderRace, skeleton), hairSkeletons.Write(bytes, template, bones));
                rebuilt[file] = (described, bones, deform);
            }
            catch (Exception ex) when (CannotRebuild(ex))
            {
                problems.Add(files.Count == 1 ? ex.Message : $"{Path.GetFileName(file)}: {ex.Message}");
            }

        var physicsKey = ExtraSkeletons.Hair.Physics(source.GenderRace, skeleton);
        foreach (var physics in FilesAt(physicsKey).GroupBy(f => f.File, StringComparer.OrdinalIgnoreCase))
        {
            // Measured on the skeleton it is loaded with: its own option's, or else Default's.
            var options = physics.Select(p => p.Container.Address).ToHashSet();
            var loadedWith = skeletonFiles
                .MinBy(s => options.Contains(s.Container.Address) ? 0 : s.Container.Address.IsDefault ? 1 : 2).File;
            if (!rebuilt.TryGetValue(loadedWith, out var bones)) continue;
            try
            {
                var sourceRests = Rests(source.GenderRace, bones.Source);
                var targetRests = Rests(target.GenderRace, bones.Source with { Bones = bones.Bones });
                Build(physicsKey, physics.Key, ExtraSkeletons.Hair.Physics(target.GenderRace, skeleton),
                    HairPhysicsRace.Convert(File.ReadAllBytes(physics.Key), sourceRests, targetRests, bones.Deform, out _));
            }
            catch (Exception ex) when (CannotRebuild(ex))
            {
                task.Diagnostics.Add(new PlanDiagnostic("hair_physics_copied",
                    $"The physics file {Path.GetFileName(physics.Key)} of hair skeleton h{skeleton:D4} could not be adjusted for " +
                    $"{RaceNames.Describe(target.GenderRace)} ({ex.Message}), so it is copied as it is: what holds the hair in place " +
                    "is where it was on the source race.", false));
            }
        }
        return problems.Count == 0 ? null : string.Join("; ", problems);

        static bool CannotRebuild(Exception ex)
            => ex is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException or OverflowException;

        // The file each container loads at a game path.
        List<(ModContainer Container, string File)> FilesAt(string key)
        {
            var found = new List<(ModContainer Container, string File)>();
            foreach (var container in mod.Containers)
            foreach (var (path, local) in container.FileEntries())
            {
                if (!string.Equals(Normalize(path), key, StringComparison.OrdinalIgnoreCase)) continue;
                try { found.Add((container, folder.Resolve(GamePath.ToLocal(local)))); }
                catch (InvalidDataException) { /* reported by path validation */ }
            }
            return found;
        }

        // The first file made for a path gets the path's name, the others a number after it.
        void Build(string key, string file, string gamePath, byte[] bytes)
        {
            if (!built.TryGetValue(key, out var made)) built[key] = made = [];
            var local = made.Count == 0 ? gamePath
                : $"{gamePath[..gamePath.LastIndexOf('.')]}_{made.Count + 1}{Path.GetExtension(gamePath)}";
            task.PlannedGeneratedFiles.Add(new PlannedGeneratedFile(PathSafety.ResolveRelative(task.ModDirectory, local), gamePath,
                bytes.ToImmutableArray()));
            made.Add(new BuiltFile(file, local));
        }

        // Where every bone rests on a race: its body's, then the hair skeleton's own.
        Dictionary<string, BoneFrame> Rests(ushort race, SkeletonDescription hair)
        {
            var rests = new Dictionary<string, BoneFrame>(StringComparer.Ordinal);
            var path = PapPath.BaseSkeletonPath(race);
            var body = resources.Files.TryGetValue(path, out var local) ? File.ReadAllBytes(local) : gameData.ReadFile(path);
            foreach (var skeletonOf in body == null ? [hair] : new[] { hairSkeletons.Describe(body), hair })
            {
                var frames = HairSkeletonRace.Frames(skeletonOf);
                for (var i = 0; i < frames.Length; i++) rests[skeletonOf.Bones[i].Name] = frames[i];
            }
            return rests;
        }
    }

    /// <summary>A hair skeleton the game has for <paramref name="race"/>, the lowest one: its header and head bone are the race's.</summary>
    private byte[]? HairSkeletonTemplate(ushort race)
    {
        var est = gameData?.ReadFile(ExtraSkeletons.Hair.Table);
        if (est == null) return null;
        // The table also names skeletons the game has no file of.
        return ExtraSkeletonTable.Skeletons(est, race)
            .Select(id => gameData!.ReadFile(ExtraSkeletons.Hair.Skeleton(race, id)))
            .FirstOrDefault(bytes => bytes != null);
    }

    /// <summary>
    /// How the racial deformation moves what is weighted to each bone of a hair skeleton: the
    /// matrices the converted model's vertices get, one race step after the other. A bone the
    /// skeleton does not have moves with the head.
    /// </summary>
    private static Func<string, System.Numerics.Matrix4x4> HairDeformation(RaceRoute route, SkeletonDescription skeleton)
    {
        var parents = skeleton.Bones.Where(b => b.Parent >= 0)
            .ToDictionary(b => b.Name, b => (string?)skeleton.Bones[b.Parent].Name, StringComparer.Ordinal);
        var plan = route.Route.Materialize(skeleton.Bones.Select(b => b.Name), route.Hierarchy.StepSkeletons,
            new BoneHierarchy(parents).MergeMissing(route.Hierarchy.SourceSkeleton));
        var matrices = skeleton.Bones.ToDictionary(b => b.Name, b => plan.Steps.Aggregate(System.Numerics.Matrix4x4.Identity,
            (matrix, step) => matrix * step.BoneMatrices.GetValueOrDefault(b.Name, System.Numerics.Matrix4x4.Identity)), StringComparer.Ordinal);
        return bone => matrices.TryGetValue(bone, out var matrix) ? matrix : matrices[HairSkeletonRace.Root];
    }

    /// <summary>
    /// Across races, the face skeleton an EST entry of the source names may not exist for the target
    /// race (every Miqo'te woman's face uses f0002, for instance). The face skeleton carries the
    /// face's bones and expressions, so such an entry names the target's own skeleton for the
    /// target face instead, and the plan says so once per skeleton. Null keeps the entry as it is.
    /// </summary>
    private Func<ushort, ushort?> FaceSkeletons(ConversionTask task, CustomizationPathEndpoint source,
        CustomizationPathEndpoint target, ModResourceIndex resources)
    {
        if (source.Kind != AssetKind.Face || target.Kind != AssetKind.Face || source.GenderRace == target.GenderRace ||
            gameData is not { } files)
            return _ => null;
        var estPath = ExtraSkeletons.Face.Table;
        ushort own = 0;
        try
        {
            var est = resources.Files.TryGetValue(estPath, out var local) ? File.ReadAllBytes(local) : files.ReadFile(estPath);
            if (est == null || !ExtraSkeletonTable.TryGet(est, target.GenderRace, target.ModelId, out own) || own == 0) return _ => null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return _ => null; }

        var reported = new HashSet<ushort>();
        return skeleton =>
        {
            if (skeleton == 0) return null;
            var path = ExtraSkeletons.Face.Skeleton(target.GenderRace, skeleton);
            if (resources.Files.ContainsKey(path) || resources.FileSwaps.ContainsKey(path) || files.FileExists(path)) return null;
            if (reported.Add(skeleton))
                task.Diagnostics.Add(new PlanDiagnostic("face_skeleton_replaced",
                    $"The mod gives the face skeleton f{skeleton:D4}, which {RaceNames.Describe(target.GenderRace)} does not have; " +
                    $"the converted face uses the race's own skeleton for face {target.ModelId} (f{own:D4}) instead.", false));
            return own;
        };
    }

    /// <summary>
    /// A hair model moves its physics parts with the bones of one hair skeleton, named after it
    /// (j_ex_h0108_*). Converted to a hair that loads another skeleton, or none (most hairs
    /// below 101 and many others have no physics bones), those bones do not exist on the
    /// character: the parts weighted to them do not move and can end up stretched or misplaced.
    /// </summary>
    /// <param name="loaded">The skeletons the target's EST entries name, from every option.</param>
    /// <param name="exists">Whether the target's race has that skeleton. A missing one the source uses
    /// is reported on its own (extra_skeleton_missing); here it only means the target loads none.</param>
    private static void WarnAboutHairSkeletons(ConversionTask task, CustomizationKindDescriptor descriptor,
        CustomizationPathEndpoint target, IReadOnlyCollection<ushort> loaded, Func<ushort, bool> exists)
    {
        if (target.Kind != AssetKind.Hair) return;
        var needed = new SortedDictionary<ushort, SortedSet<string>>();
        foreach (var file in task.AllAssetFiles.Where(f => f.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)))
        {
            IReadOnlyList<string> strings;
            try { strings = ResourceReferences.ReadMdlStrings(File.ReadAllBytes(file)); }
            catch (Exception ex) when (IsMalformed(ex))
            {
                continue; // The model's own planning step names the file and the problem.
            }
            foreach (var skeleton in CustomizationPaths.HairSkeletons(strings))
            {
                if (!needed.TryGetValue(skeleton, out var models)) needed[skeleton] = models = new(StringComparer.OrdinalIgnoreCase);
                models.Add(Path.GetFileName(file));
            }
        }

        var named = loaded.Where(id => id != 0).ToHashSet();
        var loads = named.Where(exists).Order().ToArray();
        var loadsText = loads.Length switch
        {
            0 => "no hair skeleton, so it has no physics bones at all",
            1 => $"hair skeleton h{loads[0]:D4}",
            _ => "hair skeleton " + string.Join(" or ", loads.Select(id => $"h{id:D4}")) + ", depending on the mod's options",
        };
        foreach (var (skeleton, models) in needed)
        {
            if (named.Contains(skeleton)) continue;
            task.Diagnostics.Add(new PlanDiagnostic("hair_skeleton_mismatch",
                $"{string.Join(", ", models)} {(models.Count == 1 ? "is" : "are")} weighted to the physics bones of hair skeleton " +
                $"h{skeleton:D4} (j_ex_h{skeleton:D4}_*), but {RaceNames.Describe(target.GenderRace)} " +
                $"{descriptor.DisplayName.ToLowerInvariant()} #{target.ModelId} loads {loadsText}. Those bones do not exist there: " +
                "the parts of the hair weighted to them will not move, and may be stretched or out of place. " +
                "Pick a target hair that loads that skeleton.", false));
        }
    }

    /// <summary>
    /// Every material the converted hair's models name has to load from somewhere: the game
    /// finds it in the folder of the target's material root (see
    /// <see cref="CustomizationPaths.MaterialPaths"/>), and either the converted mod or the game
    /// must have a file there. A model that loads no material is not drawn at all.
    /// </summary>
    private void WarnAboutUnloadedMaterials(ConversionTask task, ModFolder folder, CustomizationKindDescriptor descriptor,
        CustomizationPathEndpoint source, CustomizationPathEndpoint target, ModResourceIndex resources, IReadOnlyList<GearOutputModel> models)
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
            foreach (var material in materials)
            {
                var name = replacements.GetValueOrDefault(material, material);
                // Skin materials load from the character's body, not from the hair's folder.
                if (ResourceReferences.IsSkinMaterial(name)) continue;
                var paths = CustomizationPaths.MaterialPaths(target, name);
                if (paths.Any(p => files.FileExists(Normalize(p)) || uses.InEveryChoice(p) || needing.All(c => uses.Covers(p, c)))) continue;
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
                task.Diagnostics.Add(new PlanDiagnostic("material_not_loaded", options.Count > 0
                    ? $"{names}The game has no file there, and in the converted mod only {string.Join(", ", options)} " +
                      $"{(options.Count == 1 ? "has" : "have")} one: without it, the converted {descriptor.DisplayName.ToLowerInvariant()} " +
                      "will not show up in game (it looks bald)."
                    : $"{names}Neither the converted mod nor the game has a file there, so the converted " +
                      $"{descriptor.DisplayName.ToLowerInvariant()} will not show up in game (it looks bald). Pick another target, " +
                      "or tell the plugin's author which conversion this was.", false));
            }
        }
    }

    /// <summary>The extra skeleton a container sets for <paramref name="endpoint"/>, if any.</summary>
    private static ushort? FindEst(ModContainer container, CustomizationPathEndpoint endpoint)
    {
        var (race, gender) = GenderRaces.Names(endpoint.GenderRace);
        foreach (var manipulation in container.ManipulationEntries())
        {
            if (!string.Equals(Json.GetString(manipulation["Type"]), "Est", StringComparison.OrdinalIgnoreCase) ||
                manipulation["Manipulation"] is not JsonObject est) continue;
            if (!Json.TryGetInt(est["SetId"], out var setId) || setId != endpoint.ModelId ||
                !Json.TryGetInt(est["Entry"], out var entry) || entry is < 0 or > ushort.MaxValue ||
                !string.Equals(Json.GetString(est["Slot"]), endpoint.Kind.ToString(), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Json.GetString(est["Race"]), race, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Json.GetString(est["Gender"]), gender, StringComparison.OrdinalIgnoreCase))
                continue;
            return (ushort)entry;
        }
        return null;
    }

    /// <summary>Decides how each redirected game path of a customization is retargeted.</summary>
    private sealed partial class KeyRules
    {
        [System.Text.RegularExpressions.GeneratedRegex(@"^v(?<v>\d{4})/(?<name>[^/]+)$")]
        private static partial System.Text.RegularExpressions.Regex VariantFolder();

        [System.Text.RegularExpressions.GeneratedRegex(@"(?<pre>[/\\]material[/\\]v)(?<v>\d{4})(?=[/\\])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
        private static partial System.Text.RegularExpressions.Regex MaterialVariant();

        private readonly CustomizationPathEndpoint _source;
        private readonly CustomizationPathEndpoint _target;
        private readonly HashSet<string> _skipped = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The other clan's root loading the target's model (Raen tail 3 for Xaela tail 103), or null.</summary>
        private readonly CustomizationPathEndpoint? _otherClan;

        /// <summary>Whether the game has a file at a game path.</summary>
        private readonly Func<string, bool> _inGame;

        /// <summary>Every path the mod redirects, in any of its options.</summary>
        private readonly HashSet<string> _inMod;

        /// <summary>Hair skeleton keys copied to the target race's folder (see <see cref="HairSkeletonCopies"/>).</summary>
        private readonly IReadOnlyDictionary<string, string> _skeletonKeys;

        /// <summary>The files rebuilt for the target race, by the hair skeleton key whose copy loads them.</summary>
        private readonly IReadOnlyDictionary<string, List<BuiltFile>> _builtFiles;

        /// <param name="loaded">The paths a hair's models load their materials from (see <see cref="LoadedMaterials"/>).</param>
        public KeyRules(CustomizationPathEndpoint source, CustomizationPathEndpoint target, ModResourceIndex resources,
            Func<string, bool> inGame, IReadOnlyDictionary<string, string> skeletonKeys,
            IReadOnlyDictionary<string, List<BuiltFile>> builtFiles, IReadOnlySet<string> loaded)
        {
            _source = source;
            _target = target;
            _inGame = inGame;
            _inMod = resources.Files.Keys.Concat(resources.FileSwaps.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _skeletonKeys = skeletonKeys;
            _builtFiles = builtFiles;
            _otherClan = CustomizationPaths.OtherClan(target);
            // The shared Midlander hair root may hold the source's own material (mt_c0201h0120_c0801_…) and
            // the one another race loads by the plain name (mt_c0201h0120_…). Both would get the target's one
            // name, so the material the source's models do not load stays out.
            if (source.Kind == AssetKind.Hair && CustomizationPaths.IsSharedMaterialRoot(CustomizationPaths.GetMaterialEndpoint(source)))
                foreach (var group in resources.Files.Keys.Concat(resources.FileSwaps.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
                             .Where(k => k.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
                             .Select(k => (Key: k, Target: Target(k)))
                             .Where(k => k.Target != null)
                             .GroupBy(k => Normalize(k.Target!), k => k.Key, StringComparer.OrdinalIgnoreCase))
                    if (group.Any(loaded.Contains)) _skipped.UnionWith(group.Where(k => !loaded.Contains(k)));
            // Hrothgar tails and skins keep the same material in up to five variant folders. A
            // target with a single folder receives one of them: the tail's own number when present.
            if (!CustomizationPaths.HasFurFolders(source) || CustomizationPaths.HasFurFolders(target)) return;
            var root = CustomizationPaths.GetMaterialEndpoint(source);
            var prefix = CustomizationKinds.Get(root.Kind).Root(root.GenderRace, root.ModelId) + "/material/";
            var candidates = resources.Files.Keys.Concat(resources.FileSwaps.Keys)
                .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(k => (Key: k, Match: VariantFolder().Match(k[prefix.Length..])))
                .Where(x => x.Match.Success)
                .GroupBy(x => x.Match.Groups["name"].Value, StringComparer.OrdinalIgnoreCase);
            foreach (var group in candidates)
            {
                var chosen = group.OrderBy(x => int.Parse(x.Match.Groups["v"].Value) == source.ModelId ? 0 : 1)
                    .ThenBy(x => x.Match.Groups["v"].Value, StringComparer.Ordinal).First();
                foreach (var other in group.Where(x => x.Key != chosen.Key)) _skipped.Add(other.Key);
            }
        }

        /// <summary>The retargeted key, or null when this key stays unchanged.</summary>
        public string? Target(string key)
        {
            if (IsSkipped(key)) return null;
            if (_skeletonKeys.TryGetValue(Normalize(key), out var copy)) return copy;
            var rewritten = CustomizationPaths.Rewrite(key, _source, _target);
            return string.Equals(rewritten, key, StringComparison.Ordinal) ? null : rewritten;
        }

        public bool IsSkipped(string key) => _skipped.Contains(Normalize(key));

        /// <summary>
        /// Whether the converted item loads what this key does: the keys that are retargeted, and the
        /// model's when both clans of a race load the same one (Raen face 1 to Xaela face 101).
        /// </summary>
        public bool LoadsTarget(string key)
            => Target(key) != null || CustomizationPaths.Owner(_source) == CustomizationPaths.Owner(_target) &&
               key.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) && CustomizationPaths.Owns(key, _target);

        /// <summary>Every path a container has once converted, with the source's own beside them.</summary>
        public IEnumerable<string> OutputKeys(ModContainer container)
            => container.FileEntries().Select(e => e.Key).Concat(container.SwapEntries().Select(e => e.Key))
                .SelectMany(key => Target(key) is { } moved ? ExtraTargetVariants(moved).Prepend(moved).Prepend(key) : [key]);

        /// <summary>
        /// The file made for the target that the copy of <paramref name="key"/> loads, as a path in the
        /// mod folder, when the key loads <paramref name="file"/>: the file it was made from. A file that
        /// could not be rebuilt is loaded as it is.
        /// </summary>
        public string? BuiltFor(string key, string file)
            => _builtFiles.GetValueOrDefault(Normalize(key))?
                .Find(b => string.Equals(b.Source, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))?.Local;

        /// <summary>
        /// Whether this key is added rather than moved: material keys under a root other
        /// customizations also load, and a copied hair skeleton's (other hairs may name it too).
        /// </summary>
        public bool IsShared(string key)
            => _skeletonKeys.ContainsKey(Normalize(key)) ||
               key.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase) &&
               CustomizationPaths.FindEndpoints(key).Any(e => CustomizationPaths.IsSharedMaterialRoot(e) &&
                   (e == _source || e == CustomizationPaths.GetMaterialEndpoint(_source)));

        public bool IsSharedMaterialFile(string localPath) => IsShared(localPath);

        /// <summary>
        /// A Hrothgar tail or skin target may load any of v0001-v0005; the other folders get the same file.
        /// The other clan loading the target's model (Raen for Xaela tail 103) gets the same file
        /// where neither the game nor the mod has a material of its own there, so the model it now loads finds one.
        /// </summary>
        public IEnumerable<string> ExtraTargetVariants(string newKey)
        {
            if (!newKey.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)) yield break;
            if (_otherClan is { } other && CustomizationPaths.Contains(newKey, _target) &&
                CustomizationPaths.Rewrite(newKey, _target, other) is var shared &&
                !_inGame(shared) && !_inMod.Contains(Normalize(shared)))
                yield return shared;
            if (!CustomizationPaths.HasFurFolders(_target)) yield break;
            var match = MaterialVariant().Match(newKey);
            if (!match.Success) yield break;
            var current = int.Parse(match.Groups["v"].Value);
            foreach (var variant in CustomizationPaths.MaterialVariants(_target).Where(v => v != current))
                yield return MaterialVariant().Replace(newKey, m => m.Groups["pre"].Value + variant.ToString("D4"), 1);
        }

        /// <summary>Source material candidates with the folder the source most likely loads first.</summary>
        public IReadOnlyList<string> OrderSourceMaterialPaths(IReadOnlyList<string> paths)
            => paths.OrderBy(p => MaterialVariant().Match(p) is { Success: true } m &&
                                  int.Parse(m.Groups["v"].Value) == _source.ModelId ? 0 : 1).ToArray();
    }

    /// <summary>The racial deformation from the source race to the target's, and the skeletons its bones are looked up in.</summary>
    private sealed record RaceRoute(RacialDeformationPlan Route, SkeletonResolution Hierarchy);

    /// <summary>
    /// The deformation a conversion to another race applies; null within one race.
    /// <paramref name="blocked"/> says it could not be worked out, which the plan reports as a blocker.
    /// </summary>
    private RaceRoute? ResolveRoute(ConversionTask task, ushort sourceRace, ushort targetRace,
        CustomizationPathEndpoint source, ModResourceIndex resources, out bool blocked)
    {
        blocked = false;
        if (sourceRace == targetRace) return null;
        blocked = true;
        var bytes = gameData?.ReadFile("chara/xls/boneDeformer/human.pbd");
        if (bytes == null)
        {
            task.Diagnostics.Add(new PlanDiagnostic("pbd_missing", "human.pbd could not be read; cross-race conversion is blocked.", true));
            return null;
        }
        HumanPbd pbd;
        RacialDeformationPlan route;
        try
        {
            pbd = new HumanPbd(bytes);
            route = RacialDeformationPlan.Create(pbd, sourceRace, targetRace);
        }
        catch (Exception ex)
        {
            task.Diagnostics.Add(new PlanDiagnostic("pbd_invalid", ex.Message, true));
            return null;
        }
        blocked = false;

        var hierarchy = skeletons == null
            ? new SkeletonResolution(new Dictionary<ushort, BoneHierarchy>(), BoneHierarchy.Empty,
                ["Skeleton hierarchy service is unavailable; bones absent from human.pbd will remain unchanged."])
            : skeletons.Resolve(pbd, route, source, resources);
        foreach (var warning in hierarchy.Warnings)
            task.Diagnostics.Add(new PlanDiagnostic("skeleton_warning", warning, false));
        return new RaceRoute(route, hierarchy);
    }

    private void PlanDeformation(ConversionTask task, ushort sourceRace, ushort targetRace,
        CustomizationPathEndpoint source, RaceRoute? raceRoute)
    {
        var route = raceRoute?.Route;
        var hierarchy = raceRoute?.Hierarchy ?? new SkeletonResolution(new Dictionary<ushort, BoneHierarchy>(), BoneHierarchy.Empty, []);

        // A face's neck has to meet the target race's bodies, which the deformation alone can miss.
        var neck = route != null && source.Kind == AssetKind.Face && (task.TargetCustomizationKind ?? task.Kind) == AssetKind.Face
            ? new NeckFit(RaceNeckSeam(sourceRace), RaceNeckSeam(targetRace))
            : null;

        foreach (var filePath in task.AllAssetFiles
                     .Where(path => string.Equals(Path.GetExtension(path), ".mdl", StringComparison.OrdinalIgnoreCase))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var input = File.ReadAllBytes(filePath);
                if (route == null)
                {
                    // Same race: only material names change. That works for MDL v5 and v6 and
                    // does not need the full geometry parser, so the structured patch stays.
                    var patch = task.PlannedBinaryPatches.FirstOrDefault(p =>
                        string.Equals(p.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
                    if (patch != null)
                        _ = ResourceReferences.RewriteMdlStrings(input,
                            patch.Patches.ToDictionary(x => x.OldString, x => x.NewString, StringComparer.Ordinal));
                    continue;
                }
                var model = MdlFile.Read(input);
                WarnAboutTailBones(task, filePath, model);
                var binary = task.PlannedBinaryPatches.FirstOrDefault(p =>
                    string.Equals(p.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
                var replacements = binary?.Patches
                    .ToDictionary(p => p.OldString, p => p.NewString, StringComparer.Ordinal)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
                if (replacements.Count > 0) model.ReplacePaths(replacements);
                var deformationPlan = route.Materialize(model.Bones, hierarchy.StepSkeletons, hierarchy.SourceSkeleton);
                var report = MdlRaceConverter.Convert(model, deformationPlan, neck);
                var output = model.Write();
                _ = MdlFile.Read(output);
                if (report.NeckProblem != null)
                    task.Diagnostics.Add(new PlanDiagnostic("neck_not_fitted",
                        $"{Path.GetFileName(filePath)}: the neck is not fitted to {RaceNames.Describe(targetRace)} bodies " +
                        $"because {report.NeckProblem}; it may not meet the body.", false));
                if (report.SkippedMeshes > 0)
                    task.Diagnostics.Add(new PlanDiagnostic("race_mesh_unskinned",
                        $"{Path.GetFileName(filePath)}: {report.SkippedMeshes} {(report.SkippedMeshes == 1 ? "mesh hangs" : "meshes hang")} on no bones and " +
                        $"cannot be reshaped, so {(report.SkippedMeshes == 1 ? "it keeps its" : "they keep their")} shape and place while the rest " +
                        $"of the model fits {RaceNames.Describe(targetRace)}.", false));

                var planned = new PlannedMdlChange
                {
                    FilePath = filePath,
                    SourceGenderRace = sourceRace,
                    TargetGenderRace = targetRace,
                    InputHash = MdlRaceConverter.Hash(input),
                    OutputHash = MdlRaceConverter.Hash(output),
                    LodCount = report.LodCount,
                    MeshCount = report.MeshCount,
                    VertexCount = report.VertexCount,
                    ShapeVertexCount = report.ShapeVertexCount,
                    DeformationPlan = deformationPlan,
                    Neck = neck,
                };
                planned.BoneResolutions.AddRange(report.BoneResolutions);
                if (binary != null)
                {
                    foreach (var patch in binary.Patches)
                        planned.PathReplacements.Add(new BinaryStringPatch
                        {
                            OldString = patch.OldString,
                            NewString = patch.NewString,
                        });
                    task.PlannedBinaryPatches.Remove(binary);
                }
                task.PlannedMdlChanges.Add(planned);
            }
            catch (UnsupportedMdlVersionException ex)
            {
                task.Diagnostics.Add(new PlanDiagnostic("unsupported_mdl_version",
                    $"{Path.GetFileName(filePath)}: {ex.Message}", true));
            }
            catch (MdlConversionException ex)
            {
                task.Diagnostics.Add(new PlanDiagnostic(ex.Code,
                    $"{Path.GetFileName(filePath)}: {ex.Message}", true));
            }
            catch (Exception ex)
            {
                task.Diagnostics.Add(new PlanDiagnostic("malformed_mdl",
                    $"{Path.GetFileName(filePath)}: {ex.Message}", true));
            }
        }

        if (task.PlannedMdlChanges.Count > 0)
            log?.Invoke($"Planned racial deformation for {task.PlannedMdlChanges.Count} model(s).");
    }

    /// <summary>
    /// The neck seam of the race's own faces, which all share one, read from the first face the
    /// game has for it; empty when it has none or it cannot be read.
    /// </summary>
    private ImmutableArray<NeckSeamPoint> RaceNeckSeam(ushort race)
    {
        if (gameData == null) return [];
        foreach (var id in Enumerable.Range(1, 10).Concat(Enumerable.Range(101, 10)))
        {
            var bytes = gameData.ReadFile($"chara/human/c{race:D4}/obj/face/f{id:D4}/model/c{race:D4}f{id:D4}_fac.mdl");
            if (bytes == null) continue;
            try { return MdlRaceConverter.NeckSeam(MdlFile.Read(bytes)); }
            catch (Exception ex) when (ex is InvalidDataException or UnsupportedMdlVersionException) { return []; }
        }
        return [];
    }

    /// <summary>
    /// Real tails are skinned to the tail bones (n_sippo*), which Viera do not have. Ear-style
    /// models placed in the tail slot use head/ear bones and convert fine.
    /// </summary>
    private static void WarnAboutTailBones(ConversionTask task, string filePath, MdlFile model)
    {
        if (task.Kind != AssetKind.Tail || task.TargetCustomizationKind != AssetKind.VieraEar) return;
        if (!model.Bones.Any(b => b.StartsWith("n_sippo", StringComparison.OrdinalIgnoreCase))) return;
        task.Diagnostics.Add(new PlanDiagnostic("tail_bones_on_ear",
            $"{Path.GetFileName(filePath)} is skinned to tail bones (n_sippo), which Viera do not have; " +
            "it will not follow the ears.", false));
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
    private static ushort ParseId(string value) => ushort.TryParse(value, out var id)
        ? id
        : throw new InvalidDataException($"Invalid ID: {value}");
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
