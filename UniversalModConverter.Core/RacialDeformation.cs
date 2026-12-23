using System.Collections.Immutable;
using System.Numerics;

namespace UniversalModConverter.Core;

public enum BoneResolutionStrategy
{
    StepSkeletonAncestor,
    SourceSkeletonAncestor,
    Heuristic,
    Identity,
}

/// <summary>A managed bone-name to parent-name hierarchy copied from one or more SKLB files.</summary>
public sealed record BoneHierarchy
{
    public BoneHierarchy(IReadOnlyDictionary<string, string?> parents)
        => Parents = parents.ToImmutableDictionary(StringComparer.Ordinal);

    public ImmutableDictionary<string, string?> Parents { get; }

    public static BoneHierarchy Empty { get; } = new(
        ImmutableDictionary<string, string?>.Empty.WithComparers(StringComparer.Ordinal));

    /// <summary>
    /// Keeps this hierarchy's entries and fills only missing bones from a fallback
    /// hierarchy. This mirrors TexTools' use of the Midlander skeleton for inherited
    /// base bones without replacing race-specific parent relationships.
    /// </summary>
    public BoneHierarchy MergeMissing(BoneHierarchy fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        var merged = fallback.Parents.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        foreach (var (bone, parent) in Parents) merged[bone] = parent;
        return new BoneHierarchy(merged);
    }
}

public interface ISkeletonHierarchyReader
{
    BoneHierarchy Read(ReadOnlyMemory<byte> sklbBytes);
}

/// <summary>One parent/child edge in the human.pbd race tree.</summary>
public sealed record RacialDeformationStep(ushort GenderRace, bool Inverse,
    ImmutableDictionary<string, Matrix4x4> BoneMatrices);

/// <summary>How one non-exact weighted bone was resolved for one deformation step.</summary>
public sealed record BoneResolution(string Bone, ushort StepRace, bool Inverse,
    BoneResolutionStrategy Strategy, string? ResolvedBone);

/// <summary>An ordered set of racial-deformation skinning passes.</summary>
public sealed record RacialDeformationPlan(
    ImmutableArray<RacialDeformationStep> Steps,
    ImmutableArray<BoneResolution> BoneResolutions)
{
    public static RacialDeformationPlan Empty { get; } = new([], []);

    public static RacialDeformationPlan Create(HumanPbd pbd, ushort sourceRace, ushort targetRace)
    {
        ArgumentNullException.ThrowIfNull(pbd);
        return pbd.BuildPlan(sourceRace, targetRace);
    }

    /// <summary>
    /// Resolves every requested model bone for every step. Exact PBD transforms win,
    /// followed by the step skeleton, the source model skeleton, TexTools-compatible
    /// naming heuristics, and finally identity.
    /// </summary>
    public RacialDeformationPlan Materialize(IEnumerable<string> bones,
        IReadOnlyDictionary<ushort, BoneHierarchy>? stepSkeletons = null,
        BoneHierarchy? sourceSkeleton = null)
    {
        ArgumentNullException.ThrowIfNull(bones);
        var requested = bones.Distinct(StringComparer.Ordinal).ToArray();
        var resolvedSteps = ImmutableArray.CreateBuilder<RacialDeformationStep>(Steps.Length);
        var resolutions = ImmutableArray.CreateBuilder<BoneResolution>();
        sourceSkeleton ??= BoneHierarchy.Empty;

        foreach (var step in Steps)
        {
            var matrices = new Dictionary<string, Matrix4x4>(step.BoneMatrices, StringComparer.Ordinal);
            var stepSkeleton = stepSkeletons != null && stepSkeletons.TryGetValue(step.GenderRace, out var hierarchy)
                ? hierarchy
                : BoneHierarchy.Empty;

            foreach (var bone in requested)
            {
                if (matrices.ContainsKey(bone)) continue;

                var ancestor = FindDeformedAncestor(bone, stepSkeleton, matrices);
                var strategy = BoneResolutionStrategy.StepSkeletonAncestor;
                if (ancestor == null)
                {
                    ancestor = FindDeformedAncestor(bone, sourceSkeleton, matrices);
                    strategy = BoneResolutionStrategy.SourceSkeletonAncestor;
                }
                if (ancestor == null)
                {
                    ancestor = HeuristicAncestor(bone, matrices);
                    strategy = BoneResolutionStrategy.Heuristic;
                }

                if (ancestor != null)
                    matrices[bone] = matrices[ancestor];
                else
                {
                    matrices[bone] = Matrix4x4.Identity;
                    strategy = BoneResolutionStrategy.Identity;
                }
                resolutions.Add(new BoneResolution(bone, step.GenderRace, step.Inverse, strategy, ancestor));
            }
            resolvedSteps.Add(step with
                { BoneMatrices = matrices.ToImmutableDictionary(StringComparer.Ordinal) });
        }

        return new RacialDeformationPlan(resolvedSteps.ToImmutable(), resolutions.ToImmutable());
    }

    private static string? FindDeformedAncestor(string bone, BoneHierarchy hierarchy,
        IReadOnlyDictionary<string, Matrix4x4> matrices)
    {
        var current = bone;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (seen.Add(current) && hierarchy.Parents.TryGetValue(current, out var parent) &&
               !string.IsNullOrEmpty(parent))
        {
            if (matrices.ContainsKey(parent)) return parent;
            current = parent;
        }
        return null;
    }

    private static string? HeuristicAncestor(string bone, IReadOnlyDictionary<string, Matrix4x4> matrices)
    {
        string? fallback = null;
        // Hair, face and head gear (met) physics bones hang from the head.
        if (bone.StartsWith("j_ex_h", StringComparison.Ordinal) ||
            bone.StartsWith("j_ex_f", StringComparison.Ordinal) ||
            bone.Contains("_ex_met_", StringComparison.Ordinal))
            fallback = "j_kao";
        else if (bone.Contains("_ex_top_", StringComparison.Ordinal))
            fallback = "j_sebo_b";
        return fallback != null && matrices.ContainsKey(fallback) ? fallback : null;
    }
}

