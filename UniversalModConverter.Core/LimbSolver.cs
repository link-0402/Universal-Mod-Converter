using System.Collections.Immutable;
using System.Numerics;

namespace UniversalModConverter.Core;

// The two-bone limb solve of XIV Instant Edit (Motion/PinChains.cs, PinSolver.cs, LimbSwing.cs at
// f0de8cf7), cut down to what planting a foot needs (RaceFeet): a hand's or a foot's limb chain, its
// rest, the reach and the held turn. Chains that are not limbs, CCD over bones above the limb and the
// tongue's slide are left out: a foot's default chain starts at its upper leg bone, so none of them run.

/// <summary>How a chain bends the bones above its end: as a two-bone limb, as a chain, or not at all.</summary>
public enum PinChainShape : byte
{
    None,
    Limb,
    Chain,
}

/// <summary>
/// The bones a solve turns to hold <paramref name="End"/>, top first. For a limb, <paramref name="Root"/>
/// and <paramref name="Mid"/> are its upper and lower bones, the last two of <paramref name="Bones"/>.
/// Bones between the lower limb bone and the end (the leg's calf link) keep their own motion.
/// </summary>
public sealed record PinChain(int End, PinChainShape Shape, ImmutableArray<int> Bones, int Root, int Mid);

/// <summary>Which limb a chain bends: an arm (a hand's) or a leg (a foot's).</summary>
public enum LimbKind : byte { Arm, Leg }

/// <summary>What a limb solve needs besides its chain. Frame is the bone the limb is measured against (-1: none, no turn).</summary>
public readonly record struct LimbRest(Vector3 Normal, LimbKind Kind, bool Right, int Frame, Quaternion FrameRest)
{
    public static readonly LimbRest None = new(Vector3.Zero, LimbKind.Arm, false, -1, Quaternion.Identity);

    /// <summary>How the frame bone is turned from rest; identity without a frame.</summary>
    public Quaternion FrameTurn(BoneTransform[] model) =>
        Frame < 0 ? Quaternion.Identity : Quaternion.Normalize(model[Frame].Rotation * Quaternion.Inverse(FrameRest));
}

/// <summary>Where a limb's elbow or knee naturally points, measured against the limb's frame bone. Pure.</summary>
public static class LimbSwing
{
    public const float ArmOutDegrees = 50, FadeShare = .5f, OwnShare = .02f, ArmCutDegrees = 220;
    public const float BackwardCos = -.5f, BackwardEndCos = -.8660254f;   // cos 120, cos 150

    /// <summary>The natural direction of the mid joint off the line along <paramref name="n"/> (model space, unit), square to <paramref name="n"/>.</summary>
    public static Vector3 Natural(Vector3 n, Quaternion frameTurn, LimbKind kind, bool right)
    {
        frameTurn = Quaternion.Normalize(frameTurn);
        // The character's axes as the frame bone carries them: x to the character's left, y up, z forward. A right limb is mirrored onto the left.
        var local = Vector3.Normalize(Vector3.Transform(n, Quaternion.Inverse(frameTurn)));
        if (right)
            local.X = -local.X;
        var (home, reference, outward) = kind == LimbKind.Arm
            ? (Vector3.Normalize(new Vector3(1, 0, 1)), -Vector3.UnitY, ArmOutDegrees)
            : (-Vector3.UnitY, Vector3.UnitZ, 0f);
        // Carried from the home direction by the shortest turn: one bad direction, opposite home.
        var carried = Vector3.Transform(reference, PinSolver.Between(home, local));
        var direction = Vector3.Transform(carried, Quaternion.CreateFromAxisAngle(local, outward * MathF.PI / 180));
        direction -= Vector3.Dot(direction, local) * local;
        if (direction.Length() < 1e-6f)
            direction = Vector3.Cross(local, Vector3.UnitX);
        if (right)
            direction.X = -direction.X;
        return Vector3.Normalize(Vector3.Transform(direction, frameTurn));
    }
}

