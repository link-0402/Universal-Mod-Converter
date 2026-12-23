using System.Collections.Immutable;
using System.Text;
using UniversalModConverter.Core;
using static TestAssets;

/// <summary>Material-root rules for hair, face, tail and Viera ear conversion.</summary>
internal static class CustomizationRuleTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Shared material roots (hair 101-200, Hrothgar t0001)", SharedRoots),
        ("Midlander hair to another race's same ID keeps the shared material name", MidlanderHairSameId),
        ("Hair material names resolve the way the game resolves them", GameHairMaterialNames),
        ("A hair material named after another hair keeps loading across material roots", ForeignHairNames),
        ("A material in another hair's folder stays that hair's", OtherHairsMaterials),
        ("A file another item loads too is told from the converted item's own", SharedFileUses),
        ("A path only some options supply is told from one that always loads", OptionalPaths),
        ("Hair physics bones name their skeleton", HairSkeletonsFromBones),
        ("A hair skeleton's files move to another race's folder", HairSkeletonRaceFolder),
        ("Hrothgar tail materials use t0001 and five variant folders", HrothgarMaterialPaths),
        ("A material named by complete game path is used as it is", CompleteMaterialPaths),
        ("Hrothgar tail to other race tail", HrothgarToOtherTail),
        ("Other race tail to Hrothgar tail", OtherToHrothgarTail),
        ("Hrothgar tail to Hrothgar tail keeps shared materials", HrothgarToHrothgarTail),
        ("A Hrothgar tail material already named for its tail keeps the shared root's name", TaggedHrothgarTail),
        ("A second clan's face keeps its own switches and the skeleton of the face it loads", ClanFaceMetadata),
        ("Face, tail and ear materials are named as the game reads them", GameMaterialIdentity),
        ("Face and ear materials have no variant folder", FaceAndEarFolders),
        ("Au Ra tails own a Xaela material root at ID + 100", AuRaXaelaRoots),
        ("Au Ra tail to Au Ra tail moves the model and one clan's materials", AuRaToAuRaTail),
        ("Au Ra tail to other race takes the chosen clan's material", AuRaToOtherTail),
        ("Other race tail to Au Ra tail gives Xaela a material root", OtherToAuRaTail),
        ("Detection lists each clan's tail of its own", AuRaXaelaDetection),
        ("A face's neck morphs move with its neck", NeckMorphsDeform),
        ("A face's neck is fitted to the target race's seam", NeckFitsTargetSeam),
        ("A neck that cannot be fitted says why and is only deformed", NeckNotFitted),
        ("A garbled neck table is left alone and the race's seam found near the vertices", GarbledNeckMorphs),
        ("Customization detection skips roots that only hold borrowed textures", CustomizationBorrowedTextures),
        ("Customization detection skips a shared material root a model loads", CustomizationSharedMaterialRoot),
        ("Skin textures are a root of their own and fan out to other races", SkinTextureRoots),
        ("Race codes are described by name", RaceNaming),
        ("Customization descriptors restrict races", TestCustomizationDescriptors),
        ("Canonical customization path rewriting", TestCustomizationPaths),
        ("Customization targets exclude Lalafell and cross-gender faces", TestCustomizationTargets),
    ];

    private static RacialDeformationPlan Translate(float x, float y, float z) => new(
        [new RacialDeformationStep(201, false, new Dictionary<string, System.Numerics.Matrix4x4>
            { ["j_kubi"] = System.Numerics.Matrix4x4.CreateTranslation(x, y, z) }.ToImmutableDictionary())], []);

    private static NeckSeamPoint SeamPoint(float x, float y, float z, System.Numerics.Vector3 normal)
        => new(new(x, y, z), normal);

    private static void NeckMorphsDeform()
    {
        var model = MdlFile.Read(TestAssets.CreateMdl(boneName: "j_kubi", neckMorph: true));
        MdlRaceConverter.Convert(model, Translate(2, 3, 4));
        var parsed = MdlFile.Read(model.Write());
        Assert.Near(new(3, 5, 7), parsed.NeckMorphs.Single().Position);
        Assert.Equal(0xFFu, parsed.NeckMorphs.Single().Unknown);
    }

    private static void NeckFitsTargetSeam()
    {
        var model = MdlFile.Read(TestAssets.CreateMdl(boneName: "j_kubi", neckMorph: true));
        var normal = System.Numerics.Vector3.Normalize(new(0, 0.6f, 0.8f));
        // The deformation puts the seam at (3, 5, 7); the target race's bodies meet it 1 cm higher.
        var target = SeamPoint(3, 5.01f, 7, normal);
        var report = MdlRaceConverter.Convert(model, Translate(2, 3, 4),
            new NeckFit([SeamPoint(1, 2, 3, System.Numerics.Vector3.UnitZ)], [target]));
        Assert.Equal(null, report.NeckProblem);
        Assert.True(MathF.Abs(report.NeckMoved - 0.01f) < 1e-4f, $"moved {report.NeckMoved}");
        var output = model.Write();
        var parsed = MdlFile.Read(output);
        Assert.Near(target.Position, TestAssets.ReadVector(output, parsed.DataOffset));
        Assert.Near(normal, TestAssets.ReadVector(output, parsed.DataOffset + 20));
        Assert.Near(target.Position, parsed.NeckMorphs.Single().Position);
        Assert.Near(normal, parsed.NeckMorphs.Single().Normal);
        Assert.Near(target.Position, new System.Numerics.Vector3(parsed.BoundingBox.Maximum.X, parsed.BoundingBox.Maximum.Y, parsed.BoundingBox.Maximum.Z));
    }

    private static void GarbledNeckMorphs()
    {
        // The model's own neck table lists a seam nowhere near its vertices; its race's seam lists
        // the vertex 2 mm from where a sculptor left it.
        var model = MdlFile.Read(TestAssets.CreateMdl(boneName: "j_kubi", neckMorph: true, garbledNeckMorph: true));
        var normal = System.Numerics.Vector3.Normalize(new(0, 0.6f, 0.8f));
        var target = SeamPoint(3, 5.01f, 7, normal);
        var report = MdlRaceConverter.Convert(model, Translate(2, 3, 4),
            new NeckFit([SeamPoint(1.002f, 2, 3, System.Numerics.Vector3.UnitZ)], [target]));
        Assert.Equal(null, report.NeckProblem);
        var output = model.Write();
        var parsed = MdlFile.Read(output);
        Assert.Near(target.Position, TestAssets.ReadVector(output, parsed.DataOffset));
        Assert.Near(new(9, 9, 9), parsed.NeckMorphs.Single().Position);
    }

    private static void NeckNotFitted()
    {
        var model = MdlFile.Read(TestAssets.CreateMdl(boneName: "j_kubi", neckMorph: true));
        var report = MdlRaceConverter.Convert(model, Translate(2, 3, 4), new NeckFit([],
            [SeamPoint(3, 5, 7, System.Numerics.Vector3.UnitZ), SeamPoint(4, 5, 7, System.Numerics.Vector3.UnitX)]));
        Assert.True(report.NeckProblem?.Contains("1 vertices and the target race's 2") == true, report.NeckProblem ?? "no problem");
        var output = model.Write();
        Assert.Near(new(3, 5, 7), TestAssets.ReadVector(output, MdlFile.Read(output).DataOffset));
        Assert.Near(new(3, 5, 7), MdlFile.Read(output).NeckMorphs.Single().Position);
    }

    private static CustomizationPathEndpoint Hair(ushort race, ushort id) => new(AssetKind.Hair, race, id);
    private static CustomizationPathEndpoint Tail(ushort race, ushort id) => new(AssetKind.Tail, race, id);

    private static void SharedRoots()
    {
        Assert.True(CustomizationPaths.IsSharedMaterialRoot(Hair(101, 120)));
        Assert.True(CustomizationPaths.IsSharedMaterialRoot(Hair(201, 101)));
        Assert.True(!CustomizationPaths.IsSharedMaterialRoot(Hair(101, 201)), "hair above 200 is per race");
        Assert.True(!CustomizationPaths.IsSharedMaterialRoot(Hair(501, 120)), "only the Midlander root is shared");
        Assert.True(!CustomizationPaths.IsSharedMaterialRoot(Hair(701, 105)), "Miqo'te 101-115 roots are their own");
        Assert.True(CustomizationPaths.IsSharedMaterialRoot(Tail(1501, 1)));
        Assert.True(!CustomizationPaths.IsSharedMaterialRoot(Tail(1501, 3)));
        Assert.True(!CustomizationPaths.IsSharedMaterialRoot(Tail(801, 1)));
        Assert.Equal(Tail(1601, 1), CustomizationPaths.GetMaterialEndpoint(Tail(1601, 4)));
        Assert.Equal(Hair(101, 130), CustomizationPaths.GetMaterialEndpoint(Hair(501, 130)));
    }

    /// <summary>
    /// Midlander male hair 111 to Viera male hair 111: both load their materials from the
    /// c0101 h0111 root, and the game finds the folder from the c0101h0111 the material's name
    /// starts with. The owner suffix the conversion adds must not turn that into c1701h0111,
    /// a folder nothing is in (the hair would load no material and not be drawn).
    /// </summary>
    private static void MidlanderHairSameId()
    {
        var source = Hair(101, 111);
        var viera = Hair(1701, 111);
        Assert.Equal("chara/human/c0101/obj/hair/h0111/material/v0001/mt_c0101h0111_c1701_hir_b.mtrl",
            CustomizationPaths.Rewrite("chara/human/c0101/obj/hair/h0111/material/v0001/mt_c0101h0111_hir_b.mtrl", source, viera));
        Assert.Equal("chara/human/c0101/obj/hair/h0111/material/v0001/mt_c0101h0111_c1701_hir_b.mtrl",
            CustomizationPaths.RewriteOwnedReference("chara/human/c0101/obj/hair/h0111/material/v0001/mt_c0101h0111_hir_b.mtrl", source, viera));
        Assert.Equal("/mt_c0101h0111_c1701_hir_scalp.mtrl",
            CustomizationPaths.RewriteOwnedReference("/mt_c0101h0111_hir_scalp.mtrl", source, viera));
        Assert.Equal("/mt_c0101h0111_c0301_hir_a.mtrl",
            CustomizationPaths.RewriteOwnedReference("/mt_c0101h0111_hir_a.mtrl", source, Hair(301, 111)));
        // Another ID was never affected.
        Assert.Equal("/mt_c0101h0109_c1701_hir_scalp.mtrl",
            CustomizationPaths.RewriteOwnedReference("/mt_c0101h0111_hir_scalp.mtrl", source, Hair(1701, 109)));
        // The model's own textures still move to the target's root.
        Assert.Equal("chara/human/c1701/obj/hair/h0111/texture/c1701h0111_hir_b_mask.tex",
            CustomizationPaths.Rewrite("chara/human/c0101/obj/hair/h0111/texture/c0101h0111_hir_b_mask.tex", source, viera));
    }

    /// <summary>
    /// What the game's own material resolver returned for hair (Human.ResolveMtrlPath, 2026-10-17):
    /// on the shared Midlander root it writes that root's race over the name's, and keeps the
    /// name's ID; a hair with a root of its own loads the name as it is.
    /// </summary>
    private static void GameHairMaterialNames()
    {
        Assert.Equal("chara/human/c0101/obj/hair/h0111/material/v0001/mt_c0101h0111_c1701_hir_a.mtrl",
            CustomizationPaths.MaterialPath(Hair(1701, 111), "/mt_c1701h0111_c1701_hir_a.mtrl"));
        Assert.Equal("chara/human/c0101/obj/hair/h0111/material/v0001/mt_c0101h0111_c1701_hir_a.mtrl",
            CustomizationPaths.MaterialPath(Hair(1701, 111), "/mt_c0101h0111_c1701_hir_a.mtrl"));
        Assert.Equal("chara/human/c0101/obj/hair/h0109/material/v0001/mt_c0101h0111_c1701_hir_a.mtrl",
            CustomizationPaths.MaterialPath(Hair(1701, 109), "/mt_c1701h0111_c1701_hir_a.mtrl"));
        Assert.Equal("chara/human/c0201/obj/hair/h0120/material/v0001/mt_c0201h0120_hir_a.mtrl",
            CustomizationPaths.MaterialPath(Hair(801, 120), "/mt_c0801h0120_hir_a.mtrl"));
        // Roots of their own: Miqo'te 101-115, Hrothgar, and every ID above 200.
        Assert.Equal("chara/human/c0701/obj/hair/h0111/material/v0001/mt_c0101h0111_c1701_hir_a.mtrl",
            CustomizationPaths.MaterialPath(Hair(701, 111), "/mt_c0101h0111_c1701_hir_a.mtrl"));
        Assert.Equal("chara/human/c1501/obj/hair/h0111/material/v0001/mt_c0101h0111_hir_a.mtrl",
            CustomizationPaths.MaterialPath(Hair(1501, 111), "/mt_c0101h0111_hir_a.mtrl"));
        Assert.Equal("chara/human/c1701/obj/hair/h0201/material/v0001/mt_c0101h0201_hir_a.mtrl",
            CustomizationPaths.MaterialPath(Hair(1701, 201), "/mt_c0101h0201_hir_a.mtrl"));
    }

    /// <summary>
    /// Whatever hair a material is named after, the converted model asks for the file's new key. A
    /// shared root writes its own race over the name, a root of its own takes the name as it is, so
    /// converting from one to the other the name has to change with it.
    /// </summary>
    private static void ForeignHairNames()
    {
        static void Converts(CustomizationPathEndpoint source, CustomizationPathEndpoint target, string name, string expected)
        {
            var key = CustomizationPaths.Rewrite(CustomizationPaths.MaterialPath(source, name), source, target);
            var renamed = CustomizationPaths.RewriteOwnedReference(name, source, target);
            Assert.Equal(key, CustomizationPaths.MaterialPath(target, renamed));
            Assert.Equal(expected, renamed);
        }

        // Named after another hair: from a root of its own to a shared one, and back.
        Converts(Hair(801, 5), Hair(1801, 120), "/mt_c0801h0010_hir_a.mtrl", "/mt_c0201h0010_hir_a.mtrl");
        Converts(Hair(801, 5), Hair(101, 120), "/mt_c0801h0010_hir_a.mtrl", "/mt_c0101h0010_hir_a.mtrl");
        Converts(Hair(201, 103), Hair(201, 5), "/mt_c0101h0001_hir_a.mtrl", "/mt_c0201h0001_hir_a.mtrl");
        // The other gender's shared root writes another race.
        Converts(Hair(201, 103), Hair(101, 120), "/mt_c0101h0001_hir_a.mtrl", "/mt_c0101h0001_hir_a.mtrl");
        Converts(Hair(201, 103), Hair(101, 120), "/mt_c0801h0001_hir_a.mtrl", "/mt_c0101h0001_hir_a.mtrl");
        // Named after another race's own ID, or marked as another race's.
        Converts(Hair(801, 120), Hair(801, 5), "/mt_c1801h0120_hir_a.mtrl", "/mt_c0801h0005_c0801_hir_a.mtrl");
        Converts(Hair(801, 120), Hair(1801, 7), "/mt_c0801h0120_c0601_hir_a.mtrl", "/mt_c0201h0120_c0601_hir_a.mtrl");
        Converts(Hair(801, 5), Hair(801, 7), "/mt_c0801h0005_c0601_hir_a.mtrl", "/mt_c0801h0005_c0601_hir_a.mtrl");

        // Right already, and left alone: both roots take the name as it is, or read it the same way.
        Converts(Hair(801, 5), Hair(801, 7), "/mt_c0801h0010_hir_a.mtrl", "/mt_c0801h0010_hir_a.mtrl");
        Converts(Hair(201, 103), Hair(801, 120), "/mt_c0101h0001_hir_a.mtrl", "/mt_c0101h0001_hir_a.mtrl");
        // The source's own names get the target's, as ever.
        Converts(Hair(801, 5), Hair(1801, 120), "/mt_c0801h0005_hir_a.mtrl", "/mt_c0201h0120_c1801_hir_a.mtrl");
        Converts(Hair(801, 120), Hair(801, 5), "/mt_c0201h0120_c0801_hir_a.mtrl", "/mt_c0801h0005_c0801_hir_a.mtrl");
        // A skin material is not the hair's to name.
        Assert.Equal("/mt_c0801b0001_a.mtrl", CustomizationPaths.RewriteOwnedReference("/mt_c0801b0001_a.mtrl", Hair(801, 5), Hair(1801, 120)));
    }

    private static void OtherHairsMaterials()
    {
        // Two hairs with one model: hair 6 finds the material under the name of hair 5, in its own folder.
        const string other = "chara/human/c0801/obj/hair/h0006/material/v0001/mt_c0801h0005_hir_a.mtrl";
        Assert.Equal(other, CustomizationPaths.Rewrite(other, Hair(801, 5), Hair(801, 7)));
        Assert.Equal(other, CustomizationPaths.RewriteOwnedReference(other, Hair(801, 5), Hair(1801, 120)));
        // A local file that names no folder of the game's still follows.
        Assert.Equal(@"custom\mt_c0801h0007_c0801_hir_a.mtrl",
            CustomizationPaths.Rewrite(@"custom\mt_c0801h0005_hir_a.mtrl", Hair(801, 5), Hair(801, 7)));
    }

    private static ModFileUses Uses(string root, string meta, out PenumbraMod mod)
        => new(mod = PenumbraMod.FromJson(System.Text.Json.Nodes.JsonNode.Parse(meta)!.AsObject()), new ModFolder(root));

    private static void SharedFileUses()
    {
        var root = Path.GetTempPath();
        const string one = "chara/human/c1401/obj/tail/t0001/model/c1401t0001_til.mdl";
        const string two = "chara/human/c1401/obj/tail/t0002/model/c1401t0002_til.mdl";
        var uses = Uses(root, $$"""
            {"FileVersion":4,"Name":"Tails","DefaultData":{"Files":{"{{one}}":"tail.mdl","chara/x.mdl":"..\\outside.mdl"} },
             "Groups":[{"Name":"More","Type":"Multi","Options":[{"Name":"Two","Files":{"{{two}}":"Tail.mdl"} },{"Name":"Own","Files":{"{{one}}":"own.mdl"} }]}]}
            """, out _);
        bool Moves(string key) => CustomizationPaths.Moves(key, Tail(1401, 1), Tail(801, 2));
        var shared = Path.Combine(root, "tail.mdl");
        // Tail 2, in another option and however the file is written, keeps loading the model.
        Assert.Equal("Default", uses.Loading(shared, Moves).Single().Label);
        Assert.Equal("More / Two", uses.Loading(shared, key => !Moves(key)).Single().Label);
        // The option's own model is only the converted tail's.
        Assert.Equal(1, uses.Loading(Path.Combine(root, "own.mdl"), Moves).Count);
        Assert.Equal(0, uses.Loading(Path.Combine(root, "own.mdl"), key => !Moves(key)).Count);
        Assert.Equal(0, uses.Loading(Path.Combine(root, "nothing.mdl"), _ => true).Count);
    }

    private static void OptionalPaths()
    {
        const string material = "chara/human/c0801/obj/hair/h0005/material/v0001/mt_c0801h0005_hir_a.mtrl";
        const string swapped = "chara/human/c0801/obj/hair/h0005/material/v0001/mt_c0801h0005_acc_b.mtrl";
        var uses = Uses(Path.GetTempPath(), $$"""
            {"FileVersion":4,"Name":"Hair","DefaultData":{"Files":{"chara/always.mtrl":"d.mtrl"} },"Groups":[
             {"Name":"Colour","Type":"Single","Options":[{"Name":"Vanilla"},
               {"Name":"Custom","Files":{"{{material}}":"a.mtrl","chara/always.mtrl":"e.mtrl"},"FileSwaps":{"{{swapped}}":"chara/b.mtrl"} }]},
             {"Name":"Style","Type":"Single","Options":[{"Name":"A","Files":{"chara/any.mtrl":"f.mtrl"} },{"Name":"B","Files":{"chara/any.mtrl":"g.mtrl"} }]}]}
            """, out var mod);
        var custom = mod.Groups[0].Containers[1];
        foreach (var path in new[] { material, swapped, material.ToUpperInvariant() })
        {
            // A model in Default needs it with the option off as well; one in the option itself has it.
            Assert.True(uses.OnlySometimes(path, [mod.Default]), path);
            Assert.True(uses.OnlySometimes(path, [custom, mod.Groups[1].Containers[0]]), path);
            Assert.True(!uses.OnlySometimes(path, [custom]), path);
            Assert.True(!uses.InEveryChoice(path), path);
        }
        Assert.True(!uses.OnlySometimes("chara/always.mtrl", mod.Containers), "Default always supplies it");
        Assert.True(!uses.OnlySometimes("chara/none.mtrl", mod.Containers), "nothing supplies it");
        Assert.True(uses.InEveryChoice("chara/any.mtrl"), "one of the options is always chosen");
    }

    private static void HairSkeletonsFromBones()
    {
        Assert.True(CustomizationPaths.HairSkeletons(["j_kao", "j_ex_h0108_ke_b", "J_EX_H0108_KE_L", "j_ex_h0112_ke_f",
                "j_ex_met_a", "/mt_c0101h0111_hir_a.mtrl"])
            .SequenceEqual(new ushort[] { 108, 112 }));
        Assert.Equal(0, CustomizationPaths.HairSkeletons(["j_kao", "j_kubi", "j_sebo_c"]).Count);
    }

    private static void HairSkeletonRaceFolder()
    {
        Assert.Equal("chara/human/c0201/skeleton/hair/h5196/skl_c0201h5196.sklb",
            CustomizationPaths.HairSkeletonPathFor("chara/human/c0801/skeleton/hair/h5196/skl_c0801h5196.sklb", 5196, 801, 201));
        Assert.Equal("chara/human/c1401/skeleton/hair/h5196/phy_c1401h5196.phyb",
            CustomizationPaths.HairSkeletonPathFor("Chara/Human/C0801/Skeleton/Hair/H5196/phy_c0801h5196.phyb", 5196, 801, 1401));
        Assert.Equal(null, CustomizationPaths.HairSkeletonPathFor("chara/human/c0801/skeleton/hair/h0189/skl_c0801h0189.sklb", 5196, 801, 201));
        Assert.Equal(null, CustomizationPaths.HairSkeletonPathFor("chara/human/c0101/skeleton/hair/h5196/skl_c0101h5196.sklb", 5196, 801, 201));
        Assert.Equal(null, CustomizationPaths.HairSkeletonPathFor("chara/human/c0801/obj/hair/h0189/model/c0801h0189_hir.mdl", 5196, 801, 201));
    }

    private static void HrothgarMaterialPaths()
    {
        var paths = CustomizationPaths.MaterialPaths(Tail(1501, 3), "/mt_c1501t0001_til_a.mtrl");
        Assert.Equal(5, paths.Length);
        Assert.Equal("chara/human/c1501/obj/tail/t0001/material/v0003/mt_c1501t0001_til_a.mtrl", paths[2]);
        Assert.Equal("chara/human/c0801/obj/tail/t0002/material/v0001/mt_c0801t0002_a.mtrl",
            CustomizationPaths.MaterialPath(Tail(801, 2), "/mt_c0801t0002_a.mtrl"));
    }

    /// <summary>
    /// A model can name its material by complete game path instead of a short /mt_….mtrl name.
    /// No folder is added to such a path, whichever kind of customization loads it.
    /// </summary>
    private static void CompleteMaterialPaths()
    {
        const string midlander = "chara/human/c0201/obj/hair/h0144/material/v0001/mt_c0201h0144_hir_b.mtrl";
        Assert.Equal(midlander, CustomizationPaths.MaterialPath(Hair(801, 144), midlander));
        Assert.Equal(midlander, CustomizationPaths.MaterialPath(Hair(801, 144), "/" + midlander));
        Assert.Equal(midlander, CustomizationPaths.MaterialPath(Hair(801, 144), midlander.Replace('/', '\\')));
        // The short name still resolves through the shared root.
        Assert.Equal(midlander, CustomizationPaths.MaterialPath(Hair(801, 144), "/mt_c0201h0144_hir_b.mtrl"));

        const string face = "chara/human/c0801/obj/face/f0002/material/mt_c0801f0002_fac_a.mtrl";
        Assert.Equal(face, CustomizationPaths.MaterialPath(new(AssetKind.Face, 801, 2), face));
        const string ear = "chara/human/c1801/obj/zear/z0003/material/mt_c1801z0003_a.mtrl";
        Assert.Equal(ear, CustomizationPaths.MaterialPath(new(AssetKind.VieraEar, 1801, 3), ear));

        // A Hrothgar tail may load any variant folder; the one the model names comes first.
        var hrothgar = CustomizationPaths.MaterialPaths(Tail(1501, 3),
            "chara/human/c1501/obj/tail/t0001/material/v0002/mt_c1501t0001_til_a.mtrl");
        Assert.Equal(5, hrothgar.Length);
        Assert.Equal("chara/human/c1501/obj/tail/t0001/material/v0002/mt_c1501t0001_til_a.mtrl", hrothgar[0]);
        Assert.True(hrothgar.Contains("chara/human/c1501/obj/tail/t0001/material/v0005/mt_c1501t0001_til_a.mtrl"));

        // An Au Ra tail: Raen load it as named, Xaela the same material from their own root.
        const string raen = "chara/human/c1401/obj/tail/t0003/material/v0001/mt_c1401t0003_a.mtrl";
        Assert.Equal(raen, CustomizationPaths.MaterialPath(Tail(1401, 3), raen));
        Assert.Equal("chara/human/c1401/obj/tail/t0103/material/v0001/mt_c1401t0103_a.mtrl",
            CustomizationPaths.MaterialPath(Tail(1401, 103), raen));
    }

    private static void HrothgarToOtherTail()
    {
        var source = Tail(1501, 3);
        var target = Tail(801, 2);
        // Materials live in the shared root and are named after it.
        Assert.Equal("chara/human/c0801/obj/tail/t0002/material/v0001/mt_c0801t0002_til_egof.mtrl",
            CustomizationPaths.Rewrite("chara/human/c1501/obj/tail/t0001/material/v0004/mt_c1501t0001_til_egof.mtrl", source, target));
        Assert.Equal("/mt_c0801t0002_til_egof.mtrl",
            CustomizationPaths.RewriteOwnedReference("/mt_c1501t0001_til_egof.mtrl", source, target));
        Assert.Equal("chara/human/c0801/obj/tail/t0002/model/c0801t0002_til.mdl",
            CustomizationPaths.Rewrite("chara/human/c1501/obj/tail/t0003/model/c1501t0003_til.mdl", source, target));
        // Shared-root textures are referenced by full path and stay where they are.
        const string texture = "chara/human/c1501/obj/tail/t0001/texture/v01_c1501t0001_etc_norm.tex";
        Assert.Equal(texture, CustomizationPaths.Rewrite(texture, source, target));
    }

    private static void OtherToHrothgarTail()
    {
        var source = Tail(801, 5);
        var target = Tail(1601, 3);
        // The target folder is the shared root. The game writes mt_c1601t0001 over the first 13
        // characters of the name, so it starts with that; the tail's own ID after it keeps the
        // materials every Hrothgar tail shares from being replaced.
        const string converted = "chara/human/c1601/obj/tail/t0001/material/v0001/mt_c1601t0001_t0003_a.mtrl";
        Assert.Equal(converted,
            CustomizationPaths.Rewrite("chara/human/c0801/obj/tail/t0005/material/v0001/mt_c0801t0005_a.mtrl", source, target));
        var reference = CustomizationPaths.RewriteOwnedReference("/mt_c0801t0005_a.mtrl", source, target);
        Assert.Equal("/mt_c1601t0001_t0003_a.mtrl", reference);
        Assert.Equal(converted, CustomizationPaths.MaterialPath(target, reference));
        // Tail 1 is a tail of its own as well.
        Assert.Equal("/mt_c1601t0001_t0001_a.mtrl", CustomizationPaths.RewriteOwnedReference("/mt_c0801t0005_a.mtrl", source, Tail(1601, 1)));
    }

    private static void HrothgarToHrothgarTail()
    {
        const string material = "chara/human/c1501/obj/tail/t0001/material/v0002/mt_c1501t0001_til_a.mtrl";
        Assert.Equal(material, CustomizationPaths.Rewrite(material, Tail(1501, 3), Tail(1501, 4)));
        Assert.Equal("/mt_c1501t0001_til_a.mtrl",
            CustomizationPaths.RewriteOwnedReference("/mt_c1501t0001_til_a.mtrl", Tail(1501, 3), Tail(1501, 4)));
        // Across genders the folder variant is kept and the name becomes the target's own, as the game reads it.
        Assert.Equal("chara/human/c1601/obj/tail/t0001/material/v0002/mt_c1601t0001_t0004_til_a.mtrl",
            CustomizationPaths.Rewrite(material, Tail(1501, 3), Tail(1601, 4)));
        Assert.Equal("/mt_c1601t0001_t0004_til_a.mtrl",
            CustomizationPaths.RewriteOwnedReference("/mt_c1501t0001_til_a.mtrl", Tail(1501, 3), Tail(1601, 4)));
    }

    private static void TaggedHrothgarTail()
    {
        // What converting another race's tail to a Hrothgar's writes: the shared root's identity, then
        // the tail's ID. Converted on to the other gender's same tail, the name keeps both, once.
        var source = Tail(1501, 3);
        var target = Tail(1601, 3);
        const string converted = "chara/human/c1601/obj/tail/t0001/material/v0001/mt_c1601t0001_t0003_a.mtrl";
        Assert.Equal(converted,
            CustomizationPaths.Rewrite("chara/human/c1501/obj/tail/t0001/material/v0001/mt_c1501t0001_t0003_a.mtrl", source, target));
        var reference = CustomizationPaths.RewriteOwnedReference("/mt_c1501t0001_t0003_a.mtrl", source, target);
        Assert.Equal("/mt_c1601t0001_t0003_a.mtrl", reference);
        Assert.Equal(converted, CustomizationPaths.MaterialPath(target, reference));
        // Another tail's ID is not this tail's tag and stays in the name.
        Assert.Equal("/mt_c1601t0001_t0004_t0003_a.mtrl",
            CustomizationPaths.RewriteOwnedReference("/mt_c1501t0001_t0003_a.mtrl", source, Tail(1601, 4)));
    }

    private static void ClanFaceMetadata()
    {
        // A second clan's face (101-104) loads the first clan's model and the skeleton of that face
        // (1-4), but Penumbra compares a switch's ID with the character's own face.
        var xaela = new CustomizationPathEndpoint(AssetKind.Face, 1401, 101);
        static System.Text.Json.Nodes.JsonObject Parse(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        Assert.True(CustomizationOutput.IsAbout(Parse(
            """{"Type":"Shp","Manipulation":{"Slot":"Face","Id":101,"GenderRaceCondition":1401,"Shape":"shpx_a","Entry":true}}"""), xaela),
            "its own shape switch");
        Assert.True(!CustomizationOutput.IsAbout(Parse(
            """{"Type":"Shp","Manipulation":{"Slot":"Face","Id":1,"GenderRaceCondition":1401,"Shape":"shpx_a","Entry":true}}"""), xaela),
            "the first clan's shape switch stays out");
        Assert.True(CustomizationOutput.IsAbout(Parse(
            """{"Type":"Est","Manipulation":{"Entry":3,"Gender":"Female","Race":"AuRa","SetId":1,"Slot":"Face"}}"""), xaela),
            "the extra skeleton of the face it loads");
        Assert.True(!CustomizationOutput.IsAbout(Parse(
            """{"Type":"Est","Manipulation":{"Entry":3,"Gender":"Female","Race":"AuRa","SetId":2,"Slot":"Face"}}"""), xaela),
            "another face's stays out");
        // A hair has no clans: ID 101 is hair 101.
        Assert.True(CustomizationOutput.IsAbout(Parse(
            """{"Type":"Est","Manipulation":{"Entry":101,"Gender":"Female","Race":"AuRa","SetId":101,"Slot":"Hair"}}"""),
            new CustomizationPathEndpoint(AssetKind.Hair, 1401, 101)), "a hair keeps its own ID");
    }

    /// <summary>
    /// The game writes the root's identity over the first 13 characters of a face, tail or ear
    /// material's name. A model naming another tail's material loads its own; converted, it loads
    /// the converted one. A second clan's face loads from its own root, but Veena take their face
    /// skin from the first clan's.
    /// </summary>
    private static void GameMaterialIdentity()
    {
        var tail = Tail(1401, 2);
        Assert.Equal("chara/human/c1401/obj/tail/t0002/material/v0001/mt_c1401t0002_a.mtrl",
            CustomizationPaths.MaterialPath(tail, "/mt_c1401t0001_a.mtrl"));
        Assert.Equal("/mt_c0801t0003_a.mtrl", CustomizationPaths.RewriteOwnedReference("/mt_c1401t0001_a.mtrl", tail, Tail(801, 3)));
        // A skin material keeps its own name.
        Assert.Equal("/mt_c1401b0001_a.mtrl", CustomizationPaths.RewriteOwnedReference("/mt_c1401b0001_a.mtrl", tail, Tail(801, 3)));

        var veena = new CustomizationPathEndpoint(AssetKind.Face, 1801, 101);
        Assert.Equal("chara/human/c1801/obj/face/f0101/material/mt_c1801f0101_iri_a.mtrl",
            CustomizationPaths.MaterialPath(veena, "/mt_c1801f0001_iri_a.mtrl"));
        Assert.Equal("chara/human/c1801/obj/face/f0001/material/mt_c1801f0001_fac_a.mtrl",
            CustomizationPaths.MaterialPath(veena, "/mt_c1801f0001_fac_a.mtrl"));
        var lost = new CustomizationPathEndpoint(AssetKind.Face, 1501, 102);
        Assert.Equal("chara/human/c1501/obj/face/f0002/material/mt_c1501f0002_etc_a.mtrl",
            CustomizationPaths.MaterialPath(lost, "/mt_c1501f0002_etc_a.mtrl"));
        Assert.Equal("chara/human/c1501/obj/face/f0102/material/mt_c1501f0102_fac_a.mtrl",
            CustomizationPaths.MaterialPath(lost, "/mt_c1501f0002_fac_a.mtrl"));
        var xaela = new CustomizationPathEndpoint(AssetKind.Face, 1401, 101);
        Assert.Equal("chara/human/c1401/obj/face/f0101/material/mt_c1401f0101_fac_a.mtrl",
            CustomizationPaths.MaterialPath(xaela, "/mt_c1401f0001_fac_a.mtrl"));

        // The model keeps naming the first clan's materials: each clan's root is read from the name by the game.
        Assert.Equal("/mt_c1401f0002_fac_a.mtrl", CustomizationPaths.RewriteOwnedReference("/mt_c1401f0001_fac_a.mtrl",
            new CustomizationPathEndpoint(AssetKind.Face, 1401, 1), new CustomizationPathEndpoint(AssetKind.Face, 1401, 2)));
        Assert.Equal("/mt_c1401t0002_a.mtrl", CustomizationPaths.RewriteOwnedReference("/mt_c1401t0001_a.mtrl", Tail(1401, 1), Tail(1401, 2)));

        // Each clan's face is its own: the Raen face leaves the Xaela materials where they are.
        var raen = new CustomizationPathEndpoint(AssetKind.Face, 1401, 1);
        const string xaelaMaterial = "chara/human/c1401/obj/face/f0101/material/mt_c1401f0101_fac_a.mtrl";
        const string raenModel = "chara/human/c1401/obj/face/f0001/model/c1401f0001_fac.mdl";
        Assert.Equal(raen, CustomizationPaths.Owner(xaela));
        Assert.Equal(xaelaMaterial, CustomizationPaths.Rewrite(xaelaMaterial, raen, new CustomizationPathEndpoint(AssetKind.Face, 1401, 2)));
        Assert.True(!CustomizationPaths.Moves(xaelaMaterial, raen, new CustomizationPathEndpoint(AssetKind.Face, 1401, 2)));
        Assert.True(!CustomizationPaths.Owns(xaelaMaterial, raen));

        // The Xaela face moves the shared model and its own materials, and nothing of Raen's.
        var miqote = new CustomizationPathEndpoint(AssetKind.Face, 801, 2);
        Assert.True(CustomizationPaths.Owns(raenModel, xaela));
        // A model under the Xaela root is one the game never loads.
        Assert.True(!CustomizationPaths.Owns("chara/human/c1401/obj/face/f0101/model/c1401f0101_fac.mdl", xaela));
        Assert.True(CustomizationPaths.Owns("chara/human/c1401/obj/face/f0101/common/texture/eye/eye01_mask.tex", xaela));
        Assert.True(!CustomizationPaths.Owns("chara/human/c1401/obj/face/f0001/common/texture/eye/eye01_mask.tex", xaela));
        Assert.True(!CustomizationPaths.Owns("chara/human/c1401/obj/face/f0001/material/mt_c1401f0001_fac_a.mtrl", xaela));
        Assert.Equal("chara/human/c0801/obj/face/f0002/model/c0801f0002_fac.mdl", CustomizationPaths.Rewrite(raenModel, xaela, miqote));
        Assert.Equal("chara/human/c0801/obj/face/f0002/material/mt_c0801f0002_fac_a.mtrl",
            CustomizationPaths.Rewrite(xaelaMaterial, xaela, miqote));
        Assert.Equal("/mt_c0801f0002_fac_a.mtrl", CustomizationPaths.RewriteOwnedReference("/mt_c1401f0001_fac_a.mtrl", xaela, miqote));

        // Raen face 1 to Xaela face 1 keeps the model and moves only the materials.
        Assert.True(!CustomizationPaths.Moves(raenModel, raen, xaela));
        Assert.Equal(xaelaMaterial,
            CustomizationPaths.Rewrite("chara/human/c1401/obj/face/f0001/material/mt_c1401f0001_fac_a.mtrl", raen, xaela));

        // Veena take their face skin from the first clan's root, on either side.
        var veenaSkin = "chara/human/c1801/obj/face/f0001/material/mt_c1801f0001_fac_a.mtrl";
        Assert.True(CustomizationPaths.Owns(veenaSkin, veena));
        Assert.Equal("chara/human/c1801/obj/face/f0002/material/mt_c1801f0002_fac_a.mtrl",
            CustomizationPaths.Rewrite(veenaSkin, veena, new CustomizationPathEndpoint(AssetKind.Face, 1801, 102)));
        Assert.Equal("chara/human/c1801/obj/face/f0102/material/mt_c1801f0102_iri_a.mtrl",
            CustomizationPaths.Rewrite("chara/human/c1801/obj/face/f0101/material/mt_c1801f0101_iri_a.mtrl", veena,
                new CustomizationPathEndpoint(AssetKind.Face, 1801, 102)));
    }

    private static void FaceAndEarFolders()
    {
        Assert.Equal("chara/human/c0101/obj/face/f0002/material/mt_c0101f0002_fac_a.mtrl",
            CustomizationPaths.MaterialPath(new CustomizationPathEndpoint(AssetKind.Face, 101, 2), "/mt_c0101f0002_fac_a.mtrl"));
        Assert.Equal("chara/human/c1801/obj/zear/z0003/material/mt_c1801z0003_a.mtrl",
            CustomizationPaths.MaterialPath(new CustomizationPathEndpoint(AssetKind.VieraEar, 1801, 3), "/mt_c1801z0003_a.mtrl"));
        Assert.Equal(0, CustomizationPaths.MaterialVariants(new CustomizationPathEndpoint(AssetKind.VieraEar, 1801, 3)).Length);
    }

    private const string RaenMaterial = "chara/human/c1401/obj/tail/t0003/material/v0001/mt_c1401t0003_a.mtrl";
    private const string XaelaMaterial = "chara/human/c1401/obj/tail/t0103/material/v0001/mt_c1401t0103_a.mtrl";
    private const string XaelaTexture = "chara/human/c1401/obj/tail/t0103/texture/v01_c1401t0103_etc_n.tex";

    private static void AuRaXaelaRoots()
    {
        Assert.Equal(Tail(1401, 103), CustomizationPaths.ClanMaterialEndpoint(Tail(1401, 3)));
        Assert.Equal(Tail(1301, 101), CustomizationPaths.ClanMaterialEndpoint(Tail(1301, 1)));
        Assert.Equal(null, CustomizationPaths.ClanMaterialEndpoint(Tail(801, 3)));
        Assert.Equal(null, CustomizationPaths.ClanMaterialEndpoint(Tail(1401, 103)));
        Assert.Equal(Tail(1401, 3), CustomizationPaths.Owner(Tail(1401, 103)));
        Assert.Equal(Tail(801, 103), CustomizationPaths.Owner(Tail(801, 103)));
        Assert.True(!CustomizationPaths.Owns(XaelaTexture, Tail(1401, 3)));
        Assert.True(CustomizationPaths.Owns(XaelaTexture, Tail(1401, 103)));
        Assert.Equal(Tail(1401, 3), CustomizationPaths.OtherClan(Tail(1401, 103)));
        Assert.Equal(Tail(1401, 103), CustomizationPaths.OtherClan(Tail(1401, 3)));
        Assert.Equal("Xaela", CustomizationPaths.ClanOf(Tail(1401, 103)));
        Assert.Equal("Raen", CustomizationPaths.ClanOf(Tail(1401, 3)));
        Assert.Equal(null, CustomizationPaths.ClanOf(Tail(801, 3)));
        // The model's material name loads under the Xaela root, named after it.
        Assert.Equal(XaelaMaterial, CustomizationPaths.MaterialPath(Tail(1401, 103), "/mt_c1401t0003_a.mtrl"));
        Assert.Equal(RaenMaterial, CustomizationPaths.MaterialPath(Tail(1401, 3), "/mt_c1401t0003_a.mtrl"));
    }

    private static void AuRaToAuRaTail()
    {
        const string model = "chara/human/c1401/obj/tail/t0003/model/c1401t0003_til.mdl";
        // Raen to Raen: the model and the Raen material move, the Xaela one stays.
        var source = Tail(1401, 3);
        var target = Tail(1401, 2);
        Assert.True(!CustomizationPaths.Moves(XaelaMaterial, source, target));
        Assert.Equal(XaelaMaterial, CustomizationPaths.Rewrite(XaelaMaterial, source, target));
        Assert.Equal("chara/human/c1401/obj/tail/t0002/material/v0001/mt_c1401t0002_a.mtrl",
            CustomizationPaths.Rewrite(RaenMaterial, source, target));
        // The other clan loading the target's model may need the material too (where the game has none).
        Assert.Equal(new[] { (source, target), (source, Tail(1401, 102)) },
            CustomizationPaths.MaterialClans(source, target).ToArray());

        // Xaela to Xaela: the shared model and the Xaela material move, the Raen one stays.
        var xaela = Tail(1401, 103);
        Assert.True(CustomizationPaths.Moves(model, xaela, Tail(1401, 102)));
        Assert.True(!CustomizationPaths.Moves(RaenMaterial, xaela, Tail(1401, 102)));
        Assert.Equal("chara/human/c1401/obj/tail/t0002/model/c1401t0002_til.mdl", CustomizationPaths.Rewrite(model, xaela, Tail(1401, 102)));
        Assert.Equal("chara/human/c1401/obj/tail/t0102/material/v0001/mt_c1401t0102_a.mtrl",
            CustomizationPaths.Rewrite(XaelaMaterial, xaela, Tail(1401, 102)));
        Assert.Equal("chara/human/c1401/obj/tail/t0102/texture/v01_c1401t0102_etc_n.tex",
            CustomizationPaths.Rewrite(XaelaTexture, xaela, Tail(1401, 102)));
        Assert.Equal(RaenMaterial, CustomizationPaths.Rewrite(RaenMaterial, xaela, Tail(1401, 102)));
        // Local files laid out like the game paths follow along.
        Assert.Equal(@"tail\aura\chara\human\c1301\obj\tail\t0103\material\v0001\mt_c1301t0103_a.mtrl",
            CustomizationPaths.Rewrite(@"tail\aura\chara\human\c1401\obj\tail\t0103\material\v0001\mt_c1401t0103_a.mtrl",
                xaela, Tail(1301, 103)));
        // Raen to Xaela: across clans, the material changes root and the model needs no change.
        Assert.Equal("chara/human/c1401/obj/tail/t0102/material/v0001/mt_c1401t0102_a.mtrl",
            CustomizationPaths.Rewrite(RaenMaterial, source, Tail(1401, 102)));
        Assert.True(!CustomizationPaths.Moves(model, source, xaela));
        Assert.True(CustomizationPaths.Moves(RaenMaterial, source, xaela));
    }

    private static void AuRaToOtherTail()
    {
        var target = Tail(801, 2);
        Assert.Equal(XaelaMaterial, CustomizationPaths.Rewrite(XaelaMaterial, Tail(1401, 3), target));
        Assert.Equal("chara/human/c0801/obj/tail/t0002/material/v0001/mt_c0801t0002_a.mtrl",
            CustomizationPaths.Rewrite(RaenMaterial, Tail(1401, 3), target));
        Assert.Equal(new[] { (Tail(1401, 3), target) }, CustomizationPaths.MaterialClans(Tail(1401, 3), target).ToArray());
        // The Xaela tail gives its own material instead.
        Assert.Equal("chara/human/c0801/obj/tail/t0002/material/v0001/mt_c0801t0002_a.mtrl",
            CustomizationPaths.Rewrite(XaelaMaterial, Tail(1401, 103), target));
        Assert.Equal(RaenMaterial, CustomizationPaths.Rewrite(RaenMaterial, Tail(1401, 103), target));
        Assert.Equal("/mt_c0801t0002_a.mtrl", CustomizationPaths.RewriteOwnedReference("/mt_c1401t0003_a.mtrl", Tail(1401, 103), target));
        Assert.Equal("chara/human/c1801/obj/zear/z0001/material/mt_c1801z0001_a.mtrl",
            CustomizationPaths.Rewrite(XaelaMaterial, Tail(1401, 103), new CustomizationPathEndpoint(AssetKind.VieraEar, 1801, 1)));
    }

    private static void OtherToAuRaTail()
    {
        var source = Tail(801, 5);
        var target = Tail(1401, 2);
        // Xaela load the source's only material too, from their own root, where the game has none of theirs.
        Assert.Equal(new[] { (source, target), (source, Tail(1401, 102)) },
            CustomizationPaths.MaterialClans(source, target).ToArray());
        Assert.Equal("chara/human/c1401/obj/tail/t0102/material/v0001/mt_c1401t0102_a.mtrl",
            CustomizationPaths.MaterialPath(Tail(1401, 102), "/mt_c1401t0002_a.mtrl"));
        Assert.Equal("chara/human/c1401/obj/tail/t0102/material/v0001/mt_c1401t0102_a.mtrl",
            CustomizationPaths.Rewrite("chara/human/c1401/obj/tail/t0002/material/v0001/mt_c1401t0002_a.mtrl", target, Tail(1401, 102)));
    }

    private static void AuRaXaelaDetection()
    {
        using var temp = new TempDir();
        var root = temp.Path;
        File.WriteAllText(Path.Combine(root, "meta.json"), $$"""
            {"FileVersion":4,"Name":"Xaela","DefaultData":{"Files":{
              "chara/human/c1401/obj/tail/t0003/model/c1401t0003_til.mdl":"a.mdl",
              "{{RaenMaterial}}":"a.mtrl","{{XaelaMaterial}}":"b.mtrl","{{XaelaTexture}}":"b.tex"} } }
            """);
        var mod = PenumbraMod.Load(root);
        // Each clan's tail is listed, both with the model they share.
        Assert.Equal(new[] { Tail(1401, 3), Tail(1401, 103) }, CustomizationDetection.FindRoots(mod, root).ToArray());
        Assert.Equal(AssetContents.Model | AssetContents.Material,
            CustomizationDetection.Contents(mod, Tail(1401, 3)));
        Assert.Equal(AssetContents.Model | AssetContents.Material | AssetContents.Texture,
            CustomizationDetection.Contents(mod, Tail(1401, 103)));

        // A mod that only retextures Xaela lists the Xaela tail alone.
        File.WriteAllText(Path.Combine(root, "meta.json"), $$"""
            {"FileVersion":4,"Name":"Xaela","DefaultData":{"Files":{"{{XaelaTexture}}":"b.tex"} } }
            """);
        mod = PenumbraMod.Load(root);
        Assert.Equal(new[] { Tail(1401, 103) }, CustomizationDetection.FindRoots(mod, root).ToArray());
        Assert.True(CustomizationDetection.CanFanOut(mod, Tail(1401, 103)));
    }

    private static void CustomizationBorrowedTextures()
    {
        using var mod = new TempDir();
        const string borrowed = "chara/human/c0801/obj/face/f0001/texture/c0801f0001_fac_mask.tex";
        const string own = "chara/human/c0801/obj/face/f0002/texture/c0801f0002_fac_base.tex";
        const string retexture = "chara/human/c0801/obj/face/f0003/texture/c0801f0003_fac_base.tex";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Face","Author":"me",
             "DefaultData":{"Files":{
               "chara/human/c0801/obj/face/f0002/model/c0801f0002_fac.mdl":"m\\face.mdl",
               "chara/human/c0801/obj/face/f0002/material/mt_c0801f0002_fac_a.mtrl":"m\\fac_a.mtrl",
               "{{{own}}}":"m\\base.tex","{{{borrowed}}}":"m\\mask.tex","{{{retexture}}}":"m\\other.tex"} } }
            """);
        mod.File("m/face.mdl", TestAssets.CreateMdl(material: "/mt_c0801f0002_fac_a.mtrl"));
        mod.File("m/fac_a.mtrl", Mtrl(own, borrowed));
        foreach (var texture in new[] { "m/base.tex", "m/mask.tex", "m/other.tex" })
            mod.File(texture, Encoding.ASCII.GetBytes(texture));

        var roots = CustomizationDetection.FindRoots(PenumbraMod.Load(mod.Path), mod.Path);
        // Face 1 only supplies a texture face 2's material loads; face 3's texture is its own retexture.
        Assert.Equal("Face c0801 #2, Face c0801 #3",
            string.Join(", ", roots.Select(r => $"{r.Kind} c{r.GenderRace:D4} #{r.ModelId}")));
    }

    /// <summary>
    /// A Miqo'te hair loads its material from the Midlander root, which the mod fills with that
    /// material and its textures. The Midlander root is the Miqo'te model's dependency, not a
    /// root of its own, whether the model names the material by complete path or by short name.
    /// </summary>
    private static void CustomizationSharedMaterialRoot()
    {
        const string material = "chara/human/c0201/obj/hair/h0144/material/v0001/mt_c0201h0144_hir_b.mtrl";
        const string norm = "chara/human/c0201/obj/hair/h0144/texture/c0201h0144_hir_b_norm.tex";
        const string mask = "chara/human/c0201/obj/hair/h0144/texture/c0201h0144_hir_b_mask.tex";
        const string miqote = "chara/human/c0801/obj/hair/h0144/model/c0801h0144_hir.mdl";
        const string midlander = "chara/human/c0201/obj/hair/h0144/model/c0201h0144_hir.mdl";

        (string Roots, string Affected) Detect(string modelMaterial, bool miqoteModel, bool midlanderModel = false)
        {
            using var mod = new TempDir();
            var files = new List<string>
            {
                $"\"{material}\":\"m\\\\hair.mtrl\"", $"\"{norm}\":\"m\\\\norm.tex\"", $"\"{mask}\":\"m\\\\mask.tex\"",
            };
            if (miqoteModel) files.Add($"\"{miqote}\":\"m\\\\miqote.mdl\"");
            if (midlanderModel) files.Add($"\"{midlander}\":\"m\\\\midlander.mdl\"");
            mod.Json("meta.json", "{\"FileVersion\":4,\"Identifier\":\"" + G1 + "\",\"Name\":\"Hair\",\"Author\":\"me\"," +
                                  "\"DefaultData\":{\"Files\":{" + string.Join(",", files) + "}}}");
            mod.File("m/miqote.mdl", TestAssets.CreateMdl(material: modelMaterial));
            mod.File("m/midlander.mdl", TestAssets.CreateMdl(material: modelMaterial));
            mod.File("m/hair.mtrl", Mtrl(norm, mask));
            foreach (var texture in new[] { "m/norm.tex", "m/mask.tex" })
                mod.File(texture, Encoding.ASCII.GetBytes(texture));

            var loaded = PenumbraMod.Load(mod.Path);
            var roots = CustomizationDetection.FindRoots(loaded, mod.Path);
            return (string.Join(", ", roots.Select(r => $"{r.Kind} c{r.GenderRace:D4} #{r.ModelId}")),
                string.Join("; ", roots.Select(r => CustomizationDetection.Affected(loaded, mod.Path, r))));
        }

        foreach (var name in new[] { material, "/" + material, "/mt_c0201h0144_hir_b.mtrl" })
        {
            var (roots, affected) = Detect(name, miqoteModel: true);
            Assert.Equal("Hair c0801 #144", roots);
            // Converting the model brings the material and its textures along, so the tags say so.
            Assert.Equal("Model, Material, Texture", affected);
        }

        // Nothing loads the material: a retexture of the shared root stays a root of its own.
        Assert.Equal("Hair c0201 #144", Detect(material, miqoteModel: false).Roots);
        // A Midlander model of its own is a root too; the material then belongs to both.
        Assert.Equal("Hair c0201 #144, Hair c0801 #144", Detect(material, miqoteModel: true, midlanderModel: true).Roots);

        // Gear models load skin materials by short name; that never hides a skin root.
        using var skin = new TempDir();
        const string body = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl";
        const string skinTexture = "chara/human/c0201/obj/body/b0001/texture/--c0201b0001_base.tex";
        skin.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Skin","Author":"me",
             "DefaultData":{"Files":{
               "chara/equipment/e0100/model/c0201e0100_top.mdl":"m\\top.mdl",
               "{{{body}}}":"m\\skin.mtrl","{{{skinTexture}}}":"m\\skin.tex"} } }
            """);
        skin.File("m/top.mdl", TestAssets.CreateMdl(material: "/mt_c0201b0001_a.mtrl"));
        skin.File("m/skin.mtrl", Mtrl(skinTexture));
        skin.File("m/skin.tex", [1]);
        Assert.Equal("Body c0201 #1", string.Join(", ", CustomizationDetection.FindRoots(PenumbraMod.Load(skin.Path), skin.Path)
            .Select(r => $"{r.Kind} c{r.GenderRace:D4} #{r.ModelId}")));
    }

    /// <summary>
    /// A skin mod replaces only textures under obj/body. It must be detected, recognised as a
    /// fan-out (the condition for offering one file under several races), retargeted by path
    /// and file name, and kept within its gender.
    /// </summary>
    private static void SkinTextureRoots()
    {
        using var mod = new TempDir();
        const string skin = "chara/human/c0201/obj/body/b0001/texture/--c0201b0001_base.tex";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Skin","DefaultData":{"Files":{"{{{skin}}}":"skin.tex"} } }
            """);
        mod.File("skin.tex", [1]);

        var loaded = PenumbraMod.Load(mod.Path);
        var root = CustomizationDetection.FindRoots(loaded, mod.Path).Single();
        Assert.Equal(new CustomizationPathEndpoint(AssetKind.Body, 201, 1), root);
        Assert.True(CustomizationDetection.CanFanOut(loaded, root), "a skin retexture can fan out");

        // Each extra race gets the same file under its own path; the file name follows the race.
        var highlander = CustomizationPaths.Rewrite(skin, root, root with { GenderRace = 401 });
        Assert.Equal("chara/human/c0401/obj/body/b0001/texture/--c0401b0001_base.tex", highlander);

        // The Xaela skin is body 101, which only Au Ra have: offered to another race it becomes
        // that race's body 1, and the other way round it can become Xaela's.
        var xaela = new CustomizationPathEndpoint(AssetKind.Body, 1401, 101);
        Assert.Equal("chara/human/c0201/obj/body/b0001/texture/--c0201b0001_base.tex",
            CustomizationPaths.Rewrite("chara/human/c1401/obj/body/b0101/texture/--c1401b0101_base.tex", xaela, root));
        Assert.Equal("chara/human/c1401/obj/body/b0101/material/v0001/mt_c1401b0101_a.mtrl",
            CustomizationPaths.Rewrite("chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl", root, xaela));
        Assert.Equal(new ushort[] { 1, 101 }, CustomizationPaths.SkinBodies(1401).ToArray());
        Assert.Equal(new ushort[] { 1 }, CustomizationPaths.SkinBodies(201).ToArray());

        // Bodies are shaped per gender, so skins stay on their side of it.
        Assert.True(CustomizationTargets.BlockReason(AssetKind.Body, 201, AssetKind.Body, 101) != null);
        Assert.True(CustomizationTargets.BlockReason(AssetKind.Body, 201, AssetKind.Body, 401) == null);

        // A root with a model has to be converted, so it never offers the fan-out.
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Skin","DefaultData":{"Files":{"{{{skin}}}":"skin.tex",
              "chara/human/c0201/obj/body/b0001/model/c0201b0001_top.mdl":"body.mdl"} } }
            """);
        Assert.True(!CustomizationDetection.CanFanOut(PenumbraMod.Load(mod.Path), root));
    }

    /// <summary>
    /// Plan messages name races; mod JSON spells them Penumbra's way. Mixing the two would
    /// either produce unreadable warnings or JSON that does not round-trip.
    /// </summary>
    private static void RaceNaming()
    {
        Assert.Equal("Midlander Female", RaceNames.Name(201));
        Assert.Equal("Midlander Female (c0201)", RaceNames.Describe(201));
        Assert.Equal("Au Ra Male (c1301)", RaceNames.Describe(1301));
        Assert.Equal("Miqo'te Female (c0801)", RaceNames.Describe(801));

        // Not a playable code: the description collapses to the code rather than inventing a name.
        Assert.Equal("c0202", RaceNames.Name(202));
        Assert.Equal("c0202", RaceNames.Describe(202));

        // Penumbra's own spellings stay as Penumbra writes them.
        Assert.Equal("Miqote", GenderRaces.Names(801).Race);
        Assert.Equal("AuRa", GenderRaces.Names(1301).Race);
    }

    private static void TestCustomizationDescriptors()
    {
        var tail = CustomizationKinds.Get(AssetKind.Tail);
        Assert.True(tail.SupportsRace(701));
        Assert.True(tail.SupportsRace(1601));
        Assert.True(!tail.SupportsRace(101));
        Assert.True(!tail.SupportsEst);

        var ear = CustomizationKinds.Get(AssetKind.VieraEar);
        Assert.Equal("zear", ear.Directory);
        Assert.True(ear.SupportsRace(1701));
        Assert.True(ear.SupportsRace(1801));
        Assert.True(!ear.SupportsRace(1601));
    }

    private static void TestCustomizationPaths()
    {
        var source = new CustomizationPathEndpoint(AssetKind.VieraEar, 1801, 1);
        var target = new CustomizationPathEndpoint(AssetKind.VieraEar, 1801, 2);
        var path = "chara/human/c1801/obj/zear/z0001/material/v0001/mt_c1801z0001_a.mtrl";
        Assert.Equal("chara/human/c1801/obj/zear/z0002/material/v0001/mt_c1801z0002_a.mtrl",
            CustomizationPaths.Rewrite(path, source, target));
        Assert.Equal("/mt_c0801t0002_til_test.mtrl",
            CustomizationPaths.RewriteOwnedReference("/mt_c1801z0001_zer_test.mtrl", source,
                new CustomizationPathEndpoint(AssetKind.Tail, 801, 2)));

        var mixed = "keep chara/human/c1701/obj/zear/z0001/a.mdl; change " + path;
        var rewritten = CustomizationPaths.Rewrite(mixed, source, target);
        Assert.True(rewritten.Contains("c1701/obj/zear/z0001", StringComparison.Ordinal));
        Assert.True(rewritten.Contains("c1801/obj/zear/z0002", StringComparison.Ordinal));
        Assert.True(CustomizationPaths.FindEndpoints(@"c0701\obj\tail\t0003\model.mdl")
            .Contains(new CustomizationPathEndpoint(AssetKind.Tail, 701, 3)));
        Assert.Equal(0, CustomizationPaths.FindEndpoints("c0701/obj/tail/z0003/model.mdl").Length);
        var tailTarget = new CustomizationPathEndpoint(AssetKind.Tail, 701, 2);
        Assert.Equal("chara/human/c0701/obj/tail/t0002/material/v0001/mt_c0701t0002_a.mtrl",
            CustomizationPaths.Rewrite(path, source, tailTarget));
        // Ear (and face) materials are unversioned; Penumbra's own item swap drops the
        // variant folder for them while tails keep v0001.
        Assert.Equal("chara/human/c1801/obj/zear/z0001/material/mt_c1801z0001_a.mtrl",
            CustomizationPaths.Rewrite(
                "chara/human/c0701/obj/tail/t0002/material/v0001/mt_c0701t0002_a.mtrl",
                tailTarget, source));
        Assert.True(CustomizationKinds.CanConvert(AssetKind.Tail, AssetKind.VieraEar));
        Assert.True(CustomizationKinds.CanConvert(AssetKind.VieraEar, AssetKind.Tail));
        Assert.True(!CustomizationKinds.CanConvert(AssetKind.Hair, AssetKind.Tail));
        Assert.Throws<ArgumentException>(() => CustomizationPaths.Rewrite(
            "chara/human/c0101/obj/hair/h0001/model.mdl",
            new CustomizationPathEndpoint(AssetKind.Hair, 101, 1), tailTarget));
    }

    private static void TestCustomizationTargets()
    {
        var hair = CustomizationTargets.AllowedRaces(AssetKind.Hair, 801, AssetKind.Hair);
        Assert.True(hair.Contains((ushort)101) && hair.Contains((ushort)1801));
        Assert.True(!hair.Contains((ushort)1101) && !hair.Contains((ushort)1201));
        Assert.Equal(16, hair.Length);

        var femaleFace = CustomizationTargets.AllowedRaces(AssetKind.Face, 801, AssetKind.Face);
        Assert.True(femaleFace.All(CustomizationTargets.IsFemale));
        Assert.Equal(8, femaleFace.Length);
        var maleFace = CustomizationTargets.AllowedRaces(AssetKind.Face, 1501, AssetKind.Face);
        Assert.True(maleFace.All(r => !CustomizationTargets.IsFemale(r)) && maleFace.Contains((ushort)1501));

        Assert.True(CustomizationTargets.BlockReason(AssetKind.Face, 801, AssetKind.Face, 701) != null);
        Assert.True(CustomizationTargets.BlockReason(AssetKind.Hair, 801, AssetKind.Hair, 1101) != null);
        Assert.True(CustomizationTargets.BlockReason(AssetKind.Hair, 1101, AssetKind.Hair, 701) != null);
        Assert.True(CustomizationTargets.BlockReason(AssetKind.Hair, 1101, AssetKind.Hair, 1201) == null);
        Assert.True(CustomizationTargets.BlockReason(AssetKind.Face, 1101, AssetKind.Face, 1201) != null);
        Assert.True(CustomizationTargets.AllowedRaces(AssetKind.Hair, 1201, AssetKind.Hair).SequenceEqual(new ushort[] { 1101, 1201 }));
        Assert.Equal((ushort)1101, CustomizationTargets.AllowedRaces(AssetKind.Face, 1101, AssetKind.Face).Single());
        Assert.True(CustomizationTargets.BlockReason(AssetKind.Tail, 701, AssetKind.VieraEar, 1801) == null);
    }
}
