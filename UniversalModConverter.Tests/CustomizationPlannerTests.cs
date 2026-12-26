using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;

/// <summary>
/// Hair, face, tail and ear conversions planned on small made-up mods and written to their folder,
/// with the plugin's own planner and executor.
/// </summary>
internal static partial class CustomizationPlannerTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Planner: a tail's model, material and texture move in every output mode", TailMoves),
        ("Planner: a material only an option supplies leaves the game's for Default", OptionalMaterial),
        ("Planner: a texture its material flags as DX11 moves with the material", Dx11Texture),
        ("Planner: a material name with a space is renamed in the model too", MaterialNameWithSpace),
        ("Planner: a game material landing on a path the option has is a conflict", BorrowedMaterialConflict),
        ("Planner: the other clan keeps the material the mod gives it", OtherClanKeepsMaterial),
        ("Planner: an option leaves the other clan the material Default gives it", OtherClanKeepsMaterialFromOption),
        ("Planner: a second clan's shape switches go by its own face ID", ClanFaceSwitches),
        ("Planner: of two materials taking one name, the hair's own gets it", SharedRootNames),
        ("Planner: options with a material name each keep their own", SharedRootNamesPerOption),
        ("Planner: a part a mod switches off by its material is no problem", PartSwitchedByMaterial),
        ("Planner: two loaded materials taking one name get a name each", SharedRootNamesApart),
        ("Planner: a model is only checked for materials where it loads", MaterialsOfEachOption),
        ("Planner: a mod folder named after the source is not renamed", FolderNamedAfterSource),
        ("Planner: a file name that is taken is no conflict", FileNameTaken),
        ("Planner: only paths the game asks for are checked for materials", MadeUpPaths),
        ("Planner: a material the original misses too is not blamed on converting", OriginalMissesMaterial),
        ("Planner: a swapped material is the game's, not the mod's own", SwapLoadsGameFile),
        ("Planner: two materials swapped for each other are no cycle", SwapsCrossed),
        ("Planner: a swapped material reaches every folder and clan of the target", SwapVariants),
        ("Planner: an option's swap to a game material keeps the mod's textures", SwapKeepsTextures),
        ("Planner: a game material that cannot be rewritten is reported", MalformedBorrowedMaterial),
        ("Planner: each option's hair physics is rebuilt for the target race", PhysicsPerOption),
        ("Planner: each option's hair skeleton is rebuilt for the target race", SkeletonPerOption),
        ("Executor: a file path with $ signs is written as it is", DollarPaths),
        ("Executor: a converted path whose file is missing is reported", MissingFileReported),
        .. Branches,
    ];

    private const ConversionOutputMode NewMod = ConversionOutputMode.NewMod, InPlace = ConversionOutputMode.InPlace,
        AddToMod = ConversionOutputMode.AddToMod;

    private static readonly ConversionOutputMode[] EveryMode = [InPlace, AddToMod, NewMod];

    private static CustomizationPathEndpoint Hair(ushort race, ushort id) => new(AssetKind.Hair, race, id);
    private static CustomizationPathEndpoint Face(ushort race, ushort id) => new(AssetKind.Face, race, id);
    private static CustomizationPathEndpoint Tail(ushort race, ushort id) => new(AssetKind.Tail, race, id);

    private static string Model(CustomizationPathEndpoint endpoint)
        => CustomizationKinds.Get(endpoint.Kind).ModelPath(endpoint.GenderRace, CustomizationPaths.Owner(endpoint).ModelId);

    private static string TailMtrl(ushort id, string part = "a") => $"chara/human/c0801/obj/tail/t{id:D4}/material/v0001/mt_c0801t{id:D4}_{part}.mtrl";
    private static string TailTex(ushort id) => $"chara/human/c0801/obj/tail/t{id:D4}/texture/c0801t{id:D4}_a_n.tex";
    private static string HairFolder(ushort race, ushort id) => $"chara/human/c{race:D4}/obj/hair/h{id:D4}";

    private const string Common = "chara/common/texture/common_n.tex";

    // ── Plain conversions ───────────────────────────────────────────────────

    private static void TailMoves()
    {
        foreach (var mode in EveryMode)
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(801, 2)), "tail/c0801t0002_til.mdl"), (TailMtrl(2), "tail/mt_c0801t0002_a.mtrl"), (TailTex(2), "tail/n.tex")));
            mod.File("tail/c0801t0002_til.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
            mod.File("tail/mt_c0801t0002_a.mtrl", TestAssets.BuildMtrl(TailTex(2), Common));
            mod.File("tail/n.tex", [1]);
            var game = new FakeGame();

            var task = Plan(mod, game, Tail(801, 2), Tail(801, 3), mode);
            var result = Apply(mod, game, task);
            Assert.Equal("/mt_c0801t0003_a.mtrl", ResourceReferences.ReadMdlMaterials(mod.Read(result.Default, Model(Tail(801, 3))))[0]);
            Assert.Equal(new[] { TailTex(3), Common }, MtrlFile.ReadTexturePaths(mod.Read(result.Default, TailMtrl(3))).ToArray());
            Assert.Equal(new byte[] { 1 }, mod.Read(result.Default, TailTex(3)));
            // Added to the mod, the original stays as it was; otherwise it is gone.
            foreach (var path in new[] { Model(Tail(801, 2)), TailMtrl(2), TailTex(2) })
                Assert.Equal(mode == AddToMod, result.Default.Files!.ContainsKey(path));
            if (mode != AddToMod) continue;
            Assert.Equal("/mt_c0801t0002_a.mtrl", ResourceReferences.ReadMdlMaterials(mod.Read(result.Default, Model(Tail(801, 2))))[0]);
            Assert.Equal(TailTex(2), MtrlFile.ReadTexturePaths(mod.Read(result.Default, TailMtrl(2)))[0]);
        }
    }

    private static void OptionalMaterial()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl")), Group("Colour", ("Red", Files((TailMtrl(2), "red.mtrl")))));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("red.mtrl", TestAssets.BuildMtrl("red.tex"));
        var game = new FakeGame { [TailMtrl(2)] = TestAssets.BuildMtrl("vanilla2.tex"), [TailMtrl(3)] = TestAssets.BuildMtrl("vanilla3.tex") };

        var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3)));
        Assert.Equal("red.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Groups[0].Containers[0], TailMtrl(3)))[0]);
        Assert.Equal("vanilla2.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, TailMtrl(3)))[0]);
    }

    private static void Dx11Texture()
    {
        // The material names the texture without the "--" its flag stands for; the mod redirects the path with it.
        const string named = "chara/human/c0801/obj/hair/h0005/texture/c0801h0005_hir_norm.tex";
        const string asked = "chara/human/c0801/obj/hair/h0005/texture/--c0801h0005_hir_norm.tex";
        var material = $"{HairFolder(801, 5)}/material/v0001/mt_c0801h0005_hir_a.mtrl";
        foreach (var mode in EveryMode)
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Hair(801, 5)), "hair.mdl"), (material, "a.mtrl"), (asked, "n.tex")));
            mod.File("hair.mdl", TestAssets.CreateMdl(material: "/mt_c0801h0005_hir_a.mtrl"));
            var bytes = TestAssets.BuildMtrl(named);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), 0x8000);
            mod.File("a.mtrl", bytes);
            mod.File("n.tex", [1]);
            var game = new FakeGame();

            var result = Apply(mod, game, Plan(mod, game, Hair(801, 5), Hair(801, 7), mode));
            var converted = mod.Read(result.Default, $"{HairFolder(801, 7)}/material/v0001/mt_c0801h0007_c0801_hir_a.mtrl");
            var texture = MtrlFile.ReadTexturePaths(converted)[0];
            Assert.Equal(asked.Replace("h0005", "h0007"), texture);
            Assert.Equal(new byte[] { 1 }, mod.Read(result.Default, texture));
        }
    }

    private static void MaterialNameWithSpace()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(801, 5)), "hair.mdl"), ($"{HairFolder(801, 5)}/material/v0001/mt_c0801h0005_hair main.mtrl", "a.mtrl")));
        mod.File("hair.mdl", TestAssets.CreateMdl(material: "/mt_c0801h0005_hair main.mtrl"));
        mod.File("a.mtrl", TestAssets.BuildMtrl(Common));
        var game = new FakeGame();

        var task = Plan(mod, game, Hair(801, 5), Hair(801, 7));
        Assert.True(!task.Diagnostics.Any(d => d.Code == "material_not_loaded"), "the model finds the material");
        var result = Apply(mod, game, task);
        var name = ResourceReferences.ReadMdlMaterials(mod.Read(result.Default, Model(Hair(801, 7))))[0];
        Assert.Equal("/mt_c0801h0007_c0801_hair main.mtrl", name);
        _ = mod.Read(result.Default, CustomizationPaths.MaterialPath(Hair(801, 7), name));
    }

    // ── Paths that meet ─────────────────────────────────────────────────────

    private static void BorrowedMaterialConflict()
    {
        foreach (var mode in new[] { InPlace, AddToMod })
        {
            // Tail 2 uses the game's material, and the mod has a recoloured one for tail 3.
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(3), "other.mtrl")));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
            mod.File("other.mtrl", TestAssets.BuildMtrl("other.tex"));
            var game = new FakeGame { [TailMtrl(2)] = TestAssets.BuildMtrl("vanilla2.tex") };

            var task = Plan(mod, game, Tail(801, 2), Tail(801, 3), mode);
            Assert.True(task.Diagnostics.Any(d => d is { Code: "target_conflict", IsBlocker: true } && d.Message.Contains(TailMtrl(3))),
                $"{mode}: the preview reports the conflict");
        }
    }

    private static void OtherClanKeepsMaterial()
    {
        static string Mtrl(ushort id) => $"chara/human/c1401/obj/tail/t{id:D4}/material/v0001/mt_c1401t{id:D4}_a.mtrl";
        foreach (var mode in EveryMode)
        {
            // Raen tail 2 to tail 7, which the game has no material of for either clan, and the mod one for Xaela.
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(1401, 2)), "tail.mdl"), (Mtrl(107), "xaela.mtrl")));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c1401t0002_a.mtrl"));
            mod.File("xaela.mtrl", TestAssets.BuildMtrl("xaela.tex"));
            var game = new FakeGame { [Mtrl(2)] = TestAssets.BuildMtrl("raen.tex") };

            var result = Apply(mod, game, Plan(mod, game, Tail(1401, 2), Tail(1401, 7), mode));
            Assert.Equal("raen.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, Mtrl(7)))[0]);
            if (mode != NewMod) Assert.Equal("xaela.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, Mtrl(107)))[0]);
        }
    }

    private static void OtherClanKeepsMaterialFromOption()
    {
        // An option recolours the Raen tail, by file or by swap; the Xaela material is Default's.
        static string Mtrl(ushort id) => $"chara/human/c1401/obj/tail/t{id:D4}/material/v0001/mt_c1401t{id:D4}_a.mtrl";
        foreach (var mode in EveryMode)
        foreach (var swap in new[] { false, true })
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(1401, 2)), "tail.mdl"), (Mtrl(107), "xaela.mtrl")),
                Group("Colour", ("Red", swap ? Files() + Swaps((Mtrl(2), Mtrl(5))) : Files((Mtrl(2), "red.mtrl")))));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c1401t0002_a.mtrl"));
            mod.File("red.mtrl", TestAssets.BuildMtrl("red.tex"));
            mod.File("xaela.mtrl", TestAssets.BuildMtrl("xaela.tex"));
            var game = new FakeGame { [Mtrl(2)] = TestAssets.BuildMtrl("raen.tex"), [Mtrl(5)] = TestAssets.BuildMtrl("red.tex") };

            var option = Apply(mod, game, Plan(mod, game, Tail(1401, 2), Tail(1401, 7), mode)).Groups[0].Containers[0];
            Assert.Equal("red.tex", MtrlFile.ReadTexturePaths(mod.Read(option, Mtrl(7), game))[0]);
            var keys = option.FileEntries().Select(e => e.Key).Concat(option.SwapEntries().Select(e => e.Key));
            Assert.True(!keys.Contains(Mtrl(107)), $"{mode}, swap {swap}: the option leaves the Xaela material alone");
        }
    }

    private static void SharedRootNames()
    {
        // The Miqo'te hair names its own material; the mod has the Midlander one of the same folder too.
        var own = $"{HairFolder(201, 120)}/material/v0001/mt_c0201h0120_c0801_hir_a.mtrl";
        var midlander = $"{HairFolder(201, 120)}/material/v0001/mt_c0201h0120_hir_a.mtrl";
        foreach (var mode in EveryMode)
        foreach (var ownFirst in new[] { true, false })
        {
            using var mod = new TempMod();
            var materials = new[] { (own, "miqote.mtrl"), (midlander, "midlander.mtrl") };
            if (!ownFirst) Array.Reverse(materials);
            mod.Meta(Files([(Model(Hair(801, 120)), "hair.mdl"), .. materials]));
            mod.File("hair.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0120_c0801_hir_a.mtrl"));
            mod.File("miqote.mtrl", TestAssets.BuildMtrl("miqote.tex"));
            mod.File("midlander.mtrl", TestAssets.BuildMtrl("midlander.tex"));
            var game = new FakeGame();

            var result = Apply(mod, game, Plan(mod, game, Hair(801, 120), Hair(801, 130), mode));
            var name = ResourceReferences.ReadMdlMaterials(mod.Read(result.Default, Model(Hair(801, 130))))[0];
            var converted = mod.Read(result.Default, CustomizationPaths.MaterialPath(Hair(801, 130), name));
            Assert.Equal("miqote.tex", MtrlFile.ReadTexturePaths(converted)[0]);
            // The Midlander hair keeps its own.
            if (mode != NewMod) Assert.Equal("midlander.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, midlander))[0]);
        }
    }

    private static void SharedRootNamesPerOption()
    {
        var own = $"{HairFolder(201, 120)}/material/v0001/mt_c0201h0120_c0801_hir_a.mtrl";
        var plain = $"{HairFolder(201, 120)}/material/v0001/mt_c0201h0120_hir_a.mtrl";
        using var mod = new TempMod();
        mod.Meta(Files(), Group("Style",
            ("Long", Files((Model(Hair(801, 120)), "long.mdl"), (own, "long.mtrl"))),
            ("Short", Files((Model(Hair(801, 120)), "short.mdl"), (plain, "short.mtrl")))));
        mod.File("long.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0120_c0801_hir_a.mtrl"));
        mod.File("short.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0120_hir_a.mtrl"));
        mod.File("long.mtrl", TestAssets.BuildMtrl("long.tex"));
        mod.File("short.mtrl", TestAssets.BuildMtrl("short.tex"));
        var game = new FakeGame();

        var result = Apply(mod, game, Plan(mod, game, Hair(801, 120), Hair(801, 130)));
        var converted = $"{HairFolder(201, 130)}/material/v0001/mt_c0201h0130_c0801_hir_a.mtrl";
        Assert.Equal("long.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Groups[0].Containers[0], converted))[0]);
        Assert.Equal("short.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Groups[0].Containers[1],
            converted.Replace("_hir_a", "_hir_ab")))[0]);
    }

    private static void SharedRootNamesApart()
    {
        // Default holds both options' materials, and both would get the target's one name, alike or not.
        var own = $"{HairFolder(201, 120)}/material/v0001/mt_c0201h0120_c0801_hir_a.mtrl";
        var plain = $"{HairFolder(201, 120)}/material/v0001/mt_c0201h0120_hir_a.mtrl";
        foreach (var mode in EveryMode)
        foreach (var same in new[] { false, true })
        {
            using var mod = new TempMod();
            mod.Meta(Files((own, "long.mtrl"), (plain, "short.mtrl")), Group("Style",
                ("Long", Files((Model(Hair(801, 120)), "long.mdl"))), ("Short", Files((Model(Hair(801, 120)), "short.mdl")))));
            mod.File("long.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0120_c0801_hir_a.mtrl"));
            mod.File("short.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0120_hir_a.mtrl"));
            mod.File("long.mtrl", TestAssets.BuildMtrl("long.tex"));
            mod.File("short.mtrl", TestAssets.BuildMtrl(same ? "long.tex" : "short.tex"));
            var game = new FakeGame();
            var task = Plan(mod, game, Hair(801, 120), Hair(801, 130), mode);
            Assert.True(task.Diagnostics.All(d => !d.IsBlocker));
            var result = Apply(mod, game, task);
            var converted = $"{HairFolder(201, 130)}/material/v0001/mt_c0201h0130_c0801_hir_a.mtrl";
            Assert.Equal("long.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, converted))[0]);
            Assert.Equal(same ? "long.tex" : "short.tex",
                MtrlFile.ReadTexturePaths(mod.Read(result.Default, converted.Replace("_hir_a", "_hir_ab")))[0]);
        }
    }

    private static void MaterialsOfEachOption()
    {
        // Every option has its own hair at the one path, naming a material of its own.
        static string Mtrl(string part) => $"{HairFolder(801, 5)}/material/v0001/mt_c0801h0005_hir_{part}.mtrl";
        foreach (var mode in EveryMode)
        foreach (var missing in new[] { false, true })
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Hair(801, 5)), "a.mdl"), (Mtrl("a"), "a.mtrl")), Group("Style",
                ("Long", missing ? Files((Model(Hair(801, 5)), "b.mdl")) : Files((Model(Hair(801, 5)), "b.mdl"), (Mtrl("b"), "b.mtrl"))),
                ("Extra", missing ? Files((Mtrl("b"), "b.mtrl")) : Files())));
            foreach (var part in new[] { "a", "b" })
            {
                mod.File(part + ".mdl", TestAssets.CreateMdl(material: $"/mt_c0801h0005_hir_{part}.mtrl"));
                mod.File(part + ".mtrl", TestAssets.BuildMtrl(Common));
            }
            var task = Plan(mod, new FakeGame(), Hair(801, 5), Hair(801, 7), mode);
            var warned = task.Diagnostics.Where(d => d.Code == "material_not_loaded").ToList();
            Assert.Equal(missing ? 1 : 0, warned.Count);
            if (missing) Assert.True(warned[0].Message.Contains("'Style / Extra'"), warned[0].Message);
        }
    }

    private static void FolderNamedAfterSource()
    {
        using var mod = new TempMod("c0801t0002 fluffy tail");
        mod.Meta(Files((Model(Tail(801, 2)), Model(Tail(801, 2))), (TailMtrl(2), "mt_c0801t0002_a.mtrl")));
        mod.File(Model(Tail(801, 2)), TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("mt_c0801t0002_a.mtrl", TestAssets.BuildMtrl(Common));
        var game = new FakeGame();

        var task = Plan(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.True(task.PlannedRenames.All(r => r.NewPath.StartsWith(mod.Path + Path.DirectorySeparatorChar, StringComparison.Ordinal)),
            string.Join(", ", task.PlannedRenames.Select(r => r.NewPath)));
        var result = Apply(mod, game, task);
        Assert.Equal(Model(Tail(801, 3)), Json.GetString(result.Default.Files![Model(Tail(801, 3))])!.Replace('\\', '/'));
    }

    private static void FileNameTaken()
    {
        // The target's file name is in use for something else, and by a file nothing loads.
        const string other = "chara/human/c0801/obj/tail/t0009/texture/c0801t0009_a_n.tex";
        foreach (var mode in EveryMode)
        foreach (var loaded in new[] { false, true })
        {
            using var mod = new TempMod();
            var files = new List<(string, string)> { (Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(2), "a.mtrl"), (TailTex(2), "c0801t0002_n.tex") };
            if (loaded) files.Add((other, "c0801t0003_n.tex"));
            mod.Meta(Files([.. files]));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
            mod.File("a.mtrl", TestAssets.BuildMtrl(TailTex(2)));
            mod.File("c0801t0002_n.tex", [1]);
            mod.File("c0801t0003_n.tex", [2]);
            var game = new FakeGame();

            var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3), mode));
            Assert.Equal(new byte[] { 1 }, mod.Read(result.Default, TailTex(3)));
            if (loaded && mode != NewMod) Assert.Equal(new byte[] { 2 }, mod.Read(result.Default, other));
        }
    }

    private static void PartSwitchedByMaterial()
    {
        // The hair loads one material whatever is chosen, and the ears theirs only with the ears on.
        var hair = $"{HairFolder(801, 5)}/material/v0001/mt_c0801h0005_hir_a.mtrl";
        var ears = $"{HairFolder(801, 5)}/material/v0001/mt_c0801h0005_hir_b.mtrl";
        foreach (var mode in EveryMode)
        foreach (var shown in new[] { true, false })
        {
            using var mod = new TempMod();
            mod.Meta(Files([(Model(Hair(801, 5)), "hair.mdl"), .. shown ? [(hair, "a.mtrl")] : Array.Empty<(string, string)>()]),
                Group("Ears", ("On", Files((ears, "b.mtrl"))), ("Off", Files())),
                Group("Colour", ("Red", Files((hair, "a.mtrl"))), ("None", Files())));
            mod.File("hair.mdl", TestAssets.CreateMultiMeshMdl(["/mt_c0801h0005_hir_a.mtrl", "/mt_c0801h0005_hir_b.mtrl"]));
            mod.File("a.mtrl", TestAssets.BuildMtrl(Common));
            mod.File("b.mtrl", TestAssets.BuildMtrl(Common));
            var warned = Plan(mod, new FakeGame(), Hair(801, 5), Hair(801, 7), mode).Diagnostics.Where(d => d.Code == "material_not_loaded").ToList();
            // With no material sure to load, nothing of the hair may show.
            Assert.Equal(shown ? 0 : 2, warned.Count);
            Assert.True(warned.All(d => d.Message.Contains("looks bald")), "the whole hair is gone");
        }
    }

    private static void MadeUpPaths()
    {
        // Default lists the option's hair again under a path the game never asks for, without its material.
        var mtrl = $"{HairFolder(801, 5)}/material/v0001/mt_c0801h0005_hir_b.mtrl";
        foreach (var mode in EveryMode)
        {
            using var mod = new TempMod();
            mod.Meta(Files(("Races/Miqote/" + Model(Hair(801, 5)), "b.mdl")),
                Group("Races", ("Miqote", Files((Model(Hair(801, 5)), "b.mdl"), (mtrl, "b.mtrl")))));
            mod.File("b.mdl", TestAssets.CreateMdl(material: "/mt_c0801h0005_hir_b.mtrl"));
            mod.File("b.mtrl", TestAssets.BuildMtrl(Common));
            var task = Plan(mod, new FakeGame(), Hair(801, 5), Hair(801, 7), mode);
            Assert.True(!task.Diagnostics.Any(d => d.Code == "material_not_loaded"), $"{mode}: the option has its material");
        }
    }

    private static void OriginalMissesMaterial()
    {
        // A name without the hair's own number is not looked for by the planner, only by the game.
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(801, 5)), "hair.mdl")));
        mod.File("hair.mdl", TestAssets.CreateMdl(material: "/Hair base.mtrl"));
        var task = Plan(mod, new FakeGame(), Hair(801, 5), Hair(801, 7));
        var warning = task.Diagnostics.Single(d => d.Code == "material_not_loaded");
        Assert.True(warning.Message.Contains("converted or not"), warning.Message);
    }

    // ── Metadata ────────────────────────────────────────────────────────────

    private static void ClanFaceSwitches()
    {
        static string Shape(int id) => $$"""{"Type":"Shp","Manipulation":{"Slot":"Face","Id":{{id}},"GenderRaceCondition":1401,"Shape":"shpx_{{id}}","Entry":true} }""";
        const string est = """{"Type":"Est","Manipulation":{"Entry":3,"Gender":"Female","Race":"AuRa","SetId":1,"Slot":"Face"} }""";
        foreach (var mode in EveryMode)
        {
            // Penumbra compares a switch's ID with the character's own face (101 for a Xaela), and
            // the game looks the skeleton up for the face whose model it loads (1).
            using var mod = new TempMod();
            mod.Meta(Files((Model(Face(1401, 101)), "face.mdl")) + $$""","Manipulations":[{{Shape(1)}},{{Shape(101)}},{{est}}]""");
            mod.File("face.mdl", TestAssets.CreateMdl(material: "/mt_c1401f0001_fac_a.mtrl"));
            var game = new FakeGame
            {
                ["chara/human/c1401/obj/face/f0101/material/mt_c1401f0101_fac_a.mtrl"] = TestAssets.BuildMtrl(Common),
                ["chara/xls/charadb/faceskeletontemplate.est"] = TestAssets.CreateEst(),
            };

            var result = Apply(mod, game, Plan(mod, game, Face(1401, 101), Face(1401, 102), mode));
            var entries = result.Default.Manipulations!.OfType<JsonObject>().ToList();
            var shapes = entries.Where(m => Json.StringEquals(m["Type"], "Shp"))
                .Select(m => (Json.GetString(m["Manipulation"]!["Shape"]), Json.GetInt(m["Manipulation"]!["Id"], 0))).Order().ToArray();
            var sets = entries.Where(m => Json.StringEquals(m["Type"], "Est"))
                .Select(m => Json.GetInt(m["Manipulation"]!["SetId"], 0)).Order().ToArray();
            Assert.Equal(mode switch
            {
                NewMod   => [("shpx_101", 102)],
                AddToMod => [("shpx_1", 1), ("shpx_101", 101), ("shpx_101", 102)],
                _        => new (string?, int)[] { ("shpx_1", 1), ("shpx_101", 102) },
            }, shapes);
            Assert.Equal(mode == AddToMod ? [1, 2] : new[] { 2 }, sets);
        }
    }

    // ── File swaps ──────────────────────────────────────────────────────────

    private static void SwapLoadsGameFile()
    {
        foreach (var mode in EveryMode)
        {
            // Tail 2 borrows the material of tail 5, for which the mod has one of its own: Penumbra loads the game's.
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(5), "own5.mtrl")) + Swaps((TailMtrl(2), TailMtrl(5))));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
            mod.File("own5.mtrl", TestAssets.BuildMtrl("own5.tex"));
            var game = new FakeGame { [TailMtrl(2)] = TestAssets.BuildMtrl("vanilla2.tex"), [TailMtrl(5)] = TestAssets.BuildMtrl("vanilla5.tex") };

            var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3), mode));
            Assert.Equal("vanilla5.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, TailMtrl(3), game))[0]);
        }
    }

    private static void SwapsCrossed()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl")) + Swaps((TailMtrl(2), TailMtrl(5)), (TailMtrl(5), TailMtrl(2))));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        var game = new FakeGame { [TailMtrl(2)] = TestAssets.BuildMtrl("vanilla2.tex"), [TailMtrl(5)] = TestAssets.BuildMtrl("vanilla5.tex") };

        var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3)));
        Assert.Equal("vanilla5.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, TailMtrl(3), game))[0]);
        // Tail 5 still gets tail 2's.
        Assert.Equal("vanilla2.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, TailMtrl(5), game))[0]);
    }

    private static void SwapVariants()
    {
        // An option's swap for a tail Raen and Xaela both load, neither of which the game has a material for.
        static string Mtrl(ushort id) => $"chara/human/c1401/obj/tail/t{id:D4}/material/v0001/mt_c1401t{id:D4}_a.mtrl";
        foreach (var mode in EveryMode)
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(1401, 2)), "tail.mdl")), Group("Colour", ("Borrowed", Swaps((Mtrl(2), Mtrl(4)))[1..])));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c1401t0002_a.mtrl"));
            var game = new FakeGame { [Mtrl(2)] = TestAssets.BuildMtrl("vanilla2.tex"), [Mtrl(4)] = TestAssets.BuildMtrl("vanilla4.tex") };

            var result = Apply(mod, game, Plan(mod, game, Tail(1401, 2), Tail(1401, 7), mode));
            foreach (var id in new ushort[] { 7, 107 })
            {
                Assert.Equal("vanilla4.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Groups[0].Containers[0], Mtrl(id), game))[0]);
                Assert.Equal("vanilla2.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, Mtrl(id), game))[0]);
            }
        }
    }

    private static void SwapKeepsTextures()
    {
        // The option swaps the tail's material for another one of the game's, which loads the same textures.
        foreach (var mode in EveryMode)
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailTex(2), "n.tex")),
                Group("Material", ("Shiny", Swaps((TailMtrl(2), TailMtrl(2, "b")))[1..])));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
            mod.File("n.tex", [1]);
            var game = new FakeGame
            {
                [TailMtrl(2)] = TestAssets.BuildMtrl(TailTex(2), "vanilla.tex"),
                [TailMtrl(2, "b")] = TestAssets.BuildMtrl(TailTex(2), "shiny.tex"),
                [TailTex(2)] = [9],
            };

            var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3), mode));
            foreach (var (container, other) in new[] { (result.Groups[0].Containers[0], "shiny.tex"), (result.Default, "vanilla.tex") })
            {
                var textures = MtrlFile.ReadTexturePaths(mod.Read(container, TailMtrl(3), game));
                Assert.Equal(other, textures[1]);
                Assert.Equal(TailTex(3), textures[0]);
                Assert.Equal(new byte[] { 1 }, mod.Read(result.Default, textures[0]));
            }
            Assert.Equal(mode == AddToMod, result.Groups[0].Containers[0].SwapEntries().Any(s => s.Key == TailMtrl(2)));
        }
    }

    private static void MalformedBorrowedMaterial()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailTex(2), "n.tex")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("n.tex", [1]);
        var game = new FakeGame { [TailMtrl(2)] = Encoding.ASCII.GetBytes($"no material\0{TailTex(2)}\0") };

        var task = Plan(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.True(task.Diagnostics.Any(d => d is { Code: "malformed_mtrl", IsBlocker: true } && d.Message.Contains("mt_c0801t0002_a.mtrl")),
            task.Diagnostics.Messages());
    }

    // ── Hair skeletons ──────────────────────────────────────────────────────

    private const ushort Skeleton = 5000;
    private static string SkeletonFile(ushort race) => $"chara/human/c{race:D4}/skeleton/hair/h{Skeleton:D4}/skl_c{race:D4}h{Skeleton:D4}.sklb";
    private static string PhysicsFile(ushort race) => $"chara/human/c{race:D4}/skeleton/hair/h{Skeleton:D4}/phy_c{race:D4}h{Skeleton:D4}.phyb";
    private static readonly string HairEst =
        $$""","Manipulations":[{"Type":"Est","Manipulation":{"Entry":{{Skeleton}},"Gender":"Male","Race":"Midlander","SetId":5,"Slot":"Hair"} }]""";

    /// <summary>A game whose Miqo'te women's heads are larger than Midlander men's, with a hair skeleton of their own.</summary>
    private static FakeGame HairGame() => new()
    {
        ["chara/xls/boneDeformer/human.pbd"] = TestAssets.CreatePbd(801, "j_kao", Matrix4x4.CreateScale(1.2f)),
        ["chara/xls/charadb/hairskeletontemplate.est"] = TestAssets.CreateEst((1, 801, 2)),
        ["chara/human/c0801/skeleton/hair/h0002/skl_c0801h0002.sklb"] = [0xAA],
        [$"{HairFolder(101, 5)}/material/v0001/mt_c0101h0005_hir_a.mtrl"] = TestAssets.BuildMtrl(Common),
    };

    /// <summary>Physics whose tips move with the hair, told apart by <paramref name="mark"/>.</summary>
    private static byte[] Physics(byte mark)
    {
        var data = HairRaceConversionTests.Physics();
        data[^1] = mark;
        return data;
    }

    private static void PhysicsPerOption()
    {
        foreach (var mode in EveryMode)
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl"), (SkeletonFile(101), "hair.sklb")) + HairEst, Group("Physics",
                ("Soft", Files((PhysicsFile(101), "soft.phyb"))), ("Stiff", Files((PhysicsFile(101), "stiff.phyb")))));
            mod.File("hair.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: "/mt_c0101h0005_hir_a.mtrl"));
            mod.File("hair.sklb", [1]);
            mod.File("soft.phyb", Physics(1));
            mod.File("stiff.phyb", Physics(2));
            var game = HairGame();

            var task = Plan(mod, game, Hair(101, 5), Hair(801, 5), mode, new FakeSkeletons());
            Assert.True(task.Diagnostics.Any(d => d.Code == "race_skeleton_rebuilt"), task.Diagnostics.Messages());
            var result = Apply(mod, game, task);
            Assert.Equal(new byte[] { 1, 0xEE }, mod.Read(result.Default, SkeletonFile(801)));
            for (var i = 0; i < 2; i++)
            {
                var physics = mod.Read(result.Groups[0].Containers[i], PhysicsFile(801));
                Assert.Equal((byte)(i + 1), physics[^1]);
                Assert.True(!physics.SequenceEqual(Physics((byte)(i + 1))), $"{mode}: option {i} was rebuilt");
            }
        }
    }

    private static void SkeletonPerOption()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl")) + HairEst, Group("Bones",
            ("Few", Files((SkeletonFile(101), "few.sklb"), (PhysicsFile(101), "few.phyb"))),
            ("Many", Files((SkeletonFile(101), "many.sklb"), (PhysicsFile(101), "many.phyb")))));
        mod.File("hair.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: "/mt_c0101h0005_hir_a.mtrl"));
        mod.File("few.sklb", [1]);
        mod.File("many.sklb", [2]);
        mod.File("few.phyb", Physics(1));
        mod.File("many.phyb", Physics(2));
        var game = HairGame();

        // Skeleton 2 rests its hair elsewhere, so each option's physics is measured from its own.
        var task = Plan(mod, game, Hair(101, 5), Hair(801, 5), InPlace, new FakeSkeletons());
        var result = Apply(mod, game, task);
        for (var i = 0; i < 2; i++)
        {
            var option = result.Groups[0].Containers[i];
            Assert.Equal(new byte[] { (byte)(i + 1), 0xEE }, mod.Read(option, SkeletonFile(801)));
            var physics = mod.Read(option, PhysicsFile(801));
            Assert.Equal((byte)(i + 1), physics[^1]);
            Assert.True(!physics.SequenceEqual(Physics((byte)(i + 1))), $"option {i} was rebuilt");
        }
        Assert.Equal(1, task.Diagnostics.Count(d => d.Code == "race_skeleton_rebuilt"));

        // One that cannot be rebuilt is copied as it is, and said.
        using var broken = new TempMod();
        broken.Meta(Files((Model(Hair(101, 5)), "hair.mdl")) + HairEst, Group("Bones",
            ("Few", Files((SkeletonFile(101), "few.sklb"))), ("Broken", Files((SkeletonFile(101), "broken.sklb")))));
        broken.File("hair.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: "/mt_c0101h0005_hir_a.mtrl"));
        broken.File("few.sklb", [1]);
        broken.File("broken.sklb", [0xFF]);
        task = Plan(broken, game, Hair(101, 5), Hair(801, 5), InPlace, new FakeSkeletons());
        Assert.True(task.Diagnostics.Any(d => d.Code == "race_skeleton_copied" && d.Message.Contains("broken.sklb")), "the copied file is named");
        result = Apply(broken, game, task);
        Assert.Equal(new byte[] { 1, 0xEE }, broken.Read(result.Groups[0].Containers[0], SkeletonFile(801)));
        Assert.Equal(new byte[] { 0xFF }, broken.Read(result.Groups[0].Containers[1], SkeletonFile(801)));
    }

    /// <summary>Skeleton files of one byte: 0xFF is unreadable, and every other holds the head and a hair bone placed by it.</summary>
    private sealed class FakeSkeletons : IHairSkeletonFiles
    {
        public SkeletonDescription Describe(byte[] sklb) => sklb[0] == 0xFF
            ? throw new InvalidDataException("Not a skeleton.")
            : new SkeletonDescription("skeleton",
            [
                new SkeletonBone("j_kao", -1, new BoneTransform(new Vector3(0, 1.4f, 0), Quaternion.Identity, Vector3.One)),
                new SkeletonBone("j_ex_hair_01_a", 0, new BoneTransform(new Vector3(0.1f * sklb[0], 0, 0), Quaternion.Identity, Vector3.One)),
                new SkeletonBone("j_ex_hair_01_b", 1, new BoneTransform(new Vector3(0.1f, 0, 0), Quaternion.Identity, Vector3.One)),
            ], [], [], []);

        public byte[] Write(byte[] source, byte[] template, ImmutableArray<SkeletonBone> bones) => [.. source, 0xEE];
    }

    // ── Writing and checking ────────────────────────────────────────────────

    private static void DollarPaths()
    {
        foreach (var mode in EveryMode)
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(801, 2)), "$$ Tail/" + Model(Tail(801, 2))), (TailMtrl(2), "$& Tail/" + TailMtrl(2))));
            mod.File("$$ Tail/" + Model(Tail(801, 2)), TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
            mod.File("$& Tail/" + TailMtrl(2), TestAssets.BuildMtrl(Common));
            var game = new FakeGame();

            var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3), mode));
            _ = mod.Read(result.Default, Model(Tail(801, 3)));
            _ = mod.Read(result.Default, TailMtrl(3));
        }
    }

    private static void MissingFileReported()
    {
        using var mod = new TempMod();
        // Default's texture was never there, which is not the conversion's doing; the material goes missing after it.
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(2), "a.mtrl"), (TailTex(2), "never.tex")),
            Group("Normal", ("Strong", Files((TailTex(2), "strong.tex")))));
        mod.File("strong.tex", [1]);
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("a.mtrl", TestAssets.BuildMtrl(TailTex(2)));
        var game = new FakeGame();
        var task = Plan(mod, game, Tail(801, 2), Tail(801, 3));
        Apply(mod, game, task);

        File.Delete(Path.Combine(mod.Path, "a.mtrl"));
        var hit = CustomizationExecutor.VerifyConverted(task, task, []).Single();
        Assert.Equal("missing", hit.HitType);
        Assert.True(hit.Detail.Contains(TailMtrl(3)), hit.Detail);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static ConversionTask Plan(TempMod mod, IGameFileProvider game, CustomizationPathEndpoint source, CustomizationPathEndpoint target,
        ConversionOutputMode mode = InPlace, IHairSkeletonFiles? skeletons = null)
    {
        var task = new ConversionTask
        {
            Kind = source.Kind, TargetCustomizationKind = target.Kind, OutputMode = mode, ModDirectory = mod.Path,
            SourceGenderRace = source.GenderRace, OldIdPadded = source.ModelId.ToString("D4"),
            TargetGenderRace = target.GenderRace, NewIdPadded = target.ModelId.ToString("D4"),
        };
        new CustomizationPlanner(game, hairSkeletons: skeletons).Plan(task);
        ConversionPlanValidator.Finalize(task);
        return task;
    }

    /// <summary>Writes the plan into the mod's own folder and checks it, as the plugin does in its staged copy.</summary>
    private static PenumbraMod Apply(TempMod mod, IGameFileProvider game, ConversionTask task)
    {
        Assert.True(!task.HasBlockers, task.ErrorMessage ?? "blocked");
        CustomizationExecutor.Apply(task, _ => { });
        if (task.PlanMode.IsNewMod())
            CustomizationOutput.KeepOnly(mod.Path, task.CustomizationOutputKeys, CustomizationExecutor.Target(task), null, game.ReadFile);
        var hits = task.PlanMode.KeepsSource()
            ? CustomizationExecutor.VerifyAdded(task, mod.Path, [])
            : CustomizationExecutor.VerifyConverted(task, task, []);
        Assert.True(hits.Count == 0, $"{task.OutputMode}: {string.Join(" ", hits.Select(h => h.Detail))}");
        return PenumbraMod.Load(mod.Path);
    }

    private static string Files(params (string Key, string Local)[] files)
        => $$"""
            "Files":{ {{string.Join(",", files.Select(f => $"\"{f.Key}\":\"{f.Local}\""))}} }
            """;

    private static string Swaps(params (string Key, string Path)[] swaps)
        => "," + Files(swaps).Replace("\"Files\"", "\"FileSwaps\"");

    private static string Group(string name, params (string Name, string Data)[] options)
    {
        var entries = options.Select(o => $$"""{"Name":"{{o.Name}}",{{o.Data}} }""");
        return $$"""{"Name":"{{name}}","Type":"Multi","Options":[{{string.Join(",", entries)}}]}""";
    }

    /// <summary>A mod folder named <paramref name="name"/> in a temporary one of its own.</summary>
    private sealed class TempMod : IDisposable
    {
        private readonly TempDir _parent = new();

        public TempMod(string name = "mod") => Directory.CreateDirectory(Path = System.IO.Path.Combine(_parent.Path, name));

        public string Path { get; }

        public void Meta(string data, params string[] groups)
            => File(PenumbraMod.MetaFileName, Encoding.UTF8.GetBytes(
                $$"""{"FileVersion":4,"Name":"Mod","DefaultData":{ {{data}} },"Groups":[{{string.Join(",", groups)}}]}"""));

        public void File(string relative, byte[] bytes)
        {
            var full = System.IO.Path.Combine(Path, GamePath.ToLocal(relative));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllBytes(full, bytes);
        }

        /// <summary>
        /// What <paramref name="container"/> loads at a game path: its file, or for a swap what
        /// <paramref name="game"/> has at the path it names.
        /// </summary>
        public byte[] Read(ModContainer container, string gamePath, IGameFileProvider? game = null)
        {
            foreach (var (key, local) in container.FileEntries())
                if (key.Equals(gamePath, StringComparison.OrdinalIgnoreCase))
                    return System.IO.File.ReadAllBytes(System.IO.Path.Combine(Path, GamePath.ToLocal(local)));
            foreach (var (key, swapped) in container.SwapEntries())
                if (key.Equals(gamePath, StringComparison.OrdinalIgnoreCase) && game?.ReadFile(swapped) is { } bytes)
                    return bytes;
            throw new Exception($"{container.Label} has nothing at {gamePath}.");
        }

        public void Dispose() => _parent.Dispose();
    }
}