/// <summary>Which bones a solve bends to hold a hand or a foot, from the skeleton. Nothing at or above the body (n_hara) ever turns. Pure.</summary>
public static class PinChains
{
    public const string FootL = "j_asi_d_l", FootR = "j_asi_d_r", Body = "n_hara", Hips = "j_kosi";

    /// <summary>The upper and lower bones of the limb a hand or a foot ends, by the end's name; null for other bones.</summary>
    private static (string Upper, string Lower)? LimbOf(string bone) => bone switch
    {
        "j_te_l" => ("j_ude_a_l", "j_ude_b_l"),
        "j_te_r" => ("j_ude_a_r", "j_ude_b_r"),
        FootL => ("j_asi_a_l", "j_asi_b_l"),
        FootR => ("j_asi_a_r", "j_asi_b_r"),
        _ => null,
    };

    /// <summary>The chain that bends to hold <paramref name="bone"/>, up to its default top. Throws <see cref="InvalidDataException"/> for a bone the skeleton lacks.</summary>
    public static PinChain Chain(SkeletonDescription skeleton, Dictionary<string, int> index, string bone)
    {
        var end = Find(index, bone);
        var ancestors = Ancestors(skeleton, end);
        var top = DefaultTop(skeleton, index, end);
        if (top < 0)
            return new PinChain(end, PinChainShape.None, [], -1, -1);
        // The path from the top down to the bone's parent, top first.
        var path = ancestors.TakeWhile(b => b != top).Append(top).Reverse().ToList();
        if (Limb(skeleton, index, end) is var (root, mid) && path.Contains(root))
        {
            // The calf link between the knee and the ankle keeps its own motion.
            path = path.TakeWhile(b => b != mid).Append(mid).ToList();
            return new PinChain(end, PinChainShape.Limb, [.. path], root, mid);
        }
        return new PinChain(end, PinChainShape.Chain, [.. path], -1, -1);
    }

    /// <summary>The default top: a limb's upper bone, else two bones up but never the body or above; -1 when nothing can bend.</summary>
    private static int DefaultTop(SkeletonDescription skeleton, Dictionary<string, int> index, int end)
    {
        if (Limb(skeleton, index, end) is var (root, _))
            return root;
        var ancestors = Ancestors(skeleton, end);
        return ancestors.Count == 0 ? -1 : ancestors[Math.Min(1, ancestors.Count - 1)];
    }

    /// <summary>A hand's or a foot's upper and lower limb bones, when both are above it, the lower one nearer.</summary>
    private static (int Root, int Mid)? Limb(SkeletonDescription skeleton, Dictionary<string, int> index, int end)
    {
        if (LimbOf(skeleton.Bones[end].Name) is not var (upper, lower) ||
            !index.TryGetValue(upper, out var root) || !index.TryGetValue(lower, out var mid))
            return null;
        var ancestors = Ancestors(skeleton, end);
        var at = ancestors.IndexOf(mid);
        return at >= 0 && ancestors.IndexOf(root) > at ? (root, mid) : null;
    }

    /// <summary><paramref name="bone"/>'s ancestors, nearest first, stopping before the body or the root.</summary>
    private static List<int> Ancestors(SkeletonDescription skeleton, int bone)
    {
        var ancestors = new List<int>();
        for (var b = (int)skeleton.Bones[bone].Parent; b >= 0 && skeleton.Bones[b].Parent >= 0 && skeleton.Bones[b].Name != Body; b = skeleton.Bones[b].Parent)
            ancestors.Add(b);
        return ancestors;
    }

    private static int Find(Dictionary<string, int> index, string bone) =>
        index.TryGetValue(bone, out var b) ? b : throw new InvalidDataException($"The skeleton has no bone {bone}.");
}

