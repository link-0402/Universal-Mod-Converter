using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using UniversalModConverter.Core;

if (args is ["--inspect-mdl", ..])
{
    foreach (var path in args.Skip(1))
    {
        var input = File.ReadAllBytes(path);
        var model = MdlFile.Read(input);
        Console.WriteLine(path);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            model.Header, model.ModelHeader, model.Materials, model.Attributes, model.Bones,
            model.Meshes, model.Submeshes, model.BoneTables, model.Shapes, model.Lods,
            model.ModelBoundingBox,
            Lossless = input.SequenceEqual(model.Write()),
            RebuiltDataUnchanged = input.AsSpan(model.DataOffset).SequenceEqual(
                model.WriteRebuilt().AsSpan(MdlFile.Read(model.WriteRebuilt()).DataOffset)),
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
    }
    return 0;
}

var tests = new (string Name, Action Run)[]
{
    ("EQDP packed entry relocation", TestEqdp),
    ("Binary path extraction and rewrite", TestBinaryPaths),
    ("Binary rewrite rejects length changes", TestBinaryLength),
    ("Path containment", TestContainment),
    ("Only a folder directly in Penumbra's mod folder is a mod of its", TestDirectChild),
    ("Case-folded collision rejection", TestCaseCollision),
    ("Source fingerprint detects changes", TestSourceFingerprint),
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
    ("MDL v6 lossless round trip", TestMdlRoundTrip),
    ("MDL v6 changed-string rebuild", TestMdlRebuild),
    ("MTRL length-changing string rebuild", TestMtrlRebuild),
    ("MTRL textures flagged for DirectX 11 go by their '--' path", TestMtrlDx11Textures),
    ("Model material names are read with spaces and other letters", TestStructuredMaterialNames),
    ("MDL v6 racial deformation", TestMdlDeformation),
    ("MDL sequential multi-influence deformation", TestMdlSequentialDeformation),
    ("MDL v6 NByte4 blend weights", TestMdlNByteBlendWeights),
    ("MDL shape and face vertices", TestMdlShapeVertices),
    ("Viera ear bone inherits head deformation", TestMdlVieraEarBone),
    ("MDL v5 rejection", TestMdlV5),
    ("MDL with an over-reported stream count deforms", TestMdlStreamCountByte),
    ("MDL neck-morph count without data (Penumbra export)", TestMdlNeckMorphCountWithoutData),
    ("MDL unresolved bone identity warning", TestMdlUnresolvedBone),
    ("MDL mesh without a bone table (index 255) is not deformed", TestMdlUnskinnedMesh),
    ("MDL meshes left out of a race conversion are counted and stay inside the model's box", TestMdlSkippedMesh),
    ("MDL race conversion keeps the bones' boxes and reaches the first global one to the origin", TestMdlConvertedBounds),
    ("MDL face data that is no vertex's position is left alone", TestMdlUnknownFaceData),
    ("MDL with impossible counts is refused before room is made for them", TestMdlImpossibleCounts),
    ("Backup retention protects a backup by its folder name", TestBackupProtectedByName),
    ("A folder move waits for files still open in it", TestFolderMoveWaitsForOpenFiles),
    ("Read-only files are copied writable and deleted with their folder", TestReadOnlyFiles),
    ("MDL mesh groups are described", TestMeshGroupsDescribe),
    ("MDL mesh removal renumbers metadata and keeps data", TestMeshRemoval),
    ("MDL mesh removal drops the removed mesh's shape", TestMeshRemovalDropsShape),
    ("MDL mesh removal drops strings nothing references", TestMeshRemovalDropsOrphanedStrings),
    ("MDL mesh removal guards", TestMeshRemovalGuards),
    ("MDL material rename with a shape name the string count leaves out", TestMdlRenameWithUncountedShapeName),
    ("Customization descriptors restrict races", TestCustomizationDescriptors),
    ("Customization targets exclude Lalafell and cross-gender faces", TestCustomizationTargets),
    ("Canonical customization path rewriting", TestCustomizationPaths),
    ("TexTools-style equipment/accessory path retargeting", TestGearPaths),
    ("Hair material sharing and skin references", TestCharacterMaterialPaths),
    ("Plan fingerprint is deterministic", TestFingerprint),
}
    .Concat(GearConversionTests.All)
    .Concat(CustomizationRuleTests.All)
    .Concat(CustomizationPlannerTests.All)
    .Concat(SkeletonHierarchyServiceTests.All)
    .Concat(AnimationTests.All)
    .Concat(SkeletonMatchingTests.All)
    .Concat(RetargetNotesTests.All)
    .Concat(ModMergerTests.All)
    .Concat(MeshPartTests.All)
    .Concat(TextureFanOutTests.All)
    .Concat(ChangedItemKeyTests.All)
    .Concat(ConvertedOptionRunTests.All)
    .Concat(FreeSetTests.All)
    .Concat(GearLookTests.All)
    .Concat(OutputDescriptionTests.All)
    .Concat(HairRaceConversionTests.All)
    .Concat(DiagnosticNoteTests.All)
    .Concat(ModFolderTests.All)
    .Concat(RecoveryJournalTests.All)
    .Concat(StagedTaskTests.All)
    .Concat(MergeContentTests.All)
    .ToArray();

// Arguments pick the tests whose name contains them.
var filter = string.Join(' ', args);
tests = [.. tests.Where(t => t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))];
if (tests.Length == 0)
{
    Console.Error.WriteLine($"No test has \"{filter}\" in its name.");
    return 1;
}

var results = new (Exception? Failure, TimeSpan Elapsed)[tests.Length];
Parallel.For(0, tests.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) }, i =>
{
    var watch = Stopwatch.StartNew();
    Exception? failure = null;
    try { tests[i].Run(); }
    catch (Exception ex) { failure = ex; }
    results[i] = (failure, watch.Elapsed);
});

for (var i = 0; i < tests.Length; i++)
{
    if (results[i].Failure is not { } failure)
    {
        Console.WriteLine($"PASS {tests[i].Name}");
        continue;
    }
    Console.Error.WriteLine($"FAIL {tests[i].Name}: {failure.Message}");
    var frames = new StackTrace(failure, true).GetFrames()
        .Where(f => f.GetFileName() != null && f.GetMethod()?.DeclaringType != typeof(Assert));
    foreach (var frame in frames.Take(5))
        Console.Error.WriteLine($"    {Path.GetFileName(frame.GetFileName())}:{frame.GetFileLineNumber()}");
}
var slowest = results.Zip(tests).OrderByDescending(r => r.First.Elapsed).Take(5);
Console.WriteLine($"Slowest: {string.Join(", ", slowest.Select(r => $"{r.Second.Name} ({r.First.Elapsed.TotalMilliseconds:F0} ms)"))}");
var failures = results.Count(r => r.Failure != null);
Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
return failures == 0 ? 0 : 1;

