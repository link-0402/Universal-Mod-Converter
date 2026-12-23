using System.Collections.Immutable;
using UniversalModConverter.Core;
using static AnimationAssets;

internal static partial class AnimationTests
{
    private static (string Name, Action Run)[] ExpressionTests =>
    [
        ("Attaching an expression names the face in the body's timeline", ExpressionAttach),
        ("Game expressions: one pose, read from the race's own face animations", GameExpressionDonor),
        ("An expression added for a new mod stays in every option that plays the file", ExpressionNewModKeepsEveryOption),
        ("An expression added to this mod goes into an option group beside the original", ExpressionAddedAsGroup),
        ("A face from another mod is checked for every race it plays on", ModFacePerRace),
        ("A facial expression swaps to another, with its timeline in every option", FaceSwap),
        ("An expression attached in place leaves other animations of the same file alone", ExpressionLeavesASharedFileAlone),
        ("An expression where the idle is gets a group that switches it for every race", IdleExpressionAtSource),
        ("An expression group holds a borrowing race's copy once, at the file it loads", ExpressionGroupGoesWhereTheRaceLoads),
        ("An expression group brings the chosen version's sound along", ExpressionGroupBringsCompanions),
    ];

    /// <summary>
    /// Attaching a face only touches the timeline of the body animation the path plays: the
    /// entries and the Havok data stay exactly as they were, and nothing is added to the pack.
    /// </summary>
    private static void ExpressionAttach()
    {
        var target = BuildPap([("cbna_add_dmg_f", 0), ("cbnm_id0", 0)]);
        var notes = new List<string>();
        var smile = new FacialAnimation("cfxf_smile", "smile");

        var result = new PapFile(PapExpressions.Attach(target, smile, ["cbnm_id0"], notes));
        var before = new PapFile(target);
        Assert.Equal(before.Entries.ToArray(), result.Entries.ToArray());
        Assert.Equal(before.Havok, result.Havok);
        Assert.Equal(before.Timeline(0), result.Timeline(0));
        var face = TmbTimeline.Parse(result.Timeline(1));
        Assert.Equal(["cfxf_smile"], face.Faces);
        Assert.Equal("smile", face.FacePack);
        // Checking a pack reads every string an edit may touch, the face pack attaching names included.
        Assert.True(PapTimeline.ReadStrings(result.ToArray()).Any(s => s.Magic == "TMPP" && s.Value == "smile"),
            "reading a pack's strings includes the face pack it loads");

        // A face in the resident pack needs no pack loaded.
        var resident = new PapFile(PapExpressions.Attach(target, new FacialAnimation("cfxf_bow", null), ["cbnm_id0"], notes));
        Assert.True(TmbTimeline.Parse(resident.Timeline(1)).FacePack == null, "no pack for a resident face");

        // A moving face keeps its frames and pace, as its source plays it: here 600 frames against a
        // 40-frame body, which the notes say. A single-frame hold is stretched over the body instead.
        var panting = new FaceTiming(600, 0, 0x08000001, 0f, 600f, 0);
        notes.Clear();
        var moving = TmbTimeline.Parse(new PapFile(PapExpressions.Attach(target, new FacialAnimation("cfxf_comeon", "comeon", panting),
            ["cbnm_id0"], notes)).Timeline(1));
        Assert.Equal(panting, moving.TimingOf("cfxf_comeon"));
        Assert.True(notes.Any(n => n.Contains("starts over")), "a face longer than the body is explained");
        var held = TmbTimeline.Parse(new PapFile(PapExpressions.Attach(target,
            new FacialAnimation("cfxf_smile", "smile", new FaceTiming(3652, 0, 1, 0f, 1f, 0)), ["cbnm_id0"], notes)).Timeline(1));
        Assert.Equal(new FaceTiming(40, 0, 1, 0f, 1f, 0), held.TimingOf("cfxf_smile"));

        // An animation that already plays a face keeps it, and nothing to attach to is refused.
        Assert.Throws<InvalidDataException>(() => PapExpressions.Attach(result.ToArray(), smile, ["cbnm_id0"], notes));
        Assert.Throws<InvalidDataException>(() => PapExpressions.Attach(target, smile, ["cbem_missing"], notes));
    }