/// <summary>
/// Bends a limb so its end reaches an aim, and holds the end's turn. Works on a pose's local transforms
/// and their model space side by side (<see cref="PoseMath.ModelSpace"/>): it rewrites chain bones' local
/// rotations and refreshes model space below them. The knee or elbow points where the limb naturally bends
/// it for the line to the aim (<see cref="LimbSwing.Natural"/>), near the pose's own spot as the motion has
/// it, bends only forward, as far as <see cref="MaxBend"/>. Bone lengths never change. Pure.
/// </summary>
public static class PinSolver
{
    /// <summary>The share of a limb's length over which it eases straight, so it never snaps.</summary>
    public const float SoftZone = 0.02f;
    /// <summary>Under this bend, in degrees, a limb's own hinge is noise: away from its own spot the solve goes by the rest pose's.</summary>
    public const float SettleDegrees = 5;
    /// <summary>The most a knee or an elbow bends, in degrees from straight.</summary>
    public const float MaxBend = 150;
    private const float Tiny = 1e-6f;
    private const float Rad = MathF.PI / 180;

    /// <summary><paramref name="d"/> eased short of <paramref name="reach"/> over a soft zone <paramref name="zone"/> long; never past reach.</summary>
    public static float SoftDistance(float d, float reach, float zone)
    {
        if (d <= reach - zone)
            return d;
        if (zone <= Tiny)
            return Math.Min(d, reach);
        return reach - zone + zone * (1 - MathF.Exp(-(d - reach + zone) / zone));
    }

    /// <summary>
    /// What a limb solve needs besides <paramref name="chain"/>: the rest pose's bend normal (in the upper bone's own space; zero when
    /// the rest limb is straight), arm or leg and which side, and the bone the limb is measured against (the chest for an arm, the hips
    /// for a leg, else the bone above the limb) with its rest turn. <see cref="LimbRest.None"/> for a chain that is not a limb.
    /// </summary>
    public static LimbRest Rest(SkeletonDescription skeleton, Dictionary<string, int> index, PinChain chain)
    {
        if (chain.Shape != PinChainShape.Limb)
            return LimbRest.None;
        var rest = PoseMath.ModelSpace(skeleton, skeleton.Bones.Select(bone => bone.Reference).ToArray());
        var a = rest[chain.Root].Position;
        var cross = Vector3.Cross(rest[chain.Mid].Position - a, rest[chain.End].Position - a);
        var scale = Vector3.Distance(rest[chain.Mid].Position, a) * Vector3.Distance(rest[chain.End].Position, rest[chain.Mid].Position);
        var normal = !(cross.Length() > 1e-4f * scale) || scale < Tiny
            ? Vector3.Zero
            : Vector3.Normalize(Vector3.Transform(cross, Quaternion.Inverse(Quaternion.Normalize(rest[chain.Root].Rotation))));
        var name = skeleton.Bones[chain.End].Name;
        var kind = name.StartsWith("j_te_", StringComparison.Ordinal) ? LimbKind.Arm : LimbKind.Leg;
        var frame = index.TryGetValue(kind == LimbKind.Arm ? "j_sebo_c" : PinChains.Hips, out var found)
            ? found
            : skeleton.Bones[chain.Root].Parent;
        return new LimbRest(normal, kind, name.EndsWith("_r", StringComparison.Ordinal), frame,
            frame < 0 ? Quaternion.Identity : Quaternion.Normalize(rest[frame].Rotation));
    }