static void TestEqdp()
{
    const ushort entry = 0b10_01_11_00_10;
    var moved = MetadataTransforms.RepositionEqdp(entry, 0, 8);
    Equal(2, (moved >> 8) & 3);
    Equal(0, moved & 3);
    Equal((entry >> 2) & 0x3f, (moved >> 2) & 0x3f);
    Equal((ushort)0, MetadataTransforms.RepositionEqdp(0, 2, 6));
}

static void TestBinaryPaths()
{
    var source = "chara/equipment/e0123/model/c0101e0123_top.mdl";
    var target = "chara/accessory/a0456/model/c0101a0456_ear.mdl";
    var bytes = Encoding.ASCII.GetBytes($"noise\0{source}\0tail");
    var paths = BinaryPathRewriter.ExtractPaths(bytes);
    Equal(source, paths.Single());
    if (source.Length != target.Length) throw new Exception("Test paths must be equal length.");
    var rewritten = BinaryPathRewriter.Rewrite(bytes, new Dictionary<string, string> { [source] = target });
    True(Encoding.ASCII.GetString(rewritten).Contains(target, StringComparison.Ordinal));
}

static void TestBinaryLength()
{
    var source = "chara/x/a0001_ear.tex";
    var bytes = Encoding.ASCII.GetBytes(source + "\0");
    Throws<InvalidDataException>(() => BinaryPathRewriter.Rewrite(bytes,
        new Dictionary<string, string> { [source] = source + "x" }));
}

static void TestMtrlRebuild()
{
    const string source = "chara/equipment/e0123/texture/c0101e0123_dwn_d.tex";
    const string target = "chara/equipment/e0456/texture/c0101e0456_dwn_top_d.tex";
    var bytes = BuildMtrl(source, "uv1", "colorset", "character.shpk", [0xaa, 0xbb, 0xcc]);
    var rewritten = StructuredPathRewriter.Rewrite("test.mtrl", bytes,
        new Dictionary<string, string> { [source] = target });

    Equal((ushort)rewritten.Length, BinaryPrimitives.ReadUInt16LittleEndian(rewritten.AsSpan(4)));
    Equal(target, BinaryPathRewriter.ExtractPaths(rewritten).Single());
    True(Encoding.UTF8.GetString(rewritten).Contains("uv1\0colorset\0character.shpk\0",
        StringComparison.Ordinal));
    True(rewritten.AsSpan(rewritten.Length - 3).SequenceEqual(new byte[] { 0xaa, 0xbb, 0xcc }));
}

// Older materials flag a texture instead of naming its DirectX 11 file: the game puts "--" before the name itself.
static void TestMtrlDx11Textures()
{
    const string plain = "chara/equipment/e0100/texture/v01_c0201e0100_top_n.tex";
    const string asked = "chara/equipment/e0100/texture/--v01_c0201e0100_top_n.tex";
    var bytes = BuildMtrl(plain, "uv1", "colorset", "character.shpk", [0xaa, 0xbb]);
    Equal(plain, MtrlFile.ReadTexturePaths(bytes).Single());
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), 0x8007);
    Equal(asked, MtrlFile.ReadTexturePaths(bytes).Single());

    // Moved to another "--" path the flag stays, and the material holds the name without the dashes.
    var moved = MtrlFile.RewritePaths(bytes, new Dictionary<string, string> { [asked] = asked.Replace("0100", "0300") });
    Equal(asked.Replace("0100", "0300"), MtrlFile.ReadTexturePaths(moved).Single());
    Equal((ushort)0x8007, BinaryPrimitives.ReadUInt16LittleEndian(moved.AsSpan(18)));
    True(Encoding.UTF8.GetString(moved).Contains(plain.Replace("0100", "0300"), StringComparison.Ordinal));
    // Moved to a path without them the flag has to go, or the game would ask for the dashes again.
    var unflagged = MtrlFile.RewritePaths(bytes, new Dictionary<string, string> { [asked] = plain });
    Equal(plain, MtrlFile.ReadTexturePaths(unflagged).Single());
    Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(unflagged.AsSpan(18)));
    // The path without the dashes is not one this material asks for.
    Equal(asked, MtrlFile.ReadTexturePaths(MtrlFile.RewritePaths(bytes, new Dictionary<string, string> { [plain] = "x.tex" })).Single());
}

static void TestStructuredMaterialNames()
{
    var original = TestAssets.CreateMultiMeshMdl(ThreeMaterials());
    var materials = MdlFile.Read(original).Materials;
    string[] names = ["/mt_c0801h0005_hair main.mtrl", "/mt_c0801h0005_haïr.mtrl"];
    var bytes = ResourceReferences.RewriteMdlStrings(original,
        new Dictionary<string, string> { [materials[0]] = names[0], [materials[1]] = names[1] });
    True(names.All(StructuredPathRewriter.Read("model.mdl", bytes).Contains));
    var renamed = StructuredPathRewriter.Rewrite("model.mdl", bytes,
        names.ToDictionary(n => n, n => n.Replace("h0005", "h0007")));
    True(names.All(n => StructuredPathRewriter.Read("model.mdl", renamed).Contains(n.Replace("h0005", "h0007"))));
    // What cannot be parsed still gives the paths its bytes hold.
    Equal("chara/a/b.tex", StructuredPathRewriter.Read("broken.mtrl", Encoding.ASCII.GetBytes("x\0chara/a/b.tex\0")).Single());
}

static void TestContainment()
{
    var root = Path.Combine(Path.GetTempPath(), "umc-core-path-test");
    Directory.CreateDirectory(root);
    Equal(Path.GetFullPath(Path.Combine(root, "a", "b")), PathSafety.ResolveRelative(root, "a/b"));
    Throws<InvalidDataException>(() => PathSafety.ResolveRelative(root, "../escape"));
    Throws<InvalidDataException>(() => PathSafety.ResolveRelative(root, Path.GetFullPath(Path.Combine(root, "absolute"))));
}

// Penumbra finds a mod by its folder's name alone: told about D:\Mods\Foo it acts on, or deletes, its own Foo.
static void TestDirectChild()
{
    var root = Path.Combine(Path.GetTempPath(), "umc-penumbra");
    True(PathSafety.IsDirectChild(root, Path.Combine(root, "Foo")));
    True(PathSafety.IsDirectChild(root + Path.DirectorySeparatorChar, Path.Combine(root.ToUpperInvariant(), "Foo") + Path.DirectorySeparatorChar));
    True(!PathSafety.IsDirectChild(root, Path.Combine(Path.GetTempPath(), "other", "Foo")));
    True(!PathSafety.IsDirectChild(root, Path.Combine(root, "nested", "Foo")));
    True(!PathSafety.IsDirectChild(root, root));
    True(!PathSafety.IsDirectChild(root + "-2", Path.Combine(root, "Foo")));
    True(!PathSafety.IsDirectChild(null, Path.Combine(root, "Foo")));
    True(!PathSafety.IsDirectChild(root, ""));
}

static void TestCaseCollision()
{
    var root = Path.Combine(Path.GetTempPath(), "umc-case-test");
    Throws<IOException>(() => PathSafety.ValidateNoCaseCollisions(
        [Path.Combine(root, "A.mdl"), Path.Combine(root, "a.mdl")]));
}

