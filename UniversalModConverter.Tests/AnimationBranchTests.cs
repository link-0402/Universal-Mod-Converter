using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;

/// <summary>
/// The animation planner's rarer decisions, its verifier's failures and what a new mod keeps beside a
/// converted customization, each pinned as it is: messages, file names and order included.
/// </summary>
internal static partial class AnimationTests
{
    private static (string Name, Action Run)[] Branches =>
    [
        ("Two files whose followers play one file at the destination: the first race's goes there", SharedFollowerGoesToTheFirst),
        ("Slot groups: followers of a second race follow the first race's group", SlotGroupFollowersFollowTheFirstGroup),
        ("A file in another folder is not written for a race that followed the animation", FollowerElsewhereIsLeftAlone),
        ("A slot whose file lies in another folder gets no option", SlotElsewhereGetsNoOption),
        ("A swap over the mod's own file says so and removes that file", SwapReplacesTheModsOwnFile),
        ("A replaced file another path still plays is not removed", ReplacedFileStillPlayedStays),
        ("A part a swap leaves out may name a file in a folder that is not there", LeftOutPartWithoutItsFolder),
        ("A new mod replaces nothing at a swap's destination", NewModReplacesNothing),
        ("Two slots that trade places replace nothing", TradedSlotsReplaceNothing),
        ("Target races that play one file at a swap's destination get it once", SwapTargetsSharingAFile),
        ("A face swap over the mod's own timeline says so and removes that timeline", FaceSwapReplacesATimeline),
        ("A face swap without a timeline of the mod's says whose pace it plays at", FaceSwapWithoutTimeline),
        ("A face timeline that cannot be read blocks the swap", FaceSwapBrokenTimeline),
        ("A face timeline that is missing blocks the swap", FaceSwapMissingTimeline),
        ("A pack without the pose's face cannot be swapped", FaceSwapWithoutTheFace),
        ("A pack that already holds the destination's face cannot be swapped", FaceSwapNameTaken),
        ("A face moved to another set of the same pose stays as it is", FaceSwapSamePose),
        ("Every version is refused where only Default has the animation", NoVersions),
        ("Versions of the same name, of none and named \"-\" get names of their own", VersionNames),
        ("Two body animations are paired with the destination's in order", TwoAnimationsPairInOrder),
        ("Two body animations that trade names are both renamed", TwoAnimationsTradeNames),
        ("One name for two body animations cannot become two", TwoAnimationsOfOneName),
        ("A swap that would give two animations one name is refused", RenameOntoATakenName),
        ("With an unreadable action timeline every body animation counts", UnreadableActionTimeline),
        ("The mod's own action timeline says which animation moves", ModActionTimelineDecides),
        ("An expression on an animation that has a face is refused", ExpressionOnAFace),
        ("An expression no race's face has is refused once per race", ExpressionMissing),
        ("Followers whose copy cannot take the expression keep the game's animation", FollowerWithoutExpression),
        ("Followers whose copy cannot be renamed keep the game's animation", FollowerWithoutRename),
        ("An emote choice only followers would play is refused in place", EmoteChoiceOfFollowersOnly),
        ("A slot group only followers would play is refused in place", SlotGroupOfFollowersOnly),
        ("An emote choice with nothing in it adds no group", EmoteChoiceOfNothing),
        ("A race with no slot to go to gets no slot group, and in place it says that its animation goes", RaceWithoutSlotsGetsNoGroup),
        ("A file swap that moved into the slot groups leaves its option", MovedFileSwapLeavesItsOption),
        ("A new mod leaves out a sound outside the mod folder or missing, in the option that has it", CompanionsOutsideOrMissing),
        ("A new mod's slot groups leave out a sound that is missing", SlotGroupCompanionMissing),
        ("A plan is not made in a run of another output mode", ModeMismatch),
        ("A swap of an animation the mod does not have is refused", NothingToSwap),
        ("A retarget from a race the mod does not have is refused, naming it", NothingToRetarget),
        ("A swap without a destination is refused", NoDestination),
        ("A swap retargeted from a race the mod does not have is refused, naming it", NothingToSwapFromTheRace),
        ("Retargeting without a retargeter is refused, on its own and in a swap", NoRetargeter),
        ("A retarget to the source race alone is refused", NoTargetRace),
        ("An expression conversion without an expression is refused", NoExpression),
        ("A destination that is no animation path is refused", InvalidDestination),
        ("An animation whose file is missing blocks its conversion", MissingAnimationFile),
        ("A retarget of a file that is no PAP is refused", RetargetOfNoPap),
        ("A file swap of the animation is not converted, which is said", FileSwapIsSaid),
        ("A game file that cannot be read counts as missing", UnreadableGameFile),
        ("What a retarget did is said, and only skeletons inside the mod folder are handed over", RetargetDetailsAndSkeletons),
        ("Verifying: a file two paths share is missing for each of them", VerifyMissing),
        ("Verifying: a file two paths share has changed for each of them", VerifyChanged),
        ("Verifying: a file two paths share cannot be read for either", VerifyUnreadable),
        ("Verifying: a path pointing elsewhere is said, and its planned file is not looked at", VerifyRepointed),
        ("Verifying: a file named in another case is the planned one", VerifyOtherCase),
        ("Verifying: a face's timeline is read as one, its pack as a pack", VerifyTimeline),
        ("A retarget with partitions refuses a bone outside the target's partition", RetargetPartitions),
        ("A bone that hangs elsewhere on the target keeps its move in model space", RetargetReparentedBone),
        ("A bone the target adds in between stays at rest", RetargetAddedBone),
        ("A new mod of a hair leaves out a texture outside the mod folder", KeepOnlyTextureOutside),
        ("A new mod of a hair leaves out a material outside the mod folder and keeps the one inside", KeepOnlyMaterialOutside),
        ("A new mod of a hair keeps its own material alone where another item's lies outside", KeepOnlyOtherMaterialOutside),
        ("A kept material outside the mod folder does not stand for the one inside", KeepOnlyOwnMaterialOutside),
    ];

    // ── What the tests below share ──────────────────────────────────────────

    /// <summary>Everything a plan reports, in order.</summary>
    private static string[] Said(AnimationConversionPlan plan)
        => [.. plan.Diagnostics.Select(d => $"{(d.IsBlocker ? "block" : "note")} {d.Code}: {d.Message}")];

    private static string[] Operations(AnimationConversionPlan plan) => [.. plan.Files.Select(f => $"{f.Operation} {f.Destination}")];

    /// <summary>A container's redirects in its own order.</summary>
    private static string[] Redirects(ModContainer container)
        => [.. container.FileEntries().Select(e => $"{GamePath.Normalize(e.Key)} > {e.Local}")];

    /// <summary>A mod whose Default holds <paramref name="files"/>, beside <paramref name="groups"/>.</summary>
    private static void DefaultFiles(TempDir mod, (string Key, string Local)[] files, string? groups = null)
        => Definition(mod, new JsonObject { ["Files"] = FileMap(files) }.ToJsonString(), groups);