    /// <summary>
    /// Bends the limb <paramref name="chain"/> so its end comes to <paramref name="aim"/> (model space): the knee or elbow where the
    /// limb naturally bends it for the line to the aim, measured against <paramref name="rest"/>'s frame bone. Near the pose's own spot
    /// the motion's own swing off that stays, fading out as the aim moves half the limb's length away. The limb eases short of an aim
    /// beyond its reach or so near that it would bend past <see cref="MaxBend"/>. Only limbs; any other chain is left as it is.
    /// </summary>
    public static void Reach(SkeletonDescription skeleton, BoneTransform[] local, BoneTransform[] model, PinChain chain, Vector3 aim, LimbRest rest)
    {
        if (chain.Shape != PinChainShape.Limb || !float.IsFinite(aim.X) || !float.IsFinite(aim.Y) || !float.IsFinite(aim.Z))
            return;
        var l1 = Vector3.Distance(model[chain.Mid].Position, model[chain.Root].Position);
        var l2 = Vector3.Distance(model[chain.End].Position, model[chain.Mid].Position);
        var reach = l1 + l2;
        var soft = SoftReach(model, chain);
        var zone = reach - soft;
        // The pose's limb, read before anything turns: its hinge in the upper bone's own space, how far it bends, and how far the aim is
        // from its own spot.
        var end0 = model[chain.End].Position;
        var upper0 = model[chain.Mid].Position - model[chain.Root].Position;
        var lower0 = end0 - model[chain.Mid].Position;
        var whole0 = end0 - model[chain.Root].Position;
        var root0 = Quaternion.Normalize(model[chain.Root].Rotation);
        var moved = Vector3.Distance(aim, end0);
        var hinge = Vector3.Transform(Vector3.Cross(upper0, lower0), Quaternion.Inverse(root0));
        var ownHinge = hinge.Length() > Tiny ? Vector3.Normalize(hinge) : Vector3.Zero;
        var upperLocal = Vector3.Normalize(Vector3.Transform(upper0, Quaternion.Inverse(root0)));
        var bent = l1 < Tiny || l2 < Tiny ? 0 : MathF.Acos(Math.Clamp(Vector3.Dot(upper0, lower0) / (l1 * l2), -1, 1)) / Rad;
        // The hinge's turn off the rest pose's, about the upper bone; about the root-end line it is the mid joint's turn off where the roll would bend it.
        var hingeTurn = rest.Normal != Vector3.Zero && ownHinge != Vector3.Zero
            ? MathF.Atan2(Vector3.Dot(Vector3.Cross(rest.Normal, ownHinge), upperLocal), Vector3.Dot(rest.Normal, ownHinge)) : 0;
        var n0 = whole0.Length() > Tiny ? Vector3.Normalize(whole0) : Vector3.Zero;
        var own = upper0 - Vector3.Dot(upper0, n0) * n0;
        var rolled = Vector3.Cross(n0, Vector3.Transform(rest.Normal, root0));
        var theta = own.Length() <= Tiny || rolled.Length() <= Tiny ? 0 : MathF.Atan2(Vector3.Dot(Vector3.Cross(rolled, own), n0), Vector3.Dot(rolled, own));
        // How far the pose's own bend is trusted: a forward bend of SettleDegrees or more everywhere, a smaller one at its own spot, a backward one nowhere.
        var forward = rest.Normal == Vector3.Zero || ownHinge == Vector3.Zero ? 1
            : PoseMath.SmoothStep(Math.Clamp((MathF.Cos(hingeTurn) - LimbSwing.BackwardEndCos) / (LimbSwing.BackwardCos - LimbSwing.BackwardEndCos), 0, 1));
        var bending = PoseMath.SmoothStep(Math.Clamp(bent / SettleDegrees, 0, 1));
        var ownZone = LimbSwing.OwnShare * reach * bending;
        var atOwn = ownZone > Tiny ? 1 - PoseMath.SmoothStep(Math.Clamp(moved / ownZone, 0, 1)) : moved <= Tiny ? 1 : 0;
        var trust = forward * Math.Max(bending, atOwn);
        // The motion's own offset from the natural direction for its own line.
        var offset = 0f;
        if (n0 != Vector3.Zero)
        {
            var effective = own.Length() <= Tiny ? rolled : rolled.Length() <= Tiny ? own
                : Vector3.Transform(rolled, Quaternion.CreateFromAxisAngle(n0, trust * theta));
            if (effective.Length() > Tiny)
            {
                var natural0 = LimbSwing.Natural(n0, rest.FrameTurn(model), rest.Kind, rest.Right);
                offset = MathF.Atan2(Vector3.Dot(Vector3.Cross(natural0, effective), n0), Vector3.Dot(natural0, effective));
                // An elbow about opposite natural comes home over the outside, never through the body; a knee the short way.
                var outward = rest.Right ? -1 : 1;
                var cut = (rest.Kind == LimbKind.Arm ? LimbSwing.ArmCutDegrees : 180) * Rad;
                if (outward * offset < cut - 2 * MathF.PI)
                    offset += outward * 2 * MathF.PI;
                else if (outward * offset > cut)
                    offset -= outward * 2 * MathF.PI;
            }
        }

        var a = model[chain.Root].Position;
        var toAim = aim - a;
        var d = toAim.Length();
        if (d < Tiny || reach < Tiny)
            return;
        var direction = toAim / d;
        if (l1 < Tiny || l2 < Tiny)
        {
            // A limb with a segment of no length can't bend; it only points at the aim.
            var toward = l1 < Tiny ? chain.End : chain.Mid;
            var from = model[toward].Position - a;
            if (from.Length() >= Tiny)
                Turn(skeleton, local, model, chain.Root, from, aim - a);
            return;
        }
        // The knee or elbow never folds past MaxBend, nor further than the motion folds it already, easing into that as into full reach.
        var now = Vector3.Distance(model[chain.End].Position, a);
        var fold = Math.Min(Folded(l1, l2), now);
        var near = FoldDistance(SoftDistance(d, reach, zone), fold, Math.Min(SoftZone * reach, Math.Max(0, now - fold)));
        var target = a + direction * Math.Max(near, Math.Abs(l1 - l2) + Tiny);

        // The mid joint goes the natural way for the line to the aim, turned by as much of the motion's own offset as the aim keeps:
        // all of it at the motion's own spot, none from a share of the limb's length away.
        var reached = Vector3.Distance(target, a);
        var keep = 1 - PoseMath.SmoothStep(Math.Clamp(moved / (LimbSwing.FadeShare * reach), 0, 1));
        var natural = LimbSwing.Natural(direction, rest.FrameTurn(model), rest.Kind, rest.Right);
        var side = Vector3.Transform(natural, Quaternion.CreateFromAxisAngle(direction, keep * offset));
        var cos = Math.Clamp((l1 * l1 + reached * reached - l2 * l2) / (2 * l1 * reached), -1, 1);
        var knee = a + l1 * (cos * direction + MathF.Sqrt(1 - cos * cos) * side);
        Turn(skeleton, local, model, chain.Root, model[chain.Mid].Position - a, knee - a);
        // The upper bone rolls about itself until its hinge lies along the bend the limb now has. The hinge is the rest pose's, turned
        // about the upper bone toward the pose's own by keep * trust. The bend is the plane the knee was put in.
        var plane = Vector3.Cross(side, direction);
        var used = rest.Normal == Vector3.Zero ? ownHinge
            : Vector3.Transform(rest.Normal, Quaternion.CreateFromAxisAngle(upperLocal, hingeTurn * keep * trust));
        if (plane.Length() > Tiny && used.Length() > Tiny)
        {
            var along = Vector3.Normalize(knee - a);
            var from = Vector3.Transform(used, Quaternion.Normalize(model[chain.Root].Rotation));
            from -= Vector3.Dot(from, along) * along;
            if (from.Length() > Tiny)
                Rotate(skeleton, local, model, chain.Root,
                    Quaternion.CreateFromAxisAngle(along, MathF.Atan2(Vector3.Dot(Vector3.Cross(from, plane), along), Vector3.Dot(from, plane))));
        }
        var mid = model[chain.Mid].Position;
        Turn(skeleton, local, model, chain.Mid, model[chain.End].Position - mid, target - mid);
    }

