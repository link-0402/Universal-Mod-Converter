using System.Collections.Immutable;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

internal sealed partial class CustomizationPlanner
{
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
}
