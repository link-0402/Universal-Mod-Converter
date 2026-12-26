using System.Collections.Immutable;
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
        var refused = new List<(string GamePath, string Reason)>();
        foreach (var container in mod.Containers)
        foreach (var (key, local) in container.FileEntries())
        {
            try { optionFiles.Add((Normalize(key), folder.Resolve(GamePath.ToLocal(local)))); }
            catch (InvalidDataException ex) { refused.Add((Normalize(key), ex.Message)); }   // no file of the mod's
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
            throw new InvalidDataException(refused.Find(r => Moves(r.GamePath)).Reason ?? (resources.FileSwaps.Keys.Any(Moves)
                ? $"This {descriptor.DisplayName.ToLowerInvariant()} root only holds file swaps, which cannot be converted. " +
                  "Convert the mod it swaps to instead."
                : $"No {descriptor.DisplayName.ToLowerInvariant()} root matched c{sourceRace:D4}/{descriptor.Token(oldId)}."));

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
                var replacement = keys.Reference(path);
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
        WarnAboutUnloadedMaterials(task, folder, targetDescriptor, source, target, resources, models, uses);
        task.OutputModels.AddRange(models);
    }

    /// <summary>
    /// A file whose new name another file has, one that does not move itself or one that moves there
    /// too, gets a free name. Which game paths they load at is what can clash, and is checked on its
    /// own (target_conflict).
    /// </summary>
    private static void FreeNames(ConversionTask task)
    {
        var moving = task.PlannedRenames.Select(r => Path.GetFullPath(r.OldPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var taken = task.PlannedRenames.Select(r => Path.GetFullPath(r.NewPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var given = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rename in task.PlannedRenames)
        {
            var first = given.Add(Path.GetFullPath(rename.NewPath));
            if (first && (!File.Exists(rename.NewPath) || moving.Contains(Path.GetFullPath(rename.NewPath)))) continue;
            var name = Path.ChangeExtension(rename.NewPath, null);
            for (var number = 2; File.Exists(rename.NewPath) || !taken.Add(Path.GetFullPath(rename.NewPath)); number++)
                rename.NewPath = $"{name}_{number}{Path.GetExtension(rename.OldPath)}";
        }
    }

    /// <summary>Whether reading or rewriting a file failed because of what is in it.</summary>
    private static bool IsMalformed(Exception ex)
        => ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or OverflowException;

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
            catch (InvalidDataException) { /* a path outside the mod folder is no file of the mod's */ }
        }
        return result;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
    private static ushort ParseId(string value) => ushort.TryParse(value, out var id)
        ? id
        : throw new InvalidDataException($"Invalid ID: {value}");
}
