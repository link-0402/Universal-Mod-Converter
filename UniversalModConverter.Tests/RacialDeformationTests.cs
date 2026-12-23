using System.Numerics;
using System.Text;
using UniversalModConverter.Core;
using static TestAssets;

/// <summary>The game's race deformers, and the skeletons their bones are looked up in.</summary>
internal static class RacialDeformationTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Weighted racial deformation", TestDeformation),
        ("Missing bone fallback behavior", TestBoneFallback),
        ("Malformed PBD is rejected", TestMalformedPbd),
        ("PBD hierarchy validation", TestPbdHierarchy),
        ("PBD reserved race entries", TestPbdReservedRace),
        ("PBD cross-branch sequential route", TestPbdRoute),
        ("Sequential multi-influence skinning", TestSequentialSkinning),
        ("Hierarchy-aware bone materialization", TestBoneMaterialization),
        ("Cyclic hierarchy falls back to identity", TestCyclicBoneHierarchy),
        ("SKLB 0x3132 and 0x3133 envelopes", TestSklbEnvelope),
        ("EST extra-skeleton lookup", TestExtraSkeletonTable),
    ];

    private static void TestDeformation()
    {
        var transforms = new Dictionary<string, Matrix4x4>
        {
            ["a"] = Matrix4x4.CreateTranslation(2, 0, 0),
            ["b"] = Matrix4x4.CreateTranslation(0, 2, 0),
        };
        var vertex = new DeformableVertex(new Vector3(1, 1, 1), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitX);
        var result = Skin(vertex, transforms, ("a", .5f), ("b", .5f));
        Assert.Near(new Vector3(2, 2, 1), result.Position);
        Assert.Near(Vector3.UnitZ, result.Normal);
    }

    private static void TestBoneFallback()
    {
        var transforms = new Dictionary<string, Matrix4x4>
        {
            ["parent"] = Matrix4x4.CreateTranslation(3, 0, 0),
            ["j_kao"] = Matrix4x4.CreateTranslation(0, 4, 0),
        };
        var vertex = new DeformableVertex(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitX);
        Assert.Near(new Vector3(3, 0, 0), Skin(vertex, transforms, ("parent", 1)).Position);
        Assert.Near(new Vector3(0, 4, 0), Skin(vertex, transforms, ("j_ex_h_test", 1)).Position);
        Assert.Near(Vector3.Zero, Skin(vertex, transforms, ("child", 1)).Position);
    }

    private static void TestMalformedPbd()
    {
        Assert.Throws<InvalidDataException>(() => _ = new HumanPbd([1, 0, 0]));
        Assert.Throws<InvalidDataException>(() => _ = new HumanPbd([0, 0, 0, 0]));
    }

    private static void TestPbdHierarchy()
    {
        Assert.True(new HumanPbd(CreatePbd(-1)).Contains(101));
        Assert.Throws<InvalidDataException>(() => _ = new HumanPbd(CreatePbd(1)));
        Assert.Throws<InvalidDataException>(() => _ = new HumanPbd(CreatePbd(0)));
    }

    private static void TestPbdReservedRace()
    {
        var bytes = new byte[44];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), 2);
        BitConverter.TryWriteBytes(bytes.AsSpan(4, 2), (ushort)101);
        BitConverter.TryWriteBytes(bytes.AsSpan(6, 2), (short)0);
        BitConverter.TryWriteBytes(bytes.AsSpan(12, 4), 1f);
        BitConverter.TryWriteBytes(bytes.AsSpan(16, 2), ushort.MaxValue);
        BitConverter.TryWriteBytes(bytes.AsSpan(18, 2), (short)-1);
        BitConverter.TryWriteBytes(bytes.AsSpan(24, 4), 1f);
        // Tree 0 -> active deformer 0; tree 1 -> reserved deformer 1.
        BitConverter.TryWriteBytes(bytes.AsSpan(28, 2), (short)-1);
        BitConverter.TryWriteBytes(bytes.AsSpan(30, 2), (short)1);
        BitConverter.TryWriteBytes(bytes.AsSpan(32, 2), (short)-1);
        BitConverter.TryWriteBytes(bytes.AsSpan(34, 2), (short)0);
        BitConverter.TryWriteBytes(bytes.AsSpan(36, 2), (short)0);
        BitConverter.TryWriteBytes(bytes.AsSpan(38, 2), (short)-1);
        BitConverter.TryWriteBytes(bytes.AsSpan(40, 2), (short)-1);
        BitConverter.TryWriteBytes(bytes.AsSpan(42, 2), (short)1);
        var pbd = new HumanPbd(bytes);
        Assert.True(pbd.Contains(101));
        Assert.True(!pbd.Contains(ushort.MaxValue));
    }

    private static void TestPbdRoute()
    {
        var pbd = new HumanPbd(CreatePbdChain());
        var plan = pbd.BuildPlan(1801, 801);
        Assert.Equal(2, plan.Steps.Length);
        Assert.Equal((ushort)1801, plan.Steps[0].GenderRace);
        Assert.True(plan.Steps[0].Inverse);
        Assert.Equal((ushort)801, plan.Steps[1].GenderRace);
        Assert.True(!plan.Steps[1].Inverse);
        var converted = new Vector3(4, 0, 0);
        foreach (var step in plan.Steps)
            converted = Vector3.Transform(converted, step.BoneMatrices["j_root"]);
        // Source -> parent uses inverse scale, then parent -> target applies translation.
        Assert.Near(new Vector3(12, 0, 0), converted);

        var reverse = pbd.BuildPlan(801, 1801);
        Assert.Equal(2, reverse.Steps.Length);
        Assert.Equal((ushort)801, reverse.Steps[0].GenderRace);
        Assert.True(reverse.Steps[0].Inverse);
        Assert.Equal((ushort)1801, reverse.Steps[1].GenderRace);
        Assert.True(!reverse.Steps[1].Inverse);
    }

    private static void TestSequentialSkinning()
    {
        var vertex = new DeformableVertex(Vector3.UnitX, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitX);
        (string, float)[] influences = [("a", .5f), ("b", .5f)];
        var first = new Dictionary<string, Matrix4x4>
        {
            ["a"] = Matrix4x4.CreateTranslation(2, 0, 0),
            ["b"] = Matrix4x4.Identity,
        };
        var second = new Dictionary<string, Matrix4x4>
        {
            ["a"] = Matrix4x4.Identity,
            ["b"] = Matrix4x4.CreateRotationZ(MathF.PI / 2),
        };
        var sequential = Skin(Skin(vertex, first, influences), second, influences);
        var composed = new Dictionary<string, Matrix4x4>
        {
            ["a"] = first["a"] * second["a"],
            ["b"] = first["b"] * second["b"],
        };
        var onePass = Skin(vertex, composed, influences);
        Assert.Near(new Vector3(1, 1, 0), sequential.Position);
        Assert.True(Vector3.Distance(sequential.Position, onePass.Position) > .1f);
    }

    private static void TestBoneMaterialization()
    {
        var route = OneStep(new Dictionary<string, Matrix4x4>
            { ["j_kao"] = Matrix4x4.CreateTranslation(0, 4, 0) }, 1801);
        var source = new BoneHierarchy(new Dictionary<string, string?>
        {
            ["j_zera_b_l"] = "j_zera_a_l",
            ["j_zera_a_l"] = "j_kao",
            ["j_kao"] = "j_kubi",
        });
        var materialized = route.Materialize(["j_zera_b_l"], sourceSkeleton: source);
        Assert.Near(new Vector3(0, 4, 0), Vector3.Transform(Vector3.Zero,
            materialized.Steps.Single().BoneMatrices["j_zera_b_l"]));
        var resolution = materialized.BoneResolutions.Single();
        Assert.Equal(BoneResolutionStrategy.SourceSkeletonAncestor, resolution.Strategy);
        Assert.Equal("j_kao", resolution.ResolvedBone!);

        var stepHierarchy = new Dictionary<ushort, BoneHierarchy>
        {
            [1801] = new BoneHierarchy(new Dictionary<string, string?>
                { ["ordinary_child"] = "j_kao" }),
        };
        var fromStep = route.Materialize(["ordinary_child"], stepHierarchy, source);
        Assert.Equal(BoneResolutionStrategy.StepSkeletonAncestor, fromStep.BoneResolutions.Single().Strategy);
        Assert.Equal("j_kao", fromStep.BoneResolutions.Single().ResolvedBone!);

        var heuristic = route.Materialize(["j_ex_h_custom"]);
        Assert.Equal(BoneResolutionStrategy.Heuristic, heuristic.BoneResolutions.Single().Strategy);
        Assert.Equal("j_kao", heuristic.BoneResolutions.Single().ResolvedBone!);
    }

    private static void TestCyclicBoneHierarchy()
    {
        var route = OneStep(new Dictionary<string, Matrix4x4>(), 801);
        var hierarchy = new BoneHierarchy(new Dictionary<string, string?>
            { ["a"] = "b", ["b"] = "a" });
        var materialized = route.Materialize(["a"], sourceSkeleton: hierarchy);
        Assert.Equal(BoneResolutionStrategy.Identity, materialized.BoneResolutions.Single().Strategy);
        Assert.Equal(Matrix4x4.Identity, materialized.Steps.Single().BoneMatrices["a"]);
    }

    private static void TestSklbEnvelope()
    {
        var old = new byte[15];
        BitConverter.TryWriteBytes(old.AsSpan(0, 4), 0x736B6C62u);
        BitConverter.TryWriteBytes(old.AsSpan(6, 2), (ushort)0x3132);
        BitConverter.TryWriteBytes(old.AsSpan(10, 2), (ushort)12);
        old[12] = 1; old[13] = 2; old[14] = 3;
        Assert.Equal(12, SklbEnvelope.GetHavokOffset(old));
        Assert.True(SklbEnvelope.ExtractHavok(old).SequenceEqual(new byte[] { 1, 2, 3 }));

        var current = new byte[18];
        BitConverter.TryWriteBytes(current.AsSpan(0, 4), 0x736B6C62u);
        BitConverter.TryWriteBytes(current.AsSpan(6, 2), (ushort)0x3133);
        BitConverter.TryWriteBytes(current.AsSpan(12, 4), 16);
        current[16] = 4; current[17] = 5;
        Assert.Equal(16, SklbEnvelope.GetHavokOffset(current));
        Assert.True(SklbEnvelope.ExtractHavok(current).SequenceEqual(new byte[] { 4, 5 }));
        Assert.Throws<InvalidDataException>(() => SklbEnvelope.GetHavokOffset([0, 1, 2, 3]));
    }

    private static void TestExtraSkeletonTable()
    {
        var bytes = new byte[16];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), 2u);
        BitConverter.TryWriteBytes(bytes.AsSpan(4, 2), (ushort)1);
        BitConverter.TryWriteBytes(bytes.AsSpan(6, 2), (ushort)1801);
        BitConverter.TryWriteBytes(bytes.AsSpan(8, 2), (ushort)7);
        BitConverter.TryWriteBytes(bytes.AsSpan(10, 2), (ushort)801);
        BitConverter.TryWriteBytes(bytes.AsSpan(12, 2), (ushort)42);
        BitConverter.TryWriteBytes(bytes.AsSpan(14, 2), (ushort)9);
        Assert.True(ExtraSkeletonTable.TryGet(bytes, 1801, 1, out var first));
        Assert.Equal((ushort)42, first);
        Assert.True(ExtraSkeletonTable.TryGet(bytes, 801, 7, out var second));
        Assert.Equal((ushort)9, second);
        Assert.True(!ExtraSkeletonTable.TryGet(bytes, 101, 1, out _));
    }

    private static byte[] CreatePbdChain()
    {
        const int sourceData = 64;
        const int targetData = 128;
        var bytes = new byte[192];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), 3);
        WriteEntry(0, 201, 0, 0, 1f);
        WriteEntry(1, 1801, 1, sourceData, 99f);
        WriteEntry(2, 801, 2, targetData, .01f);
        var tree = 40;
        WriteTree(tree, -1, 1, -1, 0);
        WriteTree(tree + 8, 0, -1, 2, 1);
        WriteTree(tree + 16, 0, -1, -1, 2);
        WriteDeformer(sourceData, Matrix4x4.CreateScale(2));
        WriteDeformer(targetData, Matrix4x4.CreateTranslation(10, 0, 0));
        return bytes;

        void WriteEntry(int index, ushort race, short treeIndex, int dataOffset, float scale)
        {
            var offset = 4 + index * 12;
            BitConverter.TryWriteBytes(bytes.AsSpan(offset, 2), race);
            BitConverter.TryWriteBytes(bytes.AsSpan(offset + 2, 2), treeIndex);
            BitConverter.TryWriteBytes(bytes.AsSpan(offset + 4, 4), dataOffset);
            BitConverter.TryWriteBytes(bytes.AsSpan(offset + 8, 4), scale);
        }
        void WriteTree(int offset, short parent, short child, short sibling, short deformer)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(offset, 2), parent);
            BitConverter.TryWriteBytes(bytes.AsSpan(offset + 2, 2), child);
            BitConverter.TryWriteBytes(bytes.AsSpan(offset + 4, 2), sibling);
            BitConverter.TryWriteBytes(bytes.AsSpan(offset + 6, 2), deformer);
        }
        void WriteDeformer(int offset, Matrix4x4 matrix)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(offset, 4), 1);
            BitConverter.TryWriteBytes(bytes.AsSpan(offset + 4, 2), (ushort)56);
            // PBD stores three rows of a column-vector matrix. This is the transpose
            // of the row-vector representation used by System.Numerics.
            WriteFloat(offset + 8, matrix.M11); WriteFloat(offset + 12, matrix.M21); WriteFloat(offset + 16, matrix.M31); WriteFloat(offset + 20, matrix.M41);
            WriteFloat(offset + 24, matrix.M12); WriteFloat(offset + 28, matrix.M22); WriteFloat(offset + 32, matrix.M32); WriteFloat(offset + 36, matrix.M42);
            WriteFloat(offset + 40, matrix.M13); WriteFloat(offset + 44, matrix.M23); WriteFloat(offset + 48, matrix.M33); WriteFloat(offset + 52, matrix.M43);
            Encoding.UTF8.GetBytes("j_root\0").CopyTo(bytes, offset + 56);
        }
        void WriteFloat(int offset, float value) => BitConverter.TryWriteBytes(bytes.AsSpan(offset, 4), value);
    }

    private static byte[] CreatePbd(short parent)
    {
        var bytes = new byte[24];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), 1);
        BitConverter.TryWriteBytes(bytes.AsSpan(4, 2), (ushort)101);
        BitConverter.TryWriteBytes(bytes.AsSpan(6, 2), (short)0);
        BitConverter.TryWriteBytes(bytes.AsSpan(8, 4), 0);
        BitConverter.TryWriteBytes(bytes.AsSpan(12, 4), 1f);
        BitConverter.TryWriteBytes(bytes.AsSpan(16, 2), parent);
        BitConverter.TryWriteBytes(bytes.AsSpan(18, 2), (short)-1);
        BitConverter.TryWriteBytes(bytes.AsSpan(20, 2), (short)-1);
        BitConverter.TryWriteBytes(bytes.AsSpan(22, 2), (short)0);
        return bytes;
    }
}