static void TestSourceFingerprint()
{
    var root = Path.Combine(Path.GetTempPath(), "umc-fingerprint-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        var path = Path.Combine(root, "asset.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        var first = ModFingerprint.Compute(root);
        File.WriteAllBytes(path, [1, 2, 4]);
        var second = ModFingerprint.Compute(root);
        True(!string.Equals(first, second, StringComparison.Ordinal));
    }
    finally
    {
        Directory.Delete(root, true);
    }
}

/// <summary>One skinning pass over a vertex that hangs on the named bones.</summary>
static DeformableVertex Skin(DeformableVertex vertex, IReadOnlyDictionary<string, Matrix4x4> transforms,
    params (string Bone, float Weight)[] influences)
    => RacialDeformation.Transform(vertex, [.. influences.Select(i => RacialDeformation.ForBone(i.Bone, transforms))],
        [.. influences.Select(i => i.Weight)]);

static void TestDeformation()
{
    var transforms = new Dictionary<string, Matrix4x4>
    {
        ["a"] = Matrix4x4.CreateTranslation(2, 0, 0),
        ["b"] = Matrix4x4.CreateTranslation(0, 2, 0),
    };
    var vertex = new DeformableVertex(new Vector3(1, 1, 1), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitX);
    var result = Skin(vertex, transforms, ("a", .5f), ("b", .5f));
    Near(new Vector3(2, 2, 1), result.Position);
    Near(Vector3.UnitZ, result.Normal);
}

static void TestBoneFallback()
{
    var transforms = new Dictionary<string, Matrix4x4>
    {
        ["parent"] = Matrix4x4.CreateTranslation(3, 0, 0),
        ["j_kao"] = Matrix4x4.CreateTranslation(0, 4, 0),
    };
    var vertex = new DeformableVertex(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitX);
    Near(new Vector3(3, 0, 0), Skin(vertex, transforms, ("parent", 1)).Position);
    Near(new Vector3(0, 4, 0), Skin(vertex, transforms, ("j_ex_h_test", 1)).Position);
    Near(Vector3.Zero, Skin(vertex, transforms, ("child", 1)).Position);
}

static void TestMalformedPbd()
{
    Throws<InvalidDataException>(() => _ = new HumanPbd([1, 0, 0]));
    Throws<InvalidDataException>(() => _ = new HumanPbd([0, 0, 0, 0]));
}

static void TestPbdHierarchy()
{
    True(new HumanPbd(CreatePbd(-1)).Contains(101));
    Throws<InvalidDataException>(() => _ = new HumanPbd(CreatePbd(1)));
    Throws<InvalidDataException>(() => _ = new HumanPbd(CreatePbd(0)));
}

static void TestPbdReservedRace()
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
    True(pbd.Contains(101));
    True(!pbd.Contains(ushort.MaxValue));
}

static void TestPbdRoute()
{
    var pbd = new HumanPbd(CreatePbdChain());
    var plan = pbd.BuildPlan(1801, 801);
    Equal(2, plan.Steps.Length);
    Equal((ushort)1801, plan.Steps[0].GenderRace);
    True(plan.Steps[0].Inverse);
    Equal((ushort)801, plan.Steps[1].GenderRace);
    True(!plan.Steps[1].Inverse);
    var converted = new Vector3(4, 0, 0);
    foreach (var step in plan.Steps)
        converted = Vector3.Transform(converted, step.BoneMatrices["j_root"]);
    // Source -> parent uses inverse scale, then parent -> target applies translation.
    Near(new Vector3(12, 0, 0), converted);

    var reverse = pbd.BuildPlan(801, 1801);
    Equal(2, reverse.Steps.Length);
    Equal((ushort)801, reverse.Steps[0].GenderRace);
    True(reverse.Steps[0].Inverse);
    Equal((ushort)1801, reverse.Steps[1].GenderRace);
    True(!reverse.Steps[1].Inverse);
}

static void TestSequentialSkinning()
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
    Near(new Vector3(1, 1, 0), sequential.Position);
    True(Vector3.Distance(sequential.Position, onePass.Position) > .1f);
}

static void TestBoneMaterialization()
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
    Near(new Vector3(0, 4, 0), Vector3.Transform(Vector3.Zero,
        materialized.Steps.Single().BoneMatrices["j_zera_b_l"]));
    var resolution = materialized.BoneResolutions.Single();
    Equal(BoneResolutionStrategy.SourceSkeletonAncestor, resolution.Strategy);
    Equal("j_kao", resolution.ResolvedBone!);

    var stepHierarchy = new Dictionary<ushort, BoneHierarchy>
    {
        [1801] = new BoneHierarchy(new Dictionary<string, string?>
            { ["ordinary_child"] = "j_kao" }),
    };
    var fromStep = route.Materialize(["ordinary_child"], stepHierarchy, source);
    Equal(BoneResolutionStrategy.StepSkeletonAncestor, fromStep.BoneResolutions.Single().Strategy);
    Equal("j_kao", fromStep.BoneResolutions.Single().ResolvedBone!);

    var heuristic = route.Materialize(["j_ex_h_custom"]);
    Equal(BoneResolutionStrategy.Heuristic, heuristic.BoneResolutions.Single().Strategy);
    Equal("j_kao", heuristic.BoneResolutions.Single().ResolvedBone!);
}

static void TestCyclicBoneHierarchy()
{
    var route = OneStep(new Dictionary<string, Matrix4x4>(), 801);
    var hierarchy = new BoneHierarchy(new Dictionary<string, string?>
        { ["a"] = "b", ["b"] = "a" });
    var materialized = route.Materialize(["a"], sourceSkeleton: hierarchy);
    Equal(BoneResolutionStrategy.Identity, materialized.BoneResolutions.Single().Strategy);
    Equal(Matrix4x4.Identity, materialized.Steps.Single().BoneMatrices["a"]);
}

static void TestSklbEnvelope()
{
    var old = new byte[15];
    BitConverter.TryWriteBytes(old.AsSpan(0, 4), 0x736B6C62u);
    BitConverter.TryWriteBytes(old.AsSpan(6, 2), (ushort)0x3132);
    BitConverter.TryWriteBytes(old.AsSpan(10, 2), (ushort)12);
    old[12] = 1; old[13] = 2; old[14] = 3;
    Equal(12, SklbEnvelope.GetHavokOffset(old));
    True(SklbEnvelope.ExtractHavok(old).SequenceEqual(new byte[] { 1, 2, 3 }));

    var current = new byte[18];
    BitConverter.TryWriteBytes(current.AsSpan(0, 4), 0x736B6C62u);
    BitConverter.TryWriteBytes(current.AsSpan(6, 2), (ushort)0x3133);
    BitConverter.TryWriteBytes(current.AsSpan(12, 4), 16);
    current[16] = 4; current[17] = 5;
    Equal(16, SklbEnvelope.GetHavokOffset(current));
    True(SklbEnvelope.ExtractHavok(current).SequenceEqual(new byte[] { 4, 5 }));
    Throws<InvalidDataException>(() => SklbEnvelope.GetHavokOffset([0, 1, 2, 3]));
}