    /// <summary>
    /// A game expression is found in the race's standard face animations: the pose's own pack,
    /// which the timeline then has the game load, or the resident one. A race without face
    /// animations of its own plays its skeleton parent's.
    /// </summary>
    private static void GameExpressionDonor()
    {
        Assert.True(GameExpressions.TryPose("facial/pose/smile", out var pose) && pose == "smile", "an expression's timeline");
        Assert.True(!GameExpressions.TryPose("emote/joy", out _), "a body animation is no expression");

        var game = new FakeGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        game.Files["chara/human/c0101/animation/f0002/resident/face.pap"] =
            BuildPap([("cfxb_blink1", 1), ("cfxf_bow", 1), ("cfxf_base", 1), ("cfxl_lip_nor1", 1)]);
        Assert.Equal(new FacialAnimation("cfxf_smile", "smile"), GameExpressions.Find(101, "smile", game.ReadFile));
        Assert.Equal(new FacialAnimation("cfxf_bow", null), GameExpressions.Find(101, "bow", game.ReadFile));
        Assert.True(GameExpressions.Find(101, "wink", game.ReadFile) == null, "a pose the race does not have");
        Assert.True(GameExpressions.Find(501, "smile", game.ReadFile) == null, "a race without face animations");

        // Elezen males have no face animations of their own, so they get their skeleton parent's.
        using var mod = new TempDir();
        const string joy = "chara/human/c0501/animation/a0001/bt_common/emote/joy.pap";
        Definition(mod, $$$"""{"Files":{"{{{joy}}}":"joy.pap"}}""");
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)], model: 501));
        var request = new AnimationConversionRequest([PapPath.TryParse(joy, out var path) ? path.Location : ""],
            AnimationOperation.Expression, ConversionOutputMode.InPlace, "test")
        {
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        ushort? Parent(ushort race) => race == 501 ? 101 : null;
        var plan = new AnimationConversionPlanner(game, Parent, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var output = new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write).Content!);
        Assert.Equal(new[] { "cbem_joy" }, output.Entries.Select(e => e.Name).ToArray());
        var timeline = TmbTimeline.Parse(output.Timeline(0));
        Assert.Equal(["cfxf_smile"], timeline.Faces);
        Assert.Equal("smile", timeline.FacePack);
        Assert.Equal(new FaceTiming(40, 0, 1, 0f, 1f, 0), timeline.TimingOf("cfxf_smile"));

        // An expression whose emote moves the face is played at the emote's pace.
        var emote = TmbTimeline.Parse(Timeline("cfxf_base"));
        var pace = new FaceTiming(90, 0, 1, 0f, 90f, 0);
        emote.AddFace("cfxf_base", "cfxf_smile", pace);
        game.Files["chara/action/facial/pose/smile.tmb"] = emote.ToArray();
        plan = new AnimationConversionPlanner(game, Parent, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        output = new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write).Content!);
        Assert.Equal(pace, TmbTimeline.Parse(output.Timeline(0)).TimingOf("cfxf_smile"));
    }

    /// <summary>
    /// Attaching an expression for a new mod edits the file once and keeps it in every option
    /// that plays it: a new mod's options start out empty, so each has to be given it again.
    /// </summary>
    private static void ExpressionNewModKeepsEveryOption()
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        using var mod = new TempDir();
        Definition(mod, """{"Files":{}}""", $$$"""
            [{"Type":"Single","Name":"Mouth","DefaultSettings":0,"Options":[
              {"Name":"Open","Files":{"{{{joy}}}":"joy.pap"}},
              {"Name":"Closed","Files":{"{{{joy}}}":"joy.pap"}}]}]
            """);
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)]));
        var game = new FakeGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);

        var request = new AnimationConversionRequest([PapPath.TryParse(joy, out var path) ? path.Location : ""],
            AnimationOperation.Expression, ConversionOutputMode.NewMod, "test")
        {
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.Equal(1, plan.Files.Count(f => f.Operation == LocalFileOperation.Write));

        var group = plan.Result.Groups.Single(g => g.Name == "Mouth");
        foreach (var container in group.Containers)
            Assert.True(container.FileEntries().Any(e => GamePath.Normalize(e.Key) == joy),
                $"'{container.Label}' plays the edited file too");
        Assert.Equal(1, group.Containers.SelectMany(c => c.FileEntries()).Select(e => GamePath.NormalizeLocal(e.Local)).Distinct().Count());
        Assert.Equal(2, plan.Outputs.Count);
    }

    /// <summary>
    /// Adding an expression to this mod keeps the animation as it was and adds the edited one as
    /// an option group that outranks the mod's own groups: "-" plays the original, the other option
    /// the one with the face. The group holds one file per game path, so where options have their
    /// own versions, the chosen one is used.
    /// </summary>
    private static void ExpressionAddedAsGroup()
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{joy}}}":"joy.pap"}}""", $$$"""
            [{"Type":"Single","Name":"Style","Priority":4,"DefaultSettings":0,"Options":[
              {"Name":"Calm","Files":{}},
              {"Name":"Wild","Files":{"{{{joy}}}":"wild.pap"}}]}]
            """);
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)]));
        mod.File("wild.pap", BuildPap([("cbem_joy", 0)], havokSize: 40));
        var game = new FakeGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);

        var request = new AnimationConversionRequest([PapPath.TryParse(joy, out var path) ? path.Location : ""],
            AnimationOperation.Expression, ConversionOutputMode.AddToMod, "test")
        {
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        var planner = new AnimationConversionPlanner(game, _ => null, null);
        var plan = planner.Plan(mod.Path, request);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "several_sources" && d.IsBlocker),
            "Default and 'Wild' have their own version, and one option can hold only one");

        plan = planner.Plan(mod.Path, request with { SourceContainer = ContainerAddress.Default });
        Assert.Unblocked(plan);
        Assert.Equal("joy.pap", plan.Result.Default.FileEntries().Single().Local);
        Assert.Equal("wild.pap", plan.Result.Groups[0].Containers[1].FileEntries().Single().Local);

        var group = plan.Result.Groups.Single(g => g.Name == AnimationConversionPlanner.ExpressionGroupName);
        Assert.Equal("Single", group.Type);
        Assert.Equal(new[] { "-", "/Smile" }, group.Options.Select(o => Json.GetString(o["Name"])).ToArray());
        Assert.Equal(1, Json.GetInt(group.Node["DefaultSettings"], -1));
        Assert.Equal(5, Json.GetInt(group.Node["Priority"], 0));
        Assert.Equal(0, group.Containers[0].FileEntries().Count());

        var edited = group.Containers[1].FileEntries().Single();
        Assert.Equal(joy, GamePath.Normalize(edited.Key));
        var write = plan.Files.Single(f => f.Operation == LocalFileOperation.Write);
        Assert.True(string.Equals(write.Destination, edited.Local, StringComparison.OrdinalIgnoreCase) && edited.Local != "joy.pap",
            $"the face goes into a copy of its own, not the original: {edited.Local}");
        Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(new PapFile(write.Content!).Timeline(0)).Faces);

        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);
        Assert.True(File.Exists(Path.Combine(mod.Path, "joy.pap")), "the original stays for \"-\"");
    }

    /// <summary>
    /// A face from another mod is played by name from the character's own face pack, so a race
    /// neither that mod nor the game has one for shows no face, and the plan says so.
    /// </summary>
    private static void ModFacePerRace()
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{joy}}}":"joy.pap"}}""");
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)]));
        var game = new FakeGame();

        AnimationConversionPlan Plan(params ushort[] races) => new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path,
            new AnimationConversionRequest([PapPath.TryParse(joy, out var path) ? path.Location : ""],
                AnimationOperation.Expression, ConversionOutputMode.InPlace, "test")
            {
                Expression = new ExpressionDonor("Other mod: grin", Face: new FacialAnimation("cfxf_grin", "grin")) { PackRaces = races },
            });

        var missing = Plan(801);
        Assert.Unblocked(missing);
        Assert.True(missing.Diagnostics.Any(d => d.Code == "expression_race_missing" && d.Message.Contains("c0101")),
            missing.Diagnostics.Messages());
        Assert.True(Plan(101).Diagnostics.All(d => d.Code != "expression_race_missing"), "the mod ships the pack for the race");

        game.Files["chara/human/c0101/animation/f0002/nonresident/grin.pap"] = BuildPap([("cfxf_grin", 1)]);
        Assert.True(Plan(801).Diagnostics.All(d => d.Code != "expression_race_missing"), "the game has a face of that name");
    }

    /// <summary>
    /// A facial expression mod (the pose's packs per face animation set, and the expression's
    /// timeline in each speed option) swapped to another expression: every pack moves to the
    /// new pose with its face renamed, and each option's timeline follows with its pack and face
    /// renamed, keeping its pace. Faces only swap; a pose in the shared resident pack is refused.
    /// </summary>
    private static void FaceSwap()
    {
        const string smile2 = "chara/human/c0801/animation/f0002/nonresident/smile.pap";
        const string smile3 = "chara/human/c0801/animation/f0003/nonresident/smile.pap";
        const string grin2 = "chara/human/c0801/animation/f0002/nonresident/grin.pap";
        const string grin3 = "chara/human/c0801/animation/f0003/nonresident/grin.pap";
        const string smileTmb = "chara/action/facial/pose/smile.tmb";
        const string grinTmb = "chara/action/facial/pose/grin.tmb";
        Assert.True(PapPath.TryParse(smile2, out var face) && face.IsFacial && face.Key == "smile" && face.Location == "f0002/nonresident/smile",
            "a face pack parses as facial");
        Assert.True(!PapPath.TryParse("chara/human/c0801/animation/f0002/resident/face.pap", out _), "the shared pack holds every face");

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{smile2}}}":"face\\{{{smile2.Replace("/", "\\\\")}}}","{{{smile3}}}":"face\\{{{smile3.Replace("/", "\\\\")}}}"}}""",
            $$$"""[{"Name":"Speed","Type":"Single","Options":[{"Name":"Full","Files":{"{{{smileTmb}}}":"full\\smile.tmb"}},{"Name":"Half","Files":{"{{{smileTmb}}}":"half\\smile.tmb"}},{"Name":"None"}]}]""");
        mod.File("face/" + smile2, BuildPap([("cfxf_smile", 1)], model: 801));
        mod.File("face/" + smile3, BuildPap([("cfxf_smile", 1)], model: 801));
        byte[] Speed(int duration)
        {
            var timeline = TmbTimeline.Parse(Timeline("cfxf_base"));
            timeline.AddFace("cfxf_base", "cfxf_smile", new FaceTiming(duration, 0, 0x08000001, 0f, 600f, 0));
            timeline.FacePack = "smile";
            return timeline.ToArray();
        }
        mod.File("full/smile.tmb", Speed(600));
        mod.File("half/smile.tmb", Speed(1200));

        var game = new FakeGame();
        game.Files[grin2] = BuildPap([("cfxf_grin", 1)], model: 801);
        game.Files["chara/human/c0801/animation/f0002/resident/face.pap"] = BuildPap([("cfxf_bow", 1)], model: 801);
        AnimationConversionRequest Request(ConversionOutputMode mode, string pose, string label) =>
            new([face.Location, "f0003/nonresident/smile"], AnimationOperation.Swap, mode, "test")
            {
                Variants = [new AnimationSwapVariant(label, ImmutableDictionary<string, string>.Empty
                    .Add(face.Location, $"f0002/nonresident/{pose}").Add("f0003/nonresident/smile", $"f0003/nonresident/{pose}"))],
            };

        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, Request(ConversionOutputMode.InPlace, "grin", "/Grin"));
        Assert.Unblocked(plan);
        // The game has no f0003 grin of its own for this race: said, not refused.
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_game_face"), "a destination the game lacks is explained");

        var files = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        Assert.Equal(new[] { grin2, grin3 }, files.Keys.Order().ToArray());
        foreach (var local in files.Values)
        {
            var pap = new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write && GamePath.NormalizeLocal(f.Destination) == local).Content!);
            Assert.Equal(new[] { "cfxf_grin" }, pap.Entries.Select(e => e.Name).ToArray());
            Assert.Equal(["cfxf_grin"], PapTimeline.ReadStrings(pap.ToArray()).Select(s => s.Value));
        }

        var speed = plan.Result.Groups.Single();
        foreach (var (option, duration) in new[] { (0, 600), (1, 1200) })
        {
            var entry = speed.Containers[option].FileEntries().Single();
            Assert.Equal(grinTmb, GamePath.Normalize(entry.Key));
            var tmb = TmbTimeline.Parse(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                                                                GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(entry.Local)).Content!);
            Assert.Equal("grin", tmb.FacePack);
            Assert.Equal(new FaceTiming(duration, 0, 0x08000001, 0f, 600f, 0), tmb.TimingOf("cfxf_grin"));
        }
        Assert.True(!speed.Containers[2].FileEntries().Any(), "the empty option stays empty");
        // In place, the files left behind are removed.
        Assert.Equal(4, plan.Files.Count(f => f.Operation == LocalFileOperation.Delete));

        // Added to the mod, the smile stays too.
        var added = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path,
            Request(ConversionOutputMode.AddToMod, "grin", "/Grin") with { KeepOriginal = true });
        Assert.Unblocked(added);
        Assert.Equal(new[] { grin2, smile2, grin3, smile3 },
            added.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
        Assert.Equal(new[] { grinTmb, smileTmb },
            added.Result.Groups.Single().Containers[0].FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());

        // The shared resident pack holds /Bow with every other face: it cannot be replaced alone.
        var bow = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, Request(ConversionOutputMode.InPlace, "bow", "/Bow"));
        Assert.True(bow.Diagnostics.Any(d => d.IsBlocker && d.Message.Contains("shared face pack")), "a resident pose is refused");

        // Faces are only swapped.
        var retarget = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path,
            new AnimationConversionRequest([face.Location], AnimationOperation.Retarget, ConversionOutputMode.NewMod, "test")
                { SourceRace = 801, TargetRaces = [101] });
        Assert.True(retarget.Diagnostics.Any(d => d.Code == "facial_swap_only" && d.IsBlocker), "a face is not retargeted");
    }

    /// <summary>
    /// A walk mapped at two locations, and in an option: attaching a face to one of them in place must
    /// not give it to the others, so the selected keys get a copy. With every key of the file selected
    /// it is edited where it is.
    /// </summary>
    private static void ExpressionLeavesASharedFileAlone()
    {
        const string plain = "chara/human/c0101/animation/a0001/bt_common/resident/move_a.pap";
        const string sword = "chara/human/c0101/animation/a0001/bt_swd_sld/resident/move_a.pap";
        const string axe = "chara/human/c0101/animation/a0001/bt_2ax_emp/resident/move_a.pap";
        var game = Game();
        foreach (var path in new[] { plain, sword, axe }) game.Files[path] = BuildPap([("cbnm_move_a", 0)]);
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        AnimationConversionRequest Smile(params string[] paths)
            => new([.. paths.Select(BodyLocation)], AnimationOperation.Expression, ConversionOutputMode.InPlace, "test")
            {
                Expression = new ExpressionDonor("/Smile", Pose: "smile"),
            };
        void Mod(TempDir dir, string sharedAs)
        {
            Definition(dir, $$$"""{"Files":{"{{{plain}}}":"walk.pap","{{{sword}}}":"{{{sharedAs}}}"}}""",
                $$$"""[{"Type":"Single","Name":"Axe","Options":[{"Name":"On","Files":{"{{{plain}}}":"walk.pap","{{{axe}}}":"{{{sharedAs}}}"}}]}]""");
            dir.File("walk.pap", BuildPap([("cbnm_move_a", 0)]));
        }
        string At(PenumbraMod result, ContainerAddress address, string path)
            => GamePath.NormalizeLocal(result.GetContainer(address).FileEntries().Single(e => GamePath.Normalize(e.Key) == path).Local);
        string[] Faces(TempDir dir, string local) => [.. TmbTimeline.Parse(new PapFile(File.ReadAllBytes(Path.Combine(dir.Path, local))).Timeline(0)).Faces];

        using var mod = new TempDir();
        Mod(mod, sharedAs: "WALK.pap");
        var original = File.ReadAllBytes(Path.Combine(mod.Path, "walk.pap"));
        var plan = Planner(game).Plan(mod.Path, Smile(plain));
        Assert.Unblocked(plan);
        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);
        Assert.True(original.SequenceEqual(File.ReadAllBytes(Path.Combine(mod.Path, "walk.pap"))), "the file the other keys play stays byte for byte");
        var result = PenumbraMod.Load(mod.Path);
        var option = new ContainerAddress(0, 0);
        Assert.Equal("walk.pap", At(result, ContainerAddress.Default, sword));
        Assert.Equal("walk.pap", At(result, option, axe));
        var copy = At(result, ContainerAddress.Default, plain);
        Assert.True(copy != "walk.pap", "the selected key gets a file of its own");
        Assert.Equal(copy, At(result, option, plain));
        Assert.Equal(["cfxf_smile"], Faces(mod, copy));

        using var all = new TempDir();
        Mod(all, sharedAs: "walk.pap");
        var whole = Planner(game).Plan(all.Path, Smile(plain, sword, axe));
        Assert.Unblocked(whole);
        Assert.Equal("walk.pap", GamePath.NormalizeLocal(whole.Files.Single().Destination));
        ModPlanWriter.ApplyInPlace(whole, all.Path);
        Assert.Equal(["cfxf_smile"], Faces(all, "walk.pap"));
    }

    /// <summary>
    /// Added to this mod, an expression where the idle is goes into an option group, which holds
    /// the target races of a retarget too; they also get their rebuilt idle without the face
    /// beside the source race's, so "-" plays all of it without. Its new slots get the face.
    /// </summary>
    private static void IdleExpressionAtSource()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        var lala3 = Loop3.Replace("c0101", "c1101");
        var lala5 = Loop5.Replace("c0101", "c1101");
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[lala5] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        var request = SlotRequest(ConversionOutputMode.AddToMod, ("Standing idle 5", Loop5, Start5)) with
        {
            StaysAtSource = true,
            KeepOriginal = true,
            SourceRace = 101,
            TargetRaces = [1101],
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        var plan = new AnimationConversionPlanner(game, race => race == 1101 ? (ushort)101 : null, new FakeRetargeter())
            .Plan(mod.Path, request);
        Assert.Unblocked(plan);
        string[] Faces(string local) => [.. TmbTimeline.Parse(new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(local)).Content!).Timeline(0)).Faces];

        var files = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { Loop3, Loop5, lala3, lala5 }.Order().ToArray(), files.Keys.Order().ToArray());
        Assert.Equal(@"c0101\loop.pap", files[Loop3]);
        Assert.Equal(0, Faces(files[lala3]).Length);
        Assert.Equal(["cfxf_smile"], Faces(files[Loop5]));
        Assert.Equal(["cfxf_smile"], Faces(files[lala5]));

        var group = plan.Result.Groups.Single(g => g.Name == AnimationConversionPlanner.ExpressionGroupName);
        Assert.Equal(0, group.Containers[0].FileEntries().Count());
        var faced = group.Containers[1].FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { Loop3, lala3 }.Order().ToArray(), faced.Keys.Order().ToArray());
        Assert.True(faced.Values.All(local => Faces(local).SequenceEqual(["cfxf_smile"])), "the group plays the face for both races");
        Assert.True(!string.Equals(GamePath.NormalizeLocal(faced[lala3]), GamePath.NormalizeLocal(files[lala3]), StringComparison.Ordinal),
            "the Lalafell idle with the face is a file of its own");
    }

    private static void ExpressionGroupGoesWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        var source = Pap(1101, Box).GamePath;
        var lender = Pap(101, Box).GamePath;
        Definition(mod, $$$"""{"Files":{"{{{source}}}":"c1101\\box.pap"}}""");
        mod.File("c1101/box.pap", BuildPap([("cbem_box", 0)], model: 1101));
        var game = BorrowingGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        game.Files["chara/human/c1101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        var request = new AnimationConversionRequest([Pap(1101, Box).Location], AnimationOperation.Swap, ConversionOutputMode.AddToMod, "test")
        {
            StaysAtSource = true,
            KeepOriginal = true,
            SourceRace = 1101,
            // Both load the Midlander's; Lalafell female plays the source's.
            TargetRaces = [801, 1301, 1201],
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        var plan = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path, request);
        Assert.Unblocked(plan);

        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(plan));
        Assert.Equal(0, TmbTimeline.Parse(WrittenAt(plan, lender).Timeline(0)).Faces.Count());
        var group = plan.Result.Groups.Single(g => g.Name == AnimationConversionPlanner.ExpressionGroupName);
        var faced = group.Containers[1].FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray();
        Assert.Equal(new[] { lender, source }.Order().ToArray(), faced);
        Assert.Equal(1, plan.Outputs.Count(o => o.Scope.Contains(AnimationConversionPlanner.ExpressionGroupName) && o.GamePath == lender));
    }

    /// <summary>Spin with a face, in a group of its own, plays Spin's hum whatever "Dances" is on.</summary>
    private static void ExpressionGroupBringsCompanions()
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        string Option(string name) => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}.pap","{{{hum}}}":"{{{name}}}.scd"}}""";
        Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}]");
        foreach (var (name, i) in new[] { ("Sway", 1), ("Spin", 2) })
        {
            mod.File(name + ".pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: motion => Timeline(motion, sound: hum)));
            mod.File(name + ".scd", [(byte)i]);
        }
        var game = BoxGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        var plan = Planner(game).Plan(mod.Path, new AnimationConversionRequest([BodyLocation(BoxLoop)], AnimationOperation.Expression,
            ConversionOutputMode.AddToMod, "test")
        {
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
            SourceContainer = new ContainerAddress(0, 1),
        });
        Assert.Unblocked(plan);
        var options = SlotOptions(plan.Result.Groups.Single(g => g.Name == AnimationConversionPlanner.ExpressionGroupName));
        Assert.Equal(0, options["-"].Count);
        Assert.Equal("spin.scd", options["/Smile"].GetValueOrDefault(hum) ?? "no hum");
        Assert.Equal("spin.scd", SlotOptions(plan.Result.Groups[0])["Spin"][hum]);
        WritesWhole(mod, plan);
    }
}