    private static JsonObject FileMap(params (string Key, string Local)[] files)
        => new(files.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Local)));

    /// <summary>A plain swap of the animation at one game path to that of another.</summary>
    private static AnimationConversionRequest Move(string from, string to, ConversionOutputMode mode = ConversionOutputMode.InPlace)
        => new AnimationConversionRequest([BodyLocation(from)], AnimationOperation.Swap, mode, "test")
        {
            Variants = [new AnimationSwapVariant("Slot", ImmutableDictionary<string, string>.Empty.Add(BodyLocation(from), BodyLocation(to)))],
        }.ForMode(mode);

    /// <summary>A mod with nothing but <paramref name="file"/> at <paramref name="path"/>.</summary>
    private static TempDir OneFile(string path, byte[] file)
    {
        var mod = new TempDir();
        DefaultFiles(mod, [(path, @"anim\one.pap")]);
        mod.File("anim/one.pap", file);
        return mod;
    }

    /// <summary>An animation whose timeline plays a face already.</summary>
    private static byte[] FacedPap(string name)
        => BuildPap([(name, 0)], timeline: motion =>
        {
            var timeline = TmbTimeline.Parse(Timeline(motion));
            timeline.AddFace(motion, "cfxf_sad");
            return timeline.ToArray();
        });

    // ── Followers ───────────────────────────────────────────────────────────

    /// <summary>
    /// Midlander and Lalafell males have the cheer. Miqo'te and Roegadyn females play the first, Au Ra males the
    /// second, and all three play the Miqo'te female's dance.
    /// </summary>
    private static FakeGame TwoLendersGame()
    {
        var game = TwoRaceDanceGame();
        game.Files[Pap(801, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: 801);
        game.Files[PapLoadTable.FilePath] = LoadTable([Cheer, Dance, Dance2], (801, Cheer, 101), (1001, Cheer, 101), (1301, Cheer, 1101),
            (1001, Dance, 801), (1301, Dance, 801));
        return game;
    }

    private static TempDir TwoCheers()
    {
        var mod = new TempDir();
        DefaultFiles(mod, [(Pap(101, Cheer).GamePath, @"hyur\cheer.pap"), (Pap(1101, Cheer).GamePath, @"lala\cheer.pap")]);
        mod.File("hyur/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("lala/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101));
        return mod;
    }

    /// <summary>The cheer as one of two dances, in a group per race or in one that chooses the emote.</summary>
    private static AnimationConversionRequest CheerGroups(ConversionOutputMode mode, bool choosesEmote = false)
        => (CheerToDance(mode) with
        {
            Variants = [.. CheerToDance(mode).Variants, .. CheerTo("Second", Dance2).Variants],
            SlotGroupName = "Cheer",
            ChoosesEmote = choosesEmote,
        }).ForMode(mode);

    private static void SharedFollowerGoesToTheFirst()
    {
        using var mod = TwoCheers();
        var plan = Planner(TwoLendersGame()).Plan(mod.Path, CheerToDance(ConversionOutputMode.InPlace));
        Assert.Equal(new[]
        {
            "note followed_file: Miqo'te Female, Roegadyn Female played the Midlander Male file for emote_sp/sp49_loop, so it also goes to " +
            "the Miqo'te Female file for emote/dance16_loop.",
            "note followed_file: Au Ra Male play the Miqo'te Female file for emote/dance16_loop as well, though they did not play the " +
            "Midlander Male file for emote_sp/sp49_loop, so they get this animation there too.",
            "note shared_follower: Default: races that played this mod's Midlander Male emote_sp/sp49_loop and races that played its " +
            "Lalafell Male emote_sp/sp49_loop both play the Miqo'te Female file for emote/dance16_loop, which gets the Midlander Male one.",
        }, Said(plan));
        Assert.Equal(new[]
        {
            $@"{Pap(101, Dance).GamePath} > hyur\c0101\dance16_loop.pap",
            $@"{Pap(1101, Dance).GamePath} > lala\c1101\dance16_loop.pap",
            $@"{Pap(801, Dance).GamePath} > hyur\c0101\dance16_loop.pap",
        }, Redirects(plan.Result.Default));
    }

    private static void SlotGroupFollowersFollowTheFirstGroup()
    {
        using var mod = TwoCheers();
        var plan = Planner(TwoLendersGame()).Plan(mod.Path, CheerGroups(ConversionOutputMode.InPlace));
        Assert.Unblocked(plan);
        Assert.Equal("note followed_file: Au Ra Male played the Lalafell Male file for emote_sp/sp49_loop and play the Miqo'te Female file for " +
                     "emote/dance16_loop, so they follow the Midlander Male group there.", Said(plan).Last());
        Assert.Equal(new[] { "Cheer (Midlander Male)", "Cheer (Lalafell Male)" }, plan.Result.Groups.Select(g => g.Name));
        Assert.Equal(new[] { Pap(101, Dance).GamePath, Pap(801, Dance).GamePath }, [.. SlotOptions(plan.Result.Groups[0])["Bee's Knees"].Keys]);
        Assert.Equal(new[] { Pap(1101, Dance).GamePath }, [.. SlotOptions(plan.Result.Groups[1])["Bee's Knees"].Keys]);
    }

    /// <summary>Only Midlander males have the cheer; <paramref name="race"/> plays a dance in another folder than it asks for.</summary>
    private static FakeGame DanceElsewhereGame(ushort race)
    {
        var game = TwoRaceDanceGame();
        game.Files[new PapPath(race, "a0001", "bt_other", Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: race);
        game.Files[PapLoadTable.FilePath] = LoadTable([Cheer, Dance, Dance2], ["bt_common", "bt_other"],
            [(801, Cheer, 101, 1, "bt_common"), (race, Dance, race, 1, "bt_other")]);
        return game;
    }

    private static void FollowerElsewhereIsLeftAlone()
    {
        using var mod = OneFile(Pap(101, Cheer).GamePath, BuildPap([("cbem_sp49_1lp", 0)]));
        var plan = Planner(DanceElsewhereGame(801)).Plan(mod.Path, CheerToDance(ConversionOutputMode.InPlace));
        Assert.Equal(new[]
        {
            "note moved_request: Miqo'te Female plays chara/human/c0801/animation/a0001/bt_other/emote/dance16_loop.pap for emote/dance16_loop. " +
            "Another animation may use that file, so nothing is written for it.",
        }, Said(plan));
        Assert.Equal(new[] { Pap(101, Dance).GamePath }, Keys(plan));
    }

    private static void SlotElsewhereGetsNoOption()
    {
        using var mod = OneFile(Pap(101, Cheer).GamePath, BuildPap([("cbem_sp49_1lp", 0)]));
        var plan = Planner(DanceElsewhereGame(101)).Plan(mod.Path, CheerGroups(ConversionOutputMode.AddToMod));
        Assert.Unblocked(plan);
        Assert.Equal(1, plan.Diagnostics.Count(d => d.Code == "moved_request"));
        Assert.Equal(new[] { "-", "Second" }, [.. SlotOptions(plan.Result.Groups.Single()).Keys]);
    }

    // ── Replaced destinations ───────────────────────────────────────────────

    /// <summary>A mod with an animation of its own in slots 3 and 5.</summary>
    private static TempDir TwoSlots(params (string Key, string Local)[] more)
    {
        var mod = new TempDir();
        DefaultFiles(mod, [(Loop3, @"three\loop.pap"), (Loop5, @"five\mine.pap"), .. more]);
        mod.File("three/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], havokSize: 24));
        mod.File("five/mine.pap", BuildPap([("cbem_pose05_1lp", 0)], havokSize: 40));
        return mod;
    }

    private static void SwapReplacesTheModsOwnFile()
    {
        using var mod = TwoSlots();
        string[] said = [$"note destination_replaced: Default: the mod's own {Loop5} is replaced."];

        var moved = Planner(Game()).Plan(mod.Path, Move(Loop3, Loop5));
        Assert.Equal(said, Said(moved));
        Assert.Equal(new[] { $@"{Loop5} > three\pose05_loop.pap" }, Redirects(moved.Result.Default));
        Assert.Equal(new[] { @"Write three\pose05_loop.pap", @"Delete three\loop.pap", @"Delete five\mine.pap" }, Operations(moved));

        var added = Planner(Game()).Plan(mod.Path, Move(Loop3, Loop5, ConversionOutputMode.AddToMod));
        Assert.Equal(said, Said(added));
        Assert.Equal(new[] { $@"{Loop3} > three\loop.pap", $@"{Loop5} > three\pose05_loop.pap" }, Redirects(added.Result.Default));
        Assert.Equal(new[] { @"Write three\pose05_loop.pap", @"Delete five\mine.pap" }, Operations(added));
    }

    private static void ReplacedFileStillPlayedStays()
    {
        using var mod = TwoSlots((Female(Loop5), @"five\mine.pap"));
        var plan = Planner(Game()).Plan(mod.Path, Move(Loop3, Loop5));
        Assert.Equal(new[] { $"note destination_replaced: Default: the mod's own {Loop5} is replaced." }, Said(plan));
        Assert.Equal(new[] { @"Write three\pose05_loop.pap", @"Delete three\loop.pap" }, Operations(plan));
    }

    private static void NewModReplacesNothing()
    {
        using var mod = TwoSlots();
        var plan = Planner(Game()).Plan(mod.Path, Move(Loop3, Loop5, ConversionOutputMode.NewMod));
        Assert.Equal(Array.Empty<string>(), Said(plan));
        Assert.Equal(new[] { $@"{Loop5} > three\pose05_loop.pap" }, Redirects(plan.Result.Default));
        Assert.Equal(new[] { @"Write three\pose05_loop.pap" }, Operations(plan));
    }

    private static void TradedSlotsReplaceNothing()
    {
        using var mod = TwoSlots();
        var (three, five) = (BodyLocation(Loop3), BodyLocation(Loop5));
        var plan = Planner(Game()).Plan(mod.Path, new AnimationConversionRequest([three, five], AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
        {
            Variants = [new AnimationSwapVariant("Trade", ImmutableDictionary<string, string>.Empty.Add(three, five).Add(five, three))],
        });
        Assert.Equal(Array.Empty<string>(), Said(plan));
        Assert.Equal(new[] { Loop3, Loop5 }, Keys(plan));
        Assert.Equal(40, WrittenAt(plan, Loop3).Havok.Length);
        Assert.Equal(24, WrittenAt(plan, Loop5).Havok.Length);
        Assert.Equal(new[] { @"Write three\pose05_loop.pap", @"Write five\pose03_loop.pap", @"Delete three\loop.pap", @"Delete five\mine.pap" }, Operations(plan));
    }

    private static void SwapTargetsSharingAFile()
    {
        var source = Pap(1101, "emote/pose03_loop").GamePath;
        using var mod = OneFile(source, BuildPap([("cbem_pose03_1lp", 0)], model: 1101));
        var plan = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter()).Plan(mod.Path,
            Move(source, Pap(101, Box).GamePath, ConversionOutputMode.NewMod) with { SourceRace = 1101, TargetRaces = [801, 1001], IncludeSourceRace = false });
        Assert.Unblocked(plan);
        Assert.Equal(new[] { Pap(101, Box).GamePath }, Keys(plan));
        Assert.Equal(new[] { new PlanChange("Retarget", "Default", source, Pap(101, Box).GamePath) }, [.. plan.Changes]);
        Assert.Equal(1, plan.Outputs.Count);
        Assert.Equal(new[] { "Miqo'te Female plays the Midlander Male file for emote/loop_emot14_loop, so its animation goes there, built for Midlander Male." },
            plan.Diagnostics.Where(d => d.Code == "borrowed_file").Select(d => d.Message));
    }

    // ── Faces ───────────────────────────────────────────────────────────────

    private const string SmilePack = "chara/human/c0801/animation/f0002/nonresident/smile.pap";
    private const string GrinPack = "chara/human/c0801/animation/f0002/nonresident/grin.pap";
    private const string SmileTimeline = "chara/action/facial/pose/smile.tmb";
    private const string GrinTimeline = "chara/action/facial/pose/grin.tmb";

    private static TempDir SmileMod(byte[] pack, params (string Key, string Local)[] more)
    {
        var mod = new TempDir();
        DefaultFiles(mod, [(SmilePack, @"face\one.pap"), .. more]);
        mod.File("face/one.pap", pack);
        return mod;
    }

    private static byte[] FaceTimeline(string pose)
    {
        var timeline = TmbTimeline.Parse(Timeline($"cfxf_{pose}"));
        timeline.FacePack = pose;
        return timeline.ToArray();
    }

    private static AnimationConversionPlan SmileTo(TempDir mod, string to = GrinPack, ConversionOutputMode mode = ConversionOutputMode.InPlace)
    {
        var game = new FakeGame();
        game.Files[to] = BuildPap([("cfxf_grin", 1)], model: 801);
        return Planner(game).Plan(mod.Path, Move(SmilePack, to, mode));
    }

    private static void FaceSwapReplacesATimeline()
    {
        using var mod = SmileMod(BuildPap([("cfxf_smile", 1)], model: 801), (SmileTimeline, @"tmb\smile.tmb"), (GrinTimeline, @"old\grin.tmb"));
        mod.File("tmb/smile.tmb", FaceTimeline("smile"));
        mod.File("old/grin.tmb", FaceTimeline("grin"));
        string[] said = [$"note destination_replaced: Default: the mod's own {GrinTimeline} is replaced."];
        string[] written = [@"Write face\c0801\f0002\grin.pap", @"Write tmb\grin.tmb"];

        var moved = SmileTo(mod);
        Assert.Equal(said, Said(moved));
        Assert.Equal(new[] { $@"{GrinPack} > face\c0801\f0002\grin.pap", $@"{GrinTimeline} > tmb\grin.tmb" }, Redirects(moved.Result.Default));
        Assert.Equal([.. written, @"Delete face\one.pap", @"Delete tmb\smile.tmb", @"Delete old\grin.tmb"], Operations(moved));

        var added = SmileTo(mod, mode: ConversionOutputMode.AddToMod);
        Assert.Equal(said, Said(added));
        Assert.Equal([.. written, @"Delete old\grin.tmb"], Operations(added));
    }

    private static void FaceSwapWithoutTimeline()
    {
        using var mod = SmileMod(BuildPap([("cfxf_smile", 1)], model: 801));
        Assert.Equal(new[]
        {
            "note no_face_timeline: The mod has no timeline of its own for smile, so Slot plays the face at the pace the game plays that expression.",
        }, Said(SmileTo(mod)));
    }

    private static void FaceSwapBrokenTimeline()
    {
        using var mod = SmileMod(BuildPap([("cfxf_smile", 1)], model: 801), (SmileTimeline, @"tmb\smile.tmb"));
        mod.File("tmb/smile.tmb", [1, 2, 3]);
        Assert.Equal(new[] { $"block timeline_swap_failed: Default: {SmileTimeline}: Invalid animation timeline header." }, Said(SmileTo(mod)));
    }

    private static void FaceSwapMissingTimeline()
    {
        using var mod = SmileMod(BuildPap([("cfxf_smile", 1)], model: 801), (SmileTimeline, @"tmb\smile.tmb"));
        Assert.Equal(new[] { @"block missing_local_file: tmb\smile.tmb is referenced by the mod but does not exist." }, Said(SmileTo(mod)));
    }

    private static void FaceSwapWithoutTheFace()
    {
        using var mod = SmileMod(BuildPap([("cfxf_sad", 1)], model: 801));
        Assert.Equal($"block swap_failed: {SmilePack}: It holds no cfxf_smile, the face the game plays for smile, so there is no face to move.",
            Said(SmileTo(mod)).First());
    }

    private static void FaceSwapNameTaken()
    {
        using var mod = SmileMod(BuildPap([("cfxf_smile", 1), ("cfxf_grin", 1)], model: 801));
        Assert.Equal($"block swap_failed: {SmilePack}: It already holds cfxf_grin beside cfxf_smile, so renaming would give both the same name.",
            Said(SmileTo(mod)).First());
    }

    private static void FaceSwapSamePose()
    {
        var third = SmilePack.Replace("f0002", "f0003");
        var pack = BuildPap([("cfxf_smile", 1)], model: 801);
        using var mod = SmileMod(pack, (SmileTimeline, @"tmb\smile.tmb"));
        mod.File("tmb/smile.tmb", FaceTimeline("smile"));
        var plan = SmileTo(mod, third);
        Assert.Equal(Array.Empty<string>(), Said(plan));
        Assert.Equal(new[] { $@"{SmileTimeline} > tmb\smile.tmb", $@"{third} > face\c0801\f0003\smile.pap" }, Redirects(plan.Result.Default));
        Assert.Equal(pack, WrittenAt(plan, third).ToArray());
    }

    // ── Versions ────────────────────────────────────────────────────────────

    private static void NoVersions()
    {
        using var mod = OneFile(BoxLoop, BuildPap([("cbem_loop_emot14_1lp", 0)]));
        foreach (var perVersion in new[] { false, true })
        {
            var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.InPlace, everyVersion: true, perVersion));
            Assert.Equal(new[]
            {
                "block no_versions: No option of this mod has its own version of this animation, so there is nothing to choose between. " +
                "Swap it without \"every version\".",
            }, Said(plan).Where(s => s.StartsWith("block")));
            Assert.Equal(0, plan.Result.Groups.Count);
            Assert.Equal(0, plan.Files.Count);
        }
    }

    private static void VersionNames()
    {
        using var mod = new TempDir();
        string[] names = ["Sway", "Sway", "-", ""];
        DefaultFiles(mod, [], new JsonArray(new JsonObject
        {
            ["Type"] = "Single",
            ["Name"] = "Dances",
            ["Options"] = new JsonArray([.. names.Select((name, i) => new JsonObject { ["Name"] = name, ["Files"] = FileMap((BoxLoop, $"{i}.pap")) })]),
        }).ToJsonString());
        for (var i = 0; i < names.Length; i++) mod.File($"{i}.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i));

        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.NewMod, everyVersion: true));
        Assert.Unblocked(plan);
        foreach (var group in plan.Result.Groups)
            Assert.Equal(new[] { "-", "Sway", "Sway (2)", "- (2)", "#4" }, [.. SlotOptions(group).Keys]);
    }

    // ── Pairing the animations of two files ─────────────────────────────────

    /// <summary>The start of slot 3, holding <paramref name="names"/>, to slot 5's, which holds <paramref name="game"/> and has no action timeline.</summary>
    private static AnimationConversionPlan PlanStart(string[] names, string[] game)
    {
        using var mod = OneFile(Start3, BuildPap([.. names.Select(n => (n, 0))]));
        var files = Game();
        files.Files[Start5] = BuildPap([.. game.Select(n => (n, 0))]);
        return Planner(files).Plan(mod.Path, Move(Start3, Start5));
    }

    private const string TwoAnimations =
        "note multiple_animations: emote/pose03_start plays 2 body animations; they are paired with emote/pose05_start's in order.";

    private static void TwoAnimationsPairInOrder()
    {
        var plan = PlanStart(["cbem_a", "cbem_b"], ["cbem_c", "cbem_d"]);
        Assert.Equal(new[] { TwoAnimations }, Said(plan));
        var written = WrittenAt(plan, Start5);
        Assert.Equal(["cbem_c", "cbem_d"], written.Entries.Select(e => e.Name));
        Assert.Equal(["cbem_c", "cbem_d"], PapTimeline.ReadStrings(written.ToArray()).Select(s => s.Value));
    }

    private static void TwoAnimationsTradeNames()
    {
        var plan = PlanStart(["cbem_a", "cbem_b"], ["cbem_b", "cbem_a"]);
        Assert.Equal(new[] { TwoAnimations }, Said(plan));
        var written = WrittenAt(plan, Start5);
        Assert.Equal(["cbem_b", "cbem_a"], written.Entries.Select(e => e.Name));
        Assert.Equal(["cbem_b", "cbem_a"], PapTimeline.ReadStrings(written.ToArray()).Select(s => s.Value));
    }

    private static void TwoAnimationsOfOneName()
    {
        var plan = PlanStart(["cbem_a", "cbem_a"], ["cbem_c", "cbem_d"]);
        Assert.Equal(new[] { TwoAnimations, $"block swap_failed: {Start3}: The animation name 'cbem_a' is used twice with different destinations." },
            Said(plan).Take(2));
        Assert.Equal(0, plan.Files.Count);
    }

    private static void RenameOntoATakenName()
    {
        using var mod = OneFile(Loop3, BuildPap([("cbem_pose03_1lp", 0), ("cbem_pose05_1lp", 0)]));
        var plan = Planner(Game()).Plan(mod.Path, Move(Loop3, Loop5));
        Assert.Equal($"block swap_failed: {Loop3}: Renaming would give two animations in the file the same name (cbem_pose05_1lp, cbem_pose05_1lp).",
            Said(plan).First());
        Assert.Equal(0, plan.Files.Count);
    }

    private static void UnreadableActionTimeline()
    {
        using var mod = OneFile(Loop3, BuildPap([("cbem_pose03_1lp", 0), ("cbem_other", 0)]));
        var game = Game();
        Assert.Equal(Array.Empty<string>(), Said(Planner(game).Plan(mod.Path, Move(Loop3, Loop5))));

        game.Files["chara/action/emote/pose03_loop.tmb"] = [1, 2, 3];
        Assert.Equal($"block swap_failed: {Loop3}: It plays 2 body animation(s) but emote/pose05_loop plays 1; the animations cannot be paired.",
            Said(Planner(game).Plan(mod.Path, Move(Loop3, Loop5))).First());
    }

    private static void ModActionTimelineDecides()
    {
        using var mod = new TempDir();
        DefaultFiles(mod, [(Loop3, "loop.pap"), ("chara/action/emote/pose03_loop.tmb", "loop.tmb")]);
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0), ("cbem_other", 0)]));
        mod.File("loop.tmb", ActionTimeline("cbem_other"));
        var plan = Planner(Game()).Plan(mod.Path, Move(Loop3, Loop5));
        Assert.Equal(Array.Empty<string>(), Said(plan));
        Assert.Equal(["cbem_pose03_1lp", "cbem_pose05_1lp"], WrittenAt(plan, Loop5).Entries.Select(e => e.Name));
    }

    // ── Expressions that cannot be attached ─────────────────────────────────

    private static readonly ExpressionDonor Grin = new("Grin", Face: new FacialAnimation("cfxf_grin", null)) { PackRaces = GenderRaces.Playable };

    private static void ExpressionOnAFace()
    {
        using var mod = OneFile(Loop3, FacedPap("cbem_pose03_1lp"));
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            var plan = Planner(Game()).Plan(mod.Path,
                new AnimationConversionRequest([BodyLocation(Loop3)], AnimationOperation.Expression, mode, "test") { Expression = Grin });
            Assert.Equal(new[]
            {
                "block expression_failed: emote/pose03_loop: attaching Grin failed: The animation already plays a facial expression: " +
                "cbem_pose03_1lp (cfxf_sad).",
            }, Said(plan).Where(s => s.StartsWith("block")));
            Assert.Equal(0, plan.Files.Count);
            Assert.Equal(0, plan.Result.Groups.Count);
        }
    }

    private static void ExpressionMissing()
    {
        using var mod = new TempDir();
        DefaultFiles(mod, [(Loop3, "loop.pap"), (Start3, "start.pap"), (Female(Loop3), "loop.pap")]);
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        var plan = Planner(Game()).Plan(mod.Path, new AnimationConversionRequest([BodyLocation(Loop3), BodyLocation(Start3)], AnimationOperation.Expression,
            ConversionOutputMode.InPlace, "test") { Expression = new ExpressionDonor("/Smile", Pose: "smile") });
        Assert.Equal(new[]
        {
            "block expression_missing: The expression /Smile could not be found for Midlander Male (c0101).",
            "block expression_missing: The expression /Smile could not be found for Midlander Female (c0201).",
        }, Said(plan));
    }

    /// <summary>The Midlander male's own dance is missing here, so his own placement does not fail first.</summary>
    private static void FollowerWithoutExpression()
    {
        using var mod = OneFile(Pap(101, Cheer).GamePath, FacedPap("cbem_sp49_1lp"));
        var game = FollowingGame();
        game.Files.Remove(Pap(101, Dance).GamePath);
        game.Files.Remove(Pap(1301, Dance).GamePath);
        var plan = Planner(game).Plan(mod.Path, CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with { Expression = Grin });
        Assert.Equal("note follower_skipped: Miqo'te Female's emote/dance16_loop: attaching Grin failed (The animation already plays a facial " +
                     "expression: cbem_dance16_1lp (cfxf_sad).), so the races that play it keep the game's animation there.", Said(plan).Last());
        Assert.Unblocked(plan);
        Assert.Equal(new[] { Pap(101, Cheer).GamePath }, Keys(plan));
    }

    private static void FollowerWithoutRename()
    {
        using var mod = OneFile(Pap(101, Cheer).GamePath, BuildPap([("cbem_sp49_1lp", 0)]));
        var game = FollowingGame();
        game.Files[Pap(801, Dance).GamePath] = BuildPap([("cbem_miqo_a", 0), ("cbem_miqo_b", 0)], model: 801);
        var plan = Planner(game).Plan(mod.Path, CheerToDance(ConversionOutputMode.InPlace));
        Assert.Equal($"note follower_skipped: Default: {Pap(101, Cheer).GamePath} cannot be renamed for Miqo'te Female's emote/dance16_loop (It plays 1 body " +
                     "animation(s) but emote/dance16_loop plays 2; the animations cannot be paired.), so the races that play that file keep the game's " +
                     "animation there.", Said(plan).First());
        Assert.Equal(new[] { Pap(101, Dance).GamePath, Pap(1301, Dance).GamePath }, Keys(plan));
    }

    // ── Groups that hold little or nothing ──────────────────────────────────

    /// <summary>The Midlander male has neither dance; Miqo'te females and Au Ra males, who play his cheer, have the first.</summary>
    private static void GroupOfFollowersOnly(bool choosesEmote, string group)
    {
        using var mod = OneFile(Pap(101, Cheer).GamePath, BuildPap([("cbem_sp49_1lp", 0)]));
        var game = FollowingGame();
        game.Files.Remove(Pap(101, Dance).GamePath);
        var refused = Planner(game).Plan(mod.Path, CheerGroups(ConversionOutputMode.InPlace, choosesEmote));
        Assert.Equal(new[]
        {
            "block nothing_written: Nothing would be written for the chosen destinations, yet the mod's own animation would be removed. " +
            "Choose a destination or race the game has an animation for, or keep the original.",
        }, Said(refused).Where(s => s.StartsWith("block")));

        var added = Planner(game).Plan(mod.Path, CheerGroups(ConversionOutputMode.AddToMod, choosesEmote));
        Assert.Unblocked(added);
        Assert.Equal(group, added.Result.Groups.Single().Name);
        var options = SlotOptions(added.Result.Groups.Single());
        Assert.Equal(new[] { "-", "Bee's Knees" }, [.. options.Keys]);
        Assert.Equal(new[] { Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath }, [.. options["Bee's Knees"].Keys]);
    }

    private static void EmoteChoiceOfFollowersOnly() => GroupOfFollowersOnly(choosesEmote: true, "Cheer");

    private static void SlotGroupOfFollowersOnly() => GroupOfFollowersOnly(choosesEmote: false, "Cheer (Midlander Male)");

    private static void EmoteChoiceOfNothing()
    {
        using var mod = OneFile(Pap(101, Cheer).GamePath, BuildPap([("cbem_sp49_1lp", 0)]));
        var plan = Planner(new FakeGame()).Plan(mod.Path, CheerGroups(ConversionOutputMode.AddToMod, choosesEmote: true));
        Assert.Equal(new[]
        {
            "note no_race_file: Midlander Male (c0101) has no Bee's Knees animation of its own (emote/dance16_loop) in the game and plays the one of a " +
            "race it inherits from, so nothing is written there for it; this mod's emote_sp/sp49_loop for it is left out there.",
            "note no_race_file: Midlander Male (c0101) has no Second animation of its own (emote/dance17_loop) in the game and plays the one of a " +
            "race it inherits from, so nothing is written there for it; this mod's emote_sp/sp49_loop for it is left out there.",
        }, Said(plan));
        Assert.Equal(0, plan.Result.Groups.Count);
        Assert.Equal(0, plan.Changes.Count);
    }

    private static void RaceWithoutSlotsGetsNoGroup()
    {
        using var mod = TwoCheers();
        var game = TwoRaceDanceGame();
        game.Files.Remove(Pap(1101, Dance).GamePath);
        game.Files.Remove(Pap(1101, Dance2).GamePath);
        var plan = Planner(game).Plan(mod.Path, CheerGroups(ConversionOutputMode.AddToMod));
        Assert.Unblocked(plan);
        Assert.Equal(new[] { "Cheer (Midlander Male)" }, plan.Result.Groups.Select(g => g.Name));
        Assert.Equal(2, plan.Diagnostics.Count(d => d.Code == "no_race_file" && d.Message.StartsWith("Lalafell Male (c1101)")));

        var converted = Planner(game).Plan(mod.Path, CheerGroups(ConversionOutputMode.InPlace));
        Assert.Unblocked(converted);
        Assert.Equal(0, Keys(converted).Length);
        Assert.Equal(2, converted.Diagnostics.Count(d => d.Code == "no_race_file" &&
            d.Message.EndsWith("; this mod's emote_sp/sp49_loop for it is removed from the mod with the rest.")));

        // With a file at one of the dances the animation stays in the mod, in that one's option.
        game.Files[Pap(1101, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: 1101);
        converted = Planner(game).Plan(mod.Path, CheerGroups(ConversionOutputMode.InPlace));
        Assert.True(converted.Diagnostics.Single(d => d.Code == "no_race_file").Message.EndsWith("for it is left out there."), "only one dance lacks it");
        Assert.Equal(2, converted.Result.Groups.Count);
    }

    private static void LeftOutPartWithoutItsFolder()
    {
        const string start = "emote_sp/sp49_start";
        using var mod = new TempDir();
        DefaultFiles(mod, [(Pap(101, Cheer).GamePath, "cheer.pap"), (Pap(101, start).GamePath, @"gone\start.pap")]);
        mod.File("cheer.pap", BuildPap([("cbem_sp49_1lp", 0)]));
        var plan = Planner(TwoRaceDanceGame()).Plan(mod.Path,
            new AnimationConversionRequest([Pap(101, Cheer).Location, Pap(101, start).Location], AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
                { Variants = CheerToDance(ConversionOutputMode.InPlace).Variants }.ForMode(ConversionOutputMode.InPlace));
        Assert.Unblocked(plan);
        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        Assert.Equal(new[] { Pap(101, Dance).GamePath }, PenumbraMod.Load(mod.Path).Default.FileEntries().Select(e => GamePath.Normalize(e.Key)));
    }

    // ── What the animation plays ────────────────────────────────────────────

    /// <summary>An option with the idle of slot 3, whose loop plays <see cref="Tone"/>, and <paramref name="more"/> of its own.</summary>
    private static TempDir HummingIdle(string more)
    {
        var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Idles","Options":[{"Name":"Calm",{{{more}}}}]}]
            """);
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: Tone)));
        return mod;
    }

    private static void MovedFileSwapLeavesItsOption()
    {
        const string other = "sound/custom/other.scd";
        using var mod = HummingIdle($$$"""
            "Files":{"{{{Loop3}}}":"loop.pap"},"FileSwaps":{"{{{Tone}}}":"sound/game/hum.scd","{{{other}}}":"sound/game/other.scd"}
            """);
        var plan = Planner(Game()).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace));
        Assert.Unblocked(plan);
        Assert.Equal(new[] { other }, plan.Result.Groups[0].Containers[0].SwapEntries().Select(e => e.Key));
        foreach (var option in plan.Result.Groups[1].Containers.Skip(1))
            Assert.Equal(new[] { $"{Tone} > sound/game/hum.scd" }, option.SwapEntries().Select(e => $"{e.Key} > {e.Target}"));
    }

    private static void CompanionsOutsideOrMissing()
    {
        const string outside = "sound/custom/outside.scd";
        using var mod = new TempDir();
        // The loop's sound is Default's, with two options that would change it; the start's lies outside altogether.
        DefaultFiles(mod, [(Loop3, "loop.pap"), (Start3, "start.pap"), (Tone, "tone.scd"), (outside, @"..\outside.scd")], $$$"""
            [{"Type":"Multi","Name":"Sound","Options":[
              {"Name":"Outside","Files":{"{{{Tone}}}":"..\\tone.scd"}},
              {"Name":"Missing","Files":{"{{{Tone}}}":"gone.scd"}},
              {"Name":"Loud","Files":{"{{{Tone}}}":"loud.scd"}}]}]
            """);
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: Tone)));
        mod.File("start.pap", BuildPap([("cbem_pose03_1st", 0)], timeline: name => Timeline(name, sound: outside)));
        mod.File("tone.scd", [1]);
        mod.File("loud.scd", [2]);

        var plan = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
        Assert.Equal(Array.Empty<string>(), Said(plan));
        Assert.Equal(new[] { $"{Loop5} > pose05_loop.pap", $"{Start5} > pose05_start.pap", $"{Tone} > tone.scd" }, Redirects(plan.Result.Default));
        Assert.Equal(new[] { "", "", $"{Tone} > loud.scd" }, plan.Result.Groups.Single().Containers.Select(c => string.Join(" ", Redirects(c))));
        Assert.Equal(new[] { "Write pose05_loop.pap", "Write pose05_start.pap", "Copy tone.scd", "Copy loud.scd" }, Operations(plan));
    }

    private static void SlotGroupCompanionMissing()
    {
        using var mod = HummingIdle($$$"""
            "Files":{"{{{Loop3}}}":"loop.pap","{{{Tone}}}":"gone.scd"}
            """);
        var plan = Planner(Game()).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.NewMod));
        Assert.Unblocked(plan);
        Assert.Equal(new[] { "", Idle0, Loop3, Loop5 }, SlotOptions(plan.Result.Groups.Single()).Values.Select(o => string.Join(" ", o.Keys)));
    }

    // ── Requests that are refused, and files that cannot be had ─────────────

    /// <summary>The idle of slot 3 for Midlander males, planned as <paramref name="request"/> asks.</summary>
    private static AnimationConversionPlan PlanIdle(AnimationConversionRequest request, IAnimationRetargeter? retargeter = null)
    {
        using var mod = OneFile(Loop3, BuildPap([("cbem_pose03_1lp", 0)]));
        return new AnimationConversionPlanner(Game(), _ => null, retargeter).Plan(mod.Path, request);
    }

    private static AnimationConversionRequest IdleRetarget(ushort source, params ushort[] targets)
        => new([BodyLocation(Loop3)], AnimationOperation.Retarget, ConversionOutputMode.InPlace, "test") { SourceRace = source, TargetRaces = [.. targets] };

    private static void ModeMismatch()
    {
        using var mod = OneFile(Loop3, BuildPap([("cbem_pose03_1lp", 0)]));
        var thrown = Assert.Throws<ArgumentException>(() =>
            Planner(Game()).Plan(new ModPlanContext(mod.Path, ConversionOutputMode.AddToMod), Move(Loop3, Loop5)));
        Assert.Equal("request", thrown.ParamName);
    }

    private static void NothingToSwap()
        => Assert.Equal(new[] { "block empty_plan: This mod does not replace the selected animation." }, Said(PlanIdle(Move(Start3, Start5))));

    private static void NothingToRetarget()
        => Assert.Equal(new[] { "block empty_plan: This mod does not replace the selected animation for Lalafell Male (c1101)." },
            Said(PlanIdle(IdleRetarget(1101, 101), new FakeRetargeter())));

    private static void NoDestination()
        => Assert.Equal(new[] { "block no_destination: Choose where the animation goes." }, Said(PlanIdle(Move(Loop3, Loop5) with { Variants = [] })));

    private static void NothingToSwapFromTheRace()
        => Assert.Equal(new[] { "block empty_plan: This mod does not replace the selected animation for Lalafell Male (c1101)." },
            Said(PlanIdle(Move(Loop3, Loop5) with { SourceRace = 1101, TargetRaces = [801] }, new FakeRetargeter())));

    private static void NoRetargeter()
    {
        string[] said = ["block retarget_unavailable: Retargeting is not available."];
        Assert.Equal(said, Said(PlanIdle(IdleRetarget(101, 801))));
        Assert.Equal(said, Said(PlanIdle(Move(Loop3, Loop5) with { SourceRace = 101, TargetRaces = [801] })));
    }

    private static void NoTargetRace()
        => Assert.Equal(new[] { "block no_target_race: Choose at least one race other than the source race." },
            Said(PlanIdle(IdleRetarget(101, 101), new FakeRetargeter())));

    private static void NoExpression()
        => Assert.Equal(new[] { "block no_expression: Choose the expression to attach." },
            Said(PlanIdle(Move(Loop3, Loop5) with { Operation = AnimationOperation.Expression })));

    private static void InvalidDestination()
    {
        var plan = PlanIdle(Move(Loop3, Loop5) with
        {
            Variants = [new AnimationSwapVariant("Slot", ImmutableDictionary<string, string>.Empty.Add(BodyLocation(Loop3), "somewhere/else"))],
        });
        Assert.Equal(new[] { "block invalid_destination: 'somewhere/else' is not an animation location." }, Said(plan));
    }

    private static void MissingAnimationFile()
    {
        using var mod = new TempDir();
        DefaultFiles(mod, [(Loop3, @"anim\gone.pap")]);
        var game = Game();
        game.Files[Pap(801, "emote/pose03_loop").GamePath] = BuildPap([("cbem_pose03_1lp", 0)], model: 801);
        foreach (var request in new[] { Move(Loop3, Loop5), IdleRetarget(101, 801) })
        {
            var plan = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path, request);
            Assert.Equal(@"block missing_local_file: anim\gone.pap is referenced by the mod but does not exist.", Said(plan).First());
            Assert.Equal(0, plan.Files.Count);
        }
    }

    private static void RetargetOfNoPap()
    {
        using var mod = OneFile(Loop3, [1, 2, 3]);
        var game = Game();
        game.Files[Pap(801, "emote/pose03_loop").GamePath] = BuildPap([("cbem_pose03_1lp", 0)], model: 801);
        var plan = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path, IdleRetarget(101, 801));
        Assert.Equal(new[] { $"block invalid_pap: {Loop3}: Not a PAP file, or its size is invalid." }, Said(plan));
    }

    private static void FileSwapIsSaid()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap"},"FileSwaps":{"{{{Female(Loop3)}}}":"{{{Loop3}}}"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        var plan = Planner(Game()).Plan(mod.Path, Move(Loop3, Loop5));
        Assert.Equal(new[] { $"note file_swap: Default: the file swap for {Female(Loop3)} is not converted." }, Said(plan));
        Assert.Equal(new[] { Female(Loop3) }, plan.Result.Default.SwapEntries().Select(e => e.Key));
    }

    private sealed class FailingGame(FakeGame game, string path) : IGameFileProvider
    {
        public byte[]? ReadFile(string gamePath) => gamePath == path ? throw new IOException("The archive is damaged.") : game.ReadFile(gamePath);
    }

    private static void UnreadableGameFile()
    {
        using var mod = OneFile(Loop3, BuildPap([("cbem_pose03_1lp", 0)]));
        var missing = Game();
        missing.Files.Remove(Loop5);
        var expected = Said(Planner(missing).Plan(mod.Path, Move(Loop3, Loop5)));
        Assert.Equal(new[] { "no_race_file", "nothing_written" }, expected.Select(s => s.Split(' ')[1].TrimEnd(':')));
        Assert.Equal(expected, Said(Planner(new FailingGame(Game(), Loop5)).Plan(mod.Path, Move(Loop3, Loop5))));
    }

    private sealed class DetailedRetargeter : IAnimationRetargeter
    {
        public List<RetargetRequest> Requests { get; } = [];
        public string? UnavailableReason => null;

        public RetargetedPap Retarget(RetargetRequest request)
        {
            Requests.Add(request);
            return new RetargetedPap(request.Pap, ["a bone is missing"], "another skeleton") { Details = ["12 of 13 bones matched", "2 clips"] };
        }
    }

    private static void RetargetDetailsAndSkeletons()
    {
        using var mod = new TempDir();
        DefaultFiles(mod, [(Loop3, "loop.pap"), (PapPath.BaseSkeletonPath(101), @"..\outside.sklb"), (PapPath.BaseSkeletonPath(801), "inside.sklb"),
            (PapPath.BaseSkeletonPath(1101), "gone.sklb")]);
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("inside.sklb", [7]);
        var game = Game();
        game.Files[Pap(801, "emote/pose03_loop").GamePath] = BuildPap([("cbem_pose03_1lp", 0)], model: 801);
        var retargeter = new DetailedRetargeter();
        var plan = new AnimationConversionPlanner(game, _ => null, retargeter).Plan(mod.Path, IdleRetarget(101, 801));
        Assert.Equal(new[]
        {
            $"note retarget_source: {Loop3} was made for another skeleton, which it is rebuilt from.",
            "note retarget_note: emote/pose03_loop (Midlander Male to Miqo'te Female): a bone is missing",
            "note retarget_detail: emote/pose03_loop (Midlander Male to Miqo'te Female): 12 of 13 bones matched",
            "note retarget_detail: emote/pose03_loop (Midlander Male to Miqo'te Female): 2 clips",
        }, Said(plan));
        var skeleton = retargeter.Requests.Single().ModSkeletons.Single();
        Assert.Equal(((ushort)801, "Default", (byte)7), (skeleton.Race, skeleton.Label, skeleton.Bytes.Single()));
    }

    // ── The verifier ────────────────────────────────────────────────────────

    private const string SharedDance = @"anim\dance16_loop.pap";

    /// <summary>
    /// The issues of a new mod whose Midlander and Miqo'te dances are one file (<see cref="SharedDance"/>) and whose Au Ra
    /// dance is another, written and then changed by <paramref name="change"/>.
    /// </summary>
    private static string[] IssuesOfTheDance(Action<string> change)
    {
        using var mod = OneFile(Pap(101, Cheer).GamePath, BuildPap([("cbem_sp49_1lp", 0)]));
        var plan = Planner(FollowingGame()).Plan(mod.Path, CheerToDance(ConversionOutputMode.NewMod));
        Assert.Equal(new[] { Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath }, plan.Outputs.Select(o => o.GamePath));
        return IssuesOf(mod, plan, change);
    }

    private static string[] IssuesOf(TempDir mod, AnimationConversionPlan plan, Action<string> change)
    {
        using var output = new TempDir(create: false);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Verified");
        Assert.Equal(0, AnimationConversionVerifier.Verify(output.Path, plan).Count);
        change(output.Path);
        var issues = AnimationConversionVerifier.Verify(output.Path, plan);
        Assert.True(issues.All(i => i.IsError), "every issue is an error");
        return [.. issues.Select(i => i.Message)];
    }

    /// <summary>Points a game path of the written mod's Default at another file.</summary>
    private static void Repoint(string directory, string gamePath, string local)
    {
        var written = PenumbraMod.Load(directory);
        written.Default.Files![gamePath] = local;
        written.Save(directory);
    }

    private static void VerifyMissing()
        => Assert.Equal(new[]
        {
            $"{SharedDance} (for {Pap(101, Dance).GamePath}) does not exist.",
            $"{SharedDance} (for {Pap(801, Dance).GamePath}) does not exist.",
        }, IssuesOfTheDance(directory => File.Delete(Path.Combine(directory, SharedDance))));

    private static void VerifyChanged()
        => Assert.Equal(new[] { $"{SharedDance} differs from the previewed output.", $"{SharedDance} differs from the previewed output." },
            IssuesOfTheDance(directory => File.WriteAllBytes(Path.Combine(directory, SharedDance), BuildPap([("cbem_dance16_1lp", 0)], havokSize: 40))));

    private static void VerifyUnreadable()
    {
        string[] once = [$"{SharedDance} differs from the previewed output.", $"{SharedDance} cannot be read: Not a PAP file, or its size is invalid."];
        Assert.Equal([.. once, .. once], IssuesOfTheDance(directory => File.WriteAllBytes(Path.Combine(directory, SharedDance), [1, 2, 3])));
    }

    /// <summary>The Miqo'te's path leads to the Au Ra's file; the file it shared is gone, which only the Midlander's path is told.</summary>
    private static void VerifyRepointed()
        => Assert.Equal(new[]
        {
            $"{SharedDance} (for {Pap(101, Dance).GamePath}) does not exist.",
            $"Default: {Pap(801, Dance).GamePath} does not point to {SharedDance}.",
        }, IssuesOfTheDance(directory =>
        {
            Repoint(directory, Pap(801, Dance).GamePath, @"anim\c1301\dance16_loop.pap");
            File.Delete(Path.Combine(directory, SharedDance));
        }));

    private static void VerifyOtherCase()
        => Assert.Equal(Array.Empty<string>(), IssuesOfTheDance(directory => Repoint(directory, Pap(801, Dance).GamePath, "ANIM/Dance16_loop.pap")));

    private static void VerifyTimeline()
    {
        const string pack = @"face\c0801\f0002\grin.pap", timeline = @"tmb\grin.tmb";
        using var mod = SmileMod(BuildPap([("cfxf_smile", 1)], model: 801), (SmileTimeline, @"tmb\smile.tmb"));
        mod.File("tmb/smile.tmb", FaceTimeline("smile"));
        // Each gets the other's bytes: what a reader accepts depends on the path's own kind of file.
        Assert.Equal(new[]
        {
            $"{pack} differs from the previewed output.",
            $"{pack} cannot be read: Not a PAP file, or its size is invalid.",
            $"{timeline} differs from the previewed output.",
            $"{timeline} cannot be read: Invalid animation timeline header.",
        }, IssuesOf(mod, SmileTo(mod, mode: ConversionOutputMode.NewMod), directory =>
        {
            var (packFile, timelineFile) = (Path.Combine(directory, pack), Path.Combine(directory, timeline));
            var bytes = File.ReadAllBytes(packFile);
            File.WriteAllBytes(packFile, File.ReadAllBytes(timelineFile));
            File.WriteAllBytes(timelineFile, bytes);
        }));
    }

    // ── Retarget math ───────────────────────────────────────────────────────

    /// <summary>A skeleton from (name, parent, position) bones at rest without turns.</summary>
    private static SkeletonDescription Bones(params (string Name, short Parent, Vector3 Position)[] bones)
        => new("bones", [.. bones.Select(b => new SkeletonBone(b.Name, b.Parent, BoneTransform.Identity with { Position = b.Position }))], [], [], []);

    private static BoneTransform[] Rest(SkeletonDescription skeleton) => [.. skeleton.Bones.Select(b => b.Reference)];

    private static void RetargetPartitions()
    {
        var source = Chain("src", 1f, "n_root", "j_kosi", "j_extra", "j_tail") with { Partitions = [new("body", 0, 3), new("tail", 3, 1)] };
        // The target lists its partitions the other way round and lacks a bone of the body.
        var target = Chain("tgt", 1f, "n_root", "j_kosi", "j_tail") with { Partitions = [new("tail", 2, 1), new("body", 0, 2)] };
        Assert.Equal([(short)1, (short)0], new SkeletonRetarget(source, target, [], [0, 1]).PartitionMap);

        var smaller = target with { Partitions = [new("tail", 1, 2), new("body", 0, 1)] };
        var refused = Assert.Throws<InvalidDataException>(() => new SkeletonRetarget(source, smaller, [], [1, 0]));
        Assert.Equal("Partition 'body' contains different bones on the target skeleton.", refused.Message);
        Assert.Equal([(short)0], new SkeletonRetarget(source, smaller, [], [1]).PartitionMap);
    }

    private static void RetargetReparentedBone()
    {
        var source = Bones(("n_root", -1, Vector3.Zero), ("j_arm", 0, new(0, 1, 0)), ("j_hand", 1, new(0, 1, 0)), ("j_prop", 0, new(2, 0, 0)));
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var twist = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f);
        var pose = Rest(source);
        pose[1] = pose[1] with { Rotation = turn };
        pose[2] = pose[2] with { Rotation = twist };
        pose[3] = pose[3] with { Rotation = turn };
        // The hand swings from (0, 2, 0) to (-1, 1, 0): one left and one down, from wherever the target has it at rest.
        var move = new Vector3(-1, -1, 0);

        foreach (var (target, rest, how) in new[]
                 {
                     (Bones(("n_root", -1, Vector3.Zero), ("j_arm", 0, new(0, 1, 0)), ("j_prop", 0, new(2, 0, 0)), ("j_hand", 2, new(1, 0, 0))),
                         new Vector3(3, 0, 0), "on another bone, which moves too"),
                     (Bones(("n_root", -1, Vector3.Zero), ("j_arm", 0, new(0, 1, 0)), ("j_prop", 0, new(2, 0, 0)), ("j_hand", -1, new(1, 0, 0))),
                         new Vector3(1, 0, 0), "on nothing"),
                 })
        {
            var hand = PoseMath.ModelSpace(target, new SkeletonRetarget(source, target, [], []).Map(pose))[3];
            Assert.True(Vector3.Distance(hand.Position, rest + move) < 1e-5f, $"{how}: the hand is at {hand.Position}, not {rest + move}");
            Assert.True(Degrees(hand.Rotation, turn * twist) < .1f, $"{how}: the hand is turned {hand.Rotation}");
        }

        // At rest on its own parent it stays at rest on the target's.
        pose[2] = Rest(source)[2];
        var beside = Bones(("n_root", -1, Vector3.Zero), ("j_arm", 0, new(0, 1, 0)), ("j_prop", 0, new(2, 0, 0)), ("j_hand", 2, new(1, 0, 0)));
        Assert.Equal(beside.Bones[3].Reference, new SkeletonRetarget(source, beside, [], []).Map(pose)[3]);
    }

    private static void RetargetAddedBone()
    {
        var source = Bones(("n_root", -1, Vector3.Zero), ("j_hand", 0, new(0, 2, 0)));
        var target = Bones(("n_root", -1, Vector3.Zero), ("j_elbow", 0, new(0, 1, 0)), ("j_hand", 1, new(0, 1, 0)));
        var pose = Rest(source);
        pose[1] = new BoneTransform(new(0, 2.5f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f), Vector3.One);
        var mapped = new SkeletonRetarget(source, target, [], []).Map(pose);
        Assert.Equal(target.Bones[1].Reference, mapped[1]);
        Assert.True(mapped[2].Near(pose[1] with { Position = new(0, 1.5f, 0) }, 1e-5f), $"the hand is at {mapped[2]}");
    }

    // ── A new mod of only a converted hair ──────────────────────────────────

    private const string Hair = "chara/human/c0201/obj/hair/h0005/";
    private const string HairModel = Hair + "model/c0201h0005_hir.mdl";
    private const string HairMaterial = Hair + "material/v0001/mt_c0201h0001_hir_a.mtrl";
    private const string OtherMaterial = "chara/human/c0201/obj/hair/h0103/material/v0001/mt_c0201h0001_hir_a.mtrl";

    /// <summary>
    /// What <see cref="CustomizationOutput.KeepOnly"/> leaves of a mod with <paramref name="files"/>, in a folder with a file
    /// "outside" beside it, and what it threw.
    /// </summary>
    private static (string[] Redirects, string[] Files, Exception? Thrown) KeptOf((string Key, string Local)[] files, string[] keys)
    {
        using var directory = new TempDir();
        directory.Json("mod/meta.json", new JsonObject
        {
            ["FileVersion"] = 4, ["Name"] = "Hair", ["DefaultData"] = new JsonObject { ["Files"] = FileMap(files) },
        }.ToJsonString());
        directory.File("mod/hair.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0001_hir_a.mtrl"));
        directory.File("mod/a.mtrl", TestAssets.BuildMtrl(Hair + "texture/in.tex", Hair + "texture/out.tex", Hair + "texture/absolute.tex"));
        directory.File("mod/in.tex", [1]);
        directory.File("outside", [2]);
        var mod = Path.Combine(directory.Path, "mod");
        Exception? thrown = null;
        try { CustomizationOutput.KeepOnly(mod, keys, new CustomizationPathEndpoint(AssetKind.Hair, 201, 5)); }
        catch (InvalidDataException ex) { thrown = ex; }
        Assert.True(File.Exists(Path.Combine(directory.Path, "outside")), "nothing outside the mod folder is touched");
        return (Redirects(PenumbraMod.Load(mod).Default),
            [.. Directory.EnumerateFiles(mod, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(mod, f)).Order(StringComparer.Ordinal)], thrown);
    }

    private static void KeepOnlyTextureOutside()
    {
        var kept = KeptOf([(HairModel, "hair.mdl"), (HairMaterial, "a.mtrl"), (Hair + "texture/in.tex", "in.tex"),
            (Hair + "texture/out.tex", @"..\outside"), (Hair + "texture/absolute.tex", @"C:\outside")], [HairModel]);
        Assert.Equal(null, kept.Thrown);
        Assert.Equal(new[] { $"{HairModel} > hair.mdl", $"{HairMaterial} > a.mtrl", $"{Hair}texture/in.tex > in.tex" }, kept.Redirects);
        Assert.Equal(new[] { "a.mtrl", "hair.mdl", "in.tex", "meta.json" }, kept.Files);
    }

    private static void KeepOnlyMaterialOutside()
    {
        var kept = KeptOf([(HairModel, "hair.mdl"), (HairMaterial, @"..\outside"), (OtherMaterial, "a.mtrl")], [HairModel]);
        Assert.Equal(null, kept.Thrown);
        Assert.Equal(new[] { $"{HairModel} > hair.mdl", $"{OtherMaterial} > a.mtrl" }, kept.Redirects);
    }

    private static void KeepOnlyOtherMaterialOutside()
    {
        var kept = KeptOf([(HairModel, "hair.mdl"), (HairMaterial, "a.mtrl"), (OtherMaterial, @"..\outside")], [HairModel, HairMaterial]);
        Assert.Equal(null, kept.Thrown);
        Assert.Equal(new[] { $"{HairModel} > hair.mdl", $"{HairMaterial} > a.mtrl" }, kept.Redirects);
    }

    /// <summary>
    /// The model's own material is kept because the conversion names it, but no file is there: the other hair's of that name
    /// may still be the one the model loads, so it stays. The mod itself is refused, for the redirect that leaves its folder.
    /// </summary>
    private static void KeepOnlyOwnMaterialOutside()
    {
        var kept = KeptOf([(HairModel, "hair.mdl"), (HairMaterial, @"..\outside"), (OtherMaterial, "a.mtrl")], [HairModel, HairMaterial]);
        Assert.Equal(new[] { $"{HairModel} > hair.mdl", $@"{HairMaterial} > ..\outside", $"{OtherMaterial} > a.mtrl" }, kept.Redirects);
        Assert.True(kept.Thrown?.Message.StartsWith("Path escapes the authorized root: ") == true, $"refused: {kept.Thrown?.Message}");
    }
}