static void TestExtraSkeletonTable()
{
    var bytes = new byte[16];
    BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), 2u);
    BitConverter.TryWriteBytes(bytes.AsSpan(4, 2), (ushort)1);
    BitConverter.TryWriteBytes(bytes.AsSpan(6, 2), (ushort)1801);
    BitConverter.TryWriteBytes(bytes.AsSpan(8, 2), (ushort)7);
    BitConverter.TryWriteBytes(bytes.AsSpan(10, 2), (ushort)801);
    BitConverter.TryWriteBytes(bytes.AsSpan(12, 2), (ushort)42);
    BitConverter.TryWriteBytes(bytes.AsSpan(14, 2), (ushort)9);
    True(ExtraSkeletonTable.TryGet(bytes, 1801, 1, out var first));
    Equal((ushort)42, first);
    True(ExtraSkeletonTable.TryGet(bytes, 801, 7, out var second));
    Equal((ushort)9, second);
    True(!ExtraSkeletonTable.TryGet(bytes, 101, 1, out _));
}

static void TestMdlRoundTrip()
{
    var bytes = CreateMdl(faceData: true);
    var model = MdlFile.Read(bytes);
    Equal((uint)MdlFile.Version6, model.Header.Version);
    Equal(1, model.Meshes.Length);
    Equal("j_root", model.Bones.Single());
    True(bytes.AsSpan().SequenceEqual(model.Write()));
}

static void TestMdlRebuild()
{
    var model = MdlFile.Read(CreateMdl(faceData: true));
    model.ReplacePaths(new Dictionary<string, string>
        { ["mt_test.mtrl"] = "mt_a_much_longer_test_name.mtrl" });
    var rebuilt = model.Write();
    var parsed = MdlFile.Read(rebuilt);
    Equal("mt_a_much_longer_test_name.mtrl", parsed.Materials.Single());
    Equal(1, parsed.FaceData.Length);
    Equal((ushort)0, parsed.BoneTables.Single().BoneIndices.Single());
}

static void TestMdlDeformation()
{
    var bytes = CreateMdl(faceData: true);
    var model = MdlFile.Read(bytes);
    var report = MdlRaceConverter.Convert(model, OneStep(
        new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, 3, 4) }));
    Equal(1, report.VertexCount);
    var output = model.Write();
    var parsed = MdlFile.Read(output);
    var position = new Vector3(BitConverter.ToSingle(output, parsed.DataOffset),
        BitConverter.ToSingle(output, parsed.DataOffset + 4), BitConverter.ToSingle(output, parsed.DataOffset + 8));
    Near(new Vector3(3, 5, 7), position);
    Near(new Vector3(3, 5, 7), parsed.FaceData.Single().Position);
    Near(Vector3.UnitZ, new Vector3(BitConverter.ToSingle(output, parsed.DataOffset + 20),
        BitConverter.ToSingle(output, parsed.DataOffset + 24), BitConverter.ToSingle(output, parsed.DataOffset + 28)));
    Equal((byte)77, output[parsed.DataOffset + 35]);
    Equal((uint)1, parsed.FaceData.Single().Sign);
    Near(new Vector3(3, 5, 7), new Vector3(parsed.ModelBoundingBox.Minimum.X,
        parsed.ModelBoundingBox.Minimum.Y, parsed.ModelBoundingBox.Minimum.Z));
}

static void TestMdlSequentialDeformation()
{
    var model = MdlFile.Read(CreateMdl(twoBones: true));
    var first = new Dictionary<string, Matrix4x4>
    {
        ["a"] = Matrix4x4.CreateTranslation(2, 0, 0),
        ["b"] = Matrix4x4.Identity,
    }.ToImmutableDictionary(StringComparer.Ordinal);
    var second = new Dictionary<string, Matrix4x4>
    {
        ["a"] = Matrix4x4.Identity,
        ["b"] = Matrix4x4.CreateRotationZ(MathF.PI / 2),
    }.ToImmutableDictionary(StringComparer.Ordinal);
    var plan = new RacialDeformationPlan(
        [new RacialDeformationStep(1801, true, first), new RacialDeformationStep(801, false, second)], []);
    _ = MdlRaceConverter.Convert(model, plan);
    var output = model.Write();
    var parsed = MdlFile.Read(output);
    var actual = new Vector3(BitConverter.ToSingle(output, parsed.DataOffset),
        BitConverter.ToSingle(output, parsed.DataOffset + 4), BitConverter.ToSingle(output, parsed.DataOffset + 8));
    (string, float)[] influences = [("a", 128f / 255f), ("b", 127f / 255f)];
    var expected = new DeformableVertex(new Vector3(1, 2, 3), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitX);
    expected = Skin(Skin(expected, first, influences), second, influences);
    Near(expected.Position, actual);
}

static void TestMdlNByteBlendWeights()
{
    var bytes = CreateMdl();
    // The first declaration's BlendWeights element is the second 8-byte
    // declaration entry; change only its vertex type. The payload remains four
    // bytes, matching the game's NByte4 character-model encoding.
    bytes[0x44 + 8 + 2] = (byte)MdlVertexType.NByte4;
    var model = MdlFile.Read(bytes);
    var report = MdlRaceConverter.Convert(model, OneStep(
        new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.Identity }));
    Equal(1, report.VertexCount);
}

static void TestMdlShapeVertices()
{
    var model = MdlFile.Read(CreateMdl(faceData: true, shape: true));
    var report = MdlRaceConverter.Convert(model, OneStep(
        new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateScale(2) }));
    Equal(2, report.VertexCount);
    Equal(1, report.ShapeVertexCount);
    var parsed = MdlFile.Read(model.Write());
    Equal(2, parsed.FaceData.Length);
    Near(new Vector3(4, 4, 6), parsed.FaceData[1].Position);
}

static void TestMdlVieraEarBone()
{
    var model = MdlFile.Read(CreateMdl(boneName: "j_zera_b_l"));
    var source = new BoneHierarchy(new Dictionary<string, string?>
    {
        ["j_zera_b_l"] = "j_zera_a_l",
        ["j_zera_a_l"] = "j_kao",
    });
    var plan = OneStep(new Dictionary<string, Matrix4x4>
        { ["j_kao"] = Matrix4x4.CreateTranslation(0, 2, 0) }, 1801)
        .Materialize(model.Bones, sourceSkeleton: source);
    var report = MdlRaceConverter.Convert(model, plan);
    Equal(BoneResolutionStrategy.SourceSkeletonAncestor, report.BoneResolutions.Single().Strategy);
    var output = model.Write();
    var parsed = MdlFile.Read(output);
    Near(new Vector3(1, 4, 3), new Vector3(BitConverter.ToSingle(output, parsed.DataOffset),
        BitConverter.ToSingle(output, parsed.DataOffset + 4), BitConverter.ToSingle(output, parsed.DataOffset + 8)));
}

static byte[] CreatePbdChain()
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

