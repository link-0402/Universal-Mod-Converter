using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using UniversalModConverter.Core;

/// <summary>Mesh group parts (submeshes): listing, removing one, and hiding removed ones for the preview.</summary>
internal static class MeshPartTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Mesh groups list their parts", DescribeParts),
        ("Removing a part hides only its triangles and moves nothing", RemovePart),
        ("The preview hides removed groups and parts in place", HideRemoved),
        ("A removed part stays hidden while a shape is on", ShapesStayHidden),
        ("A model whose LOD struct is a few bytes off the header still reads", HeaderBufferOffsetsWin),
        ("The preview hides a removed group that has no parts", HideGroupWithoutParts),
        ("Only parts the model has are counted", PartsStayInTheTable),
        ("Removing a mesh group takes its face data along, or is refused", FaceDataFollowsItsMeshes),
        ("The preview shows the model of the option the character uses", PreviewFollowsTheOption),
        ("A race conversion warns of a mesh that hangs on no bones", UnskinnedMeshIsWarnedOf),
    ];

    /// <summary>Where the mesh records start: after the model header and the three LOD records.</summary>
    private static int MeshRecord(byte[] mdl, int mesh) => ModelHeader(mdl) + 56 + 3 * 60 + mesh * 36;

    private static int ModelHeader(byte[] mdl)
    {
        var table = 0x44 + (int)BitConverter.ToUInt32(mdl, 4);
        return table + 8 + (int)BitConverter.ToUInt32(mdl, table + 4);
    }

    private static void HideGroupWithoutParts()
    {
        var input = TestAssets.CreateMultiMeshMdl(["/mt_a.mtrl", "/mt_b.mtrl"], shapeMesh: 1, partsPerMesh: 2);
        BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(MeshRecord(input, 1) + 12), 0);
        Assert.Equal(0, MdlMeshGroups.Describe(input)[1].Parts);
        var output = MdlMeshGroups.Hide(input, new MeshRemoval([1], 2));
        var indices = Indices(output);
        Assert.Equal(1, indices[6..12].Distinct().Count());
        Assert.True(indices[..6].SequenceEqual(Indices(input)[..6]), "The other group is untouched.");
        Assert.Equal(indices[6], MdlFile.Read(output).ShapeValues.Single().ReplacementVertexIndex);
    }

    /// <summary>A mesh naming parts past the end of the table has only those in it, in the count as in the list the window draws.</summary>
    private static void PartsStayInTheTable()
    {
        var input = Model();
        BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(MeshRecord(input, 1) + 10), 3);
        var group = MdlMeshGroups.Describe(input)[1];
        Assert.Equal(1, group.PartList.Length);
        Assert.Equal(1, group.Parts);
    }

    /// <summary>
    /// A face's table has an entry for every vertex, in order for the highest level of detail. The entries of a removed
    /// mesh go with it, or those behind it would belong to the wrong vertices.
    /// </summary>
    private static void FaceDataFollowsItsMeshes()
    {
        string[] materials = ["/mt_a.mtrl", "/mt_b.mtrl", "/mt_c.mtrl"];
        var input = WithFaceData(TestAssets.CreateMultiMeshMdl(materials), 3);
        Assert.Equal(3, MdlFile.Read(input).FaceData.Length);
        var output = MdlFile.Read(MdlMeshGroups.Remove(input, new MeshRemoval([1], 3)));
        Assert.Equal(new[] { 1f, 3f }, output.FaceData.Select(f => f.Position.X).ToArray());
        Assert.Equal(new[] { 0u, 2u }, output.FaceData.Select(f => f.Sign).ToArray());

        Assert.Throws<InvalidDataException>(() => MdlMeshGroups.Remove(WithFaceData(TestAssets.CreateMultiMeshMdl(materials), 2), new MeshRemoval([1], 3)));

        // Two levels of detail with two meshes each: which entries are the lower one's meshes' is not known.
        var lods = WithFaceData(TestAssets.CreateMultiMeshMdl(["/mt_a.mtrl", "/mt_b.mtrl", "/mt_c.mtrl", "/mt_d.mtrl"]), 4);
        var header = ModelHeader(lods);
        lods[64] = 2;
        lods[header + 22] = 2;
        foreach (var at in new[] { 16, 28, 40, 52 }) lods.AsSpan(at, 4).CopyTo(lods.AsSpan(at + 4));
        lods.AsSpan(header + 56, 60).CopyTo(lods.AsSpan(header + 56 + 60));
        BinaryPrimitives.WriteUInt16LittleEndian(lods.AsSpan(header + 56 + 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(lods.AsSpan(header + 56 + 60), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(lods.AsSpan(header + 56 + 60 + 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(lods.AsSpan(MeshRecord(lods, 3) + 8), 1);
        Assert.True(Assert.Throws<InvalidDataException>(() => MdlMeshGroups.Remove(lods, new MeshRemoval([1], 2))).Message.Contains("lower levels"),
            "the message says why");
        // Group 0 has no counterpart there, so its entry can go.
        Assert.Equal(new[] { 2f, 3f, 4f },
            MdlFile.Read(MdlMeshGroups.Remove(lods, new MeshRemoval([0], 2))).FaceData.Select(f => f.Position.X).ToArray());
    }

    /// <summary>The model with a face-data table of <paramref name="count"/> entries: positions (i + 1, 2, 3), signs i.</summary>
    private static byte[] WithFaceData(byte[] mdl, int count)
    {
        // The table sits before the padding count and its bytes, which end where the boxes start.
        var end = MdlFile.Read(mdl).BoundsOffset;
        var padding = 7;
        while (mdl[end - 1 - padding] != padding) padding--;
        var table = new byte[count * 16];
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(table.AsSpan(i * 16), i + 1);
            BinaryPrimitives.WriteSingleLittleEndian(table.AsSpan(i * 16 + 4), 2);
            BinaryPrimitives.WriteSingleLittleEndian(table.AsSpan(i * 16 + 8), 3);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(i * 16 + 12), (uint)i);
        }
        byte[] result = [.. mdl[..(end - 1 - padding)], .. table, .. mdl[(end - 1 - padding)..]];
        var header = ModelHeader(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(header + 48), (uint)count);
        // The runtime size, and where the buffers are in the file header and the LOD record.
        foreach (var at in new[] { 8, 16, 28, header + 56 + 52, header + 56 + 56 })
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at), BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(at)) + (uint)table.Length);
        return result;
    }

    /// <summary>
    /// Two options with a model each for one path: the character shows the selected one's, whichever comes first, and
    /// where none is loaded the first stands in and is named. A path only one model has needs no choice.
    /// </summary>
    private static void PreviewFollowsTheOption()
    {
        const string body = "chara/equipment/e0100/model/c0101e0100_top.mdl", other = "chara/equipment/e0100/model/c0201e0100_top.mdl";
        static GearOutputModel Of(string name, params string[] paths) => new($"{name}.mdl", ["target"], [name], 101, [], null, $@"G:\Mods\A\{name}.mdl", [.. paths]);
        GearOutputModel shorter = Of("Short", body), longer = Of("Long", body, other), copy = new("copy.mdl", ["target"], ["Copy"], 101, [], null);

        var shown = PreviewModels.Choose([shorter, longer, copy], new Dictionary<string, string> { [body] = "g:/mods/a/LONG.mdl" });
        Assert.Equal("Long", shown.ByPath[body].Options.Single());
        Assert.Equal("Long", shown.ByPath[other].Options.Single());
        Assert.Equal("Long", string.Join(",", shown.Selected.Select(m => m.Options.Single())));
        Assert.Equal(0, shown.Guessed.Count);

        shown = PreviewModels.Choose([shorter, longer], new Dictionary<string, string> { [body] = @"G:\Mods\A\Short.mdl" });
        Assert.Equal("Short", shown.ByPath[body].Options.Single());
        Assert.Equal("Long", shown.ByPath[other].Options.Single());

        shown = PreviewModels.Choose([shorter, longer], new Dictionary<string, string> { [body] = body });
        Assert.Equal("Short", string.Join(",", shown.Guessed.Select(m => m.Options.Single())));
        Assert.Equal(0, shown.Selected.Count);
        Assert.Equal(2, shown.ByPath.Count);
    }

    private sealed class PbdOnly : IGameFileProvider
    {
        public byte[]? ReadFile(string gamePath)
            => gamePath.EndsWith("human.pbd", StringComparison.OrdinalIgnoreCase)
                ? TestAssets.CreatePbd(1401, "j_root", Matrix4x4.CreateTranslation(0, 1, 0))
                : null;
    }

    private static void UnskinnedMeshIsWarnedOf()
    {
        var directory = Path.Combine(Path.GetTempPath(), "umc-unskinned-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "meta.json"), """
                {"FileVersion":4,"Name":"Hat","DefaultData":{"Files":{"chara/equipment/e0350/model/c0101e0350_met.mdl":"hat.mdl"}}}
                """);
            foreach (var (table, warned) in new[] { (255, true), (0, false) })
            {
                var mdl = TestAssets.CreateMultiMeshMdl(["/mt_c0101e0350_met_a.mtrl", "/mt_c0101e0350_met_b.mtrl"]);
                BinaryPrimitives.WriteUInt16LittleEndian(mdl.AsSpan(MeshRecord(mdl, 1) + 14), (ushort)table);
                File.WriteAllBytes(Path.Combine(directory, "hat.mdl"), mdl);
                var item = new GearItem(GearSlot.Head, 350, 1);
                var plan = new GearConversionPlanner(new PbdOnly()).Plan(directory,
                    new GearConversionRequest(item, item, ConversionOutputMode.NewMod) { Race = new GearRaceChange(101, 1401) });
                Assert.True(plan.Changes.Any(c => c.To.Contains("reshaped")), string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
                Assert.Equal(warned, plan.Diagnostics.Any(d => d.Code == "race_mesh_unskinned" && d.Message.Contains("1 mesh hangs")));
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    /// <summary>
    /// The header's buffer offsets match the file; some exporters leave the LOD struct's copies a
    /// few bytes off, and the game ignores them. Reading such a model must not refuse it.
    /// </summary>
    private static void HeaderBufferOffsetsWin()
    {
        var bytes = TestAssets.CreateMdl();
        var model = MdlFile.Read(bytes);
        var vertex = model.Lods[0].VertexDataOffset;
        var index = model.Lods[0].IndexDataOffset;
        var pair = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(pair, vertex);
        BinaryPrimitives.WriteUInt32LittleEndian(pair.AsSpan(4), index);
        var at = bytes.AsSpan().IndexOf(pair);
        Assert.True(at >= 0, "the LOD struct holds the buffer locations");
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 4), index + 12);

        var read = MdlFile.Read(bytes);   // was refused: the index buffer ran past the end of the file
        Assert.Equal(index, read.Lods[0].IndexDataOffset);
        Assert.Equal(vertex, read.Lods[0].VertexDataOffset);
    }

    /// <summary>
    /// A shape replaces index-buffer entries with vertices of its own. Aimed at a removed part,
    /// it is pointed at the part's collapsed vertex, so the part cannot come back with the shape.
    /// The test model's one shape value replaces the first entry of group 1, which its part 0 holds.
    /// </summary>
    private static void ShapesStayHidden()
    {
        var input = TestAssets.CreateMultiMeshMdl(["/mt_a.mtrl", "/mt_b.mtrl"], shapeMesh: 1, partsPerMesh: 2);
        Assert.Equal((ushort)1, MdlFile.Read(input).ShapeValues.Single().ReplacementVertexIndex);

        var other = MdlMeshGroups.Remove(input, new MeshRemoval([], 2, [new MeshPartRef(1, 1)]));
        Assert.Equal((ushort)1, MdlFile.Read(other).ShapeValues.Single().ReplacementVertexIndex);

        foreach (var output in new[]
                 {
                     MdlMeshGroups.Remove(input, new MeshRemoval([], 2, [new MeshPartRef(1, 0)])),
                     MdlMeshGroups.Hide(input, new MeshRemoval([], 2, [new MeshPartRef(1, 0)])),
                 })
        {
            Assert.Equal(input.Length, output.Length);
            Assert.Equal(Indices(output)[6], MdlFile.Read(output).ShapeValues.Single().ReplacementVertexIndex);
        }
    }

    private static byte[] Model() => TestAssets.CreateMultiMeshMdl(["/mt_a.mtrl", "/mt_b.mtrl"], partsPerMesh: 2);

    private static void DescribeParts()
    {
        var groups = MdlMeshGroups.Describe(Model());
        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].PartList.Length);
        Assert.Equal(1, groups[0].PartList[1].Triangles);
        Assert.Equal("atr_test", groups[0].PartList[0].Attributes.Single());
        Assert.True(groups[0].PartList[1].Attributes.IsEmpty, "Only the first part carries the attribute.");
    }

    private static void RemovePart()
    {
        var input = Model();
        var output = MdlMeshGroups.Remove(input, new MeshRemoval([], 2, [new MeshPartRef(0, 1)]));
        Assert.Equal(input.Length, output.Length);

        var before = Indices(input);
        var after = Indices(output);
        // Submesh 1 (group 0, part 1) is indices 3..5: all the same now, a zero-area triangle.
        Assert.True(after[3] == after[4] && after[4] == after[5], "The removed part is degenerate.");
        Assert.True(before[3..6].Distinct().Count() == 3, "The test model starts with a real triangle there.");
        Assert.True(before[..3].SequenceEqual(after[..3]) && before[6..].SequenceEqual(after[6..]), "Other parts are untouched.");
        Assert.Equal(2, MdlFile.Read(output).Meshes.Length);
    }

    private static void HideRemoved()
    {
        var input = Model();
        var output = MdlMeshGroups.Hide(input, new MeshRemoval([1], 2, [new MeshPartRef(0, 0)]));
        Assert.Equal(input.Length, output.Length);
        Assert.Equal(2, MdlFile.Read(output).Meshes.Length);
        var indices = Indices(output);
        for (var submesh = 0; submesh < 4; submesh++)
        {
            var degenerate = indices[(submesh * 3)..(submesh * 3 + 3)].Distinct().Count() == 1;
            // Part 0 of group 0 and all of group 1 are hidden; group 0's part 1 (submesh 1) stays.
            Assert.True(degenerate == (submesh != 1), $"Submesh {submesh} {(degenerate ? "is" : "is not")} hidden.");
        }
    }

    private static ushort[] Indices(byte[] data)
    {
        var model = MdlFile.Read(data);
        var lod = model.Lods[0];
        var count = (int)model.Submeshes.Sum(s => s.IndexCount);
        var result = new ushort[count];
        for (var i = 0; i < count; i++)
            result[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)lod.IndexDataOffset + i * 2));
        return result;
    }
}
