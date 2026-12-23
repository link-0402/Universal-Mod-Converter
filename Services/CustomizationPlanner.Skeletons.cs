using System.Collections.Immutable;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

internal sealed partial class CustomizationPlanner
{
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
}
