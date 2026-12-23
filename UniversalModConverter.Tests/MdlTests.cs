using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using UniversalModConverter.Core;
using static TestAssets;

/// <summary>The model format: reading, writing, reshaping and taking mesh groups out.</summary>
internal static class MdlTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Model material names are read with spaces and other letters", TestStructuredMaterialNames),
        ("MDL v6 lossless round trip", TestMdlRoundTrip),
        ("MDL v6 changed-string rebuild", TestMdlRebuild),
        ("MDL v6 racial deformation", TestMdlDeformation),
        ("MDL sequential multi-influence deformation", TestMdlSequentialDeformation),
        ("MDL v6 NByte4 blend weights", TestMdlNByteBlendWeights),
        ("MDL shape and face vertices", TestMdlShapeVertices),
        ("Viera ear bone inherits head deformation", TestMdlVieraEarBone),
        ("MDL v5 rejection", TestMdlV5),
        ("MDL unresolved bone identity warning", TestMdlUnresolvedBone),
        ("MDL with an over-reported stream count deforms", TestMdlStreamCountByte),
        ("MDL neck-morph count without data (Penumbra export)", TestMdlNeckMorphCountWithoutData),
        ("MDL mesh without a bone table (index 255) is not deformed", TestMdlUnskinnedMesh),
        ("MDL meshes left out of a race conversion are counted and stay inside the model's box", TestMdlSkippedMesh),
        ("MDL race conversion keeps the bones' boxes and reaches the first global one to the origin", TestMdlConvertedBounds),
        ("MDL face data that is no vertex's position is left alone", TestMdlUnknownFaceData),
        ("MDL with impossible counts is refused before room is made for them", TestMdlImpossibleCounts),
        ("MDL mesh groups are described", TestMeshGroupsDescribe),
        ("MDL mesh removal renumbers metadata and keeps data", TestMeshRemoval),
        ("MDL mesh removal drops the removed mesh's shape", TestMeshRemovalDropsShape),
        ("MDL mesh removal drops strings nothing references", TestMeshRemovalDropsOrphanedStrings),
        ("MDL material rename with a shape name the string count leaves out", TestMdlRenameWithUncountedShapeName),
        ("MDL mesh removal guards", TestMeshRemovalGuards),
        ("MDL v5 same-length material rewrite", MdlV5Rewrite),
    ];

    private static void TestStructuredMaterialNames()
    {
        var original = TestAssets.CreateMultiMeshMdl(ThreeMaterials());
        var materials = MdlFile.Read(original).Materials;
        string[] names = ["/mt_c0801h0005_hair main.mtrl", "/mt_c0801h0005_haïr.mtrl"];
        var bytes = ResourceReferences.RewriteMdlStrings(original,
            new Dictionary<string, string> { [materials[0]] = names[0], [materials[1]] = names[1] });
        Assert.True(names.All(StructuredPathRewriter.Read("model.mdl", bytes).Contains));
        var renamed = StructuredPathRewriter.Rewrite("model.mdl", bytes,
            names.ToDictionary(n => n, n => n.Replace("h0005", "h0007")));
        Assert.True(names.All(n => StructuredPathRewriter.Read("model.mdl", renamed).Contains(n.Replace("h0005", "h0007"))));
        // What cannot be parsed still gives the paths its bytes hold.
        Assert.Equal("chara/a/b.tex", StructuredPathRewriter.Read("broken.mtrl", Encoding.ASCII.GetBytes("x\0chara/a/b.tex\0")).Single());
    }

    private static void TestMdlRoundTrip()
    {
        var bytes = TestAssets.CreateMdl(faceData: true);
        var model = MdlFile.Read(bytes);
        Assert.Equal((uint)MdlFile.Version6, model.Header.Version);
        Assert.Equal(1, model.Meshes.Length);
        Assert.Equal("j_root", model.Bones.Single());
        Assert.True(bytes.AsSpan().SequenceEqual(model.Write()));
    }

    private static void TestMdlRebuild()
    {
        var model = MdlFile.Read(TestAssets.CreateMdl(faceData: true));
        model.ReplacePaths(new Dictionary<string, string>
            { ["mt_test.mtrl"] = "mt_a_much_longer_test_name.mtrl" });
        var rebuilt = model.Write();
        var parsed = MdlFile.Read(rebuilt);
        Assert.Equal("mt_a_much_longer_test_name.mtrl", parsed.Materials.Single());
        Assert.Equal(1, parsed.FaceData.Length);
        Assert.Equal((ushort)0, parsed.BoneTables.Single().BoneIndices.Single());
    }

    private static void TestMdlDeformation()
    {
        var bytes = TestAssets.CreateMdl(faceData: true);
        var model = MdlFile.Read(bytes);
        var report = MdlRaceConverter.Convert(model, OneStep(
            new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, 3, 4) }));
        Assert.Equal(1, report.VertexCount);
        var output = model.Write();
        var parsed = MdlFile.Read(output);
        var position = TestAssets.ReadVector(output, parsed.DataOffset);
        Assert.Near(new Vector3(3, 5, 7), position);
        Assert.Near(new Vector3(3, 5, 7), parsed.FaceData.Single().Position);
        Assert.Near(Vector3.UnitZ, TestAssets.ReadVector(output, parsed.DataOffset + 20));
        Assert.Equal((byte)77, output[parsed.DataOffset + 35]);
        Assert.Equal((uint)1, parsed.FaceData.Single().Sign);
        Assert.Near(new Vector3(3, 5, 7), new Vector3(parsed.ModelBoundingBox.Minimum.X,
            parsed.ModelBoundingBox.Minimum.Y, parsed.ModelBoundingBox.Minimum.Z));
    }

    private static void TestMdlSequentialDeformation()
    {
        var model = MdlFile.Read(TestAssets.CreateMdl(twoBones: true));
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
        var actual = TestAssets.ReadVector(output, parsed.DataOffset);
        (string, float)[] influences = [("a", 128f / 255f), ("b", 127f / 255f)];
        var expected = new DeformableVertex(new Vector3(1, 2, 3), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitX);
        expected = Skin(Skin(expected, first, influences), second, influences);
        Assert.Near(expected.Position, actual);
    }

    private static void TestMdlNByteBlendWeights()
    {
        var bytes = TestAssets.CreateMdl();
        // The first declaration's BlendWeights element is the second 8-byte
        // declaration entry; change only its vertex type. The payload remains four
        // bytes, matching the game's NByte4 character-model encoding.
        bytes[0x44 + 8 + 2] = (byte)MdlVertexType.NByte4;
        var model = MdlFile.Read(bytes);
        var report = MdlRaceConverter.Convert(model, OneStep(
            new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.Identity }));
        Assert.Equal(1, report.VertexCount);
    }

    private static void TestMdlShapeVertices()
    {
        var model = MdlFile.Read(TestAssets.CreateMdl(faceData: true, shape: true));
        var report = MdlRaceConverter.Convert(model, OneStep(
            new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateScale(2) }));
        Assert.Equal(2, report.VertexCount);
        Assert.Equal(1, report.ShapeVertexCount);
        var parsed = MdlFile.Read(model.Write());
        Assert.Equal(2, parsed.FaceData.Length);
        Assert.Near(new Vector3(4, 4, 6), parsed.FaceData[1].Position);
    }

    private static void TestMdlVieraEarBone()
    {
        var model = MdlFile.Read(TestAssets.CreateMdl(boneName: "j_zera_b_l"));
        var source = new BoneHierarchy(new Dictionary<string, string?>
        {
            ["j_zera_b_l"] = "j_zera_a_l",
            ["j_zera_a_l"] = "j_kao",
        });
        var plan = OneStep(new Dictionary<string, Matrix4x4>
            { ["j_kao"] = Matrix4x4.CreateTranslation(0, 2, 0) }, 1801)
            .Materialize(model.Bones, sourceSkeleton: source);
        var report = MdlRaceConverter.Convert(model, plan);
        Assert.Equal(BoneResolutionStrategy.SourceSkeletonAncestor, report.BoneResolutions.Single().Strategy);
        var output = model.Write();
        var parsed = MdlFile.Read(output);
        Assert.Near(new Vector3(1, 4, 3), TestAssets.ReadVector(output, parsed.DataOffset));
    }

    private static void TestMdlV5()
    {
        var bytes = TestAssets.CreateMdl();
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), MdlFile.Version5);
        Assert.Throws<UnsupportedMdlVersionException>(() => MdlFile.Read(bytes));
    }

    private static void TestMdlUnresolvedBone()
    {
        var model = MdlFile.Read(TestAssets.CreateMdl());
        var plan = OneStep(new Dictionary<string, Matrix4x4>(), 801).Materialize(model.Bones);
        var report = MdlRaceConverter.Convert(model, plan);
        Assert.Equal(BoneResolutionStrategy.Identity, report.BoneResolutions.Single().Strategy);
        var output = model.Write();
        var parsed = MdlFile.Read(output);
        var position = TestAssets.ReadVector(output, parsed.DataOffset);
        Assert.Near(new Vector3(1, 2, 3), position);
    }

    private static void TestMdlStreamCountByte()
    {
        // Exported models can store a stream count above 3 (seen: 6 with two real streams);
        // the vertex declaration is authoritative.
        var bytes = TestAssets.CreateMdl();
        var modelHeader = TestAssets.ModelHeader(bytes);
        var mesh = modelHeader + 56 + 3 * 60;
        Assert.Equal((byte)2, bytes[mesh + 35]);
        bytes[mesh + 35] = 6;
        var model = MdlFile.Read(bytes);
        MdlRaceConverter.Convert(model, OneStep(
            new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, 3, 4) }));
        var output = model.Write();
        var parsed = MdlFile.Read(output);
        Assert.Near(new Vector3(3, 5, 7), TestAssets.ReadVector(output, parsed.DataOffset));
        Assert.Equal((byte)6, parsed.Meshes.Single().VertexStreamCount);
    }

    private static void TestMdlNeckMorphCountWithoutData()
    {
        // Penumbra writes the neck-morph count but no neck-morph data.
        var bytes = TestAssets.CreateMdl();
        var modelHeader = TestAssets.ModelHeader(bytes);
        bytes[modelHeader + 43] = 3;
        var model = MdlFile.Read(bytes);
        Assert.Equal(0, model.NeckMorphs.Length);
        Assert.Equal("j_root", model.Bones.Single());
        Assert.True(bytes.AsSpan().SequenceEqual(model.Write()));
        model.ReplacePaths(new Dictionary<string, string> { ["mt_test.mtrl"] = "mt_a_longer_test.mtrl" });
        var rebuilt = MdlFile.Read(model.Write());
        Assert.Equal((byte)3, rebuilt.ModelHeader.NeckMorphCount);
        Assert.Equal("mt_a_longer_test.mtrl", rebuilt.Materials.Single());
    }

    private static void TestMdlUnskinnedMesh()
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
        catch (MdlConversionException ex) { Assert.Equal("empty_mdl", ex.Code); }
    }

    private static void TestMdlSkippedMesh()
    {
        // The second of two meshes hangs on no bones: it stays where it is while the first moves.
        var bytes = TestAssets.CreateMultiMeshMdl(["mt_a.mtrl", "mt_b.mtrl"]);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(TestAssets.ModelHeader(bytes) + 56 + 3 * 60 + 36 + 14), 255);
        var model = MdlFile.Read(bytes);
        var report = MdlRaceConverter.Convert(model, OneStep(
            new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, 3, 4) }));
        Assert.Equal(1, report.SkippedMeshes);
        Assert.Equal(1, report.VertexCount);
        var output = MdlFile.Read(model.Write());
        Assert.Near(new Vector3(2, 2, 3), Box(output.ModelBoundingBox.Minimum));
        Assert.Near(new Vector3(3, 5, 7), Box(output.ModelBoundingBox.Maximum));
    }

    private static void TestMdlConvertedBounds()
    {
        // The game's models store each bone's box relative to the bone, and their first global box includes the origin.
        var bytes = TestAssets.CreateMdl();
        var box = MdlFile.Read(bytes).BoundsOffset + 4 * 32;
        float[] values = [-.1f, -.2f, -.3f, 1f, .1f, .2f, .3f, 1f];
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(box + i * 4), values[i]);
        var model = MdlFile.Read(bytes);
        MdlRaceConverter.Convert(model, OneStep(
            new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, -5, 4) }));
        var output = MdlFile.Read(model.Write());
        Assert.Near(new Vector3(-.1f, -.2f, -.3f), Box(output.BoneBoundingBoxes.Single().Minimum));
        Assert.Near(new Vector3(.1f, .2f, .3f), Box(output.BoneBoundingBoxes.Single().Maximum));
        Assert.Near(new Vector3(0, -3, 0), Box(output.BoundingBox.Minimum));
        Assert.Near(new Vector3(3, 0, 7), Box(output.BoundingBox.Maximum));
        Assert.Near(new Vector3(3, -3, 7), Box(output.ModelBoundingBox.Minimum));
    }

    private static void TestMdlUnknownFaceData()
    {
        // In the game's faces the entries of the lower LODs mostly hold something other than their vertex's position.
        var bytes = TestAssets.CreateMdl(faceData: true, shape: true);
        var second = new byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(second, 2);
        BinaryPrimitives.WriteSingleLittleEndian(second.AsSpan(4), 2);
        BinaryPrimitives.WriteSingleLittleEndian(second.AsSpan(8), 3);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(bytes.AsSpan().IndexOf(second) + 8), 9);
        var model = MdlFile.Read(bytes);
        Assert.Near(new Vector3(2, 2, 9), model.FaceData[1].Position);
        MdlRaceConverter.Convert(model, OneStep(
            new Dictionary<string, Matrix4x4> { ["j_root"] = Matrix4x4.CreateTranslation(2, 3, 4) }));
        var output = MdlFile.Read(model.Write());
        Assert.Near(new Vector3(3, 5, 7), output.FaceData[0].Position);
        Assert.Near(new Vector3(2, 2, 9), output.FaceData[1].Position);
    }

    private static void TestMdlImpossibleCounts()
    {
        var bytes = TestAssets.CreateMdl();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(TestAssets.ModelHeader(bytes) + 48), 9_000_000);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => MdlFile.Read(bytes));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000_000);

        // No level of detail at all: there would be no mesh to describe.
        bytes = TestAssets.CreateMdl();
        bytes[64] = 0;
        bytes[TestAssets.ModelHeader(bytes) + 22] = 0;
        Assert.Throws<InvalidDataException>(() => MdlFile.Read(bytes));

        // A table whose count leaves out more strings than any model has.
        bytes = TestAssets.CreateMultiMeshMdl(["mt_a.mtrl"], attributes: Enumerable.Repeat("a", 20_000).ToArray());
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x44 + (int)BitConverter.ToUInt32(bytes, 4)), 3);
        Assert.Throws<InvalidDataException>(() => MdlFile.Read(bytes));
    }

    private static Vector3 Box(Vector4 corner) => new(corner.X, corner.Y, corner.Z);

    private static string[] ThreeMaterials() =>
        ["/mt_c0201e0100_top_a.mtrl", "/mt_c0201b0001_a.mtrl", "/mt_c0201e0100_top_b.mtrl"];

    private static void TestMeshGroupsDescribe()
    {
        var groups = MdlMeshGroups.Describe(TestAssets.CreateMultiMeshMdl(ThreeMaterials()));
        Assert.Equal(3, groups.Count);
        Assert.Equal("atr_test", groups[0].Attributes.Single());
        Assert.True(groups[1].Attributes.IsEmpty);
        Assert.True(!groups[0].IsSkin && groups[1].IsSkin && !groups[2].IsSkin);
        Assert.Equal(1, groups[2].Triangles);
        Assert.Equal("/mt_c0201e0100_top_b.mtrl", groups[2].Material);
    }

    private static void TestMeshRemoval()
    {
        var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials(), shapeMesh: 2);
        var original = MdlFile.Read(bytes);
        var parsed = MdlFile.Read(MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 3)));

        Assert.Equal(2, parsed.Meshes.Length);
        Assert.Equal(2, parsed.VertexDeclarations.Length);
        Assert.Equal("/mt_c0201e0100_top_a.mtrl", parsed.Materials[parsed.Meshes[0].MaterialIndex]);
        Assert.Equal("/mt_c0201e0100_top_b.mtrl", parsed.Materials[parsed.Meshes[1].MaterialIndex]);
        Assert.Equal(2, parsed.Submeshes.Length);
        Assert.Equal((ushort)1, parsed.Meshes[1].SubmeshIndex);
        Assert.Equal(1u, parsed.Submeshes[0].AttributeMask);
        Assert.Equal((ushort)2, parsed.Lods[0].MeshCount);
        Assert.Equal((ushort)2, parsed.Lods[0].WaterMeshIndex);
        Assert.Equal((ushort)2, parsed.Lods[0].ShadowMeshIndex);
        // The kept mesh's shape still points at its first index.
        Assert.Equal((ushort)1, parsed.Shapes[0].MeshCounts[0]);
        Assert.Equal(parsed.Meshes[1].StartIndex, parsed.ShapeMeshes[parsed.Shapes[0].MeshStarts[0]].MeshIndexOffset);
        // Vertex and index data are carried over byte for byte; only metadata changed.
        Assert.True(bytes.AsSpan(original.DataOffset).SequenceEqual(MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 3))
            .AsSpan(parsed.DataOffset)));
        Assert.Equal(2, MdlMeshGroups.Describe(MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 3))).Count);
    }

    private static void TestMeshRemovalDropsShape()
    {
        var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials(), shapeMesh: 2);
        var parsed = MdlFile.Read(MdlMeshGroups.Remove(bytes, new MeshRemoval([0, 2], 3)));
        Assert.Equal(1, parsed.Meshes.Length);
        Assert.Equal("/mt_c0201b0001_a.mtrl", parsed.Materials[parsed.Meshes[0].MaterialIndex]);
        Assert.Equal((ushort)0, parsed.Meshes[0].SubmeshIndex);
        Assert.Equal("shp_test", parsed.Shapes.Single().Name);
        Assert.Equal((ushort)0, parsed.Shapes[0].MeshCounts[0]);
        Assert.Equal(0, parsed.ShapeMeshes.Length);
    }

    private static void TestMeshRemovalDropsOrphanedStrings()
    {
        // Mesh 1 is the only user of the skin material, so its slot goes and its name must go too.
        var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials(), shapeMesh: 2);
        var original = MdlFile.Read(bytes);
        var output = MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 3));
        var parsed = MdlFile.Read(output);

        string[] referenced = ["j_root", "/mt_c0201e0100_top_a.mtrl", "/mt_c0201e0100_top_b.mtrl", "atr_test", "shp_test"];
        var strings = ResourceReferences.ReadMdlStrings(output);
        Assert.Equal(referenced.Length, strings.Count);
        Assert.True(strings.ToHashSet().SetEquals(referenced));
        Assert.True(parsed.Strings.SequenceEqual(strings));

        // Every offset table still names what it named before.
        Assert.True(parsed.Attributes.SequenceEqual(original.Attributes));
        Assert.True(parsed.Bones.SequenceEqual(original.Bones));
        Assert.True(parsed.Shapes.Select(s => s.Name).SequenceEqual(original.Shapes.Select(s => s.Name)));
        Assert.True(parsed.Materials.SequenceEqual(["/mt_c0201e0100_top_a.mtrl", "/mt_c0201e0100_top_b.mtrl"]));
        Assert.True(ResourceReferences.ReadMdlMaterials(output).SequenceEqual(parsed.Materials));
        Assert.Equal("/mt_c0201e0100_top_b.mtrl", parsed.Materials[parsed.Meshes[1].MaterialIndex]);
        Assert.Equal("atr_test", MdlMeshGroups.Describe(output)[0].Attributes.Single());
    }

    private static void TestMdlRenameWithUncountedShapeName()
    {
        // As in one hair mod: the shape's name sits behind the strings the table's count covers.
        var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials(), shapeMesh: 2, shapeNameUncounted: true);
        var original = MdlFile.Read(bytes);
        const string renamed = "/mt_c0201e0100_top_a_longer_name.mtrl";
        var output = ResourceReferences.Rewrite("model.mdl", bytes,
            new Dictionary<string, string> { [original.Materials[0]] = renamed });
        var parsed = MdlFile.Read(output);

        Assert.Equal(renamed, parsed.Materials[0]);
        Assert.True(parsed.Materials.Skip(1).SequenceEqual(original.Materials.Skip(1)));
        Assert.True(parsed.Attributes.SequenceEqual(original.Attributes));
        Assert.True(parsed.Bones.SequenceEqual(original.Bones));
        Assert.True(parsed.Shapes.Select(s => s.Name).SequenceEqual(original.Shapes.Select(s => s.Name)));
        Assert.True(bytes.AsSpan(original.DataOffset).SequenceEqual(output.AsSpan(parsed.DataOffset)));
        Assert.Equal("shp_test", parsed.Shapes.Single().Name);
        Assert.Equal("shp_test", MdlFile.Read(parsed.WriteRebuilt()).Shapes.Single().Name);
    }

    private static void TestMeshRemovalGuards()
    {
        var bytes = TestAssets.CreateMultiMeshMdl(ThreeMaterials());
        Assert.Throws<InvalidDataException>(() => MdlMeshGroups.Remove(bytes, new MeshRemoval([0, 1, 2], 3)));
        Assert.Throws<InvalidDataException>(() => MdlMeshGroups.Remove(bytes, new MeshRemoval([1], 4)));
        Assert.Throws<InvalidDataException>(() => MdlMeshGroups.Remove(bytes, new MeshRemoval([3], 3)));
        Assert.True(bytes.AsSpan().SequenceEqual(MdlFile.Read(bytes).Write()));
    }

    private static void MdlV5Rewrite()
    {
        var bytes = TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl");
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, MdlFile.Version5);
        Assert.Equal("/mt_c0201e0100_top_a.mtrl", ResourceReferences.ReadMdlMaterials(bytes).Single());
        var rewritten = ResourceReferences.RewriteMdlStrings(bytes,
            new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201e0300_glv_a.mtrl" });
        Assert.Equal(bytes.Length, rewritten.Length);
        Assert.Equal("/mt_c0201e0300_glv_a.mtrl", ResourceReferences.ReadMdlMaterials(rewritten).Single());
        // Length changes rebuild the string table: the new name takes the old one's place (v5 and v6).
        var longerV5 = ResourceReferences.RewriteMdlStrings(bytes,
            new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201e0300_top_glv_a.mtrl" });
        Assert.Equal("/mt_c0201e0300_top_glv_a.mtrl", ResourceReferences.ReadMdlMaterials(longerV5).Single());
        Assert.Equal(0, (longerV5.Length - bytes.Length) % 16);
        Assert.True(!Encoding.ASCII.GetString(longerV5).Contains("mt_c0201e0100_top_a"), "the old name is not left in a v5 model");

        var v6 = TestAssets.CreateMdl(faceData: true, material: "/mt_c0201e0100_top_a.mtrl");
        var longer = ResourceReferences.RewriteMdlStrings(v6,
            new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201e0300_dwn_glv_a.mtrl" });
        // The strict parser validates every section and buffer offset of the result.
        var parsed = MdlFile.Read(longer);
        Assert.Equal("/mt_c0201e0300_dwn_glv_a.mtrl", parsed.Materials.Single());
        Assert.Equal("j_root", parsed.Bones.Single());
        Assert.True(!parsed.Strings.Contains("/mt_c0201e0100_top_a.mtrl"), "the old name is not left in a v6 model");
        // A shorter name shrinks the table again, and the model still reads.
        var shorter = MdlFile.Read(ResourceReferences.RewriteMdlStrings(longer,
            new Dictionary<string, string> { ["/mt_c0201e0300_dwn_glv_a.mtrl"] = "/mt_a.mtrl" }));
        Assert.Equal("/mt_a.mtrl|j_root", $"{shorter.Materials.Single()}|{shorter.Bones.Single()}");
        Assert.True(shorter.Strings.All(n => !n.Contains("e0300")), "nothing of the longer name is left");
        // Names after the material in the table (a shape's) move with it.
        var shaped = TestAssets.CreateMdl(shape: true, material: "/mt_c0201e0100_top_a.mtrl");
        var shapeName = MdlFile.Read(shaped).Shapes.Single().Name;
        var reshaped = MdlFile.Read(ResourceReferences.RewriteMdlStrings(shaped,
            new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201e0300_dwn_glv_a.mtrl" }));
        Assert.Equal($"/mt_c0201e0300_dwn_glv_a.mtrl|{shapeName}", $"{reshaped.Materials.Single()}|{reshaped.Shapes.Single().Name}");
        var shift = longer.Length - v6.Length;
        Assert.True(longer.AsSpan(parsed.DataOffset).SequenceEqual(v6.AsSpan(MdlFile.Read(v6).DataOffset)),
            "vertex and index data are unchanged");
        Assert.Equal(MdlFile.Read(v6).DataOffset + shift, parsed.DataOffset);
    }
}