    /// <summary>Turns <paramref name="bone"/> so its model rotation is <paramref name="rotation"/> under its parent as it stands, and refreshes what hangs below.</summary>
    public static void HoldTurn(SkeletonDescription skeleton, BoneTransform[] local, BoneTransform[] model, int bone, Quaternion rotation)
    {
        var parent = skeleton.Bones[bone].Parent;
        var parentRotation = parent >= 0 ? Quaternion.Normalize(model[parent].Rotation) : Quaternion.Identity;
        local[bone] = local[bone] with { Rotation = Quaternion.Normalize(Quaternion.Inverse(parentRotation) * Quaternion.Normalize(rotation)) };
        Refresh(skeleton, local, model, bone);
    }

    /// <summary>Recomputes <paramref name="model"/> for <paramref name="from"/> and every bone below it; parents come before children.</summary>
    public static void Refresh(SkeletonDescription skeleton, BoneTransform[] local, BoneTransform[] model, int from)
    {
        var bones = skeleton.Bones;
        var below = new bool[bones.Length];
        below[from] = true;
        var parent = bones[from].Parent;
        model[from] = parent < 0 ? local[from] : PoseMath.Compose(model[parent], local[from]);
        for (var b = from + 1; b < bones.Length; b++)
        {
            parent = bones[b].Parent;
            if (parent < 0 || !below[parent])
                continue;
            below[b] = true;
            model[b] = PoseMath.Compose(model[parent], local[b]);
        }
    }

