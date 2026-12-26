using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;

/// <summary>
/// The planner's rarer decisions: what it refuses, what it warns of and in which words, and the
/// options, skeletons and material folders only some mods and races need.
/// </summary>
internal static partial class CustomizationPlannerTests
{
    private static readonly (string Name, Action Run)[] Branches =
    [
        ("Planner: a conversion between things that do not go together is refused with the reason", ImpossibleConversions),
        ("Planner: a root of textures only is left to the texture fan-out", TexturesOnlyRefused),
        ("Planner: a root the mod has nothing of, or only swaps of, is refused", NothingToConvert),
        ("Planner: a file the mod names without having it is reported and skipped", MissingFileSkipped),
        ("Planner: a material of the mod's that cannot be rewritten stops the plan", MalformedOwnMaterial),
        ("Planner: without the game's files only what the mod holds is converted", WithoutGameFiles),
        ("Planner: a new name another file has gets a number", NewNameTaken),
        ("Planner: a file only its folder ties to the source is renamed, the definition left alone", FileNothingRedirects),
        ("Planner: other items' entries that name no file of the mod's are left alone", EntriesWithoutFile),
        ("Planner: a description that names the source follows it, except beside the source", DescriptionFollows),
        ("Planner: the conversions of a run are planned as each would be alone", RunPlannedAsAlone),

        ("Planner: the converted item's own option takes the new files and leaves the rest", OwnOptionTakesNewFiles),
        ("Planner: the converted item's own option takes its metadata", OwnOptionTakesMetadata),
        ("Planner: the converted item's own option goes beside a lone option", OwnOptionBesideLoneOption),
        ("Planner: no own option when each option has a model of its own", OwnOptionRefused),
        ("Planner: a material only some options have stays out of the own option", OwnOptionKeepsSome),

        ("Planner: a material two tails load follows the textures that move, a model gets a copy", SharedFilesFollow),
        ("Planner: a hair without a model in the mod keeps the material the game's model loads", VanillaModelPicksMaterial),
        ("Planner: two source paths with one file take the target's one path", SameFileTwice),
        ("Planner: two source paths swapped to different files are a conflict", DifferentSwapsClash),
        ("Planner: two hair materials the models load keep a name each", HairMaterialsNamedApart),
        ("Planner: a target path the mod has already is a conflict", TargetPathTaken),
        ("Planner: a material only the other clan has is taken for this one, and said", MaterialOfOtherClan),
        ("Planner: a material nobody has stops the plan", MaterialOfNobody),
        ("Planner: a material named after another hair that nobody has is only a warning", MaterialOfAnotherHair),
        ("Planner: two game materials taking one name get a name each", GameMaterialsNamedApart),
        ("Planner: Default gets the game's texture where only an option has the mod's", TextureFallback),
        ("Planner: a swapped material's copy reaches the other clan", SwapCopyForOtherClan),
        ("Planner: a skin material on a hair is not looked for in the hair's folder", SkinMaterialOnHair),
        ("Planner: a model only at a path the game never asks for is not checked for materials", MadeUpPathOnly),
        ("Planner: a target model the mod keeps is the one checked for materials", KeptTargetModelChecked),

        ("Planner: of a Hrothgar tail's fur folders the tail's own number is converted", FurFolderOfTheTail),
        ("Planner: of fur folders without the tail's number the first is converted", FirstFurFolder),
        ("Planner: a Hrothgar tail target gets the material in all five fur folders", AllFurFolders),
        ("Planner: fur folders with a material each keep their own", FurFoldersKeepTheirOwn),

        ("Planner: only the skeleton entry of this very hair moves", OnlyThisHairsSkeletonEntry),
        ("Planner: numbers written as text are converted as text", NumbersAsText),
        ("Planner: only the shape switches of this very hair move, with their race", OnlyThisHairsShapes),
        ("Planner: a skeleton only the game's table names is written for the target", GameSkeletonWritten),
        ("Planner: a skeleton entry is written into a definition without any data", SkeletonEntryOnly),
        ("Planner: a target the mod gives a skeleton keeps it", TargetSkeletonKept),
        ("Planner: a skeleton table that is missing or broken is reported", SkeletonTableUnusable),
        ("Planner: a skeleton the target race lacks is reported and not written", SkeletonMissingForRace),
        ("Planner: physics bones of a skeleton the target does not load are reported", PhysicsBonesOfAnotherSkeleton),
        ("Planner: a face skeleton the target race lacks becomes its own", FaceSkeletonReplaced),
        ("Planner: an option's face skeleton is replaced without a second warning", FaceSkeletonOfOption),
        ("Planner: a face skeleton entry is kept where there is no better one", FaceSkeletonKept),

        ("Planner: a hair skeleton the target race has is not copied", RaceHasHairSkeleton),
        ("Planner: a hair skeleton that cannot be rebuilt is copied, with the reason", SkeletonCopiedReasons),
        ("Planner: physics that cannot be adjusted is copied, and said", PhysicsCopied),
        ("Planner: physics of a skeleton that was not rebuilt is copied with it", PhysicsOfCopiedSkeleton),

        ("Planner: no deformation between races without the game's table", DeformationTableUnusable),
        ("Planner: the races' skeletons decide where unknown bones go", SkeletonsResolveBones),
        ("Planner: a face's neck is fitted to the first face the target race has", NeckFitted),
        ("Planner: a neck that cannot be fitted is reported", NeckNotFitted),
        ("Planner: meshes without bones keep their shape, and that is said", UnskinnedMeshes),
        ("Planner: models no race conversion can change stop it, each with its code", UnusableModels),
        ("Planner: tail bones on Viera ears are reported", TailBonesOnEars),
        ("Planner: a model that is old or unreadable is converted within its race, without its parts", ModelsWithoutParts),

        ("Executor: a source path in a list, and a redirect with brackets in its path, are changed as planned", ListsAndBrackets),
        ("Executor: a plan is not written over a mod that changed since", ModChangedSince),
        ("Executor: whatever is left of the source is listed", LeftoversListed),
        ("Executor: a material others load too is no leftover", SharedMaterialIsNoLeftover),
        ("Executor: an option whose file is outside the mod folder does not stop a new mod", OptionOutsideLeftOut),
    ];

    /// <summary>A material name every race's own skin answers to, so a model needs no other.</summary>
    private const string Skin = "/mt_c0101b0001_a.mtrl";

    private const string HairTable = "chara/xls/charadb/hairskeletontemplate.est", FaceTable = "chara/xls/charadb/faceskeletontemplate.est",
        DeformerTable = "chara/xls/boneDeformer/human.pbd";

    private static string SkeletonOf(string kind, ushort race, ushort id)
        => $"chara/human/c{race:D4}/skeleton/{kind}/{kind[0]}{id:D4}/skl_c{race:D4}{kind[0]}{id:D4}.sklb";

    // ── What is refused ─────────────────────────────────────────────────────

