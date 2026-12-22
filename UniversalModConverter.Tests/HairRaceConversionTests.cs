using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using UniversalModConverter.Core;

/// <summary>A custom hair skeleton and its physics file, rebuilt for another race.</summary>
internal static class HairRaceConversionTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("A hair skeleton's bones move with the hair around the target race's head", SkeletonFollowsTheHair),
        ("A hair skeleton that needs no change keeps its bones", SkeletonUnchanged),
        ("A skeleton that does not start at the head is refused", SkeletonWithoutHead),
        ("Hair physics tips, attracts and pins move with the hair", PhysicsPlacesMove),
        ("Hair physics places on unknown bones or points stay", PhysicsUnknownStays),
        ("A truncated physics file is refused", PhysicsTruncated),
        ("The skeletons an EST table names for a race", EstSkeletons),
    ];

    // The values of a Miqo'te hair skeleton made by Instant Edit, and a Viera's head.
    private static readonly Quaternion HeadTurn = new(0.70710677f, 0, 0.70710677f, 0);
    private static readonly BoneTransform MiqoteHead = new(new Vector3(0, 1.4336f, 0.035f), HeadTurn, Vector3.One);
    private static readonly BoneTransform VieraHead = new(new Vector3(0, 1.4943f, 0.0395f), HeadTurn, Vector3.One);

    private static readonly Matrix4x4 Deform =
        Matrix4x4.CreateScale(1.054f, 1.005f, 1.06f) * Matrix4x4.CreateTranslation(0, 0.049f, -0.01f);

    private static SkeletonDescription Skeleton(BoneTransform head) => new("skeleton",
    [
        new SkeletonBone("j_kao", -1, head),
        new SkeletonBone("j_ex_hair_01_a", 0, new BoneTransform(new Vector3(-0.1073f, -0.1017f, -0.0524f),
            Quaternion.Normalize(new Quaternion(-0.4933f, -0.6529f, 0.443f, 0.3662f)), Vector3.One)),
        new SkeletonBone("j_ex_hair_01_b", 1, new BoneTransform(new Vector3(0.1422f, 0, 0),
            Quaternion.Normalize(new Quaternion(-0.0268f, 0.0249f, 0.0248f, -0.999f)), Vector3.One)),
    ], [], [], []);

    private static void SkeletonFollowsTheHair()
    {
        var source = Skeleton(MiqoteHead);
        var bones = HairSkeletonRace.Convert(source, VieraHead, bone => bone == "j_ex_hair_01_b" ? Deform : Matrix4x4.Identity);
        Assert.Equal(source.Bones.Select(b => (b.Name, b.Parent)).ToArray(), bones.Select(b => (b.Name, b.Parent)).ToArray());
        Assert.True(bones[0].Reference == VieraHead, "the first bone is the target race's head");

        var before = HairSkeletonRace.Frames(source);
        var after = HairSkeletonRace.Frames(source with { Bones = bones });
        // Each bone rests where its own matrix puts it, wherever its parent went, and keeps its turn.
        Near(before[1].Position, after[1].Position);
        Near(Vector3.Transform(before[2].Position, Deform), after[2].Position);
        for (var i = 1; i < 3; i++)
            Assert.True(Math.Abs(Quaternion.Dot(before[i].Rotation, after[i].Rotation)) > 0.99999f, $"bone {i} turned");
        // Copied as it is, the head bone stays the Miqo'te's: 6 cm under the Viera's.
        Assert.True(Math.Abs(VieraHead.Position.Y - before[0].Position.Y - 0.0607f) < 1e-4f);
    }

    private static void SkeletonUnchanged()
    {
        var source = Skeleton(MiqoteHead);
        var bones = HairSkeletonRace.Convert(source, MiqoteHead, _ => Matrix4x4.Identity);
        for (var i = 0; i < bones.Length; i++)
            Assert.True(bones[i].Reference.Near(source.Bones[i].Reference, 1e-6f), $"bone {i} moved");
    }

    private static void SkeletonWithoutHead()
    {
        var source = Skeleton(MiqoteHead);
        var other = source with { Bones = source.Bones.SetItem(0, source.Bones[0] with { Name = "n_root" }) };
        Assert.Throws<InvalidDataException>(() => HairSkeletonRace.Convert(other, VieraHead, _ => Matrix4x4.Identity));
    }

    // ── Physics ─────────────────────────────────────────────────────────────

    private const int Basis = 20, Chain = Basis + 72, Nodes = Chain + 48, Attracts = Nodes + 3 * 84, Pins = Attracts + 3 * 52;
    private static readonly Vector3 Tip = new(0.0742f, 0, 0);
    private static readonly Vector3 Anchor = new(0.3075f, 0.0551f, 0.0607f);
    private static readonly Vector3 Pin = new(0.01f, 0.02f, 0.03f);

    /// <summary>One simulator with one chain (two bones and a tip), three attracts and a pin.</summary>
    internal static byte[] Physics()
    {
        var data = new byte[Pins + 48];
        void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
        void I16(int at, short value) => BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(at), value);
        void Name(int at, string name)
        {
            data.AsSpan(at, 32).Fill(name.Length == 0 ? (byte)0 : (byte)0xFE);
            Encoding.ASCII.GetBytes(name).CopyTo(data.AsSpan(at));
        }
        void Place(int at, Vector3 value)
        {
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at), value.X);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at + 4), value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at + 8), value.Z);
        }

        U32(0, 0x01000001); U32(4, 3); U32(8, 16); U32(12, 16); U32(16, 1);
        data[Basis + 2] = 1; data[Basis + 4] = 3; data[Basis + 5] = 1;
        U32(Basis + 40 + 2 * 4, Chain - Basis);
        U32(Basis + 40 + 4 * 4, Attracts - Basis);
        U32(Basis + 40 + 5 * 4, Pins - Basis);
        data[Chain + 2] = 3;
        Place(Chain + 24, Tip);
        U32(Chain + 44, Nodes - Basis);
        Name(Nodes, "j_ex_hair_01_a"); Name(Nodes + 84, "j_ex_hair_01_b"); Name(Nodes + 168, string.Empty);

        // The tip held from the spine, a point of a chain the file lacks, and one on a bone nobody has.
        Name(Attracts, "j_sebo_b"); Place(Attracts + 32, Anchor); I16(Attracts + 44, 0); I16(Attracts + 46, 2);
        Name(Attracts + 52, "j_sebo_b"); Place(Attracts + 84, Anchor); I16(Attracts + 96, 5); I16(Attracts + 98, 1);
        Name(Attracts + 104, "j_nowhere"); Place(Attracts + 136, Anchor); I16(Attracts + 148, 0); I16(Attracts + 150, 1);
        Name(Pins, "j_ex_hair_01_a"); Place(Pins + 32, Pin); I16(Pins + 44, 0); I16(Pins + 46, 0);
        return data;
    }

    private static Vector3 PlaceAt(byte[] data, int at)
        => new(BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at)), BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at + 4)),
            BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at + 8)));

    private static (Dictionary<string, BoneFrame> Source, Dictionary<string, BoneFrame> Target) Rests()
    {
        var source = Skeleton(MiqoteHead);
        var converted = source with { Bones = HairSkeletonRace.Convert(source, VieraHead, _ => Deform) };
        var spine = Quaternion.Normalize(new Quaternion(0.5f, 0.5f, 0.5f, 0.5f));
        Dictionary<string, BoneFrame> Named(SkeletonDescription skeleton, float spineHeight)
        {
            var frames = HairSkeletonRace.Frames(skeleton);
            var named = skeleton.Bones.Select((bone, i) => (bone.Name, Frame: frames[i])).ToDictionary(b => b.Name, b => b.Frame);
            named["j_sebo_b"] = new BoneFrame(new Vector3(0, spineHeight, -0.0124f), spine);
            return named;
        }
        return (Named(source, 1.1199f), Named(converted, 1.1576f));
    }

    private static void PhysicsPlacesMove()
    {
        var (source, target) = Rests();
        var input = Physics();
        var output = HairPhysicsRace.Convert(input, source, target, _ => Deform, out var moved);
        Assert.Equal(3, moved);
        Assert.Equal(input.Length, output.Length);

        // Each place is where the hair took it, measured from where its bone now rests.
        Vector3 Expected(string bone, Vector3 place)
            => target[bone].ToLocal(Vector3.Transform(source[bone].ToModel(place), Deform));
        Near(Expected("j_ex_hair_01_b", Tip), PlaceAt(output, Chain + 24));
        Near(Expected("j_sebo_b", Anchor), PlaceAt(output, Attracts + 32));
        Near(Expected("j_ex_hair_01_a", Pin), PlaceAt(output, Pins + 32));
        // The spine rests 3.8 cm higher on the target and the hair 6 cm, so the anchor moved along it.
        Assert.True(Vector3.Distance(Anchor, PlaceAt(output, Attracts + 32)) > 0.01f, "the anchor stayed");
        // Nothing but the three places changed.
        var changed = Enumerable.Range(0, input.Length).Where(i => input[i] != output[i]).ToArray();
        Assert.True(changed.All(i => i is >= Chain + 24 and < Chain + 36 or >= Attracts + 32 and < Attracts + 44 or >= Pins + 32 and < Pins + 44),
            "other bytes changed");
    }

    private static void PhysicsUnknownStays()
    {
        var (source, target) = Rests();
        var output = HairPhysicsRace.Convert(Physics(), source, target, _ => Deform, out _);
        Assert.True(PlaceAt(output, Attracts + 84) == Anchor, "a point of a missing chain moved");
        Assert.True(PlaceAt(output, Attracts + 136) == Anchor, "a place on an unknown bone moved");

        // Without the hair's bones nothing is known to move.
        var bare = HairPhysicsRace.Convert(Physics(), new Dictionary<string, BoneFrame>(), target, _ => Deform, out var moved);
        Assert.Equal(0, moved);
        Assert.Equal(Physics(), bare);
    }

    private static void PhysicsTruncated()
    {
        var (source, target) = Rests();
        Assert.Throws<InvalidDataException>(() => HairPhysicsRace.Convert(Physics().AsSpan(0, Pins + 10), source, target, _ => Deform, out _));
        Assert.Throws<InvalidDataException>(() => HairPhysicsRace.Convert(new byte[7], source, target, _ => Deform, out _));
        Assert.Throws<InvalidDataException>(() => HairPhysicsRace.Convert(Physics().AsSpan(0, 12), source, target, _ => Deform, out _));
        // A file without simulators is returned as it is, the game's own 12 bytes for no physics as well.
        foreach (var empty in new[] { new byte[16], [0, 0, 0, 0, 12, 0, 0, 0, 12, 0, 0, 0] })
            Assert.Equal(empty, HairPhysicsRace.Convert(empty, source, target, _ => Deform, out _));
    }

    private static void EstSkeletons()
    {
        (ushort Set, ushort Race, ushort Skeleton)[] entries = [(1, 1801, 42), (2, 1801, 7), (3, 801, 9), (4, 1801, 42), (5, 1801, 0)];
        var bytes = new byte[4 + entries.Length * 6];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4 + i * 4), entries[i].Set);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6 + i * 4), entries[i].Race);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4 + entries.Length * 4 + i * 2), entries[i].Skeleton);
        }
        Assert.Equal(new ushort[] { 7, 42 }, ExtraSkeletonTable.Skeletons(bytes, 1801).ToArray());
        Assert.Equal(0, ExtraSkeletonTable.Skeletons(bytes, 101).Count);
    }

    private static void Near(Vector3 expected, Vector3 actual)
        => Assert.True(Vector3.Distance(expected, actual) < 1e-5f, $"Expected {expected}, got {actual}.");
}