static void TestMdlV5()
{
    var bytes = CreateMdl();
    BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), MdlFile.Version5);
    Throws<UnsupportedMdlVersionException>(() => MdlFile.Read(bytes));
}

static void TestMdlUnresolvedBone()
{
    var model = MdlFile.Read(CreateMdl());
    var plan = OneStep(new Dictionary<string, Matrix4x4>(), 801).Materialize(model.Bones);
    var report = MdlRaceConverter.Convert(model, plan);
    Equal(BoneResolutionStrategy.Identity, report.BoneResolutions.Single().Strategy);
    var output = model.Write();
    var parsed = MdlFile.Read(output);
    var position = new Vector3(BitConverter.ToSingle(output, parsed.DataOffset),
        BitConverter.ToSingle(output, parsed.DataOffset + 4),
        BitConverter.ToSingle(output, parsed.DataOffset + 8));
    Near(new Vector3(1, 2, 3), position);
}

static void TestMdlStreamCountByte()
{
    // Exported models can store a stream count above 3 (seen: 6 with two real streams);
    // the vertex declaration is authoritative.
    var bytes = CreateMdl();
    var table = 0x44 + (int)BitConverter.ToUInt32(bytes, 4);
    var modelHeader = table + 8 + (int)BitConverter.ToUInt32(bytes, table + 4);
    var mesh = modelHeader + 56 + 3 * 60;
    Equal((byte)2, bytes[mesh + 35]);
    bytes[mesh + 35] = 6;
    var model = MdlFile.Read(bytes);
    MdlRaceConverter.Convert(model, OneStep(
        new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, 3, 4) }));
    var output = model.Write();
    var parsed = MdlFile.Read(output);
    Near(new Vector3(3, 5, 7), new Vector3(BitConverter.ToSingle(output, parsed.DataOffset),
        BitConverter.ToSingle(output, parsed.DataOffset + 4), BitConverter.ToSingle(output, parsed.DataOffset + 8)));
    Equal((byte)6, parsed.Meshes.Single().VertexStreamCount);
}

static void TestMdlNeckMorphCountWithoutData()
{
    // Penumbra writes the neck-morph count but no neck-morph data.
    var bytes = CreateMdl();
    var table = 0x44 + (int)BitConverter.ToUInt32(bytes, 4);
    var modelHeader = table + 8 + (int)BitConverter.ToUInt32(bytes, table + 4);
    bytes[modelHeader + 43] = 3;
    var model = MdlFile.Read(bytes);
    Equal(0, model.NeckMorphs.Length);
    Equal("j_root", model.Bones.Single());
    True(bytes.AsSpan().SequenceEqual(model.Write()));
    model.ReplacePaths(new Dictionary<string, string> { ["mt_test.mtrl"] = "mt_a_longer_test.mtrl" });
    var rebuilt = MdlFile.Read(model.Write());
    Equal((byte)3, rebuilt.ModelHeader.NeckMorphCount);
    Equal("mt_a_longer_test.mtrl", rebuilt.Materials.Single());
}

static RacialDeformationPlan OneStep(IReadOnlyDictionary<string, Matrix4x4> matrices, ushort race = 101)
    => new([new RacialDeformationStep(race, false,
        matrices.ToImmutableDictionary(StringComparer.Ordinal))], []);

static byte[] CreateMdl(bool faceData = false, bool shape = false, string boneName = "j_root",
    bool twoBones = false)
    => TestAssets.CreateMdl(faceData, shape, boneName, twoBones);

static void TestMdlUnskinnedMesh()
{
    // Penumbra's importer writes bone table 255 for a mesh without bones. With fewer tables than
    // that it names none, and the mesh has nothing to deform: here it is the only mesh.
    var model = MdlFile.Read(TestAssets.CreateMdl(boneTableIndex: 255));
    try
    {
        MdlRaceConverter.Convert(model, OneStep(
            new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, 3, 4) }));
        throw new Exception("Expected MdlConversionException.");
    }
    catch (MdlConversionException ex) { Equal("empty_mdl", ex.Code); }
}

static void TestMdlSkippedMesh()
{
    // The second of two meshes hangs on no bones: it stays where it is while the first moves.
    var bytes = TestAssets.CreateMultiMeshMdl(["mt_a.mtrl", "mt_b.mtrl"]);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(MdlModelHeader(bytes) + 56 + 3 * 60 + 36 + 14), 255);
    var model = MdlFile.Read(bytes);
    var report = MdlRaceConverter.Convert(model, OneStep(
        new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, 3, 4) }));
    Equal(1, report.SkippedMeshes);
    Equal(1, report.VertexCount);
    var output = MdlFile.Read(model.Write());
    Near(new Vector3(2, 2, 3), Box(output.ModelBoundingBox.Minimum));
    Near(new Vector3(3, 5, 7), Box(output.ModelBoundingBox.Maximum));
}

static void TestMdlConvertedBounds()
{
    // The game's models store each bone's box relative to the bone, and their first global box includes the origin.
    var bytes = CreateMdl();
    var box = MdlFile.Read(bytes).BoundsOffset + 4 * 32;
    float[] values = [-.1f, -.2f, -.3f, 1f, .1f, .2f, .3f, 1f];
    for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(box + i * 4), values[i]);
    var model = MdlFile.Read(bytes);
    MdlRaceConverter.Convert(model, OneStep(
        new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, -5, 4) }));
    var output = MdlFile.Read(model.Write());
    Near(new Vector3(-.1f, -.2f, -.3f), Box(output.BoneBoundingBoxes.Single().Minimum));
    Near(new Vector3(.1f, .2f, .3f), Box(output.BoneBoundingBoxes.Single().Maximum));
    Near(new Vector3(0, -3, 0), Box(output.BoundingBox.Minimum));
    Near(new Vector3(3, 0, 7), Box(output.BoundingBox.Maximum));
    Near(new Vector3(3, -3, 7), Box(output.ModelBoundingBox.Minimum));
}

static void TestMdlUnknownFaceData()
{
    // In the game's faces the entries of the lower LODs mostly hold something other than their vertex's position.
    var bytes = CreateMdl(faceData: true, shape: true);
    var second = new byte[12];
    BinaryPrimitives.WriteSingleLittleEndian(second, 2);
    BinaryPrimitives.WriteSingleLittleEndian(second.AsSpan(4), 2);
    BinaryPrimitives.WriteSingleLittleEndian(second.AsSpan(8), 3);
    BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(bytes.AsSpan().IndexOf(second) + 8), 9);
    var model = MdlFile.Read(bytes);
    Near(new Vector3(2, 2, 9), model.FaceData[1].Position);
    MdlRaceConverter.Convert(model, OneStep(
        new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, 3, 4) }));
    var output = MdlFile.Read(model.Write());
    Near(new Vector3(3, 5, 7), output.FaceData[0].Position);
    Near(new Vector3(2, 2, 9), output.FaceData[1].Position);
}

