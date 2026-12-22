using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Text;

namespace UniversalModConverter.Core;

/// <summary>
/// A bone's rest place in model space. Havok composes positions and rotations down the parents
/// and leaves the parents' scale out of it.
/// </summary>
public readonly record struct BoneFrame(Vector3 Position, Quaternion Rotation)
{
    public Vector3 ToModel(Vector3 local) => Position + Vector3.Transform(local, Rotation);

    public Vector3 ToLocal(Vector3 model) => Vector3.Transform(model - Position, Quaternion.Conjugate(Rotation));
}

/// <summary>Reads and writes skeleton files, which takes the game's Havok runtime.</summary>
public interface IHairSkeletonFiles
{
    /// <summary>The main skeleton of a skeleton file.</summary>
    SkeletonDescription Describe(byte[] sklb);

    /// <summary>
    /// <paramref name="source"/> with <paramref name="bones"/> as its reference pose, behind the
    /// header of <paramref name="template"/>, a hair skeleton of the race the file is for (Instant
    /// Edit builds its hair skeletons on such a header too). The bones must be the source's, in
    /// its order.
    /// </summary>
    byte[] Write(byte[] source, byte[] template, ImmutableArray<SkeletonBone> bones);
}

/// <summary>
/// A hair skeleton made for one race, rebuilt for another. The game binds the hair's physics
/// bones at the rest places its skeleton file gives them, measured from the file's own first bone,
/// the race's <c>j_kao</c> in model space. A file copied from another race therefore binds them
/// around that race's head (6 cm lower for a Miqo'te file on a Viera), while the converted model
/// was reshaped for the target's: everything weighted to those bones ends up shifted.
/// </summary>
public static class HairSkeletonRace
{
    /// <summary>The first bone of every hair skeleton: the head, which the game hangs the others from.</summary>
    public const string Root = "j_kao";

    /// <summary>The model-space rest of every bone, in the skeleton's order.</summary>
    public static BoneFrame[] Frames(SkeletonDescription skeleton)
    {
        var frames = new BoneFrame[skeleton.Bones.Length];
        for (var i = 0; i < frames.Length; i++)
        {
            var bone = skeleton.Bones[i];
            var rotation = Quaternion.Normalize(bone.Reference.Rotation);
            frames[i] = bone.Parent < 0
                ? new BoneFrame(bone.Reference.Position, rotation)
                : new BoneFrame(frames[bone.Parent].ToModel(bone.Reference.Position),
                    Quaternion.Normalize(frames[bone.Parent].Rotation * rotation));
        }
        return frames;
    }

    /// <summary>
    /// The bones of <paramref name="source"/> for a race whose head rests at <paramref name="targetRoot"/>:
    /// the first bone becomes that head, and every other bone's model-space rest place moves the way
    /// <paramref name="deform"/> moves the vertices weighted to it (the matrix of the racial deformation
    /// for that bone, as the converted model got it). Names, parents, order and model-space rotations stay.
    /// </summary>
    public static ImmutableArray<SkeletonBone> Convert(SkeletonDescription source, BoneTransform targetRoot,
        Func<string, Matrix4x4> deform)
    {
        source.Validate();
        if (source.Bones[0] is not { Name: Root, Parent: -1 })
            throw new InvalidDataException($"The hair skeleton starts with '{source.Bones[0].Name}', not {Root}.");
        if (!targetRoot.IsFinite) throw new InvalidDataException("The target race's head bone has an invalid rest place.");

        var frames = Frames(source);
        var moved = new BoneFrame[frames.Length];
        moved[0] = new BoneFrame(targetRoot.Position, Quaternion.Normalize(targetRoot.Rotation));
        var bones = ImmutableArray.CreateBuilder<SkeletonBone>(frames.Length);
        bones.Add(source.Bones[0] with { Reference = targetRoot });
        for (var i = 1; i < frames.Length; i++)
        {
            var bone = source.Bones[i];
            moved[i] = new BoneFrame(Vector3.Transform(frames[i].Position, deform(bone.Name)), frames[i].Rotation);
            var reference = bone.Parent < 0
                ? new BoneTransform(moved[i].Position, moved[i].Rotation, bone.Reference.Scale)
                : new BoneTransform(moved[bone.Parent].ToLocal(moved[i].Position),
                    Quaternion.Normalize(Quaternion.Conjugate(moved[bone.Parent].Rotation) * moved[i].Rotation),
                    bone.Reference.Scale);
            if (!reference.IsFinite) throw new InvalidDataException($"Bone '{bone.Name}' cannot be placed for the target race.");
            bones.Add(bone with { Reference = reference });
        }
        return bones.MoveToImmutable();
    }
}

