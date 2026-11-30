using System.Numerics;

namespace UniversalModConverter.Core;

/// <summary>
/// Bone transforms composed the way Havok composes them (hkQsTransform): a child's model position is
/// the parent's plus the child's local position turned by the parent's rotation (the parent's scale
/// does not reach it), rotations multiply and scales multiply per axis. A chain therefore never shears,
/// whatever its scales, and <see cref="Relative"/> undoes <see cref="Compose"/> exactly. Ported from
/// XIV Instant Edit's MotionEvaluator. Pure.
/// </summary>
public static class PoseMath
{
    /// <summary>A child's model transform from its parent's and its own local one.</summary>
    public static BoneTransform Compose(BoneTransform parent, BoneTransform local) =>
        new(parent.Position + Vector3.Transform(local.Position, parent.Rotation),
            Quaternion.Normalize(parent.Rotation * local.Rotation), parent.Scale * local.Scale);

    /// <summary>A child's local transform from its parent's and its own model one.</summary>
    public static BoneTransform Relative(BoneTransform parent, BoneTransform model)
    {
        var inverse = Quaternion.Inverse(Quaternion.Normalize(parent.Rotation));
        return new(Vector3.Transform(model.Position - parent.Position, inverse),
            Quaternion.Normalize(inverse * model.Rotation), Divide(model.Scale, parent.Scale));
    }

    /// <summary>Every bone's model-space transform from its local one.</summary>
    public static BoneTransform[] ModelSpace(SkeletonDescription skeleton, IReadOnlyList<BoneTransform> local)
    {
        if (local.Count != skeleton.Bones.Length)
            throw new InvalidDataException("The pose does not match the skeleton.");
        var model = new BoneTransform[local.Count];
        for (var b = 0; b < local.Count; b++)
        {
            var parent = skeleton.Bones[b].Parent;
            model[b] = parent < 0 ? local[b] : Compose(model[parent], local[b]);
        }
        return model;
    }

    /// <summary>Every bone's local transform from its model-space one: the inverse of <see cref="ModelSpace"/>.</summary>
    public static BoneTransform[] LocalSpace(SkeletonDescription skeleton, IReadOnlyList<BoneTransform> model)
    {
        if (model.Count != skeleton.Bones.Length)
            throw new InvalidDataException("The pose does not match the skeleton.");
        var local = new BoneTransform[model.Count];
        for (var b = 0; b < model.Count; b++)
        {
            var parent = skeleton.Bones[b].Parent;
            local[b] = parent < 0 ? model[b] : Relative(model[parent], model[b]);
        }
        return local;
    }

    /// <summary>Bone indices by name.</summary>
    public static Dictionary<string, int> Index(SkeletonDescription skeleton)
    {
        var index = new Dictionary<string, int>(skeleton.Bones.Length, StringComparer.Ordinal);
        for (var i = 0; i < skeleton.Bones.Length; i++)
            index[skeleton.Bones[i].Name] = i;
        return index;
    }

    /// <summary>The rotation turned <paramref name="k"/> times as far, the short way: 0 is none, 1 itself, 2 twice as far.</summary>
    public static Quaternion Pow(Quaternion q, float k)
    {
        q = Quaternion.Normalize(q);
        if (q.W < 0)
            q = -q;
        var sin = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z);
        if (sin < 1e-6f)
            return Quaternion.Normalize(new Quaternion(q.X * k, q.Y * k, q.Z * k, 1));
        var angle = MathF.Atan2(sin, q.W) * k;
        var scale = MathF.Sin(angle) / sin;
        return new Quaternion(q.X * scale, q.Y * scale, q.Z * scale, MathF.Cos(angle));
    }

    public static float SmoothStep(float t) => t * t * (3 - 2 * t);

    private static Vector3 Divide(Vector3 value, Vector3 by) => new(
        Math.Abs(by.X) < 1e-12f ? value.X : value.X / by.X,
        Math.Abs(by.Y) < 1e-12f ? value.Y : value.Y / by.Y,
        Math.Abs(by.Z) < 1e-12f ? value.Z : value.Z / by.Z);
}