static void TestMdlImpossibleCounts()
{
    var bytes = CreateMdl();
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(MdlModelHeader(bytes) + 48), 9_000_000);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Throws<InvalidDataException>(() => MdlFile.Read(bytes));
    True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000_000);

    // No level of detail at all: there would be no mesh to describe.
    bytes = CreateMdl();
    bytes[64] = 0;
    bytes[MdlModelHeader(bytes) + 22] = 0;
    Throws<InvalidDataException>(() => MdlFile.Read(bytes));

    // A table whose count leaves out more strings than any model has.
    bytes = TestAssets.CreateMultiMeshMdl(["mt_a.mtrl"], attributes: Enumerable.Repeat("a", 20_000).ToArray());
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x44 + (int)BitConverter.ToUInt32(bytes, 4)), 3);
    Throws<InvalidDataException>(() => MdlFile.Read(bytes));
}

static int MdlModelHeader(byte[] bytes)
{
    var table = 0x44 + (int)BitConverter.ToUInt32(bytes, 4);
    return table + 8 + (int)BitConverter.ToUInt32(bytes, table + 4);
}

static Vector3 Box(Vector4 corner) => new(corner.X, corner.Y, corner.Z);

// A folder with a file still open cannot move; the move waits until it is let go, and gives up on
// a destination that is taken.
static void TestFolderMoveWaitsForOpenFiles()
{
    var root = Path.Combine(Path.GetTempPath(), "umc-foldermove-" + Guid.NewGuid().ToString("N"));
    var from = Path.Combine(root, "stage");
    var to = Path.Combine(root, "mod");
    Directory.CreateDirectory(from);
    try
    {
        var file = Path.Combine(from, "loop.pap");
        File.WriteAllBytes(file, [1, 2, 3]);
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var refused = false;
        try { Directory.Move(from, Path.Combine(root, "probe")); } catch (IOException) { refused = true; }
        Assert.True(refused, "an open file keeps the folder from moving");
        // Let go once the first refusal is logged, late enough for a second one.
        Task? release = null;
        var said = new List<string>();
        FolderMove.Move(from, to, message =>
        {
            said.Add(message);
            release = Task.Run(() => { Thread.Sleep(150); held.Dispose(); });
        }, TimeSpan.FromSeconds(10));
        release!.Wait();
        Assert.True(Directory.Exists(to) && !Directory.Exists(from), "moved once the file was let go");
        Assert.Equal(1, said.Count);

        Directory.CreateDirectory(from);
        var taken = false;
        try { FolderMove.Move(from, to, null, TimeSpan.FromSeconds(10)); } catch (IOException) { taken = true; }
        Assert.True(taken, "a taken destination fails at once");
    }
    finally
    {
        Directory.Delete(root, true);
    }
}