/// <summary>
/// A hair physics file (.phyb) made for one race, adjusted for another. Only the places the file
/// stores relative to bones are moved, where they are: a chain's tip, and the points attracts and
/// pins pull the hair to. Those sit where the hair rests, so they move with the hair, and are then
/// measured from where their bone rests on the target race (an attract on <c>j_sebo_b</c> is a
/// few centimetres off between races otherwise). Collision shapes, sizes and tuning stay.
/// </summary>
public static class HairPhysicsRace
{
    private const int SimulatorSize = 72, ChainSize = 48, NodeSize = 84, AttractSize = 52, PinSize = 48, NameSize = 32;

    /// <param name="source">Rest places on the source race, by bone name: the body's bones and the hair skeleton's.</param>
    /// <param name="target">The same on the target race, with the hair skeleton as converted.</param>
    /// <param name="deform">How the racial deformation moves what is weighted to a hair bone.</param>
    /// <param name="moved">How many places changed.</param>
    public static byte[] Convert(ReadOnlySpan<byte> phyb, IReadOnlyDictionary<string, BoneFrame> source,
        IReadOnlyDictionary<string, BoneFrame> target, Func<string, Matrix4x4> deform, out int moved)
    {
        var data = phyb.ToArray();
        var count = 0;
        moved = 0;
        // A file without a version or data type holds no simulators, and may end there: the game's own
        // files for hair without physics are 12 bytes.
        Need(0, 8);
        if (U32(0) == 0 || U32(4) == 0) return data;
        var simulators = U32(12);
        if ((long)simulators + 4 > data.Length) return data;
        var basis = checked((int)simulators + 4);
        var simulatorCount = U32((int)simulators);
        if (simulatorCount > 1024) throw new InvalidDataException("The physics file's simulator count is invalid.");

        for (var s = 0; s < simulatorCount; s++)
        {
            var header = Need(basis + s * SimulatorSize, SimulatorSize);
            int chains = data[header + 2], attracts = data[header + 4], pins = data[header + 5];
            int List(int index) => checked(basis + (int)U32(header + 40 + index * 4));

            var nodes = new string[chains][];
            for (var c = 0; c < chains; c++)
            {
                var chain = Need(List(2) + c * ChainSize, ChainSize);
                var nodeCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(chain + 2));
                var first = Need(checked(basis + (int)U32(chain + 44)), nodeCount * NodeSize);
                nodes[c] = [.. Enumerable.Range(0, nodeCount).Select(n => Name(first + n * NodeSize))];
                // The tip is the first point without a bone, placed from the bone before it.
                var named = nodes[c].TakeWhile(Known).Count();
                if (named > 0) Move(chain + 24, nodes[c][named - 1], nodes[c][named - 1]);
            }
            Anchors(List(4), attracts, AttractSize);
            Anchors(List(5), pins, PinSize);

            // An attract or a pin: the bone it is measured from, the place, then the chain and point it holds.
            void Anchors(int start, int number, int size)
            {
                for (var i = 0; i < number; i++)
                {
                    var at = Need(start + i * size, size);
                    var chain = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at + NameSize + 12));
                    var node = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at + NameSize + 14));
                    // Presets name points past a chain's end, which the game copes with.
                    if (chain < 0 || chain >= nodes.Length || node < 0) continue;
                    var holder = nodes[chain].Take(node + 1).LastOrDefault(Known);
                    if (holder != null) Move(at + NameSize, Name(at), holder);
                }
            }
        }
        moved = count;
        return data;

        bool Known(string bone) => source.ContainsKey(bone) && target.ContainsKey(bone);

        // The place at <paramref name="at"/>, measured from <paramref name="bone"/>, moves the way the hair on <paramref name="hair"/> does.
        void Move(int at, string bone, string hair)
        {
            if (!source.TryGetValue(bone, out var from) || !target.TryGetValue(bone, out var to)) return;
            var local = new Vector3(F32(at), F32(at + 4), F32(at + 8));
            var placed = to.ToLocal(Vector3.Transform(from.ToModel(local), deform(hair)));
            if (!float.IsFinite(placed.LengthSquared())) throw new InvalidDataException($"A place on '{bone}' cannot be moved to the target race.");
            if (placed == local) return;
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at), placed.X);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at + 4), placed.Y);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at + 8), placed.Z);
            count++;
        }

        int Need(int at, int size)
            => at >= 0 && size >= 0 && (long)at + size <= data.Length
                ? at
                : throw new InvalidDataException("The physics file is truncated or its offsets are invalid.");

        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(Need(at, 4)));
        float F32(int at) => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(Need(at, 4)));

        // Names fill 32 bytes, padded with 0xFE; an empty one is zeros.
        string Name(int at)
        {
            var raw = data.AsSpan(Need(at, NameSize), NameSize);
            var end = raw.IndexOfAny((byte)0, (byte)0xFE);
            return Encoding.ASCII.GetString(end < 0 ? raw : raw[..end]);
        }
    }
}
