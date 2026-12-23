using System.Collections.Immutable;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace UniversalModConverter.Core;

/// <summary>A bone's local transform: translation, rotation and scale, applied scale first.</summary>
/// <remarks>A struct, because a long clip keeps one for every bone and frame until it is rebuilt.</remarks>
public readonly record struct BoneTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    public static BoneTransform Identity { get; } = new(Vector3.Zero, Quaternion.Identity, Vector3.One);

    public bool IsFinite
        => float.IsFinite(Position.LengthSquared()) && float.IsFinite(Scale.LengthSquared()) &&
           float.IsFinite(Rotation.LengthSquared()) && Math.Abs(Rotation.LengthSquared() - 1) <= 0.01f;

    public bool Near(BoneTransform other, float tolerance)
        => Vector3.Distance(Position, other.Position) <= tolerance && Vector3.Distance(Scale, other.Scale) <= tolerance &&
           1 - Math.Abs(Quaternion.Dot(Quaternion.Normalize(Rotation), Quaternion.Normalize(other.Rotation))) <= tolerance;
}

public sealed record SkeletonBone(string Name, short Parent, BoneTransform Reference);

public sealed record SkeletonPartition(string Name, short Start, short Count);

/// <summary>A Havok skeleton as plain managed data: bones in parent-first order, float slots and partitions.</summary>
public sealed record SkeletonDescription(string Name, ImmutableArray<SkeletonBone> Bones,
    ImmutableArray<string> FloatNames, ImmutableArray<float> ReferenceFloats, ImmutableArray<SkeletonPartition> Partitions)
{
    public void Validate()
    {
        if (Bones.IsDefault || FloatNames.IsDefault || ReferenceFloats.IsDefault || Partitions.IsDefault ||
            Bones.Length is < 1 or > 4096 || FloatNames.Length > 4096 || FloatNames.Length != ReferenceFloats.Length ||
            Partitions.Length > 4096)
            throw new InvalidDataException("The skeleton's channel counts are invalid.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < Bones.Length; i++)
        {
            var bone = Bones[i];
            if (string.IsNullOrEmpty(bone.Name) || !names.Add(bone.Name) || bone.Parent < -1 || bone.Parent >= i)
                throw new InvalidDataException("The skeleton's bone names or hierarchy are ambiguous.");
            if (!bone.Reference.IsFinite) throw new InvalidDataException($"Bone '{bone.Name}' has an invalid reference pose.");
        }
        if (ReferenceFloats.Any(f => !float.IsFinite(f)) ||
            Partitions.Any(p => p.Start < 0 || p.Count < 0 || p.Start + p.Count > Bones.Length))
            throw new InvalidDataException("The skeleton's float slots or partitions are invalid.");
    }

    public int IndexOf(string bone)
    {
        for (var i = 0; i < Bones.Length; i++)
            if (Bones[i].Name == bone) return i;
        return -1;
    }

    /// <summary>A content hash of everything an animation depends on, so files holding the same skeleton are known to.</summary>
    public string Fingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Text(string value) => hash.AppendData(Encoding.UTF8.GetBytes(value + "\0"));
        void Number(float value) => hash.AppendData(BitConverter.GetBytes(value));
        Text(Name);
        foreach (var bone in Bones)
        {
            Text(bone.Name);
            hash.AppendData(BitConverter.GetBytes(bone.Parent));
            var r = bone.Reference;
            foreach (var value in new[] { r.Position.X, r.Position.Y, r.Position.Z, r.Rotation.X, r.Rotation.Y, r.Rotation.Z,
                         r.Rotation.W, r.Scale.X, r.Scale.Y, r.Scale.Z })
                Number(value);
        }
        foreach (var name in FloatNames) Text(name);
        foreach (var value in ReferenceFloats) Number(value);
        foreach (var partition in Partitions)
        {
            Text(partition.Name);
            hash.AppendData(BitConverter.GetBytes(partition.Start));
            hash.AppendData(BitConverter.GetBytes(partition.Count));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

/// <summary>
/// Moves a pose from one skeleton onto another with the same bone names (XIV Instant Edit's
/// AnimationRetarget at f0de8cf7). Bones are matched by exact name.
/// <list type="bullet">
/// <item>A rebuild for another race (<c>convertsRace</c>) converts the clip as the game converts one
/// borrowed from another race (<see cref="Convert"/>): local rotations copied, translations mapped by
/// the rests' lengths, then the feet planted on the floor (<see cref="RaceFeet"/>). Not an additive clip: it holds moves off the
/// reference, and copied rotations would add what the two rests differ to every frame.</item>
/// <item>A bone the other race hangs from another bone follows its parent there and keeps its own move (<see cref="Rehang"/>,
/// Instant Edit's 21fd74f2), in additive clips too.</item>
/// <item>Otherwise rotation and scale are transferred relative to each skeleton's reference pose
/// (<see cref="Transfer"/>), so a bone at rest stays at the target's rest.</item>
/// <item>Bones the target does not have are dropped; their motion is folded into their children,
/// which are measured from their nearest shared ancestor. Target bones the source does not have stay
/// at their reference pose.</item>
/// <item>Chains are composed as Havok composes them (<see cref="PoseMath"/>), so a folded chain with
/// uneven scale never needs a shear the file cannot store.</item>
/// </list>
/// </summary>
public sealed class SkeletonRetarget
{
    private readonly SkeletonDescription _source;
    private readonly SkeletonDescription _target;
    private readonly bool _convertsRace;
    private readonly RaceFeet? _feet;
    private readonly bool[] _tracked;
    // The source bone of each target bone, or -1: BoneMap the other way round.
    private readonly int[] _sourceForTarget;
    private readonly int[] _sourceAncestors;
    private readonly int[] _targetAncestors;
    private readonly BoneTransform[] _sourceRest;
    private readonly BoneTransform[] _targetRest;
    private readonly BoneTransform[] _targetHelpers;
    // How far each bone's move from rest is stretched by Transfer: the bones that place the body (the hips under n_root) by the
    // ratio of the two rests' heights, every other bone 1 (IE: a lying pose of a taller race sank 7.8 cm otherwise).
    private readonly float[] _placementScales;
    // Set for the bones another race hangs from another bone, additive clips included.
    private readonly Rehang?[] _rehangs;
    private readonly BoneTransform[] _sourceReferences;
    private readonly BoneTransform[] _targetReferences;

    /// <param name="floatSlots">Source float slot of each float track of the animation.</param>
    /// <param name="partitions">Source partitions the animation binding uses.</param>
    /// <param name="tracks">Source bone of each transform track; empty when the binding lists none, which binds every bone.</param>
    /// <param name="convertsRace">The pose is rebuilt for another race: converted as the game does, feet planted.</param>
    /// <param name="blendHint">The binding's Havok blend hint; other than 0, the clip is additive and always transferred relative to the rests.</param>
    public SkeletonRetarget(SkeletonDescription source, SkeletonDescription target,
        IReadOnlyList<short> floatSlots, IReadOnlyList<short> partitions, IReadOnlyList<short>? tracks = null, bool convertsRace = false,
        sbyte blendHint = 0)
    {
        source.Validate();
        target.Validate();
        _source = source;
        _target = target;
        _convertsRace = convertsRace && blendHint == 0;
        // The game copies a tracked bone's rotation even where it is the source's rest, which is not the target's; only an
        // untracked bone sits at the target's rest.
        _tracked = new bool[source.Bones.Length];
        if (tracks == null || tracks.Count == 0) Array.Fill(_tracked, true);
        else
            foreach (var bone in tracks)
                if (bone >= 0 && bone < _tracked.Length) _tracked[bone] = true;
        // The rests of two races differ 6-9 degrees at the hips and legs: a rest-relative rebuild floated a standing clip's feet
        // 5-8 cm and tilted them up to 15 degrees, the game's own conversion 1-2 cm (measured in game 2026-11-25).
        _feet = _convertsRace ? RaceFeet.For(source, target, _tracked) : null;

        var targetNames = PoseMath.Index(target);
        BoneMap = source.Bones.Select(b => targetNames.GetValueOrDefault(b.Name, -1)).ToArray();
        _sourceForTarget = new int[target.Bones.Length];
        Array.Fill(_sourceForTarget, -1);
        for (var i = 0; i < BoneMap.Length; i++)
            if (BoneMap[i] >= 0) _sourceForTarget[BoneMap[i]] = i;
        FloatMap = floatSlots.Select(slot => Unique(target.FloatNames, SourceName(source.FloatNames, slot), "float channel")).ToArray();
        PartitionMap = partitions.Select(p => Unique(target.Partitions.Select(t => t.Name).ToImmutableArray(),
            SourceName(source.Partitions.Select(s => s.Name).ToImmutableArray(), p), "partition")).ToArray();

        var count = source.Bones.Length;
        _sourceAncestors = new int[count];
        _targetAncestors = new int[count];
        _sourceRest = new BoneTransform[count];
        _targetRest = new BoneTransform[count];
        _targetHelpers = new BoneTransform[count];
        _placementScales = new float[count];
        _rehangs = new Rehang?[count];
        _sourceReferences = source.Bones.Select(b => b.Reference).ToArray();
        _targetReferences = target.Bones.Select(b => b.Reference).ToArray();

        var shared = BoneMap.Where(i => i >= 0).ToHashSet();
        for (var i = 0; i < count; i++)
        {
            if (BoneMap[i] < 0) continue;
            var a = source.Bones[i].Parent;
            while (a >= 0 && BoneMap[a] < 0) a = source.Bones[a].Parent;
            var b = target.Bones[BoneMap[i]].Parent;
            while (b >= 0 && !shared.Contains(b)) b = target.Bones[b].Parent;
            _sourceAncestors[i] = a;
            _targetAncestors[i] = b;
            _sourceRest[i] = Collapse(source, _sourceReferences, i, a);
            _targetRest[i] = Collapse(target, _targetReferences, BoneMap[i], b);
            _placementScales[i] = PlacementScale(a < 0 || source.Bones[a].Parent < 0, _sourceRest[i], _targetRest[i]);
            if (convertsRace && (a < 0 ? -1 : BoneMap[a]) != b) _rehangs[i] = Rehang.Between(source, i, a, target, BoneMap[i], b);

            // Target bones between this bone and its shared ancestor stay at rest, so their
            // combined reference transform is divided out of the retargeted result.
            var helper = BoneTransform.Identity;
            for (var p = target.Bones[BoneMap[i]].Parent; p != b; p = target.Bones[p].Parent)
                helper = PoseMath.Compose(_targetReferences[p], helper);
            if (Math.Abs(helper.Scale.X * helper.Scale.Y * helper.Scale.Z) < 1e-12f)
                throw new InvalidDataException($"A target bone above '{source.Bones[i].Name}' has a singular scale.");
            _targetHelpers[i] = helper;
        }

        for (var p = 0; p < partitions.Count; p++)
        {
            var from = source.Partitions[partitions[p]];
            var to = target.Partitions[PartitionMap[p]];
            for (var i = from.Start; i < from.Start + from.Count; i++)
                if (BoneMap[i] >= 0 && (BoneMap[i] < to.Start || BoneMap[i] >= to.Start + to.Count))
                    throw new InvalidDataException($"Partition '{from.Name}' contains different bones on the target skeleton.");
        }
    }

    /// <summary>Target bone index of each source bone, or -1 when the target has no such bone.</summary>
    public int[] BoneMap { get; }

    /// <summary>Target float slot of each float track.</summary>
    public short[] FloatMap { get; }

    /// <summary>Target partition of each binding partition.</summary>
    public short[] PartitionMap { get; }

    /// <summary>Names of source bones that moved at some point but do not exist on the target.</summary>
    public SortedSet<string> DroppedBones { get; } = new(StringComparer.Ordinal);

    /// <summary>Maps the source bones of an animation's transform tracks to the target, dropping missing bones.</summary>
    public short[] MapTracks(IEnumerable<short> tracks)
    {
        var result = new List<short>();
        foreach (var sourceBone in tracks)
        {
            if (sourceBone < 0 || sourceBone >= BoneMap.Length)
                throw new InvalidDataException("An animation track is outside its source skeleton.");
            var targetBone = BoneMap[sourceBone];
            if (targetBone >= 0 && !result.Contains((short)targetBone)) result.Add(checked((short)targetBone));
        }
        return result.ToArray();
    }

    /// <summary>Maps one complete local-space source pose to a complete local-space target pose.</summary>
    public BoneTransform[] Map(IReadOnlyList<BoneTransform> values)
    {
        if (values.Count != _source.Bones.Length) throw new InvalidDataException("The source pose does not fit the source skeleton.");
        for (var i = 0; i < values.Count; i++)
            if (BoneMap[i] < 0 && !values[i].Near(_sourceReferences[i], 1e-6f))
                DroppedBones.Add(_source.Bones[i].Name);

        var result = _targetReferences.ToArray();
        // Target order guarantees that a reparented bone's target parent is final before its
        // global transform is made local.
        for (var dest = 0; dest < _sourceForTarget.Length; dest++)
        {
            var i = _sourceForTarget[dest];
            if (i < 0) continue;
            var sample = Collapse(_source, values, i, _sourceAncestors[i]);
            if (sample.Near(_sourceRest[i], 1e-6f) && !(_convertsRace && _tracked[i])) continue;

            var mappedAncestor = _sourceAncestors[i] < 0 ? -1 : BoneMap[_sourceAncestors[i]];
            if (_rehangs[i] == null && mappedAncestor != _targetAncestors[i])
            {
                // The bone hangs off a different ancestor on the target: transfer in model space. At rest it follows its
                // target parent instead: the move is in the source's metres, which on a smaller body lead off it.
                var sourceGlobal = Collapse(_source, values, i, -1);
                var sourceGlobalRest = Collapse(_source, _sourceReferences, i, -1);
                var targetGlobalRest = Collapse(_target, _targetReferences, dest, -1);
                var targetGlobal = Transfer(sourceGlobal, sourceGlobalRest, targetGlobalRest);
                var parent = _target.Bones[dest].Parent;
                result[dest] = parent < 0 ? targetGlobal : PoseMath.Relative(Collapse(_target, result, parent, -1), targetGlobal);
                continue;
            }

            var retargeted = _rehangs[i] is { } hung ? hung.Lay(sample, _sourceRest[i], _targetRest[i])
                : _convertsRace ? Convert(sample, _sourceRest[i], _targetRest[i])
                : Transfer(sample, _sourceRest[i], _targetRest[i], _placementScales[i]);
            result[dest] = PoseMath.Relative(_targetHelpers[i], retargeted);
        }
        _feet?.Plant(values, result);
        return result;
    }

    /// <summary>
    /// How the move of a bone off its rest goes onto a race that hangs it from another bone (the IVCS pec bones: j_sebo_b on some
    /// races, j_sebo_c on the others). The bone follows its parent there and keeps its own move in the body's axes:
    /// <paramref name="Turn"/> is from its parent's axes at rest to the other's, <paramref name="Scale"/> the ratio of the heights it
    /// rests at. Copied, its rotation would be off by what the two rests differ (83 degrees); moved in model space, it left a body
    /// of another size.
    /// </summary>
    private readonly record struct Rehang(Quaternion Turn, float Scale)
    {
        /// <summary>
        /// For <paramref name="bone"/> under <paramref name="parent"/> (-1: none) and <paramref name="targetBone"/> under
        /// <paramref name="targetParent"/>, the bones the moves are relative to.
        /// </summary>
        public static Rehang Between(SkeletonDescription source, int bone, int parent, SkeletonDescription target, int targetBone, int targetParent)
        {
            var from = PoseMath.ModelSpace(source, source.Bones.Select(b => b.Reference).ToArray());
            var to = PoseMath.ModelSpace(target, target.Bones.Select(b => b.Reference).ToArray());
            var turn = Quaternion.Inverse(targetParent < 0 ? Quaternion.Identity : to[targetParent].Rotation) *
                (parent < 0 ? Quaternion.Identity : from[parent].Rotation);
            return new(Quaternion.Normalize(turn), PlacementScale(true, from[bone], to[targetBone]));
        }

        /// <summary><paramref name="value"/>'s move off <paramref name="sourceRest"/>, laid on <paramref name="targetRest"/>.</summary>
        public BoneTransform Lay(BoneTransform value, BoneTransform sourceRest, BoneTransform targetRest)
        {
            if (Math.Abs(sourceRest.Scale.X * sourceRest.Scale.Y * sourceRest.Scale.Z) < 1e-12f)
                throw new InvalidDataException("Cannot retarget from a reference pose with zero scale.");
            return new(targetRest.Position + Vector3.Transform(value.Position - sourceRest.Position, Turn) * Scale,
                Quaternion.Normalize(Turn * value.Rotation * Quaternion.Inverse(sourceRest.Rotation) * Quaternion.Inverse(Turn) * targetRest.Rotation),
                targetRest.Scale * (value.Scale / sourceRest.Scale));
        }
    }

    /// <summary>
    /// The value the game plays on <paramref name="targetRest"/> for <paramref name="value"/>, a track of a clip made on
    /// <paramref name="sourceRest"/>'s race (measured in game 2026-11-02 and, on the legs, 2026-11-25): the rotation copied, the
    /// translation the target's rest plus the move off the source's rest, times the target's rest length over the source's
    /// (unscaled when either is about 0 long).
    /// </summary>
    public static BoneTransform Convert(BoneTransform value, BoneTransform sourceRest, BoneTransform targetRest)
    {
        if (Math.Abs(sourceRest.Scale.X * sourceRest.Scale.Y * sourceRest.Scale.Z) < 1e-12f)
            throw new InvalidDataException("Cannot retarget from a reference pose with zero scale.");
        var (from, to) = (sourceRest.Position.Length(), targetRest.Position.Length());
        var ratio = from < 1e-5f || to < 1e-5f ? 1 : to / from;
        return new BoneTransform(targetRest.Position + (value.Position - sourceRest.Position) * ratio, value.Rotation,
            targetRest.Scale * (value.Scale / sourceRest.Scale));
    }

    /// <summary>
    /// For a bone at the top of the skeleton (<paramref name="placement"/>) that stands above the root at rest, the ratio of
    /// the target's rest height to the source's; otherwise 1. Bones at the root itself (n_throw) have no height to compare.
    /// </summary>
    public static float PlacementScale(bool placement, BoneTransform sourceRest, BoneTransform targetRest) =>
        placement && sourceRest.Position.Y > .01f && targetRest.Position.Y > .01f ? targetRest.Position.Y / sourceRest.Position.Y : 1;

    /// <summary>
    /// The value that moves <paramref name="targetRest"/> as <paramref name="value"/> moves <paramref name="sourceRest"/>: the
    /// rest-relative rotation and scale, and the move from rest turned into the target rest's frame and stretched by
    /// <paramref name="placementScale"/> (<see cref="PlacementScale"/>).
    /// </summary>
    public static BoneTransform Transfer(BoneTransform value, BoneTransform sourceRest, BoneTransform targetRest, float placementScale = 1)
    {
        if (Math.Abs(sourceRest.Scale.X * sourceRest.Scale.Y * sourceRest.Scale.Z) < 1e-12f)
            throw new InvalidDataException("Cannot retarget from a reference pose with zero scale.");
        var alignment = Quaternion.Normalize(targetRest.Rotation * Quaternion.Inverse(sourceRest.Rotation));
        return new BoneTransform(
            targetRest.Position + Vector3.Transform(value.Position - sourceRest.Position, alignment) * placementScale,
            Quaternion.Normalize(alignment * value.Rotation),
            targetRest.Scale * (value.Scale / sourceRest.Scale));
    }

    /// <summary>
    /// The track value that gives <paramref name="pose"/> on <paramref name="reference"/> under Havok blend hint
    /// <paramref name="blendHint"/>. The game applies a deprecated-additive track (1) as delta * reference, a QS product: position
    /// delta.t + delta.r * reference.t, rotation delta.r * reference.r, scale delta.s * reference.s (fitted in game by Instant Edit,
    /// 2026-10-10). An additive track (2) adds its position and turns after the reference.
    /// </summary>
    public static BoneTransform Encode(BoneTransform pose, BoneTransform reference, sbyte blendHint)
    {
        if (blendHint == 0) return pose;
        if (blendHint is not (1 or 2)) throw new InvalidDataException($"Unsupported animation blend hint {blendHint}.");
        if (Math.Abs(reference.Scale.X * reference.Scale.Y * reference.Scale.Z) < 1e-12f)
            throw new InvalidDataException("Cannot encode an additive animation against a reference pose with zero scale.");
        var inverse = Quaternion.Inverse(reference.Rotation);
        if (blendHint == 2)
            return new BoneTransform(pose.Position - reference.Position, Quaternion.Normalize(inverse * pose.Rotation), pose.Scale / reference.Scale);
        var rotation = Quaternion.Normalize(pose.Rotation * inverse);
        return new BoneTransform(pose.Position - Vector3.Transform(reference.Position, rotation), rotation, pose.Scale / reference.Scale);
    }

    public static float MapFloat(float value, float sourceReference, float targetReference, sbyte blendHint)
        => blendHint == 0 ? value : value - sourceReference + targetReference;

    private static string SourceName(ImmutableArray<string> names, short index)
        => index >= 0 && index < names.Length ? names[index] : throw new InvalidDataException("An animation channel is outside its source skeleton.");

    private static short Unique(ImmutableArray<string> names, string name, string kind)
    {
        var matches = names.Select((n, i) => (n, i)).Where(v => v.n == name && name.Length > 0).ToArray();
        if (matches.Length != 1) throw new InvalidDataException($"The target skeleton has no unique {kind} '{name}'.");
        return checked((short)matches[0].i);
    }

    /// <summary>The transform of <paramref name="bone"/> relative to <paramref name="ancestor"/> (-1: model space), composed as Havok does.</summary>
    private static BoneTransform Collapse(SkeletonDescription skeleton, IReadOnlyList<BoneTransform> values, int bone, int ancestor)
    {
        var value = values[bone];
        for (var p = skeleton.Bones[bone].Parent; p != ancestor; p = skeleton.Bones[p].Parent)
            value = PoseMath.Compose(values[p], value);
        return value;
    }
}