// Mods unpacked from an archive can hold read-only files, which neither a folder delete nor a write
// to a plain copy gets past.
static void TestReadOnlyFiles()
{
    var root = Path.Combine(Path.GetTempPath(), "umc-readonly-" + Guid.NewGuid().ToString("N"));
    var outside = root + "-outside";
    var folder = Path.Combine(root, "stage");
    var source = Path.Combine(folder, "deep", "meta.json");
    var behind = Path.Combine(outside, "kept.txt");
    Directory.CreateDirectory(Path.GetDirectoryName(source)!);
    Directory.CreateDirectory(outside);
    try
    {
        File.WriteAllText(source, "{}");
        File.SetAttributes(source, FileAttributes.ReadOnly);
        var copy = Path.Combine(folder, "copy.json");
        WritableFiles.Copy(source, copy);
        File.WriteAllText(copy, "changed");
        Assert.True(File.GetAttributes(source).HasFlag(FileAttributes.ReadOnly), "the source keeps its attribute");
        Throws<IOException>(() => WritableFiles.Copy(source, copy));

        File.WriteAllText(behind, "mine");
        File.SetAttributes(behind, FileAttributes.ReadOnly);
        var link = Path.Combine(folder, "deep", "link");
        using (var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                   $"/c mklink /J \"{link}\" \"{outside}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
            made.WaitForExit();
        Assert.True(Directory.Exists(link), "the junction was made");

        WritableFiles.DeleteFolder(folder);
        Assert.True(!Directory.Exists(folder), "the folder is gone with its read-only file");
        Assert.True(File.Exists(behind) && File.GetAttributes(behind).HasFlag(FileAttributes.ReadOnly),
            "what a junction leads to is left alone");
    }
    finally
    {
        foreach (var file in new[] { source, behind }.Where(File.Exists)) File.SetAttributes(file, FileAttributes.Normal);
        foreach (var made in new[] { root, outside }.Where(Directory.Exists)) Directory.Delete(made, true);
    }
}

static void TestBackupProtectedByName()
{
    var now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    var taken = now.AddDays(-60);
    var name = BackupRetention.FolderName("MyMod", taken, "0123456789abcdef");
    // The folder a revert depends on, reached through another spelling of its parent than the one
    // the conversion recorded (an 8.3 short name, a junction): it is still that backup.
    var folders = new[] { new BackupFolder(@"C:\Users\FIRSTN~1\AppData\Local\Temp\UniversalModConverter-backups\" + name, taken) };
    var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name.ToUpperInvariant() };
    Equal(0, BackupRetention.Expired(folders, protectedNames, 14, 10, now).Count);
    Equal(1, BackupRetention.Expired(folders, new HashSet<string>(), 14, 10, now).Count);
}

static byte[] CreatePbd(short parent)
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

static void TestCustomizationDescriptors()
{
    var tail = CustomizationKinds.Get(AssetKind.Tail);
    True(tail.SupportsRace(701));
    True(tail.SupportsRace(1601));
    True(!tail.SupportsRace(101));
    True(!tail.SupportsEst);

    var ear = CustomizationKinds.Get(AssetKind.VieraEar);
    Equal("zear", ear.Directory);
    True(ear.SupportsRace(1701));
    True(ear.SupportsRace(1801));
    True(!ear.SupportsRace(1601));
}

static void TestCustomizationPaths()
{
    var source = new CustomizationPathEndpoint(AssetKind.VieraEar, 1801, 1);
    var target = new CustomizationPathEndpoint(AssetKind.VieraEar, 1801, 2);
    var path = "chara/human/c1801/obj/zear/z0001/material/v0001/mt_c1801z0001_a.mtrl";
    Equal("chara/human/c1801/obj/zear/z0002/material/v0001/mt_c1801z0002_a.mtrl",
        CustomizationPaths.Rewrite(path, source, target));
    Equal("/mt_c0801t0002_til_test.mtrl",
        CustomizationPaths.RewriteOwnedReference("/mt_c1801z0001_zer_test.mtrl", source,
            new CustomizationPathEndpoint(AssetKind.Tail, 801, 2)));

    var mixed = "keep chara/human/c1701/obj/zear/z0001/a.mdl; change " + path;
    var rewritten = CustomizationPaths.Rewrite(mixed, source, target);
    True(rewritten.Contains("c1701/obj/zear/z0001", StringComparison.Ordinal));
    True(rewritten.Contains("c1801/obj/zear/z0002", StringComparison.Ordinal));
    True(CustomizationPaths.FindEndpoints(@"c0701\obj\tail\t0003\model.mdl")
        .Contains(new CustomizationPathEndpoint(AssetKind.Tail, 701, 3)));
    Equal(0, CustomizationPaths.FindEndpoints("c0701/obj/tail/z0003/model.mdl").Length);
    var tailTarget = new CustomizationPathEndpoint(AssetKind.Tail, 701, 2);
    Equal("chara/human/c0701/obj/tail/t0002/material/v0001/mt_c0701t0002_a.mtrl",
        CustomizationPaths.Rewrite(path, source, tailTarget));
    // Ear (and face) materials are unversioned; Penumbra's own item swap drops the
    // variant folder for them while tails keep v0001.
    Equal("chara/human/c1801/obj/zear/z0001/material/mt_c1801z0001_a.mtrl",
        CustomizationPaths.Rewrite(
            "chara/human/c0701/obj/tail/t0002/material/v0001/mt_c0701t0002_a.mtrl",
            tailTarget, source));
    True(CustomizationKinds.CanConvert(AssetKind.Tail, AssetKind.VieraEar));
    True(CustomizationKinds.CanConvert(AssetKind.VieraEar, AssetKind.Tail));
    True(!CustomizationKinds.CanConvert(AssetKind.Hair, AssetKind.Tail));
    Throws<ArgumentException>(() => CustomizationPaths.Rewrite(
        "chara/human/c0101/obj/hair/h0001/model.mdl",
        new CustomizationPathEndpoint(AssetKind.Hair, 101, 1), tailTarget));
}

static void TestGearPaths()
{
    var source = new GearPathEndpoint(false, 123, "top");
    var target = new GearPathEndpoint(true, 456, "ear");
    Equal("chara/accessory/a0456/model/c0101a0456_ear.mdl",
        GearPaths.RewriteGamePath(
            "chara/equipment/e0123/model/c0101e0123_top.mdl", source, target));
    Equal("chara/accessory/a0456/material/v0001/mt_c0101a0456_ear_a.mtrl",
        GearPaths.RewriteGamePath(
            "chara/equipment/e0123/material/v0001/mt_c0101e0123_top_a.mtrl", source, target));
    Equal("/mt_c0101a0456_dwn_ear_a.mtrl",
        GearPaths.RewriteOwnedReference("/mt_c0101e0123_dwn_a.mtrl", source, target));
    Equal("chara/accessory/a0456/common/texture/shared.tex",
        GearPaths.RewriteGamePath("chara/common/texture/shared.tex", source, target, relocateCommon: true));
    Equal(@"C:\mod\chara\accessory\a0456\common\texture\shared.tex",
        GearPaths.RewriteGamePath(@"C:\mod\chara\common\texture\shared.tex", source, target,
            relocateCommon: true));

    var sameRootTarget = new GearPathEndpoint(false, 123, "glv");
    Equal("chara/equipment/e0123/model/c0101e0123_glv.mdl",
        GearPaths.RewriteGamePath(
            "chara/equipment/e0123/model/c0101e0123_top.mdl", source, sameRootTarget));
    True(!GearPaths.RewriteGamePath("chara/equipment/e0123/e0123.imc", source, sameRootTarget)
        .Contains("e0123_glv.imc", StringComparison.Ordinal));
}

static void TestCharacterMaterialPaths()
{
    var source = new CustomizationPathEndpoint(AssetKind.Hair, 501, 120);
    var target = new CustomizationPathEndpoint(AssetKind.Hair, 1801, 120);
    Equal(new CustomizationPathEndpoint(AssetKind.Hair, 101, 120),
        CustomizationPaths.GetHairMaterialEndpoint(source));
    Equal(new CustomizationPathEndpoint(AssetKind.Hair, 201, 120),
        CustomizationPaths.GetHairMaterialEndpoint(target));
    Equal(
        "chara/human/c0201/obj/hair/h0120/material/v0001/mt_c0201h0120_c1801_a.mtrl",
        CustomizationPaths.Rewrite(
            "chara/human/c0101/obj/hair/h0120/material/v0001/mt_c0101h0120_c0501_a.mtrl",
            source, target));
    Equal("/mt_c0201h0120_c1801_a.mtrl",
        CustomizationPaths.RewriteOwnedReference("/mt_c0101h0120_c0501_a.mtrl", source, target));
    Equal("/mt_c0401b0001_a.mtrl",
        CustomizationPaths.FixSkinMaterialReference("/mt_c0101b0099_a.mtrl", 1001));
    Equal("/mt_c0101b0099_a.mtrl",
        CustomizationPaths.FixSkinMaterialReference("/mt_c0101b0099_a.mtrl", 701));
    Equal("/mt_c1801b0001_b.mtrl",
        CustomizationPaths.FixSkinMaterialReference("/mt_c0201b0007_b.mtrl", 1801));
    // A body the target's skin race has as well keeps its ID.
    Equal("/mt_c0901b0091_a.mtrl",
        CustomizationPaths.FixSkinMaterialReference("/mt_c0101b0091_a.mtrl", 901));
    Equal("/mt_c1701b0001_a.mtrl",
        CustomizationPaths.FixSkinMaterialReference("/mt_c0101b0091_a.mtrl", 1701));
}

static void TestFingerprint()
{
    var operations = new[]
    {
        new ConversionOperation("asset", "b", "d"),
        new ConversionOperation("asset", "a", "c"),
    };
    Equal(ModFingerprint.ComputePlan(operations), ModFingerprint.ComputePlan(operations.Reverse()));
}

static byte[] BuildMtrl(string texture, string map, string colorSet, string shader, byte[] tail)
    => TestAssets.BuildMtrl(texture, map, colorSet, shader, tail);

static void TestCustomizationTargets()
{
    var hair = CustomizationTargets.AllowedRaces(AssetKind.Hair, 801, AssetKind.Hair);
    True(hair.Contains((ushort)101) && hair.Contains((ushort)1801));
    True(!hair.Contains((ushort)1101) && !hair.Contains((ushort)1201));
    Equal(16, hair.Length);

    var femaleFace = CustomizationTargets.AllowedRaces(AssetKind.Face, 801, AssetKind.Face);
    True(femaleFace.All(CustomizationTargets.IsFemale));
    Equal(8, femaleFace.Length);
    var maleFace = CustomizationTargets.AllowedRaces(AssetKind.Face, 1501, AssetKind.Face);
    True(maleFace.All(r => !CustomizationTargets.IsFemale(r)) && maleFace.Contains((ushort)1501));

    True(CustomizationTargets.BlockReason(AssetKind.Face, 801, AssetKind.Face, 701) != null);
    True(CustomizationTargets.BlockReason(AssetKind.Hair, 801, AssetKind.Hair, 1101) != null);
    True(CustomizationTargets.BlockReason(AssetKind.Hair, 1101, AssetKind.Hair, 701) != null);
    True(CustomizationTargets.BlockReason(AssetKind.Hair, 1101, AssetKind.Hair, 1201) == null);
    True(CustomizationTargets.BlockReason(AssetKind.Face, 1101, AssetKind.Face, 1201) != null);
    True(CustomizationTargets.AllowedRaces(AssetKind.Hair, 1201, AssetKind.Hair).SequenceEqual(new ushort[] { 1101, 1201 }));
    Equal((ushort)1101, CustomizationTargets.AllowedRaces(AssetKind.Face, 1101, AssetKind.Face).Single());
    True(CustomizationTargets.BlockReason(AssetKind.Tail, 701, AssetKind.VieraEar, 1801) == null);
}

static string[] ThreeMaterials() =>
    ["/mt_c0201e0100_top_a.mtrl", "/mt_c0201b0001_a.mtrl", "/mt_c0201e0100_top_b.mtrl"];

static void TestMeshGroupsDescribe()
{
    var groups = MdlMeshGroups.Describe(TestAssets.CreateMultiMeshMdl(ThreeMaterials()));
    Equal(3, groups.Count);
    Equal("atr_test", groups[0].Attributes.Single());
    True(groups[1].Attributes.IsEmpty);
    True(!groups[0].IsSkin && groups[1].IsSkin && !groups[2].IsSkin);
    Equal(1, groups[2].Triangles);
    Equal("/mt_c0201e0100_top_b.mtrl", groups[2].Material);
}

static void TestMeshRemoval()
{
    var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials(), shapeMesh: 2);
    var original = MdlFile.Read(bytes);
    var parsed = MdlFile.Read(MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 3)));

    Equal(2, parsed.Meshes.Length);
    Equal(2, parsed.VertexDeclarations.Length);
    Equal("/mt_c0201e0100_top_a.mtrl", parsed.Materials[parsed.Meshes[0].MaterialIndex]);
    Equal("/mt_c0201e0100_top_b.mtrl", parsed.Materials[parsed.Meshes[1].MaterialIndex]);
    Equal(2, parsed.Submeshes.Length);
    Equal((ushort)1, parsed.Meshes[1].SubmeshIndex);
    Equal(1u, parsed.Submeshes[0].AttributeMask);
    Equal((ushort)2, parsed.Lods[0].MeshCount);
    Equal((ushort)2, parsed.Lods[0].WaterMeshIndex);
    Equal((ushort)2, parsed.Lods[0].ShadowMeshIndex);
    // The kept mesh's shape still points at its first index.
    Equal((ushort)1, parsed.Shapes[0].MeshCounts[0]);
    Equal(parsed.Meshes[1].StartIndex, parsed.ShapeMeshes[parsed.Shapes[0].MeshStarts[0]].MeshIndexOffset);
    // Vertex and index data are carried over byte for byte; only metadata changed.
    True(bytes.AsSpan(original.DataOffset).SequenceEqual(MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 3))
        .AsSpan(parsed.DataOffset)));
    Equal(2, MdlMeshGroups.Describe(MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 3))).Count);
}