    /// <summary>
    /// How far from its upper bone a limb reaches its end exactly, before the soft zone eases it short of full reach. The zone never
    /// starts below where the motion has the limb, so an aim at the motion's own spot leaves it there.
    /// </summary>
    public static float SoftReach(BoneTransform[] model, PinChain chain)
    {
        var reach = Vector3.Distance(model[chain.Mid].Position, model[chain.Root].Position) +
                    Vector3.Distance(model[chain.End].Position, model[chain.Mid].Position);
        var zone = Math.Min(SoftZone * reach, Math.Max(0, reach - Vector3.Distance(model[chain.End].Position, model[chain.Root].Position)));
        return reach - zone;
    }

    /// <summary>
    /// How far from its root a limb puts its end when aimed <paramref name="d"/> away, at the near end: unchanged down to
    /// the soft zone (<paramref name="zone"/> long) above <paramref name="fold"/>, then easing toward it, never nearer.
    /// </summary>
    public static float FoldDistance(float d, float fold, float zone)
    {
        if (d >= fold + zone)
            return d;
        if (zone <= Tiny)
            return Math.Max(d, fold);
        return fold + zone - zone * (1 - MathF.Exp(-(fold + zone - d) / zone));
    }

    /// <summary>How far apart a limb's root and end are when its mid joint bends <see cref="MaxBend"/> degrees.</summary>
    public static float Folded(float l1, float l2)
    {
        var inside = (180 - MaxBend) * MathF.PI / 180;
        return MathF.Sqrt(Math.Max(0, l1 * l1 + l2 * l2 - 2 * l1 * l2 * MathF.Cos(inside)));
    }

    /// <summary>Turns <paramref name="bone"/> by the smallest rotation taking <paramref name="from"/> to <paramref name="to"/> (model space).</summary>
    private static void Turn(SkeletonDescription skeleton, BoneTransform[] local, BoneTransform[] model, int bone, Vector3 from, Vector3 to)
    {
        if (from.Length() < Tiny || to.Length() < Tiny)
            return;
        Rotate(skeleton, local, model, bone, Between(from, to));
    }

    /// <summary>Applies a model-space <paramref name="turn"/> to <paramref name="bone"/> about its joint.</summary>
    private static void Rotate(SkeletonDescription skeleton, BoneTransform[] local, BoneTransform[] model, int bone, Quaternion turn) =>
        HoldTurn(skeleton, local, model, bone, Quaternion.Normalize(turn * Quaternion.Normalize(model[bone].Rotation)));

    /// <summary>The smallest rotation taking direction <paramref name="from"/> to direction <paramref name="to"/>.</summary>
    public static Quaternion Between(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var dot = Vector3.Dot(from, to);
        if (dot < -1 + 1e-6f)
        {
            // Opposite: any axis at right angles will do.
            var axis = Vector3.Cross(Vector3.UnitX, from);
            if (axis.Length() < 1e-3f)
                axis = Vector3.Cross(Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross.X, cross.Y, cross.Z, 1 + dot));
    }
}