    private static void ImpossibleConversions()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: Skin));
        void Refused(string reason, AssetKind kind, ushort? race, AssetKind? targetKind, ushort? targetRace, string id = "0003")
        {
            var task = new ConversionTask
            {
                Kind = kind, TargetCustomizationKind = targetKind, OutputMode = InPlace, ModDirectory = mod.Path,
                SourceGenderRace = race, OldIdPadded = "0002", TargetGenderRace = targetRace, NewIdPadded = id,
            };
            Assert.Equal(reason, Assert.Throws<InvalidDataException>(() => new CustomizationPlanner(new FakeGame()).Plan(task)).Message);
        }

        Refused("Gear is not a customization asset kind.", AssetKind.Gear, 801, null, 801);
        Refused("Unsupported customization conversion: Hair -> Tail.", AssetKind.Hair, 801, AssetKind.Tail, 801);
        Refused("Source and target playable race/gender codes are required.", AssetKind.Tail, null, null, 801);
        Refused("Source and target playable race/gender codes are required.", AssetKind.Tail, 801, null, null);
        Refused("Tail is not valid for Midlander Male (c0101).", AssetKind.Tail, 101, null, 801);
        Refused("Tail is not valid for Midlander Female (c0201).", AssetKind.Tail, 801, null, 201);
        Refused("Lalafell can only be converted to and from other Lalafell.", AssetKind.Hair, 801, null, 1101);
        Refused("Invalid ID: x", AssetKind.Tail, 801, null, 801, "x");
        Refused("Source and target customization roots are identical.", AssetKind.Tail, 801, null, 801, "0002");
        // Without a target kind it is the source's, and so it is when that is said.
        Refused("Source and target customization roots are identical.", AssetKind.Tail, 801, AssetKind.Tail, 801, "0002");
    }

    private static void TexturesOnlyRefused()
    {
        using var mod = new TempMod();
        mod.Meta(Files((TailTex(2), "n.tex")));
        mod.File("n.tex", [1]);
        Assert.Equal("This root only holds textures or materials; choose where to add its paths instead.",
            Assert.Throws<InvalidDataException>(() => Plan(mod, new FakeGame(), Tail(801, 2), Tail(801, 3))).Message);
    }

    private static void NothingToConvert()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 9)), "tail.mdl")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: Skin));
        Assert.Equal("No tail root matched c0801/t0002.",
            Assert.Throws<InvalidDataException>(() => Plan(mod, new FakeGame(), Tail(801, 2), Tail(801, 3))).Message);

        mod.Meta(Files((Model(Tail(801, 9)), "tail.mdl")) + Swaps((Model(Tail(801, 2)), Model(Tail(801, 5)))));
        Assert.Equal("This tail root only holds file swaps, which cannot be converted. Convert the mod it swaps to instead.",
            Assert.Throws<InvalidDataException>(() => Plan(mod, new FakeGame(), Tail(801, 2), Tail(801, 3))).Message);

        // Its only file lies outside the mod folder: the reason, not that there is none.
        mod.Meta(Files((Model(Tail(801, 2)), "../elsewhere/tail.mdl")));
        Assert.True(Assert.Throws<InvalidDataException>(() => Plan(mod, new FakeGame(), Tail(801, 2), Tail(801, 3))).Message
            .StartsWith("Path escapes the authorized root: "), "the path is named");
    }

    private static void MissingFileSkipped()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailTex(2), "sub/never.tex")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: Skin));
        var game = new FakeGame();
        var task = Plan(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.Equal(new[] { new PlanDiagnostic("missing_local_file",
            "The mod redirects a game path under this root to 'sub\\never.tex', which does not exist; it is skipped.", false) }, task.Diagnostics.ToArray());
        Assert.Equal(new[] { "sub\\never.tex" }, task.MissingLocalFiles.ToArray());
        // The path itself moves all the same.
        Assert.Equal(new[] { $"{Model(Tail(801, 3))} = tail.mdl", $"{TailTex(3)} = sub/never.tex" }, Entries(Apply(mod, game, task).Default));
    }

    private static void MalformedOwnMaterial()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(2), "a.mtrl"), (TailTex(2), "n.tex")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("a.mtrl", Encoding.ASCII.GetBytes($"no material\0{TailTex(2)}\0"));
        mod.File("n.tex", [1]);
        Assert.Equal(new[] { new PlanDiagnostic("malformed_mtrl", "a.mtrl: Unsupported MTRL signature.", true) },
            Plan(mod, new FakeGame(), Tail(801, 2), Tail(801, 3)).Diagnostics.ToArray());
    }

    private static void WithoutGameFiles()
    {
        using var tail = new TempMod();
        tail.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(2), "a.mtrl")));
        tail.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        tail.File("a.mtrl", TestAssets.BuildMtrl(Common));
        var task = Run(Input(tail, Tail(801, 2), Tail(801, 3), InPlace), null);
        Assert.Equal(0, task.Diagnostics.Count);
        Assert.Equal(new[] { $"{TailMtrl(3)} = a.mtrl", $"{Model(Tail(801, 3))} = tail.mdl" }, Entries(Apply(tail, new FakeGame(), task).Default));

        static string[] Codes(ConversionTask planned) => planned.Diagnostics.Select(d => d.Code).ToArray();
        // Whether the game has the hair's material cannot be told, so nothing is said of it.
        using var hair = new TempMod();
        hair.Meta(Files((Model(Hair(101, 5)), "hair.mdl")));
        hair.File("hair.mdl", TestAssets.CreateMdl(material: "/Hair base.mtrl"));
        Assert.Equal(new[] { "est_unavailable" }, Codes(Run(Input(hair, Hair(101, 5), Hair(101, 7), InPlace), null)));
        Assert.Equal(new[] { "pbd_missing", "est_unavailable" }, Codes(Run(Input(hair, Hair(101, 5), Hair(801, 7), InPlace), null)));
        hair.File("hair.mdl", TestAssets.CreateMdl(material: "/mt_c0101h0005_hir_a.mtrl"));
        Assert.Equal(new[] { "missing_material_dependency", "est_unavailable" }, Codes(Run(Input(hair, Hair(101, 5), Hair(101, 7), InPlace), null)));
    }

    // ── Names and other entries ─────────────────────────────────────────────

    private static void NewNameTaken()
    {
        // The new name and the first number after it are taken by files nothing loads.
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), Model(Tail(801, 2)))));
        mod.File(Model(Tail(801, 2)), TestAssets.CreateMdl(material: Skin));
        mod.File(Model(Tail(801, 3)), [3]);
        mod.File(Model(Tail(801, 3)).Replace(".mdl", "_2.mdl"), [4]);
        var game = new FakeGame();
        var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3)));
        Assert.Equal(new[] { $"{Model(Tail(801, 3))} = {Model(Tail(801, 3)).Replace(".mdl", "_3.mdl")}" }, Entries(result.Default));
        Assert.Equal(new byte[] { 3 }, File.ReadAllBytes(Path.Combine(mod.Path, Model(Tail(801, 3)))));
    }

    private static void FileNothingRedirects()
    {
        using var mod = new TempMod();
        mod.Meta(Files());
        mod.File(Model(Tail(801, 2)), TestAssets.CreateMdl(material: Skin));
        var before = File.ReadAllText(Path.Combine(mod.Path, "meta.json"));
        var game = new FakeGame();
        var task = Plan(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.Equal(0, task.PlannedJsonChanges.Count);
        Assert.Equal(0, task.OutputModels.Count);
        Apply(mod, game, task);
        Assert.True(File.Exists(Path.Combine(mod.Path, Model(Tail(801, 3)))), "the file is renamed");
        Assert.True(!Directory.Exists(Path.Combine(mod.Path, "chara/human/c0801/obj/tail/t0002")), "the empty folder is gone");
        Assert.Equal(before, File.ReadAllText(Path.Combine(mod.Path, "meta.json")));
    }

    private static void EntriesWithoutFile()
    {
        // Two paths outside the mod folder and a number, all for another tail.
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (Model(Tail(801, 9)), "C:/elsewhere/tail.mdl"), (TailMtrl(9), "../elsewhere/tail.mtrl"),
            (TailTex(9), "5")).Replace("\"5\"", "5"));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: Skin));
        var game = new FakeGame();
        var task = Plan(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.Equal(0, task.Diagnostics.Count);
        Assert.Equal(new[] { Model(Tail(801, 3)) }, task.OutputModels.Single().GamePaths.ToArray());
        CustomizationExecutor.Apply(task, _ => { });
        var files = PenumbraMod.Load(mod.Path).Default.Files!;
        Assert.Equal("tail.mdl", Json.GetString(files[Model(Tail(801, 3))]));
        Assert.Equal("C:/elsewhere/tail.mdl", Json.GetString(files[Model(Tail(801, 9))]));
        Assert.Equal("../elsewhere/tail.mtrl", Json.GetString(files[TailMtrl(9)]));
        Assert.Equal(5, Json.GetInt(files[TailTex(9)], 0));
    }

    private static void DescriptionFollows()
    {
        const string group = """{"Name":"Notes","Description":"Replaces c0801/obj/tail/t0002, not t0002 or c0801/obj/tail/t0009.","Type":"Multi","Options":[]}""";
        foreach (var mode in new[] { InPlace, AddToMod })
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl")), group);
            mod.File("tail.mdl", TestAssets.CreateMdl(material: Skin));
            var game = new FakeGame();
            var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3), mode));
            Assert.Equal($"Replaces c0801/obj/tail/{(mode == InPlace ? "t0003" : "t0002")}, not t0002 or c0801/obj/tail/t0009.",
                Json.GetString(result.Groups[0].Node["Description"]));
        }
    }

    // ── The converted item's own option ─────────────────────────────────────

    private static readonly ConvertedOptionRequest OwnOption = new("Other tail", "Made by a test.");

    private static ConversionTask PlanWithOption(TempMod mod, IGameFileProvider game, CustomizationPathEndpoint source, CustomizationPathEndpoint target)
    {
        var task = Input(mod, source, target, AddToMod);
        task.ConvertedOption = OwnOption;
        task.UsesConvertedOption = true;
        return Run(task, game);
    }

    private static void OwnOptionTakesNewFiles()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(2), "a.mtrl"), (TailTex(2), "n.tex")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("a.mtrl", TestAssets.BuildMtrl(TailTex(2)));
        mod.File("n.tex", [1]);
        var game = new FakeGame();

        var task = PlanWithOption(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.Equal(0, task.Diagnostics.Count);
        var change = task.PlannedJsonChanges.Single().Changes[^1];
        Assert.Equal(("<root>.Groups", "converted_option", "2 new files", "Converted / Other tail (new option, switched on)"),
            (change.JsonPath, change.ChangeType, change.OldValue, change.NewValue));
        var data = JsonSerializer.Deserialize<CustomizationExecutor.ConvertedOptionData>(change.Data!)!;
        Assert.Equal((OwnOption.Name, OwnOption.Description), (data.Name, data.Description));
        Assert.Equal(new[] { "a_c0801t0003.mtrl", "tail_c0801t0003.mdl" }, data.Files);
        Assert.Equal(new[] { new ConvertedOptionPlacement("Converted", "Other tail", false, true) }, task.ConvertedPlacements.ToArray());
        Assert.Equal(new[] { "Converted / Other tail" }, task.OutputModels.Single().Options.ToArray());

        var result = Apply(mod, game, task);
        // The mod's own texture is loaded by both, so it stays beside the source's.
        Assert.Equal(new[] { $"{Model(Tail(801, 2))} = tail.mdl", $"{TailTex(2)} = n.tex", $"{TailTex(3)} = n.tex", $"{TailMtrl(2)} = a.mtrl" }.Order(StringComparer.Ordinal).ToArray(),
            Entries(result.Default));
        Assert.Equal(new[] { $"{TailMtrl(3)} = a_c0801t0003.mtrl", $"{Model(Tail(801, 3))} = tail_c0801t0003.mdl" }, Entries(result.Groups.Single().Containers.Single()));
        Assert.Equal(TailTex(3), MtrlFile.ReadTexturePaths(mod.Read(result.Groups[0].Containers[0], TailMtrl(3)))[0]);
    }

    private static void OwnOptionTakesMetadata()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl")) + Manipulations(Est("Hair", "Midlander", "Male", 5, 50)));
        mod.File("hair.mdl", TestAssets.CreateMdl(material: Skin));
        var game = new FakeGame { [SkeletonOf("hair", 101, 50)] = [1] };

        var task = PlanWithOption(mod, game, Hair(101, 5), Hair(101, 7));
        Assert.Equal("1 new file, 1 metadata entry", task.PlannedJsonChanges.Single().Changes[^1].OldValue);
        var result = Apply(mod, game, task);
        Assert.Equal(new[] { "Hair Midlander Male 5 = 50" }, Skeletons(result.Default));
        Assert.Equal(new[] { "Hair Midlander Male 7 = 50" }, Skeletons(result.Groups[0].Containers[0]));
    }

    private static void OwnOptionBesideLoneOption()
    {
        using var mod = new TempMod();
        mod.Meta(Files(), Group("Tail", ("On", Files((Model(Tail(801, 2)), "tail.mdl")))).Replace("\"Multi\"", "\"Single\""));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: Skin));
        var game = new FakeGame();

        var task = PlanWithOption(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.Equal("Tail / Other tail (new option, switched on; the group becomes multi-select)", task.PlannedJsonChanges.Single().Changes[^1].NewValue);
        Assert.Equal(new[] { new ConvertedOptionPlacement("Tail", "Other tail", true, false) }, task.ConvertedPlacements.ToArray());
        var group = Apply(mod, game, task).Groups.Single();
        Assert.Equal("Multi", group.Type);
        Assert.Equal(new[] { $"{Model(Tail(801, 2))} = tail.mdl" }, Entries(group.Containers[0]));
        Assert.Equal(new[] { $"{Model(Tail(801, 3))} = tail_c0801t0003.mdl" }, Entries(group.Containers[1]));
    }

    private static void OwnOptionRefused()
    {
        using var mod = new TempMod();
        mod.Meta(Files(), Group("Style", ("Long", Files((Model(Tail(801, 2)), "long.mdl"))), ("Short", Files((Model(Tail(801, 2)), "short.mdl")))));
        mod.File("long.mdl", TestAssets.CreateMdl(material: Skin));
        mod.File("short.mdl", TestAssets.CreateMdl(material: Skin, twoBones: true));
        var game = new FakeGame();

        var task = PlanWithOption(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.Equal(new[] { new PlanDiagnostic("converted_option_refused",
            $"The converted tail gets no option of its own: its model, {Model(Tail(801, 3))}, stays in the options that have it, since " +
            "the mod's options each load a file of their own for it. Everything is added beside the original's.", false) }, task.Diagnostics.ToArray());
        Assert.Equal(0, task.ConvertedPlacements.Count);
        Assert.Equal(new[] { "Style / Long", "Style / Short" }, task.OutputModels.SelectMany(m => m.Options).ToArray());
        var group = Apply(mod, game, task).Groups.Single();
        Assert.Equal(new[] { $"{Model(Tail(801, 2))} = short.mdl", $"{Model(Tail(801, 3))} = short_c0801t0003.mdl" }, Entries(group.Containers[1]));
    }

    private static void OwnOptionKeepsSome()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailTex(2), "n.tex")), Group("Colour", ("Red", Files((TailMtrl(2), "red.mtrl")))));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("red.mtrl", TestAssets.BuildMtrl(TailTex(2)));
        mod.File("n.tex", [1]);
        var game = new FakeGame();

        var task = PlanWithOption(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.Equal(new[] { new PlanDiagnostic("converted_option_kept",
            $"{TailMtrl(3)} stays beside the original's, in the options that have it, since only some of the mod's options load it.", false) },
            task.Diagnostics.ToArray());
        Assert.Equal("1 new file", task.PlannedJsonChanges.Single().Changes[^1].OldValue);
        var result = Apply(mod, game, task);
        Assert.Equal(new[] { $"{TailMtrl(2)} = red.mtrl", $"{TailMtrl(3)} = red_c0801t0003.mtrl" }, Entries(result.Groups[0].Containers[0]));
        Assert.Equal(new[] { $"{Model(Tail(801, 3))} = tail_c0801t0003.mdl" }, Entries(result.Groups[1].Containers[0]));
    }

    // ── Files and materials ─────────────────────────────────────────────────

    private static void SharedFilesFollow()
    {
        // Tail 9 loads tail 2's model, and its material with tail 2's texture.
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (Model(Tail(801, 9)), "tail.mdl"), (TailMtrl(2), "a.mtrl"), (TailMtrl(9), "a.mtrl"), (TailTex(2), "n.tex")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("a.mtrl", TestAssets.BuildMtrl(TailTex(2), Common));
        mod.File("n.tex", [1]);
        var game = new FakeGame();
        var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3)));
        Assert.Equal(new[]
        {
            $"{TailMtrl(3)} = a.mtrl", $"{Model(Tail(801, 3))} = tail_c0801t0003.mdl", $"{TailTex(3)} = n.tex",
            $"{TailMtrl(9)} = a.mtrl", $"{Model(Tail(801, 9))} = tail.mdl",
        }, Entries(result.Default));
        Assert.Equal(new[] { TailTex(3), Common }, MtrlFile.ReadTexturePaths(mod.Read(result.Default, TailMtrl(9))).ToArray());
        Assert.Equal("/mt_c0801t0002_a.mtrl", ResourceReferences.ReadMdlMaterials(mod.Read(result.Default, Model(Tail(801, 9))))[0]);
        Assert.Equal("/mt_c0801t0003_a.mtrl", ResourceReferences.ReadMdlMaterials(mod.Read(result.Default, Model(Tail(801, 3))))[0]);
    }

    private static string SharedHair(string name) => $"{HairFolder(201, 120)}/material/v0001/mt_c0201h0120_{name}.mtrl";
    private static readonly string SharedHairTarget = $"{HairFolder(201, 130)}/material/v0001/mt_c0201h0130_c0801_hir_a.mtrl";

    private static void VanillaModelPicksMaterial()
    {
        using var mod = new TempMod();
        mod.Meta(Files((SharedHair("hir_a"), "plain.mtrl"), (SharedHair("c0201_hir_a"), "named.mtrl")));
        mod.File("plain.mtrl", TestAssets.BuildMtrl("plain.tex"));
        mod.File("named.mtrl", TestAssets.BuildMtrl("named.tex"));
        foreach (var known in new[] { false, true })
        {
            var game = HairTables();
            if (known) game[Model(Hair(201, 120))] = TestAssets.CreateMdl(material: "/mt_c0201h0120_c0201_hir_a.mtrl");
            var task = Plan(mod, game, Hair(201, 120), Hair(201, 130), AddToMod);
            Assert.Equal(known ? [] : new[] { "target_conflict" }, task.Diagnostics.Select(d => d.Code).ToArray());
            if (!known) continue;
            var result = Apply(mod, game, task);
            Assert.Equal("named.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, SharedHairTarget.Replace("c0801", "c0201")))[0]);
            Assert.Equal("plain.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, SharedHair("hir_a")))[0]);
        }
    }

    /// <summary>Two options with a hair each, one naming the Miqo'te's own material and one the plain name.</summary>
    private static void SharedHairMod(TempMod mod, string data)
    {
        mod.Meta(data, Group("Style",
            ("Long", Files((Model(Hair(801, 120)), "long.mdl"))), ("Short", Files((Model(Hair(801, 120)), "short.mdl")))));
        mod.File("long.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0120_c0801_hir_a.mtrl"));
        mod.File("short.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0120_hir_a.mtrl"));
    }

    private static void SameFileTwice()
    {
        using var mod = new TempMod();
        SharedHairMod(mod, Files((SharedHair("c0801_hir_a"), "one.mtrl"), (SharedHair("hir_a"), "One.mtrl")));
        mod.File("one.mtrl", TestAssets.BuildMtrl("one.tex"));
        var game = HairTables();
        var task = Plan(mod, game, Hair(801, 120), Hair(801, 130));
        Assert.Equal(0, task.Diagnostics.Count);
        Assert.Equal("one.tex", MtrlFile.ReadTexturePaths(mod.Read(Apply(mod, game, task).Default, SharedHairTarget))[0]);
    }

    private static void DifferentSwapsClash()
    {
        using var mod = new TempMod();
        string x = $"{HairFolder(201, 121)}/material/v0001/mt_c0201h0121_hir_a.mtrl", y = $"{HairFolder(201, 122)}/material/v0001/mt_c0201h0122_hir_a.mtrl";
        mod.Meta(Files((Model(Hair(801, 120)), "hair.mdl")) + Swaps((SharedHair("c0801_hir_a"), x), (SharedHair("hir_a"), y)));
        mod.File("hair.mdl", TestAssets.CreateMdl(material: Skin));
        // Alike in content, which only the game could tell.
        var game = new FakeGame { [HairTable] = TestAssets.CreateEst(), [x] = TestAssets.BuildMtrl("one.tex"), [y] = TestAssets.BuildMtrl("one.tex") };
        Assert.Equal(new[] { new PlanDiagnostic("target_conflict",
            $"Different files of the source would take the same path of the target, such as {SharedHairTarget}; " +
            "only one of them would be left. Remove one from the mod, or give each its own option.", true) },
            Plan(mod, game, Hair(801, 120), Hair(801, 130)).Diagnostics.ToArray());
    }

    private static void HairMaterialsNamedApart()
    {
        // From the shared root, and from a hair's own, whose files are renamed as well.
        foreach (var (id, race) in new (ushort, ushort)[] { (120, 201), (5, 801) })
        foreach (var mode in new[] { InPlace, AddToMod })
        {
            using var mod = new TempMod();
            var to = (ushort)(id + 1);
            string Name(ushort hair, string end) => $"mt_c{race:D4}h{hair:D4}_{end}.mtrl";
            string Key(ushort hair, string end) => $"{HairFolder(race, hair)}/material/v0001/{Name(hair, end)}";
            string tagged = Key(id, "c0801_hir_a"), plain = Key(id, "hir_a");
            mod.Meta(Files((tagged, tagged), (plain, plain)), Group("Style",
                ("Long", Files((Model(Hair(801, id)), "long.mdl"))), ("Short", Files((Model(Hair(801, id)), "short.mdl")))));
            mod.File("long.mdl", TestAssets.CreateMdl(material: "/" + Name(id, "c0801_hir_a")));
            mod.File("short.mdl", TestAssets.CreateMdl(material: "/" + Name(id, "hir_a")));
            mod.File(tagged, TestAssets.BuildMtrl("tagged.tex"));
            mod.File(plain, TestAssets.BuildMtrl("plain.tex"));
            // The first free name is the game's.
            var game = HairTables();
            game[Key(to, "c0801_hir_ab")] = TestAssets.BuildMtrl("vanilla.tex");
            var task = Plan(mod, game, Hair(801, id), Hair(801, to), mode);
            Assert.Equal(0, task.Diagnostics.Count);
            var result = Apply(mod, game, task);
            foreach (var (option, end, texture) in new[] { (0, "c0801_hir_a", "tagged.tex"), (1, "c0801_hir_abb", "plain.tex") })
            {
                Assert.Equal("/" + Name(to, end), ResourceReferences.ReadMdlMaterials(
                    mod.Read(result.Groups[0].Containers[option], Model(Hair(801, to))))[0]);
                Assert.Equal(texture, MtrlFile.ReadTexturePaths(mod.Read(result.Default, Key(to, end)))[0]);
            }
        }
    }

    private static void TargetPathTaken()
    {
        foreach (var mode in new[] { InPlace, AddToMod })
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(801, 3)), "other.mdl"), (TailTex(3), "o.tex"), (Model(Tail(801, 2)), "tail.mdl"), (TailTex(2), "n.tex")));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: Skin));
            mod.File("other.mdl", TestAssets.CreateMdl(material: Skin));
            mod.File("n.tex", [1]);
            mod.File("o.tex", [2]);
            Assert.Equal(new[] { new PlanDiagnostic("target_conflict",
                $"The mod already redirects 2 of the target's path(s) itself, such as {Model(Tail(801, 3))}; " +
                "converting would replace them. Choose another target, or remove those from the mod first.", true) },
                Plan(mod, new FakeGame(), Tail(801, 2), Tail(801, 3), mode).Diagnostics.ToArray());
        }
    }

    private static string AuRaMtrl(ushort id) => $"chara/human/c1401/obj/tail/t{id:D4}/material/v0001/mt_c1401t{id:D4}_a.mtrl";

    private static void MaterialOfOtherClan()
    {
        // A Raen tail whose material the mod has for Xaela only, and the game for neither.
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(1401, 2)), "tail.mdl"), (AuRaMtrl(102), "xaela.mtrl")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c1401t0002_a.mtrl"));
        mod.File("xaela.mtrl", TestAssets.BuildMtrl("xaela.tex"));
        var game = new FakeGame { [AuRaMtrl(107)] = TestAssets.BuildMtrl("vanilla.tex") };
        var task = Plan(mod, game, Tail(1401, 2), Tail(1401, 7));
        Assert.Equal(new[] { new PlanDiagnostic("material_from_other_clan",
            $"'tail.mdl' loads '{AuRaMtrl(2)}', which neither the mod nor the game has; the target gets the mod's '{AuRaMtrl(102)}' there instead.", false) },
            task.Diagnostics.ToArray());
        var result = Apply(mod, game, task);
        Assert.Equal(new[] { $"{AuRaMtrl(7)} = {AuRaMtrl(7)}", $"{Model(Tail(1401, 7))} = tail.mdl", $"{AuRaMtrl(102)} = xaela.mtrl" }, Entries(result.Default));
        Assert.Equal("xaela.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, AuRaMtrl(7)))[0]);
    }

    private static void MaterialOfNobody()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        Assert.Equal(new[] { new PlanDiagnostic("missing_material_dependency",
            $"Material '{TailMtrl(2)}' required by 'tail.mdl' could not be read. If a separate modpack supplies it (a base mod this one " +
            "builds on, for example), combine the two with Merge modpacks first.", true) },
            Plan(mod, new FakeGame(), Tail(801, 2), Tail(801, 3)).Diagnostics.ToArray());
    }

    private static void MaterialOfAnotherHair()
    {
        // The shared root reads the name as the Midlander one's, hair 5 as it stands.
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(801, 120)), "hair.mdl")));
        mod.File("hair.mdl", TestAssets.CreateMdl(material: "/mt_c0801h0099_hir_a.mtrl"));
        Assert.Equal(new[] { new PlanDiagnostic("material_not_loaded",
            "hair.mdl names material '/mt_c0801h0099_hir_a.mtrl', which neither the mod nor the game has, so the part with it does not show " +
            "up in game, converted or not. If another modpack supplies it (a base mod this one builds on, for example), combine the two " +
            "with Merge modpacks first.", false) },
            Plan(mod, HairTables(), Hair(801, 120), Hair(801, 5)).Diagnostics.ToArray());
    }

    private static void GameMaterialsNamedApart()
    {
        using var mod = new TempMod();
        SharedHairMod(mod, Files());
        FakeGame Game(string second) => new()
        {
            [SharedHair("c0801_hir_a")] = TestAssets.BuildMtrl("one.tex"), [SharedHair("hir_a")] = TestAssets.BuildMtrl(second),
        };
        var game = Game("two.tex");
        var result = Apply(mod, game, Plan(mod, game, Hair(801, 120), Hair(801, 130)));
        Assert.Equal("one.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Groups[0].Containers[0], SharedHairTarget))[0]);
        Assert.Equal("two.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Groups[0].Containers[1],
            SharedHairTarget.Replace("_hir_a", "_hir_ab")))[0]);
    }

    private static void TextureFallback()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(2), "a.mtrl")), Group("Normal", ("Strong", Files((TailTex(2), "strong.tex")))));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("a.mtrl", TestAssets.BuildMtrl(TailTex(2)));
        mod.File("strong.tex", [1]);
        var game = new FakeGame { [TailTex(2)] = [9] };
        var task = Plan(mod, game, Tail(801, 2), Tail(801, 3));
        Assert.True(task.CustomizationOutputKeys.Contains(TailTex(3)), "a new mod keeps the texture's path");
        var result = Apply(mod, game, task);
        Assert.Equal(new[] { (TailTex(3), TailTex(2)) }, result.Default.SwapEntries().Select(s => (s.Key, s.Target)).ToArray());
        Assert.Equal(new[] { $"{TailTex(3)} = strong.tex" }, Entries(result.Groups[0].Containers[0]));
    }

    private static void SwapCopyForOtherClan()
    {
        // The option swaps the Raen tail's material for another naming the mod's texture. Xaela tail 107 has none of its own.
        const string tex = "chara/human/c1401/obj/tail/t0002/texture/c1401t0002_a_n.tex";
        foreach (var own in new[] { false, true })
        {
            using var mod = new TempMod();
            var files = new List<(string, string)> { (Model(Tail(1401, 2)), "tail.mdl"), (tex, "n.tex") };
            if (own) files.Add((AuRaMtrl(107), "xaela.mtrl"));
            mod.Meta(Files([.. files]), Group("Material", ("Shiny", Swaps((AuRaMtrl(2), AuRaMtrl(5)))[1..])));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c1401t0002_a.mtrl"));
            mod.File("n.tex", [1]);
            mod.File("xaela.mtrl", TestAssets.BuildMtrl("xaela.tex"));
            var game = new FakeGame { [AuRaMtrl(2)] = TestAssets.BuildMtrl(tex, "vanilla.tex"), [AuRaMtrl(5)] = TestAssets.BuildMtrl(tex, "shiny.tex") };

            var option = Apply(mod, game, Plan(mod, game, Tail(1401, 2), Tail(1401, 7))).Groups[0].Containers[0];
            Assert.Equal(0, option.SwapEntries().Count());
            // A material the mod has for the other clan stays that clan's.
            Assert.Equal(own ? [AuRaMtrl(7)] : new[] { AuRaMtrl(7), AuRaMtrl(107) }, option.FileEntries().Select(f => f.Key).Order(StringComparer.Ordinal).ToArray());
            foreach (var (key, _) in option.FileEntries())
                Assert.Equal(new[] { tex.Replace("t0002", "t0007"), "shiny.tex" }, MtrlFile.ReadTexturePaths(mod.Read(option, key)).ToArray());
        }
    }

    private static void SkinMaterialOnHair()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(801, 5)), "hair.mdl")));
        mod.File("hair.mdl", TestAssets.CreateMdl(material: "/mt_c0201b0001_a.mtrl"));
        var game = HairTables();
        var task = Plan(mod, game, Hair(801, 5), Hair(801, 7));
        Assert.Equal(0, task.Diagnostics.Count);
        Assert.Equal("/mt_c0201b0001_a.mtrl", ResourceReferences.ReadMdlMaterials(mod.Read(Apply(mod, game, task).Default, Model(Hair(801, 7))))[0]);
    }

    private static void MadeUpPathOnly()
    {
        using var mod = new TempMod();
        mod.Meta(Files(("Races/Miqote/" + Model(Hair(801, 5)), "hair.mdl")));
        mod.File("hair.mdl", TestAssets.CreateMdl(material: "/Hair base.mtrl"));
        var game = HairTables();
        var task = Plan(mod, game, Hair(801, 5), Hair(801, 7));
        Assert.Equal(0, task.Diagnostics.Count);
        Assert.Equal(new[] { "Races/Miqote/" + Model(Hair(801, 7)) }, Apply(mod, game, task).Default.FileEntries().Select(f => f.Key).ToArray());
    }

    private static void KeptTargetModelChecked()
    {
        // The conversion cannot put its model where the mod has one already: whatever loads there needs the material.
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(801, 5)), "hair.mdl"), (Model(Hair(801, 7)), "other.mdl")),
            Group("Colour", ("Red", Files(($"{HairFolder(801, 5)}/material/v0001/mt_c0801h0005_hir_a.mtrl", "red.mtrl")))));
        mod.File("hair.mdl", TestAssets.CreateMdl(material: "/mt_c0801h0005_hir_a.mtrl"));
        mod.File("other.mdl", TestAssets.CreateMdl(material: Skin));
        mod.File("red.mtrl", TestAssets.BuildMtrl("red.tex"));
        var task = Plan(mod, HairTables(), Hair(801, 5), Hair(801, 7), AddToMod);
        Assert.Equal(new[] { "target_conflict", "material_not_loaded" }, task.Diagnostics.Select(d => d.Code).ToArray());
        Assert.Equal("hair_c0801h0007.mdl names material '/mt_c0801h0007_c0801_hir_a.mtrl', which Miqo'te Female (c0801) hair #7 loads from " +
                     $"{HairFolder(801, 7)}/material/v0001/mt_c0801h0007_c0801_hir_a.mtrl. The game has no file there, and in the converted mod only " +
                     "'Colour / Red' has one: without it, the converted hair will not show up in game (it looks bald).", task.Diagnostics[1].Message);
    }

    // ── Hrothgar's fur folders ──────────────────────────────────────────────

    private static string FurMtrl(int folder, string name = "a") => $"chara/human/c1501/obj/tail/t0001/material/v{folder:D4}/mt_c1501t0001_{name}.mtrl";
    private static string MiqoteMtrl(ushort id) => $"chara/human/c0701/obj/tail/t{id:D4}/material/v0001/mt_c0701t{id:D4}_a.mtrl";

    /// <summary>A Hrothgar tail with a material file in each of <paramref name="folders"/>, named after it.</summary>
    private static void FurMod(TempMod mod, ushort id, params int[] folders)
    {
        mod.Meta(Files([(Model(Tail(1501, id)), "tail.mdl"), .. folders.Select(f => (FurMtrl(f), $"fur{f}.mtrl"))]));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c1501t0001_a.mtrl"));
        foreach (var folder in folders) mod.File($"fur{folder}.mtrl", TestAssets.BuildMtrl($"fur{folder}.tex"));
    }

    private static void FurFolderOfTheTail()
    {
        using var mod = new TempMod();
        FurMod(mod, 3, 1, 2, 3, 4, 5);
        var game = new FakeGame { [DeformerTable] = Pbd(701, 1501) };
        var result = Apply(mod, game, Plan(mod, game, Tail(1501, 3), Tail(701, 2)));
        // Every Hrothgar tail loads the shared root, so all of its entries stay.
        Assert.Equal(Enumerable.Range(1, 5).Select(f => $"{FurMtrl(f)} = fur{f}.mtrl")
            .Append($"{MiqoteMtrl(2)} = fur3.mtrl").Append($"{Model(Tail(701, 2))} = tail.mdl").Order(StringComparer.Ordinal).ToArray(), Entries(result.Default));
        Assert.Equal("/mt_c0701t0002_a.mtrl", ResourceReferences.ReadMdlMaterials(mod.Read(result.Default, Model(Tail(701, 2))))[0]);
    }

    private static void FirstFurFolder()
    {
        using var mod = new TempMod();
        FurMod(mod, 7, 4, 2);
        var game = new FakeGame { [DeformerTable] = Pbd(701, 1501) };
        var result = Apply(mod, game, Plan(mod, game, Tail(1501, 7), Tail(701, 2)));
        Assert.Equal("fur2.tex", MtrlFile.ReadTexturePaths(mod.Read(result.Default, MiqoteMtrl(2)))[0]);
    }

    private static void AllFurFolders()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(701, 2)), "tail.mdl"), (MiqoteMtrl(2), "a.mtrl")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0701t0002_a.mtrl"));
        mod.File("a.mtrl", TestAssets.BuildMtrl("a.tex"));
        var game = new FakeGame { [DeformerTable] = Pbd(701, 1501) };
        var task = Plan(mod, game, Tail(701, 2), Tail(1501, 3));
        var result = Apply(mod, game, task);
        Assert.Equal(Enumerable.Range(1, 5).Select(f => $"{FurMtrl(f, "t0003_a")} = a.mtrl")
            .Append($"{Model(Tail(1501, 3))} = tail.mdl").Order(StringComparer.Ordinal).ToArray(), Entries(result.Default));
        Assert.True(Enumerable.Range(1, 5).All(f => task.CustomizationOutputKeys.Contains(FurMtrl(f, "t0003_a"))), "a new mod keeps every folder");
        Assert.Equal("/mt_c1501t0001_t0003_a.mtrl", ResourceReferences.ReadMdlMaterials(mod.Read(result.Default, Model(Tail(1501, 3))))[0]);
    }

    private static void FurFoldersKeepTheirOwn()
    {
        // Two of the folders and one material beside them, which is no folder's.
        const string loose = "chara/human/c1501/obj/tail/t0001/material/mt_c1501t0001_a.mtrl";
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(1501, 3)), "tail.mdl"), (FurMtrl(1), "fur1.mtrl"), (FurMtrl(4), "fur4.mtrl"), (loose, "loose.mtrl")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c1501t0001_a.mtrl"));
        foreach (var name in new[] { "fur1", "fur4", "loose" }) mod.File(name + ".mtrl", TestAssets.BuildMtrl(name + ".tex"));
        var game = new FakeGame { [DeformerTable] = Pbd(1501, 1601) };
        var result = Apply(mod, game, Plan(mod, game, Tail(1501, 3), Tail(1601, 3)));
        static string Moved(string path) => path.Replace("c1501t0001_a", "c1601t0001_t0003_a").Replace("c1501", "c1601");
        string Texture(string path) => MtrlFile.ReadTexturePaths(mod.Read(result.Default, path))[0];
        Assert.Equal(("fur1.tex", "fur4.tex", "loose.tex"), (Texture(Moved(FurMtrl(1))), Texture(Moved(FurMtrl(4))), Texture(Moved(loose))));
        // The folders the mod has none for get the last one's.
        Assert.Equal(new[] { "fur4.tex", "fur4.tex", "fur4.tex" }, new[] { 2, 3, 5 }.Select(f => Texture(Moved(FurMtrl(f)))).ToArray());
        Assert.Equal(6, result.Default.FileEntries().Count(f => f.Key.Contains("c1601/obj/tail/t0001")));
    }

    // ── Skeleton entries ────────────────────────────────────────────────────

    /// <summary>A game with an empty hair skeleton table.</summary>
    private static FakeGame HairTables() => new() { [HairTable] = TestAssets.CreateEst() };

    private static void HairMod(TempMod mod, string? manipulations = null, string bone = "j_kao")
    {
        mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl")) + manipulations);
        mod.File("hair.mdl", TestAssets.CreateMdl(boneName: bone, material: Skin));
    }

    private static void OnlyThisHairsSkeletonEntry()
    {
        string[] others =
        [
            Est("Hair", "Midlander", "Male", 6, 50), Est("Face", "Midlander", "Male", 5, 50), Est("Head", "Midlander", "Male", 5, 50),
            Est("Hair", "Highlander", "Male", 5, 50), Est("Hair", "Midlander", "Female", 5, 50),
        ];
        foreach (var mode in new[] { InPlace, AddToMod })
        {
            using var mod = new TempMod();
            HairMod(mod, Manipulations([.. others, Est("Hair", "Midlander", "Male", 5, 50)]));
            var game = new FakeGame { [SkeletonOf("hair", 101, 50)] = [1] };
            var skeletons = Skeletons(Apply(mod, game, Plan(mod, game, Hair(101, 5), Hair(101, 7), mode)).Default);
            string[] kept = ["Hair Midlander Male 6 = 50", "Face Midlander Male 5 = 50", "Head Midlander Male 5 = 50", "Hair Highlander Male 5 = 50", "Hair Midlander Female 5 = 50"];
            Assert.Equal(mode == InPlace ? [.. kept, "Hair Midlander Male 7 = 50"] : [.. kept, "Hair Midlander Male 5 = 50", "Hair Midlander Male 7 = 50"], skeletons);
        }
    }

    private static void NumbersAsText()
    {
        foreach (var mode in new[] { InPlace, AddToMod })
        {
            using var mod = new TempMod();
            HairMod(mod, Manipulations(Est("Hair", "Midlander", "Male", "\"5\"", 50)));
            var game = new FakeGame { [SkeletonOf("hair", 101, 50)] = [1] };
            var entry = Apply(mod, game, Plan(mod, game, Hair(101, 5), Hair(101, 7), mode)).Default.Manipulations![^1]!["Manipulation"]!;
            Assert.Equal(JsonValueKind.String, entry["SetId"]!.GetValueKind());
            Assert.Equal((7, 50), (Json.GetInt(entry["SetId"], 0), Json.GetInt(entry["Entry"], 0)));
        }
    }

    private static void OnlyThisHairsShapes()
    {
        static string Shape(string slot, int id, int race, string type = "Shp")
            => $$"""{"Type":"{{type}}","Manipulation":{"Slot":"{{slot}}","Id":{{id}},"GenderRaceCondition":{{race}},"Entry":true} }""";
        using var mod = new TempMod();
        HairMod(mod, Manipulations(Shape("Hair", 5, 101), Shape("Hair", 5, 0, "Atr"), Shape("Hair", 5, 201), Shape("Face", 5, 101), Shape("Hair", 6, 101)));
        var game = HairGame();
        var shapes = Apply(mod, game, Plan(mod, game, Hair(101, 5), Hair(801, 7))).Default.Manipulations!
            .Select(m => $"{m!["Type"]} {m["Manipulation"]!["Slot"]} {m["Manipulation"]!["Id"]} {m["Manipulation"]!["GenderRaceCondition"]}").ToArray();
        Assert.Equal(new[] { "Shp Hair 7 801", "Atr Hair 7 0", "Shp Hair 5 201", "Shp Face 5 101", "Shp Hair 6 101" }, shapes);
    }

    private static void GameSkeletonWritten()
    {
        using var mod = new TempMod();
        HairMod(mod);
        var game = new FakeGame { [HairTable] = TestAssets.CreateEst((5, 101, 50), (6, 101, 50)), [SkeletonOf("hair", 101, 50)] = [1] };
        var task = Plan(mod, game, Hair(101, 5), Hair(101, 7));
        Assert.Equal(0, task.Diagnostics.Count);
        var change = task.PlannedJsonChanges.Single().Changes[^1];
        Assert.Equal(("<root>.DefaultData", "manipulation_insert", "Est Hair c0101 #7 (target vanilla h0000, source default h0050)",
                """{"Type":"Est","Manipulation":{"Entry":50,"Gender":"Male","Race":"Midlander","SetId":7,"Slot":"Hair"}}"""),
            (change.JsonPath, change.ChangeType, change.OldValue, change.NewValue));
        // A target loading that skeleton anyway needs no entry.
        Assert.Equal(0, Plan(mod, game, Hair(101, 5), Hair(101, 6)).PlannedJsonChanges.Single().Changes.Count(c => c.ChangeType == "manipulation_insert"));
        Assert.Equal(new[] { "Hair Midlander Male 7 = 50" }, Skeletons(Apply(mod, game, task).Default));
    }

    private static void SkeletonEntryOnly()
    {
        // Penumbra leaves out DefaultData when it is empty, and nothing redirects the renamed file.
        using var mod = new TempMod();
        mod.File("meta.json", Encoding.UTF8.GetBytes("""{"FileVersion":4,"Name":"Mod"}"""));
        mod.File(Model(Hair(101, 5)), TestAssets.CreateMdl(material: Skin));
        var game = new FakeGame { [HairTable] = TestAssets.CreateEst((5, 101, 50)), [SkeletonOf("hair", 101, 50)] = [1] };
        var task = Plan(mod, game, Hair(101, 5), Hair(101, 7));
        Assert.Equal(1, task.PlannedJsonChanges.Single().Changes.Count);
        Assert.Equal(new[] { "Hair Midlander Male 7 = 50" }, Skeletons(Apply(mod, game, task).Default));
    }

    private static void TargetSkeletonKept()
    {
        using var mod = new TempMod();
        HairMod(mod, Manipulations(Est("Hair", "Midlander", "Male", 7, 60)), bone: "j_ex_h0050_ke_b");
        var game = new FakeGame
        {
            [HairTable] = TestAssets.CreateEst((5, 101, 50)), [SkeletonOf("hair", 101, 50)] = [1], [SkeletonOf("hair", 101, 60)] = [1],
        };
        var task = Plan(mod, game, Hair(101, 5), Hair(101, 7));
        Assert.True(task.Diagnostics.Single() is { Code: "hair_skeleton_mismatch" } warning && warning.Message.Contains("#7 loads hair skeleton h0060. "), task.Diagnostics[0].Message);
        Assert.Equal(new[] { "Hair Midlander Male 7 = 60" }, Skeletons(Apply(mod, game, task).Default));
    }

    private static void SkeletonTableUnusable()
    {
        using var mod = new TempMod();
        HairMod(mod);
        Assert.Equal(new[] { new PlanDiagnostic("est_unavailable",
            $"{HairTable} is unavailable, so the extra skeleton of Hair c0101 #5 could not be copied to the target; physics may not transfer.", false) },
            Plan(mod, new FakeGame(), Hair(101, 5), Hair(101, 7)).Diagnostics.ToArray());
        Assert.Equal(new[] { new PlanDiagnostic("est_invalid", $"{HairTable} could not be read: EST entry table is truncated or invalid.", false) },
            Plan(mod, new FakeGame { [HairTable] = [1, 0, 0, 0] }, Hair(101, 5), Hair(101, 7)).Diagnostics.ToArray());
        // The mod's own table is asked before the game's.
        mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl"), (HairTable, "own.est")));
        mod.File("own.est", TestAssets.CreateEst((5, 101, 60)));
        var game = new FakeGame { [HairTable] = TestAssets.CreateEst((5, 101, 50)), [SkeletonOf("hair", 101, 50)] = [1], [SkeletonOf("hair", 101, 60)] = [1] };
        Assert.Equal(new[] { "Hair Midlander Male 7 = 60" }, Skeletons(Apply(mod, game, Plan(mod, game, Hair(101, 5), Hair(101, 7))).Default));
    }

    private static void SkeletonMissingForRace()
    {
        using var mod = new TempMod();
        HairMod(mod);
        var game = HairGame();
        game[HairTable] = TestAssets.CreateEst((5, 101, 50), (6, 101, 1), (1, 801, 2));
        game[SkeletonOf("hair", 101, 50)] = [1];
        var task = Plan(mod, game, Hair(101, 5), Hair(801, 7), skeletons: new FakeSkeletons());
        Assert.Equal(new PlanDiagnostic("extra_skeleton_missing",
            $"The source uses extra skeleton h0050, which does not exist for Miqo'te Female (c0801) ({SkeletonOf("hair", 801, 50)}); " +
            "physics bones of the converted hair may not move.", false), task.Diagnostics.Single(d => d.Code != "skeleton_warning"));
        Assert.Equal(0, Skeletons(Apply(mod, game, task).Default).Length);

        // Entry 1 of the game's table, a skeleton the source race lacks as well, means none: nothing goes missing.
        using var plain = new TempMod();
        plain.Meta(Files((Model(Hair(101, 6)), "hair.mdl")));
        plain.File("hair.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: Skin));
        Assert.True(Plan(plain, game, Hair(101, 6), Hair(801, 7)).Diagnostics.All(d => d.Code == "skeleton_warning"), "no skeleton is missing");
    }

    private static void PhysicsBonesOfAnotherSkeleton()
    {
        static string Expected(string models, string loads)
            => $"{models} weighted to the physics bones of hair skeleton h0108 (j_ex_h0108_*), but Midlander Male (c0101) hair #7 loads {loads}. " +
               "Those bones do not exist there: the parts of the hair weighted to them will not move, and may be stretched or out of place. " +
               "Pick a target hair that loads that skeleton.";
        string? Warning(string data, string[] groups, ushort vanilla)
        {
            using var mod = new TempMod();
            mod.Meta(data, groups);
            foreach (var name in new[] { "a.mdl", "b.mdl" }) mod.File(name, TestAssets.CreateMdl(boneName: "j_ex_h0108_ke_b", material: Skin));
            var game = new FakeGame { [HairTable] = TestAssets.CreateEst((5, 101, vanilla)) };
            foreach (var id in new ushort[] { 50, 60, 108 }) game[SkeletonOf("hair", 101, id)] = [1];
            var warnings = Plan(mod, game, Hair(101, 5), Hair(101, 7)).Diagnostics;
            Assert.True(warnings.All(d => d is { Code: "hair_skeleton_mismatch", IsBlocker: false }), string.Join(" ", warnings));
            return warnings.SingleOrDefault()?.Message;
        }

        var hair = Files((Model(Hair(101, 5)), "a.mdl"));
        Assert.Equal(Expected("a.mdl is", "no hair skeleton, so it has no physics bones at all"), Warning(hair, [], 0));
        Assert.Equal(Expected("a.mdl is", "hair skeleton h0050"), Warning(hair, [], 50));
        // Default's and an option's.
        var option = Group("Bones", ("More", Manipulations(Est("Hair", "Midlander", "Male", 5, 60))[1..]));
        Assert.Equal(Expected("a.mdl is", "hair skeleton h0050 or h0060, depending on the mod's options"), Warning(hair, [option], 50));
        Assert.Equal(null, Warning(hair, [], 108));
        Assert.Equal(Expected("a.mdl, b.mdl are", "hair skeleton h0050"), Warning(hair, [Group("Style", ("B", Files((Model(Hair(101, 5)), "b.mdl"))))], 50));
    }

    private static FakeGame FaceGame(params (ushort Set, ushort Race, ushort Skeleton)[] table) => new()
    {
        [DeformerTable] = TestAssets.CreatePbd(301, "j_kubi", Matrix4x4.CreateScale(1.2f)), [FaceTable] = TestAssets.CreateEst(table),
        [SkeletonOf("face", 101, 3)] = [1], [SkeletonOf("face", 101, 4)] = [1],
    };

    private static void FaceMod(TempMod mod, string? manipulations = null, params string[] groups)
    {
        mod.Meta(Files((Model(Face(101, 1)), "face.mdl")) + manipulations, groups);
        mod.File("face.mdl", TestAssets.CreateMdl(boneName: "j_kubi", material: Skin));
    }

    private static string[] FaceDiagnostics(ConversionTask task)
        => task.Diagnostics.Where(d => d.Code is not ("skeleton_warning" or "neck_not_fitted")).Select(d => $"{d.Code}: {d.Message}").ToArray();

    private static void FaceSkeletonReplaced()
    {
        const string replaced = "face_skeleton_replaced: The mod gives the face skeleton f0003, which Highlander Male (c0301) does not have; " +
                                "the converted face uses the race's own skeleton for face 2 (f0007) instead.";
        foreach (var mode in new[] { InPlace, AddToMod })
        {
            // Default and an option name it, which is said once.
            using var mod = new TempMod();
            var entry = Est("Face", "Midlander", "Male", 1, 3);
            FaceMod(mod, Manipulations(entry), Group("Again", ("On", Manipulations(entry)[1..])));
            var game = FaceGame((1, 101, 3), (2, 301, 7));
            var task = Plan(mod, game, Face(101, 1), Face(301, 2), mode);
            Assert.Equal(new[] { replaced, "extra_skeleton_missing: The source uses extra skeleton f0003, which does not exist for Highlander Male (c0301) " +
                                           $"({SkeletonOf("face", 301, 3)}); the converted face keeps the race's own face skeleton." }, FaceDiagnostics(task));
            var result = Apply(mod, game, task);
            foreach (var container in new[] { result.Default, result.Groups[0].Containers[0] })
                Assert.Equal(mode == InPlace ? ["Face Highlander Male 2 = 7"] : new[] { "Face Midlander Male 1 = 3", "Face Highlander Male 2 = 7" }, Skeletons(container));
        }
    }

    private static void FaceSkeletonOfOption()
    {
        // The table's skeleton 3 exists for the target race too, the option's 4 does not.
        using var mod = new TempMod();
        FaceMod(mod, null, Group("Bones", ("Four", Manipulations(Est("Face", "Midlander", "Male", 1, 4))[1..])));
        var game = FaceGame((1, 101, 3), (2, 301, 7));
        game[SkeletonOf("face", 301, 3)] = [1];
        var task = Plan(mod, game, Face(101, 1), Face(301, 2));
        Assert.Equal(new[] { "face_skeleton_replaced" }, FaceDiagnostics(task).Select(d => d[..d.IndexOf(':')]).ToArray());
        var result = Apply(mod, game, task);
        Assert.Equal(new[] { "Face Highlander Male 2 = 3" }, Skeletons(result.Default));
        Assert.Equal(new[] { "Face Highlander Male 2 = 7" }, Skeletons(result.Groups[0].Containers[0]));
    }

    private static void FaceSkeletonKept()
    {
        int Kept(int entry, FakeGame game)
        {
            using var mod = new TempMod();
            FaceMod(mod, Manipulations(Est("Face", "Midlander", "Male", 1, entry)));
            var task = Plan(mod, game, Face(101, 1), Face(301, 2));
            Assert.True(task.Diagnostics.All(d => d.Code != "face_skeleton_replaced"), "nothing is replaced");
            return Json.GetInt(Apply(mod, game, task).Default.Manipulations!.Single()!["Manipulation"]!["Entry"], -1);
        }

        Assert.Equal(0, Kept(0, FaceGame((2, 301, 7))));
        // The target race has it.
        var has = FaceGame((2, 301, 7));
        has[SkeletonOf("face", 301, 3)] = [1];
        Assert.Equal(3, Kept(3, has));
        // The target face has none of its own to take, or its table cannot be read.
        Assert.Equal(3, Kept(3, FaceGame((1, 301, 7))));
        Assert.Equal(3, Kept(3, FaceGame((2, 301, 0))));
        var broken = FaceGame();
        broken[FaceTable] = [1, 0, 0, 0];
        Assert.Equal(3, Kept(3, broken));
    }

    // ── Hair skeletons of another race ──────────────────────────────────────

    private static void RaceHasHairSkeleton()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl"), (SkeletonFile(101), "hair.sklb")) + HairEst);
        mod.File("hair.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: Skin));
        mod.File("hair.sklb", [1]);
        var game = HairGame();
        game[SkeletonFile(801)] = [1];
        var task = Plan(mod, game, Hair(101, 5), Hair(801, 7), skeletons: new FakeSkeletons());
        Assert.True(task.Diagnostics.All(d => d.Code == "skeleton_warning"), string.Join(" ", task.Diagnostics));
        Assert.Equal(new[] { $"{Model(Hair(801, 7))} = hair.mdl", $"{SkeletonFile(101)} = hair.sklb" }.Order(StringComparer.Ordinal).ToArray(), Entries(Apply(mod, game, task).Default));

        // One the mod names without having it is not the mod's to copy.
        mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl")) + HairEst);
        game = HairGame();
        game[SkeletonFile(101)] = [1];
        Assert.Equal(new[] { "extra_skeleton_missing" }, Plan(mod, game, Hair(101, 5), Hair(801, 7), skeletons: new FakeSkeletons())
            .Diagnostics.Select(d => d.Code).Where(c => c != "skeleton_warning").ToArray());
    }

    private static void SkeletonCopiedReasons()
    {
        void Copied(string reason, FakeGame game, IHairSkeletonFiles? skeletons, bool swapped = false, bool blocked = false)
        {
            using var mod = new TempMod();
            mod.Meta((swapped
                ? Files((Model(Hair(101, 5)), "hair.mdl")) + Swaps((SkeletonFile(101), SkeletonOf("hair", 101, 60)))
                : Files((Model(Hair(101, 5)), "hair.mdl"), (SkeletonFile(101), "hair.sklb"))) + HairEst);
            mod.File("hair.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: Skin));
            mod.File("hair.sklb", [1]);
            var task = Plan(mod, game, Hair(101, 5), Hair(801, 7), skeletons: skeletons);
            Assert.Equal(new PlanDiagnostic("race_skeleton_copied",
                "Miqo'te Female (c0801) has no hair skeleton h5000, and the mod's Midlander Male (c0101) one could not be rebuilt for it " +
                $"({reason}), so it is copied as it is: the parts of the hair that move with physics will sit where the source race's head is, " +
                "off the converted hair.", false), task.Diagnostics.Single(d => d.Code.StartsWith("race_skeleton", StringComparison.Ordinal)));
            Assert.Equal(blocked, task.HasBlockers);
            if (blocked) return;
            var result = Apply(mod, game, task).Default;
            var copies = (swapped ? result.SwapEntries() : result.FileEntries().Select(f => (f.Key, Target: f.Local))).ToList();
            Assert.Equal(new[] { SkeletonFile(101), SkeletonFile(801) }, copies.Select(e => e.Key).Where(k => k.EndsWith(".sklb")).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(1, copies.Where(e => e.Key.EndsWith(".sklb")).Select(e => e.Target).Distinct().Count());
        }

        Copied("the game's skeleton reader is unavailable", HairGame(), null);
        Copied("the mod loads it through a file swap", HairGame(), new FakeSkeletons(), swapped: true);
        Copied("the game's Miqo'te Female (c0801) hair skeleton starts with n_root", HairGame(), new OtherRoots());
        var game = HairGame();
        game[HairTable] = TestAssets.CreateEst((1, 101, 2), (1, 801, 9));
        Copied("the game has no hair skeleton of Miqo'te Female (c0801) to build it on", game, new FakeSkeletons());
        game = new FakeGame { [DeformerTable] = TestAssets.CreatePbd(801, "j_kao", Matrix4x4.Identity) };
        Copied("the game has no hair skeleton of Miqo'te Female (c0801) to build it on", game, new FakeSkeletons());
        Copied("the racial deformation is unavailable", HairTables(), new FakeSkeletons(), blocked: true);
    }

    private static void PhysicsCopied()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl"), (SkeletonFile(101), "hair.sklb"), (PhysicsFile(101), "hair.phyb")) + HairEst);
        mod.File("hair.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: Skin));
        mod.File("hair.sklb", [1]);
        mod.File("hair.phyb", [7]);
        var game = HairGame();
        var problem = Assert.Throws<InvalidDataException>(() => HairPhysicsRace.Convert([7], new Dictionary<string, BoneFrame>(),
            new Dictionary<string, BoneFrame>(), _ => Matrix4x4.Identity, out _)).Message;
        var task = Plan(mod, game, Hair(101, 5), Hair(801, 7), skeletons: new FakeSkeletons());
        Assert.Equal(new[] { "hair_physics_copied", "race_skeleton_rebuilt" }, task.Diagnostics.Select(d => d.Code).Where(c => c != "skeleton_warning").ToArray());
        Assert.Equal($"The physics file hair.phyb of hair skeleton h5000 could not be adjusted for Miqo'te Female (c0801) ({problem}), " +
                     "so it is copied as it is: what holds the hair in place is where it was on the source race.",
            task.Diagnostics.Single(d => d.Code == "hair_physics_copied").Message);
        var result = Apply(mod, game, task).Default;
        Assert.Equal(new byte[] { 7 }, mod.Read(result, PhysicsFile(801)));
        Assert.Equal(new byte[] { 1, 0xEE }, mod.Read(result, SkeletonFile(801)));
    }

    private static void PhysicsOfCopiedSkeleton()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl"), (SkeletonFile(101), "broken.sklb"), (PhysicsFile(101), "hair.phyb")) + HairEst);
        mod.File("hair.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: Skin));
        mod.File("broken.sklb", [0xFF]);
        mod.File("hair.phyb", Physics(1));
        var game = HairGame();
        var task = Plan(mod, game, Hair(101, 5), Hair(801, 7), skeletons: new FakeSkeletons());
        // The one skeleton is not named, as it would be among several.
        Assert.True(task.Diagnostics.Single(d => d.Code != "skeleton_warning") is { Code: "race_skeleton_copied" } warning &&
                    warning.Message.Contains("(Not a skeleton.)"), string.Join(" ", task.Diagnostics));
        Assert.Equal(Physics(1), mod.Read(Apply(mod, game, task).Default, PhysicsFile(801)));
    }

    /// <summary>Skeleton files whose first bone is not the head.</summary>
    private sealed class OtherRoots : IHairSkeletonFiles
    {
        public SkeletonDescription Describe(byte[] sklb) => new("skeleton",
            [new SkeletonBone("n_root", -1, new BoneTransform(Vector3.Zero, Quaternion.Identity, Vector3.One))], [], [], []);

        public byte[] Write(byte[] source, byte[] template, ImmutableArray<SkeletonBone> bones) => throw new NotSupportedException();
    }

    // ── Reshaping for another race ──────────────────────────────────────────

    private static void DeformationTableUnusable()
    {
        using var mod = new TempMod();
        HairMod(mod);
        var game = HairTables();
        var task = Plan(mod, game, Hair(101, 5), Hair(801, 7));
        Assert.Equal(new[] { new PlanDiagnostic("pbd_missing", "human.pbd could not be read; cross-race conversion is blocked.", true) }, task.Diagnostics.ToArray());
        Assert.Equal(0, task.PlannedMdlChanges.Count);

        game[DeformerTable] = [0, 0, 0, 0];
        Assert.Equal(new[] { new PlanDiagnostic("pbd_invalid", "PBD entry count is invalid.", true) },
            Plan(mod, game, Hair(101, 5), Hair(801, 7)).Diagnostics.ToArray());
        game[DeformerTable] = Pbd(701);
        Assert.Equal(new[] { new PlanDiagnostic("pbd_invalid", "Target gender/race c0801 is absent from human.pbd.", true) },
            Plan(mod, game, Hair(101, 5), Hair(801, 7)).Diagnostics.ToArray());
    }

    private static void SkeletonsResolveBones()
    {
        using var mod = new TempMod();
        HairMod(mod, bone: "j_custom");
        var game = HairGame();
        game[HairTable] = TestAssets.CreateEst((5, 101, 50));
        game[SkeletonOf("hair", 101, 50)] = game[SkeletonOf("hair", 801, 50)] = SkeletonHierarchyServiceTests.Sklb("j_custom:j_kao");
        game["chara/human/c0101/skeleton/base/b0001/skl_c0101b0001.sklb"] = SkeletonHierarchyServiceTests.Sklb("j_kao:j_kubi");

        var without = Run(Input(mod, Hair(101, 5), Hair(801, 7), InPlace), game);
        Assert.Equal(new[] { new PlanDiagnostic("skeleton_warning",
            "Skeleton hierarchy service is unavailable; bones absent from human.pbd will remain unchanged.", false) }, without.Diagnostics.ToArray());
        Assert.Equal(new BoneResolution("j_custom", 801, false, BoneResolutionStrategy.Identity, null), without.PlannedMdlChanges.Single().BoneResolutions.Single());

        // The source's hair skeleton hangs the bone on the head, which the deformation knows.
        var task = Run(Input(mod, Hair(101, 5), Hair(801, 7), InPlace), game,
            new SkeletonHierarchyService(game, new SkeletonHierarchyServiceTests.TextSkeletons()));
        Assert.Equal(new[] { new PlanDiagnostic("skeleton_warning",
            "Skeleton 'chara/human/c0801/skeleton/base/b0001/skl_c0801b0001.sklb' could not be read; unresolved bones will remain unchanged. " +
            "Game SKLB file was not found.", false) }, task.Diagnostics.ToArray());
        Assert.Equal(new BoneResolution("j_custom", 801, false, BoneResolutionStrategy.SourceSkeletonAncestor, "j_kao"),
            task.PlannedMdlChanges.Single().BoneResolutions.Single());
        var moved = Position(mod.Read(Apply(mod, game, task).Default, Model(Hair(801, 7))));
        Assert.True(Vector3.Distance(new Vector3(1.2f, 2.4f, 3.6f), moved) < 1e-4f, $"moved to {moved}");
    }

    private static byte[] NeckFace(bool morph = true) => TestAssets.CreateMdl(boneName: "j_kubi", material: Skin, neckMorph: morph);

    private static Vector3 Position(byte[] model)
    {
        var at = MdlFile.Read(model).DataOffset;
        return new Vector3(BitConverter.ToSingle(model, at), BitConverter.ToSingle(model, at + 4), BitConverter.ToSingle(model, at + 8));
    }

    private static void NeckFitted()
    {
        foreach (var ownSeam in new[] { true, false })
        {
            using var mod = new TempMod();
            FaceMod(mod);
            mod.File("face.mdl", NeckFace(ownSeam));
            // Each race's first face counts, the second clan's after the first's. A model without a seam takes its race's.
            var game = FaceGame();
            if (!ownSeam) game[Model(Face(101, 10))] = NeckFace();
            game[Model(Face(301, 101))] = NeckFace();
            game[Model(Face(301, 102))] = [1];
            var task = Plan(mod, game, Face(101, 1), Face(301, 2));
            Assert.True(task.Diagnostics.All(d => d.Code == "skeleton_warning"), string.Join(" ", task.Diagnostics));
            var neck = task.PlannedMdlChanges.Single().Neck!;
            Assert.Equal((ownSeam ? 0 : 1, 1), (neck.Source.Length, neck.Target.Length));
            // The deformation alone would take the seam to 1.2, 2.4, 3.6.
            Assert.Equal(new Vector3(1, 2, 3), Position(mod.Read(Apply(mod, game, task).Default, Model(Face(301, 2)))));
        }
    }

    private static void NeckNotFitted()
    {
        void Reported(string reason, FakeGame game, bool ownSeam = true)
        {
            using var mod = new TempMod();
            FaceMod(mod);
            mod.File("face.mdl", NeckFace(ownSeam));
            var task = Plan(mod, game, Face(101, 1), Face(301, 2));
            Assert.Equal(new PlanDiagnostic("neck_not_fitted", $"face.mdl: the neck is not fitted to Highlander Male (c0301) bodies because {reason}; it may not meet the body.",
                false), task.Diagnostics.Single(d => d.Code != "skeleton_warning"));
            var moved = Position(mod.Read(Apply(mod, game, task).Default, Model(Face(301, 2))));
            Assert.True(Vector3.Distance(new Vector3(1.2f, 2.4f, 3.6f), moved) < 1e-4f, $"moved to {moved}");
        }

        Reported("the target race's neck seam could not be read", FaceGame());
        // An unreadable first face is not made up for by the next.
        var broken = FaceGame();
        broken[Model(Face(301, 1))] = [1];
        broken[Model(Face(301, 2))] = NeckFace();
        Reported("the target race's neck seam could not be read", broken);
        var old = FaceGame();
        old[Model(Face(301, 1))] = Version5(NeckFace());
        Reported("the target race's neck seam could not be read", old);
        var target = FaceGame();
        target[Model(Face(301, 1))] = NeckFace();
        Reported("the source race's neck seam could not be read", target, ownSeam: false);
    }

    private static byte[] Version5(byte[] model)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(model, MdlFile.Version5);
        return model;
    }

    private static void UnskinnedMeshes()
    {
        void Reported(string text, int unskinned)
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl")));
            // Penumbra's importer marks a mesh without bones with bone table 255.
            var bytes = TestAssets.CreateMultiMeshMdl(["/mt_c0101b0001_a.mtrl", "/mt_c0101b0001_b.mtrl", "/mt_c0101b0001_c.mtrl"]);
            var table = 0x44 + (int)BitConverter.ToUInt32(bytes, 4);
            var meshes = table + 8 + (int)BitConverter.ToUInt32(bytes, table + 4) + 56 + 3 * 60;
            for (var mesh = 1; mesh <= unskinned; mesh++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(meshes + mesh * 36 + 14), 255);
            mod.File("hair.mdl", bytes);
            Assert.Equal(new PlanDiagnostic("race_mesh_unskinned",
                $"hair.mdl: {text} shape and place while the rest of the model fits Miqo'te Female (c0801).", false),
                Plan(mod, HairGame(), Hair(101, 5), Hair(801, 7)).Diagnostics.Single(d => d.Code != "skeleton_warning"));
        }

        Reported("1 mesh hangs on no bones and cannot be reshaped, so it keeps its", 1);
        Reported("2 meshes hang on no bones and cannot be reshaped, so they keep their", 2);
    }

    private static void UnusableModels()
    {
        void Blocked(string code, string message, byte[] model)
        {
            using var mod = new TempMod();
            HairMod(mod);
            mod.File("hair.mdl", model);
            var task = Plan(mod, HairGame(), Hair(101, 5), Hair(801, 7));
            Assert.Equal(new[] { new PlanDiagnostic(code, $"hair.mdl: {message}", true) }, task.Diagnostics.Where(d => d.Code != "skeleton_warning").ToArray());
            Assert.Equal(0, task.PlannedMdlChanges.Count);
        }

        Blocked("unsupported_mdl_version", "MDL version 5 is not supported for race conversion.", Version5(TestAssets.CreateMdl(material: Skin)));
        Blocked("empty_mdl", "The MDL contains no transformable vertices.", TestAssets.CreateMdl(material: Skin, boneTableIndex: 255));
        Blocked("malformed_mdl", "MDL header is truncated.", [1, 2, 3]);
    }

    private static void TailBonesOnEars()
    {
        foreach (var (bone, warned) in new[] { ("N_sippo_a", true), ("j_kao", false) })
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl")));
            mod.File("tail.mdl", TestAssets.CreateMdl(boneName: bone, material: Skin));
            var game = new FakeGame { [DeformerTable] = Pbd(801, 1801) };
            var task = Plan(mod, game, Tail(801, 2), new(AssetKind.VieraEar, 1801, 1));
            Assert.Equal(warned ? [new PlanDiagnostic("tail_bones_on_ear",
                    "tail.mdl is skinned to tail bones (n_sippo), which Viera do not have; it will not follow the ears.", false)] : Array.Empty<PlanDiagnostic>(),
                task.Diagnostics.Where(d => d.Code != "skeleton_warning").ToArray());
            Assert.Equal(new[] { "chara/human/c1801/obj/zear/z0001/model/c1801z0001_zer.mdl = tail.mdl" }, Entries(Apply(mod, game, task).Default));
        }
    }

    private static void ModelsWithoutParts()
    {
        void Converted(byte[] model, string error)
        {
            using var mod = new TempMod();
            HairMod(mod);
            mod.File("hair.mdl", model);
            var game = HairTables();
            var task = Plan(mod, game, Hair(101, 5), Hair(101, 7));
            Assert.Equal(0, task.Diagnostics.Count);
            var output = task.OutputModels.Single();
            Assert.Equal((error, 0, false), (output.EditError, output.Groups.Count, output.Editable));
            Assert.Equal(model, mod.Read(Apply(mod, game, task).Default, Model(Hair(101, 7))));
        }

        Converted(Version5(TestAssets.CreateMdl(material: Skin)), "MDL version 5 models cannot be edited. Re-export the model with a current tool.");
        Converted([1, 2, 3], "The model cannot be read: MDL header is truncated.");
    }

    // ── Writing and checking ────────────────────────────────────────────────

    private static void ListsAndBrackets()
    {
        using var mod = new TempMod();
        static string Odd(ushort id) => "Old [v1].x/" + Model(Tail(801, id));
        mod.File(PenumbraMod.MetaFileName, Encoding.UTF8.GetBytes($$"""
            {"FileVersion":4,"Name":"Mod","ModTags":["tail","replaces c0801/obj/tail/t0002"],
             "DefaultData":{ {{Files((Odd(2), Model(Tail(801, 2))), (Model(Tail(801, 2)), Model(Tail(801, 2))))}} } }
            """));
        mod.File(Model(Tail(801, 2)), TestAssets.CreateMdl(material: Skin));
        var game = new FakeGame();
        var result = Apply(mod, game, Plan(mod, game, Tail(801, 2), Tail(801, 3)));
        Assert.Equal(new[] { "tail", "replaces c0801/obj/tail/t0003" }, result.Meta["ModTags"]!.AsArray().Select(t => Json.GetString(t)!).ToArray());
        Assert.Equal(new[] { $"{Odd(3)} = {Model(Tail(801, 3))}", $"{Model(Tail(801, 3))} = {Model(Tail(801, 3))}" }, Entries(result.Default));
    }

    private static void ModChangedSince()
    {
        string Refused<T>(Action<TempMod, ConversionTask> change, bool otherRace = false) where T : Exception
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Hair(101, 5)), "hair.mdl"), ($"{HairFolder(101, 5)}/material/v0001/mt_c0101h0005_hir_a.mtrl", "a.mtrl"), (Tex(5), Tex(5))));
            mod.File("hair.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: "/mt_c0101h0005_hir_a.mtrl"));
            mod.File("a.mtrl", TestAssets.BuildMtrl(Tex(5)));
            mod.File(Tex(5), [1]);
            var task = Plan(mod, HairGame(), Hair(101, 5), otherRace ? Hair(801, 7) : Hair(101, 7));
            Assert.True(!task.HasBlockers, task.ErrorMessage ?? "blocked");
            change(mod, task);
            return Assert.Throws<T>(() => CustomizationExecutor.Apply(task, _ => { })).Message.Replace(mod.Path + Path.DirectorySeparatorChar, "").Replace('\\', '/');
        }

        static string Tex(ushort id) => $"{HairFolder(101, id)}/texture/c0101h{id:D4}_hir_n.tex";
        Assert.Equal("Planned rename source is missing.", Refused<FileNotFoundException>((mod, _) => File.Delete(Path.Combine(mod.Path, Tex(5)))));
        Assert.Equal($"Planned rename destination exists: {Tex(7)}", Refused<IOException>((mod, _) => mod.File(Tex(7), [2])));
        Assert.Equal("No planned structured paths were found in a.mtrl.", Refused<InvalidDataException>((mod, _) => mod.File("a.mtrl", TestAssets.BuildMtrl(Common))));
        Assert.Equal("Only 0 of 4 planned JSON changes applied in meta.json.", Refused<InvalidDataException>((mod, _) => mod.Meta(Files())));
        Assert.Equal("MDL changed after preview: hair.mdl", Refused<InvalidOperationException>((mod, _) => mod.File("hair.mdl", TestAssets.CreateMdl()), otherRace: true));

        // A plan that made a file and was written has let go of its contents.
        using var tail = new TempMod();
        tail.Meta(Files((Model(Tail(801, 2)), "tail.mdl")));
        tail.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        var written = Plan(tail, new FakeGame { [TailMtrl(2)] = TestAssets.BuildMtrl(Common) }, Tail(801, 2), Tail(801, 3), AddToMod);
        written.ReleaseContents();
        Assert.Equal("This plan was already written. Wait for the preview to update, then try again.",
            Assert.Throws<InvalidOperationException>(() => CustomizationExecutor.Apply(written, _ => { })).Message);
    }

    private static void LeftoversListed()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), Model(Tail(801, 2))), (TailMtrl(2), "a.mtrl"), (TailTex(2), "n.tex")));
        mod.File(Model(Tail(801, 2)), TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("a.mtrl", TestAssets.BuildMtrl(TailTex(2)));
        mod.File("n.tex", [1]);
        // Checked without having been written.
        var task = Plan(mod, new FakeGame(), Tail(801, 2), Tail(801, 3));
        const string root = "chara/human/c0801/obj/tail/t0002";
        Assert.Equal(new[]
        {
            "binary Binary resource still contains the old customization root: a.mtrl",
            $"filename Path still contains the old customization root: {root}",
            $"filename Path still contains the old customization root: {root}/model",
            $"filename Path still contains the old customization root: {Model(Tail(801, 2))}",
            "json JSON still contains the old customization root: meta.json",
        }, CustomizationExecutor.VerifyConverted(task, task, []).Select(h => $"{h.HitType} {h.Detail}").Order(StringComparer.Ordinal).ToArray());
        Apply(mod, new FakeGame(), task);
        Assert.Equal(0, CustomizationExecutor.VerifyConverted(task, task, []).Count);
    }

    /// <summary>The Midlander root of hairs 101-200 and the first Hrothgar tail's hold materials for others, which stay.</summary>
    private static void SharedMaterialIsNoLeftover()
    {
        foreach (var (source, target, material) in new[]
                 {
                     (Hair(201, 120), Hair(201, 130), $"{HairFolder(201, 120)}/material/v0001/mt_c0201h0120_hir_a.mtrl"),
                     (Tail(1501, 1), Tail(701, 2), "chara/human/c1501/obj/tail/t0001/material/v0001/mt_c1501t0001_a.mtrl"),
                 })
        foreach (var local in new[] { "a.mtrl", material })
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(source), "model.mdl"), (material, local)));
            mod.File("model.mdl", TestAssets.CreateMdl(material: "/" + Path.GetFileName(material)));
            mod.File(local, TestAssets.BuildMtrl(Common));
            var game = new FakeGame { ["chara/xls/boneDeformer/human.pbd"] = Pbd(701, 1501) };
            // Apply checks that nothing is reported.
            var result = Apply(mod, game, Plan(mod, game, source, target));
            Assert.True(result.Default.FileEntries().Any(e => GamePath.Normalize(e.Key) == material), "the shared path stays");
            Assert.True(result.Default.FileEntries().All(e => GamePath.Normalize(e.Key) != Model(source)), "the model moved");
        }
    }

    private static void OptionOutsideLeftOut()
    {
        foreach (var mode in new[] { NewMod, InPlace })
        {
            using var mod = new TempMod();
            mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(2), "a.mtrl")),
                Group("Colour", ("In", Files((TailTex(2), "in.tex"))), ("Out", Files((TailTex(2), "../out.tex")))));
            mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
            mod.File("a.mtrl", TestAssets.BuildMtrl(TailTex(2)));
            mod.File("in.tex", [1]);
            var game = new FakeGame();
            var task = Plan(mod, game, Tail(801, 2), Tail(801, 3), mode);
            if (mode == NewMod)
            {
                var options = Apply(mod, game, task).Groups.Single().Containers;
                Assert.Equal(new[] { $"{TailTex(3)} = in.tex" }, Entries(options[0]));
                Assert.Equal(0, Entries(options[1]).Length);
                continue;
            }
            Assert.True(!task.HasBlockers, task.ErrorMessage ?? "blocked");
            CustomizationExecutor.Apply(task, _ => { });
            Assert.Equal(new[] { $"Colour / Out: {TailTex(3)} loads ../out.tex, which is outside the mod folder." },
                CustomizationExecutor.VerifyConverted(task, task, []).Select(h => h.Detail).ToArray());
        }
    }

    /// <summary>What a run's conversions share is what they read, and none of what an earlier one planned.</summary>
    private static void RunPlannedAsAlone()
    {
        using var mod = new TempMod();
        mod.Meta(Files((Model(Tail(801, 2)), "tail.mdl"), (TailMtrl(2), "a.mtrl"), (TailTex(2), "n.tex")));
        mod.File("tail.mdl", TestAssets.CreateMdl(material: "/mt_c0801t0002_a.mtrl"));
        mod.File("a.mtrl", TestAssets.BuildMtrl(TailTex(2)));
        mod.File("n.tex", [1]);
        var planner = new CustomizationPlanner(new FakeGame());
        string[] Planned(ushort id, CustomizationPlanner.PlanReads? reads)
        {
            var task = Input(mod, Tail(801, 2), Tail(801, id), ConversionOutputMode.AddToMod);
            planner.Plan(task, reads);
            return
            [
                .. task.PlannedRenames.Select(r => $"{r.OldPath} > {r.NewPath}"),
                .. task.PlannedJsonChanges.SelectMany(j => j.Changes).Select(c => $"{c.ChangeType} {c.JsonPath} {c.NewValue}"),
                .. task.PlannedBinaryPatches.SelectMany(b => b.Patches.Select(p => $"{b.FilePath} {p.OldString} > {p.NewString}")),
            ];
        }

        var shared = new CustomizationPlanner.PlanReads(mod.Path);
        foreach (ushort id in new[] { 3, 4 })
        {
            var alone = Planned(id, null);
            Assert.True(alone.Length > 0, "nothing is planned");
            Assert.Equal(alone, Planned(id, shared));
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static ConversionTask Input(TempMod mod, CustomizationPathEndpoint source, CustomizationPathEndpoint target, ConversionOutputMode mode) => new()
    {
        Kind = source.Kind, TargetCustomizationKind = target.Kind, OutputMode = mode, ModDirectory = mod.Path,
        SourceGenderRace = source.GenderRace, OldIdPadded = source.ModelId.ToString("D4"),
        TargetGenderRace = target.GenderRace, NewIdPadded = target.ModelId.ToString("D4"),
    };

    private static ConversionTask Run(ConversionTask task, IGameFileProvider? game, SkeletonHierarchyService? hierarchies = null)
    {
        new CustomizationPlanner(game, skeletons: hierarchies).Plan(task);
        ConversionPlanValidator.Finalize(task);
        return task;
    }

    /// <summary>A human.pbd with <paramref name="children"/> right below Midlander men, none of which reshapes anything.</summary>
    private static byte[] Pbd(params ushort[] children)
    {
        var count = children.Length + 1;
        var bytes = new byte[4 + count * 20];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, count);
        for (var i = 0; i < count; i++)
        {
            var entry = bytes.AsSpan(4 + i * 12);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, i == 0 ? (ushort)101 : children[i - 1]);
            BinaryPrimitives.WriteInt16LittleEndian(entry[2..], (short)i);
            BinaryPrimitives.WriteSingleLittleEndian(entry[8..], 1f);
            var node = bytes.AsSpan(4 + count * 12 + i * 8);
            BinaryPrimitives.WriteInt16LittleEndian(node, (short)(i == 0 ? -1 : 0));
            BinaryPrimitives.WriteInt16LittleEndian(node[2..], (short)(i == 0 ? 1 : -1));
            BinaryPrimitives.WriteInt16LittleEndian(node[4..], (short)(i == 0 || i == count - 1 ? -1 : i + 1));
            BinaryPrimitives.WriteInt16LittleEndian(node[6..], (short)i);
        }
        return bytes;
    }

    private static string Manipulations(params string[] entries) => $",\"Manipulations\":[{string.Join(",", entries)}]";

    private static string Est(string slot, string race, string gender, object set, int skeleton)
        => $$"""{"Type":"Est","Manipulation":{"Entry":{{skeleton}},"Gender":"{{gender}}","Race":"{{race}}","SetId":{{set}},"Slot":"{{slot}}"} }""";

    /// <summary>A container's skeleton entries in their order: "Hair Midlander Male 5 = 50".</summary>
    private static string[] Skeletons(ModContainer container)
        => (container.Manipulations ?? []).OfType<JsonObject>().Where(m => Json.StringEquals(m["Type"], "Est")).Select(m => m["Manipulation"]!)
            .Select(e => $"{e["Slot"]} {e["Race"]} {e["Gender"]} {e["SetId"]} = {e["Entry"]}").ToArray();

    /// <summary>A container's files, sorted: "game path = local file".</summary>
    private static string[] Entries(ModContainer container)
        => container.FileEntries().Select(f => $"{f.Key} = {f.Local.Replace('\\', '/')}").Order(StringComparer.Ordinal).ToArray();
}