static void TestMeshRemovalDropsShape()
{
    var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials(), shapeMesh: 2);
    var parsed = MdlFile.Read(MdlMeshGroups.Remove(bytes, new MeshRemoval([0, 2], 3)));
    Equal(1, parsed.Meshes.Length);
    Equal("/mt_c0201b0001_a.mtrl", parsed.Materials[parsed.Meshes[0].MaterialIndex]);
    Equal((ushort)0, parsed.Meshes[0].SubmeshIndex);
    Equal("shp_test", parsed.Shapes.Single().Name);
    Equal((ushort)0, parsed.Shapes[0].MeshCounts[0]);
    Equal(0, parsed.ShapeMeshes.Length);
}

static void TestMeshRemovalDropsOrphanedStrings()
{
    // Mesh 1 is the only user of the skin material, so its slot goes and its name must go too.
    var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials(), shapeMesh: 2);
    var original = MdlFile.Read(bytes);
    var output = MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 3));
    var parsed = MdlFile.Read(output);

    string[] referenced = ["j_root", "/mt_c0201e0100_top_a.mtrl", "/mt_c0201e0100_top_b.mtrl", "atr_test", "shp_test"];
    var strings = ResourceReferences.ReadMdlStrings(output);
    Equal(referenced.Length, strings.Count);
    True(strings.ToHashSet().SetEquals(referenced));
    True(parsed.Strings.SequenceEqual(strings));

    // Every offset table still names what it named before.
    True(parsed.Attributes.SequenceEqual(original.Attributes));
    True(parsed.Bones.SequenceEqual(original.Bones));
    True(parsed.Shapes.Select(s => s.Name).SequenceEqual(original.Shapes.Select(s => s.Name)));
    True(parsed.Materials.SequenceEqual(["/mt_c0201e0100_top_a.mtrl", "/mt_c0201e0100_top_b.mtrl"]));
    True(ResourceReferences.ReadMdlMaterials(output).SequenceEqual(parsed.Materials));
    Equal("/mt_c0201e0100_top_b.mtrl", parsed.Materials[parsed.Meshes[1].MaterialIndex]);
    Equal("atr_test", MdlMeshGroups.Describe(output)[0].Attributes.Single());
}

static void TestMdlRenameWithUncountedShapeName()
{
    // As in one hair mod: the shape's name sits behind the strings the table's count covers.
    var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials(), shapeMesh: 2, shapeNameUncounted: true);
    var original = MdlFile.Read(bytes);
    const string renamed = "/mt_c0201e0100_top_a_longer_name.mtrl";
    var output = ResourceReferences.Rewrite("model.mdl", bytes,
        new Dictionary<string, string> { [original.Materials[0]] = renamed });
    var parsed = MdlFile.Read(output);

    Equal(renamed, parsed.Materials[0]);
    True(parsed.Materials.Skip(1).SequenceEqual(original.Materials.Skip(1)));
    True(parsed.Attributes.SequenceEqual(original.Attributes));
    True(parsed.Bones.SequenceEqual(original.Bones));
    True(parsed.Shapes.Select(s => s.Name).SequenceEqual(original.Shapes.Select(s => s.Name)));
    True(bytes.AsSpan(original.DataOffset).SequenceEqual(output.AsSpan(parsed.DataOffset)));
    Equal("shp_test", parsed.Shapes.Single().Name);
    Equal("shp_test", MdlFile.Read(parsed.WriteRebuilt()).Shapes.Single().Name);
}

static void TestMeshRemovalGuards()
{
    var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials());
    Throws<InvalidDataException>(() => MdlMeshGroups.Remove(bytes, new MeshRemoval([0, 1, 2], 3)));
    Throws<InvalidDataException>(() => MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 4)));
    Throws<InvalidDataException>(() => MdlMeshGroups.Remove(bytes, new MeshRemoval([3], 3)));
    True(bytes.AsSpan().SequenceEqual(MdlFile.Read(bytes).Write()));
}

static void Equal<T>(T expected, T actual) where T : notnull
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}, got {actual}.");
}

static void True(bool value)
{
    if (!value) throw new Exception("Expected true.");
}

static void Near(Vector3 expected, Vector3 actual)
{
    if (Vector3.Distance(expected, actual) > 0.0001f)
        throw new Exception($"Expected {expected}, got {actual}.");
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}