/// <summary>What a deformation moves of a vertex.</summary>
public readonly record struct DeformableVertex(Vector3 Position, Vector3 Normal, Vector3 Tangent, Vector3 Flow);

/// <summary>How one deformation step moves what hangs on a bone: normals by a matrix of their own, the rest by the bone's.</summary>
public sealed record BoneDeformation(Matrix4x4 Matrix, Matrix4x4 NormalMatrix);

public static class RacialDeformation
{
    /// <summary>
    /// How a step with these <paramref name="transforms"/> moves <paramref name="bone"/>: by the bone's own, a hair or
    /// face physics bone without one by the head's, and any other bone not at all.
    /// </summary>
    public static BoneDeformation ForBone(string bone, IReadOnlyDictionary<string, Matrix4x4> transforms)
    {
        var matrix = Resolve(bone, transforms);
        if (!Matrix4x4.Invert(matrix, out var inverse))
            throw new InvalidDataException($"Deformation matrix for '{bone}' is singular.");
        return new BoneDeformation(matrix, Matrix4x4.Transpose(inverse));
    }

    /// <summary>One skinning pass over a vertex that hangs on <paramref name="bones"/> with these <paramref name="weights"/>.</summary>
    public static DeformableVertex Transform(DeformableVertex vertex, ReadOnlySpan<BoneDeformation> bones, ReadOnlySpan<float> weights)
    {
        var position = Vector3.Zero;
        var normal = Vector3.Zero;
        var tangent = Vector3.Zero;
        var flow = Vector3.Zero;
        for (var i = 0; i < bones.Length; i++)
        {
            var matrix = bones[i].Matrix;
            position += Vector3.Transform(vertex.Position, matrix) * weights[i];
            normal += Vector3.TransformNormal(vertex.Normal, bones[i].NormalMatrix) * weights[i];
            tangent += Vector3.TransformNormal(vertex.Tangent, matrix) * weights[i];
            flow += Vector3.TransformNormal(vertex.Flow, matrix) * weights[i];
        }

        // TexTools applies the byte weights exactly as stored (weight / 255)
        // and does not renormalize the position after blending.
        return new DeformableVertex(position, NormalizeOrZero(normal), NormalizeOrZero(tangent), NormalizeOrZero(flow));
    }

    private static Matrix4x4 Resolve(string bone, IReadOnlyDictionary<string, Matrix4x4> transforms)
    {
        if (transforms.TryGetValue(bone, out var matrix)) return matrix;
        if ((bone.StartsWith("j_ex_h", StringComparison.Ordinal) ||
             bone.StartsWith("j_ex_f", StringComparison.Ordinal)) &&
            transforms.TryGetValue("j_kao", out var face))
            return face;
        return Matrix4x4.Identity;
    }

    private static Vector3 NormalizeOrZero(Vector3 value)
        => value.LengthSquared() <= float.Epsilon ? Vector3.Zero : Vector3.Normalize(value);
}
