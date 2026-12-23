using System.Collections.Immutable;
using System.Numerics;
using UniversalModConverter.Core;

/// <summary>How a pose of one skeleton is carried over to another.</summary>
internal static class RetargetMathTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Retarget keeps rest poses and scales translation", RetargetRestAndScale),
        ("Retarget transfers rotation and folds dropped bones", RetargetRotationAndDroppedBones),
        ("Retarget folds a dropped bone with uneven scale as Havok composes it, without shear", RetargetUnevenScaleFold),
        ("A race rebuild converts the clip as the game does", RetargetRaceConversion),
        ("A race rebuild plants standing feet and keeps raised, tipped and untracked legs", RetargetRaceFeet),
        ("A race rebuild adds no leg motion to a clip that tracks no leg", RetargetUntrackedLegs),
        ("A race rebuild of an additive clip adds no turn of its own", RetargetAdditiveKeepsRest),
        ("Deprecated-additive tracks encode as the game applies them", RetargetDeprecatedAdditive),
        ("A retarget with partitions refuses a bone outside the target's partition", RetargetPartitions),
        ("A bone that hangs elsewhere on the target keeps its move in model space", RetargetReparentedBone),
        ("A race rebuild keeps a bone the other race hangs from another one on the body", RetargetRaceOtherParent),
        ("A bone the target adds in between stays at rest", RetargetAddedBone),
    ];

    private static SkeletonDescription Chain(string name, float length, params string[] bones)
    {
        var list = ImmutableArray.CreateBuilder<SkeletonBone>();
        for (var i = 0; i < bones.Length; i++)
            list.Add(new SkeletonBone(bones[i], (short)(i - 1),
                BoneTransform.Identity with { Position = i == 0 ? Vector3.Zero : new Vector3(0, length, 0) }));
        return new SkeletonDescription(name, list.ToImmutable(), [], [], []);
    }

    private static void RetargetRestAndScale()
    {
        var source = Chain("src", 1f, "n_root", "j_kosi", "j_sebo");
        var target = Chain("tgt", 0.5f, "n_root", "j_kosi", "j_sebo");
        var retarget = new SkeletonRetarget(source, target, [], []);

        var rest = retarget.Map(source.Bones.Select(b => b.Reference).ToArray());
        for (var i = 0; i < rest.Length; i++) Assert.True(rest[i].Near(target.Bones[i].Reference, 1e-5f), $"Bone {i} left its rest pose.");

        // The waist moves up by 0.2 on a 1.0 bone: on a 0.5 bone that is 0.1.
        var pose = source.Bones.Select(b => b.Reference).ToArray();
        pose[1] = pose[1] with { Position = new Vector3(0, 1.2f, 0) };
        var mapped = retarget.Map(pose);
        Assert.True(Vector3.Distance(mapped[1].Position, new Vector3(0, 0.6f, 0)) < 1e-4f, $"Got {mapped[1].Position}.");
        Assert.Equal(0, retarget.DroppedBones.Count);
    }

    private static void RetargetRotationAndDroppedBones()
    {
        var source = Chain("src", 1f, "n_root", "j_kosi", "j_extra", "j_sebo");
        var target = Chain("tgt", 1f, "n_root", "j_kosi", "j_sebo");
        var retarget = new SkeletonRetarget(source, target, [], []);
        Assert.Equal([0, 1, -1, 2], retarget.BoneMap);
        Assert.Equal([(short)0, (short)2], retarget.MapTracks([0, 2, 3]));

        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        var pose = source.Bones.Select(b => b.Reference).ToArray();
        pose[1] = pose[1] with { Rotation = turn };
        pose[2] = pose[2] with { Rotation = turn };
        var mapped = retarget.Map(pose);
        Assert.True(Math.Abs(Quaternion.Dot(mapped[1].Rotation, turn)) > 0.9999f, "The waist rotation must transfer.");
        // The dropped bone's rotation is carried by its child, measured from the shared ancestor.
        var expected = Quaternion.Normalize(turn);
        Assert.True(Math.Abs(Quaternion.Dot(mapped[2].Rotation, expected)) > 0.9999f, "The dropped bone's rotation must be folded in.");
        Assert.Equal(["j_extra"], retarget.DroppedBones);

        var encoded = SkeletonRetarget.Encode(mapped[1], target.Bones[1].Reference, 2);
        Assert.True(Vector3.Distance(encoded.Position, Vector3.Zero) < 1e-5f, "Additive translation is relative to the reference.");
        Assert.Throws<InvalidDataException>(() => SkeletonRetarget.Encode(mapped[1], target.Bones[1].Reference, 5));
    }

    private static float Degrees(Quaternion a, Quaternion b) =>
        2 * MathF.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180 / MathF.PI;

    /// <summary>
    /// A dropped bone stretched along one axis above a turned child: composed as 4x4 matrices that is a shear, which
    /// threw "Retargeting would need shear" (Booty Jiggle's loop, 2026-11-30). Havok composes it without shear; the
    /// child keeps its model-space turn and scale.
    /// </summary>
    private static void RetargetUnevenScaleFold()
    {
        var source = Chain("src", 1f, "n_root", "j_kosi", "j_extra", "j_sebo");
        var target = Chain("tgt", 1f, "n_root", "j_kosi", "j_sebo");
        var pose = source.Bones.Select(b => b.Reference).ToArray();
        pose[2] = pose[2] with { Scale = new Vector3(1, 2, 1) };
        pose[3] = pose[3] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f) };
        var sourceModel = PoseMath.ModelSpace(source, pose);
        foreach (var converts in new[] { false, true })
        {
            var mapped = new SkeletonRetarget(source, target, [], [], null, converts).Map(pose);
            var model = PoseMath.ModelSpace(target, mapped);
            Assert.True(Degrees(model[2].Rotation, sourceModel[3].Rotation) < .01f &&
                        Vector3.Distance(model[2].Scale, sourceModel[3].Scale) < 1e-5f,
                $"The folded child keeps its model turn and scale (convert {converts}: {model[2].Rotation} {model[2].Scale}).");
        }
    }

    // Instant Edit's RaceConversionFixture (f0de8cf7), tolerances unchanged.
    private static readonly Quaternion Tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 7 * MathF.PI / 180);
    private const float Ratio = .93f;

    private static void RetargetRaceConversion()
    {
        var turn = Quaternion.CreateFromYawPitchRoll(.4f, .2f, -.3f);
        var value = new BoneTransform(new(.3f, .5f, -.1f), turn, Vector3.One);
        var (sourceRest, targetRest) = (new BoneTransform(new(0, .4f, 0), Quaternion.Identity, Vector3.One), new BoneTransform(new(0, .3f, 0), Tilt, Vector3.One));
        var converted = SkeletonRetarget.Convert(value, sourceRest, targetRest);
        Assert.True(converted.Rotation == value.Rotation && Vector3.Distance(converted.Position, new(.225f, .375f, -.075f)) < 1e-6f,
            "A race conversion copies the rotation and maps the translation by the rests' lengths, as the game converts a borrowed clip.");
    }

    /// <summary>A leg rig built from model-space rests: the source's, or the other race's (shorter, its hips, thigh, ankle and toe tilted).</summary>
    private static SkeletonDescription Rig(bool other)
    {
        (string Name, int Parent, Vector3 Position, Quaternion Rotation)[] bones =
        [
            ("n_root", -1, Vector3.Zero, Quaternion.Identity),
            ("n_hara", 0, new(0, 1, 0), Quaternion.Identity),
            ("j_kosi", 1, new(0, 1, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_a_l", 2, new(.1f, .95f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_b_l", 3, new(.1f, .52f, .02f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_c_l", 4, new(.1f, .5f, .02f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_d_l", 5, new(.1f, .09f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_e_l", 6, new(.1f, .015f, .12f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)),
            ("j_asi_a_r", 2, new(-.1f, .95f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_b_r", 8, new(-.1f, .52f, .02f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_c_r", 9, new(-.1f, .5f, .02f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_d_r", 10, new(-.1f, .09f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_e_r", 11, new(-.1f, .015f, .12f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)),
        ];
        var tilted = new HashSet<string> { "j_kosi", "j_asi_a_l", "j_asi_a_r", "j_asi_d_l", "j_asi_d_r", "j_asi_e_l", "j_asi_e_r" };
        var model = bones.Select(b => new BoneTransform(other ? b.Position * Ratio : b.Position,
            other && tilted.Contains(b.Name) ? Quaternion.Normalize(Tilt * b.Rotation) : b.Rotation, Vector3.One)).ToArray();
        var description = new SkeletonDescription(other ? "other" : "source",
            [.. bones.Select(b => new SkeletonBone(b.Name, (short)b.Parent, BoneTransform.Identity))], [], [], []);
        var local = model.Select((m, i) => bones[i].Parent < 0 ? m : PoseMath.Relative(model[bones[i].Parent], m)).ToArray();
        return description with { Bones = [.. description.Bones.Select((b, i) => b with { Reference = local[i] })] };
    }

    /// <summary>
    /// A pose on <paramref name="rig"/>: the hips <paramref name="drop"/> lower and turned <paramref name="yaw"/> degrees on n_hara, each
    /// foot brought back to its rest spot turned with the body and held flat, the left one lifted by <paramref name="lift"/>.
    /// </summary>
    private static BoneTransform[] Pose(SkeletonDescription rig, float drop, float yaw, float lift = 0, float tip = 0)
    {
        var index = PoseMath.Index(rig);
        var local = rig.Bones.Select(b => b.Reference).ToArray();
        var rest = PoseMath.ModelSpace(rig, local);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * MathF.PI / 180);
        local[index["n_hara"]] = new(local[index["n_hara"]].Position - new Vector3(0, drop, 0), turn, Vector3.One);
        var model = PoseMath.ModelSpace(rig, local);
        foreach (var side in new[] { "l", "r" })
        {
            var foot = "j_asi_d_" + side;
            var chain = PinChains.Leg(rig, index, foot)!;
            var spot = Vector3.Transform(rest[index[foot]].Position, turn) + (side == "l" ? new Vector3(0, lift, 0) : Vector3.Zero);
            PinSolver.Reach(rig, local, model, chain, spot, PinSolver.Rest(rig, index, chain));
            var tipped = side == "l" ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, tip * MathF.PI / 180) : Quaternion.Identity;
            PinSolver.HoldTurn(rig, local, model, index[foot], Quaternion.Normalize(turn * tipped * rest[index[foot]].Rotation));
            PinSolver.HoldTurn(rig, local, model, index["j_asi_e_" + side], Quaternion.Normalize(turn * rest[index["j_asi_e_" + side]].Rotation));
        }
        return local;
    }

    private static void RetargetRaceFeet()
    {
        var (source, other) = (Rig(false), Rig(true));
        var convert = new SkeletonRetarget(source, other, [], [], null, convertsRace: true);
        var restModel = PoseMath.ModelSpace(other, other.Bones.Select(b => b.Reference).ToArray());
        var index = PoseMath.Index(other);
        var sourceIndex = PoseMath.Index(source);
        foreach (var yaw in new[] { 0f, 170f })
        {
            var pose = Pose(source, .04f, yaw);
            var model = PoseMath.ModelSpace(other, convert.Map(pose));
            var sourceModel = PoseMath.ModelSpace(source, pose);
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * MathF.PI / 180);
            var worst = new[] { "l", "r" }.Max(side =>
            {
                var (toe, ankle) = (index["j_asi_e_" + side], index["j_asi_d_" + side]);
                return Math.Max(Math.Abs(model[toe].Position.Y - restModel[toe].Position.Y),
                    Vector2.Distance(new(model[ankle].Position.X, model[ankle].Position.Z),
                        new(sourceModel[ankle].Position.X * Ratio, sourceModel[ankle].Position.Z * Ratio)));
            });
            var flat = new[] { "l", "r" }.Max(side => Degrees(model[index["j_asi_d_" + side]].Rotation, turn * restModel[index["j_asi_d_" + side]].Rotation));
            Assert.True(worst < .001f && flat < .1f,
                $"A standing pose rebuilt for another race keeps its feet flat on the floor where the source's stand, the body turned {yaw:0} degrees " +
                $"(worst {worst * 1000:0.00} mm, {flat:0.00} degrees).");
        }
        var raised = Pose(source, .04f, 0, lift: .3f);
        var mapped = convert.Map(raised);
        var copied = new[] { "j_asi_a_l", "j_asi_b_l", "j_asi_d_l", "j_asi_e_l" }.Max(bone =>
            Degrees(mapped[index[bone]].Rotation, raised[sourceIndex[bone]].Rotation));
        var right = PoseMath.ModelSpace(other, mapped)[index["j_asi_e_r"]].Position.Y - restModel[index["j_asi_e_r"]].Position.Y;
        Assert.True(copied < .01f && Math.Abs(right) < .001f, "A foot lifted off the floor keeps the copied rotations while the other stays planted.");
        var still = new SkeletonRetarget(source, other, [], [], [2], convertsRace: true).Map([.. source.Bones.Select(b => b.Reference)]);
        // The calf link (5): untracked, and the feet's planting doesn't turn it.
        Assert.True(Degrees(still[2].Rotation, source.Bones[2].Reference.Rotation) < .01f && Degrees(still[5].Rotation, other.Bones[5].Reference.Rotation) < .01f &&
                    Degrees(source.Bones[2].Reference.Rotation, other.Bones[2].Reference.Rotation) > 6,
            "A tracked bone at the source's rest keeps that rotation, as the game copies it; an untracked one sits at the target's rest.");
        var kneeling = Pose(source, .04f, 0, tip: 60);
        var kept = convert.Map(kneeling);
        Assert.True(new[] { "j_asi_a_l", "j_asi_b_l", "j_asi_d_l" }.Max(bone => Degrees(kept[index[bone]].Rotation, kneeling[sourceIndex[bone]].Rotation)) < .01f,
            "A foot tipped well off flat on the floor (kneeling, sitting on the heels) keeps the copied rotations.");
    }

    /// <summary>
    /// An upper-body emote tracks no leg bone. One off the target's rest becomes a track of the rebuilt file, which would hold
    /// a standing leg pose over whatever the legs are doing.
    /// </summary>
    private static void RetargetUntrackedLegs()
    {
        var (source, other) = (Rig(false), Rig(true));
        var rest = source.Bones.Select(b => b.Reference).ToArray();
        void AtRest(BoneTransform[] pose, IEnumerable<int> bones, string what)
        {
            foreach (var i in bones)
                Assert.True(pose[i].Near(other.Bones[i].Reference, 1e-6f),
                    $"{what}: {other.Bones[i].Name} is {Degrees(pose[i].Rotation, other.Bones[i].Reference.Rotation):0.00} degrees off the target's rest.");
        }

        AtRest(new SkeletonRetarget(source, other, [], [], [2], convertsRace: true).Map(rest), Enumerable.Range(3, 10), "No leg tracked");
        // The left thigh, shin, foot and toe tracked: that foot is planted, its calf link and the right leg stay at rest.
        var pose = Pose(source, .04f, 0);
        for (var i = 8; i < pose.Length; i++) pose[i] = rest[i];
        var left = new SkeletonRetarget(source, other, [], [], [1, 2, 3, 4, 6, 7], convertsRace: true).Map(pose);
        AtRest(left, [5, 8, 9, 10, 11, 12], "Only the left leg tracked");
        var (toe, restToe) = (PoseMath.ModelSpace(other, left)[7], PoseMath.ModelSpace(other, other.Bones.Select(b => b.Reference).ToArray())[7]);
        Assert.True(Math.Abs(toe.Position.Y - restToe.Position.Y) < .001f, "The tracked leg's foot is still planted.");
    }

    /// <summary>
    /// An additive clip (the idle's hit reaction) stores moves off the reference, not poses: with the source's rotations copied,
    /// a frame without motion turned the neck, hips and thighs by what the two races' rests differ.
    /// </summary>
    private static void RetargetAdditiveKeepsRest()
    {
        var (source, other) = (Rig(false), Rig(true));
        var turn = new BoneTransform(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(.2f, .1f, 0), Vector3.One);
        foreach (sbyte hint in new sbyte[] { 1, 2 })
        {
            var retarget = new SkeletonRetarget(source, other, [], [], null, convertsRace: true, hint);
            var pose = source.Bones.Select(b => b.Reference).ToArray();
            var still = retarget.Map(pose);
            for (var i = 0; i < still.Length; i++)
            {
                var delta = SkeletonRetarget.Encode(still[i], other.Bones[i].Reference, hint);
                Assert.True(delta.Near(BoneTransform.Identity, 1e-4f),
                    $"Hint {hint}: {other.Bones[i].Name} without motion turns {Degrees(delta.Rotation, Quaternion.Identity):0.00} degrees.");
            }
            pose[2] = hint == 1 ? PoseMath.Compose(turn, pose[2]) : PoseMath.Compose(pose[2], turn);
            var moved = SkeletonRetarget.Encode(retarget.Map(pose)[2], other.Bones[2].Reference, hint);
            Assert.True(Math.Abs(Degrees(moved.Rotation, Quaternion.Identity) - Degrees(turn.Rotation, Quaternion.Identity)) < .05f,
                $"Hint {hint}: the clip's own turn keeps its size.");
        }
    }

    /// <summary>The game plays a deprecated-additive track (1) as delta * reference, a QS product; the encoded delta gives the pose back.</summary>
    private static void RetargetDeprecatedAdditive()
    {
        var reference = new BoneTransform(new(.1f, .5f, -.2f), Quaternion.CreateFromYawPitchRoll(.3f, -.2f, .1f), new Vector3(1, 1.1f, .9f));
        var pose = new BoneTransform(new(.3f, .4f, .1f), Quaternion.CreateFromYawPitchRoll(-.5f, .4f, .2f), new Vector3(1.2f, 1, .8f));
        var played = PoseMath.Compose(SkeletonRetarget.Encode(pose, reference, 1), reference);
        Assert.True(played.Near(pose, 1e-5f), $"Got {played}.");
    }

    /// <summary>A skeleton from (name, parent, position) bones at rest without turns.</summary>
    private static SkeletonDescription Bones(params (string Name, short Parent, Vector3 Position)[] bones)
        => new("bones", [.. bones.Select(b => new SkeletonBone(b.Name, b.Parent, BoneTransform.Identity with { Position = b.Position }))], [], [], []);

    private static BoneTransform[] Rest(SkeletonDescription skeleton) => [.. skeleton.Bones.Select(b => b.Reference)];

    private static void RetargetPartitions()
    {
        var source = Chain("src", 1f, "n_root", "j_kosi", "j_extra", "j_tail") with { Partitions = [new("body", 0, 3), new("tail", 3, 1)] };
        // The target lists its partitions the other way round and lacks a bone of the body.
        var target = Chain("tgt", 1f, "n_root", "j_kosi", "j_tail") with { Partitions = [new("tail", 2, 1), new("body", 0, 2)] };
        Assert.Equal([(short)1, (short)0], new SkeletonRetarget(source, target, [], [0, 1]).PartitionMap);

        var smaller = target with { Partitions = [new("tail", 1, 2), new("body", 0, 1)] };
        var refused = Assert.Throws<InvalidDataException>(() => new SkeletonRetarget(source, smaller, [], [1, 0]));
        Assert.Equal("Partition 'body' contains different bones on the target skeleton.", refused.Message);
        Assert.Equal([(short)0], new SkeletonRetarget(source, smaller, [], [1]).PartitionMap);
    }

    private static void RetargetReparentedBone()
    {
        var source = Bones(("n_root", -1, Vector3.Zero), ("j_arm", 0, new(0, 1, 0)), ("j_hand", 1, new(0, 1, 0)), ("j_prop", 0, new(2, 0, 0)));
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var twist = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f);
        var pose = Rest(source);
        pose[1] = pose[1] with { Rotation = turn };
        pose[2] = pose[2] with { Rotation = twist };
        pose[3] = pose[3] with { Rotation = turn };
        // The hand swings from (0, 2, 0) to (-1, 1, 0): one left and one down, from wherever the target has it at rest.
        var move = new Vector3(-1, -1, 0);

        foreach (var (target, rest, how) in new[]
                 {
                     (Bones(("n_root", -1, Vector3.Zero), ("j_arm", 0, new(0, 1, 0)), ("j_prop", 0, new(2, 0, 0)), ("j_hand", 2, new(1, 0, 0))),
                         new Vector3(3, 0, 0), "on another bone, which moves too"),
                     (Bones(("n_root", -1, Vector3.Zero), ("j_arm", 0, new(0, 1, 0)), ("j_prop", 0, new(2, 0, 0)), ("j_hand", -1, new(1, 0, 0))),
                         new Vector3(1, 0, 0), "on nothing"),
                 })
        {
            var hand = PoseMath.ModelSpace(target, new SkeletonRetarget(source, target, [], []).Map(pose))[3];
            Assert.True(Vector3.Distance(hand.Position, rest + move) < 1e-5f, $"{how}: the hand is at {hand.Position}, not {rest + move}");
            Assert.True(Degrees(hand.Rotation, turn * twist) < .1f, $"{how}: the hand is turned {hand.Rotation}");
        }

        // At rest on its own parent it stays at rest on the target's.
        pose[2] = Rest(source)[2];
        var beside = Bones(("n_root", -1, Vector3.Zero), ("j_arm", 0, new(0, 1, 0)), ("j_prop", 0, new(2, 0, 0)), ("j_hand", 2, new(1, 0, 0)));
        Assert.Equal(beside.Bones[3].Reference, new SkeletonRetarget(source, beside, [], []).Map(pose)[3]);
    }

    /// <summary>
    /// The IVCS pec bones hang from j_sebo_b on some races and j_sebo_c on the others, resting about 83 degrees apart. A tracked one
    /// took the whole body's travel turned by that: 50 cm off the chest with the hips 40 cm down (measured offline 2026-12-23).
    /// </summary>
    private static void RetargetRaceOtherParent()
    {
        static SkeletonDescription Chest(bool other)
        {
            (string Name, int Parent, Vector3 Position, Quaternion Rotation)[] bones =
            [
                ("n_root", -1, Vector3.Zero, Quaternion.Identity),
                ("n_hara", 0, new(0, 1, 0), Quaternion.Identity),
                ("j_sebo_b", 1, new(0, 1.2f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2)),
                ("j_sebo_c", 2, new(0, 1.35f, -.02f), Quaternion.CreateFromYawPitchRoll(0, .3f, MathF.PI / 2)),
                ("iv_kyokin_phys_l", other ? 3 : 2, new(.08f, 1.33f, .1f), other ? Quaternion.CreateFromYawPitchRoll(1.4f, .2f, .3f) : Quaternion.Identity),
            ];
            var model = bones.Select(b => new BoneTransform(other ? b.Position * Ratio : b.Position, b.Rotation, Vector3.One)).ToArray();
            return new(other ? "other" : "source", [.. bones.Select((b, i) => new SkeletonBone(b.Name, (short)b.Parent,
                b.Parent < 0 ? model[i] : PoseMath.Relative(model[b.Parent], model[i])))], [], [], []);
        }
        const int hips = 1, upper = 3, pec = 4;
        var swing = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new(1, .5f, 0)), .25f);
        var shift = new Vector3(.01f, -.02f, .015f);
        foreach (var reverse in new[] { false, true })
        {
            var (source, other) = (Chest(reverse), Chest(!reverse));
            var (rest, otherRest) = (PoseMath.ModelSpace(source, Rest(source)), PoseMath.ModelSpace(other, Rest(other)));
            var size = reverse ? 1 / Ratio : Ratio;
            foreach (sbyte hint in new sbyte[] { 0, 1 })
            {
                var retarget = new SkeletonRetarget(source, other, [], [], null, convertsRace: true, hint);
                var how = $"Hint {hint}, from {source.Bones[source.Bones[pec].Parent].Name} to {other.Bones[other.Bones[pec].Parent].Name}";
                var pose = Rest(source);
                pose[hips] = pose[hips] with { Position = pose[hips].Position - new Vector3(0, .4f, 0) };
                pose[upper] = pose[upper] with { Rotation = Quaternion.Normalize(pose[upper].Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .35f)) };
                var still = retarget.Map(pose)[pec];
                Assert.True(still.Near(other.Bones[pec].Reference, 1e-4f), $"{how}: at rest with the hips down and the spine bent, it is at {still}.");

                // Its own move, in the body's axes, seen with the rest of the body at rest.
                var moved = new BoneTransform(rest[pec].Position + shift, Quaternion.Normalize(swing * rest[pec].Rotation), Vector3.One);
                pose[pec] = PoseMath.Relative(rest[source.Bones[pec].Parent], moved);
                var got = PoseMath.Compose(otherRest[other.Bones[pec].Parent], retarget.Map(pose)[pec]);
                Assert.True(Vector3.Distance(got.Position, otherRest[pec].Position + shift * size) < 1e-4f &&
                            Degrees(got.Rotation, swing * otherRest[pec].Rotation) < .05f, $"{how}: its own move ends at {got}.");
            }
        }
    }

    private static void RetargetAddedBone()
    {
        var source = Bones(("n_root", -1, Vector3.Zero), ("j_hand", 0, new(0, 2, 0)));
        var target = Bones(("n_root", -1, Vector3.Zero), ("j_elbow", 0, new(0, 1, 0)), ("j_hand", 1, new(0, 1, 0)));
        var pose = Rest(source);
        pose[1] = new BoneTransform(new(0, 2.5f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f), Vector3.One);
        var mapped = new SkeletonRetarget(source, target, [], []).Map(pose);
        Assert.Equal(target.Bones[1].Reference, mapped[1]);
        Assert.True(mapped[2].Near(pose[1] with { Position = new(0, 1.5f, 0) }, 1e-5f), $"the hand is at {mapped[2]}");
    }
}
