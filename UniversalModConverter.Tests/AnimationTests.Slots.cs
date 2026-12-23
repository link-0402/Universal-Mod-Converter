using System.Collections.Immutable;
using UniversalModConverter.Core;
using static AnimationAssets;

internal static partial class AnimationTests
{
    private static (string Name, Action Run)[] SlotTests =>
    [
        ("Emote swaps pair every position an animation plays in", EmotePositions),
        ("Idles and looped emotes pair by role: loop to loop, start to start", LoopRolesPair),
        ("An idle goes to a looped emote, its start left out where the emote has none", IdleToLoopedEmote),
        ("A standing idle goes into chair sitting slots and keeps its own place as the output mode says", IdleToOtherFamily),
        ("A looped emote goes into slot groups and keeps its own place as the output mode says", LoopedEmoteToSlotGroups),
        ("Idle swap in place renames and moves the file", IdleSwapInPlace),
        ("An idle goes to several slots at once, moved or kept where it is", IdleSeveralSlots),
        ("A new mod holds the idle in every slot it plays in", IdleSeveralSlotsNewMod),
        ("Swapped files follow game-path layouts and reuse unchanged files", SwapLocalNames),
        ("An animation inside an option goes to its new slots in that option", IdleSlotsInOption),
        ("Adding slots to the mod keeps the original, and each option its own version", IdleSlotsKeepOriginal),
        ("A swap retargets on the way: the target races get it in every slot", IdleSlotsRetargeted),
        ("Slot groups count the idle's own slot while it stays there, as adding to the mod does", IdleSlotGroupsCountTheOwnSlot),
        ("Several slots become the options of a group per race, in slot order, starting on \"-\"", IdleSlotGroups),
        ("Slot groups give every race written its own options, only where the game has its file", IdleSlotGroupsRetargeted),
        ("Slot groups added to this mod take the original out of its option too", IdleSlotGroupsAdded),
        ("Slot groups hold the version of the idle chosen among several options", IdleSlotGroupsVersions),
        ("An option chosen for one race stands for its group for the other races", IdleSlotGroupsVersionsPerRace),
        ("A swap writes nothing for a race without the destination of its own", SwapSkipsRaceWithoutFile),
        ("A swap that would write nothing is refused instead of removing the mod's animation", SwapWritingNothingIsRefused),
        ("Swap pairs the animation the action timeline plays", SwapFromDefaultIdle),
    ];

    /// <summary>
    /// A destination with no start animation leaves the mod's start animation nowhere to go.
    /// The warning has to say that in those terms, not in terms of pap keys and "counterparts".
    /// </summary>
    /// <summary>
    /// /Doze plays its own animation for ground sitting, chair sitting and the upper body; /Cheer
    /// plays u_cheer for all three. Doze to Cheer gives u_cheer the upper body one (and leaves the
    /// other two out); Cheer to Doze gives all three of Doze's u_cheer. One animation each pair
    /// whatever their positions.
    /// </summary>
    private static void EmotePositions()
    {
        const string root = "a0001/bt_common/emote/";
        EmotePairing.Timeline T(string key, params int[] positions) => new(root + key, [.. positions]);
        var doze = new[] { T("doze", 0), T("j_doze", 2), T("s_doze", 3), T("u_doze", 4) };
        var cheer = new[] { T("cheer", 0), T("u_cheer", 2, 3, 4) };

        var (toCheer, toCheerMore) = EmotePairing.Pair(doze, cheer);
        Assert.Equal(new[] { "doze>cheer", "u_doze>u_cheer" },
            toCheer.Select(p => $"{p.Key[root.Length..]}>{p.Value[root.Length..]}").Order(StringComparer.Ordinal).ToArray());
        Assert.True(toCheerMore.IsEmpty);

        var (toDoze, toDozeMore) = EmotePairing.Pair(cheer, doze);
        Assert.Equal(root + "j_doze", toDoze[root + "u_cheer"]);
        Assert.Equal(new[] { root + "s_doze", root + "u_doze" }, toDozeMore[root + "u_cheer"].ToArray());
        var variant = new AnimationSwapVariant("/Doze", toDoze) { AlsoTo = toDozeMore };
        Assert.Equal(new[] { "j_doze", "s_doze", "u_doze" },
            variant.Destinations(root + "u_cheer").Select(d => d[root.Length..]).ToArray());

        var (single, _) = EmotePairing.Pair([T("a", 0)], [T("b", 2)]);
        Assert.Equal(root + "b", single[root + "a"]);

        // The planner writes the animation at every destination.
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var request = new AnimationConversionRequest([Location(Loop3)], AnimationOperation.Swap, ConversionOutputMode.NewMod, "test")
        {
            Variants = [new AnimationSwapVariant("Both", ImmutableDictionary<string, string>.Empty.Add(Location(Loop3), Location(Loop5)))
                { AlsoTo = ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add(Location(Loop3), [Location(Start5)]) }],
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.Equal(new[] { Loop5, Start5 }, plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    private static void LoopRolesPair()
    {
        Assert.Equal(false, LoopRoles.IsStart("a0001/bt_common/resident/idle"));
        Assert.Equal(false, LoopRoles.IsStart("a0001/bt_common/emote/s_pose02_loop"));
        Assert.Equal(true, LoopRoles.IsStart("a0001/bt_common/emote/pose03_start"));
        Assert.Equal(false, LoopRoles.IsStart("a0001/bt_common/emote/swim_on_emot01_loop"));
        Assert.Equal(true, LoopRoles.IsStart("a0001/bt_common/emote_sp/sp10_start"));
        Assert.Equal(null, LoopRoles.IsStart("a0001/bt_common/emote/cheer"));
        Assert.Equal(null, LoopRoles.IsStart("f0002/nonresident/smile"));

        var idle = new[] { BodyLocation(Loop3), BodyLocation(Start3) };
        var toBox = LoopRoles.Variant("/Box", idle, BodyLocation(BoxLoop), null);
        Assert.Equal(new[] { BodyLocation(Loop3) }, toBox.Locations.Keys.ToArray());
        Assert.Equal(BodyLocation(BoxLoop), toBox.Locations[BodyLocation(Loop3)]);
        Assert.Equal("start", toBox.SourceRoles[BodyLocation(Start3)]);

        var toSlot = LoopRoles.Variant("Standing idle 5", [BodyLocation(BoxStart), BodyLocation(BoxLoop)], BodyLocation(Loop5), BodyLocation(Start5));
        Assert.Equal(BodyLocation(Loop5), toSlot.Locations[BodyLocation(BoxLoop)]);
        Assert.Equal(BodyLocation(Start5), toSlot.Locations[BodyLocation(BoxStart)]);
    }

    /// <summary>
    /// An idle moved to a looped emote plays as the emote's loop, renamed for it; the emote has no
    /// start, so the idle's start has nowhere to go and leaves with the rest, which is explained.
    /// </summary>
    private static void IdleToLoopedEmote()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        var request = new AnimationConversionRequest([BodyLocation(Loop3), BodyLocation(Start3)], AnimationOperation.Swap,
            ConversionOutputMode.InPlace, "test")
        {
            Variants = [LoopRoles.Variant("/Box", [BodyLocation(Loop3), BodyLocation(Start3)], BodyLocation(BoxLoop), null)],
        };

        var plan = Planner(BoxGame()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.Equal(new[] { BoxLoop }, Keys(plan));
        var written = WrittenAt(plan, BoxLoop);
        Assert.Equal("cbem_loop_emot14_1lp", written.Entries.Single().Name);
        Assert.Equal(["cbem_loop_emot14_1lp"], PapTimeline.ReadStrings(written.ToArray()).Select(s => s.Value));
        var unpaired = plan.Diagnostics.Single(d => d.Code == "unpaired");
        Assert.True(unpaired.Message.Contains("/Box has no start animation of its own"), unpaired.Message);

        // Added to the mod, the idle stays in its slot and plays as /Box too.
        var added = Planner(BoxGame()).Plan(mod.Path, request.ForMode(ConversionOutputMode.AddToMod));
        Assert.Unblocked(added);
        Assert.Equal(new[] { BoxLoop, Loop3, Start3 }.Order(StringComparer.Ordinal).ToArray(), Keys(added));
    }

    private const string ChairLoop1 = "chara/human/c0101/animation/a0001/bt_common/emote/s_pose01_loop.pap";
    private const string ChairStart1 = "chara/human/c0101/animation/a0001/bt_common/emote/s_pose01_start.pap";
    private const string ChairLoop2 = "chara/human/c0101/animation/a0001/bt_common/emote/s_pose02_loop.pap";

    /// <summary>A game with two chair sitting slots, the second without a start.</summary>
    private static FakeGame ChairGame()
    {
        var game = Game();
        game.Files[ChairLoop1] = BuildPap([("cbem_s_pose01_1lp", 0)]);
        game.Files[ChairStart1] = BuildPap([("cbem_s_pose01_1st", 0)]);
        game.Files[ChairLoop2] = BuildPap([("cbem_s_pose02_1lp", 0)]);
        game.Files["chara/action/emote/s_pose01_loop.tmb"] = ActionTimeline("cbem_s_pose01_1lp");
        game.Files["chara/action/emote/s_pose02_loop.tmb"] = ActionTimeline("cbem_s_pose02_1lp");
        return game;
    }

    /// <summary>
    /// A standing idle going to another family's slots pairs by role like a looped emote: its loop
    /// to each slot's loop, its start to a slot's start where there is one. Its own slot is no
    /// option there, so it stays or goes as the output mode says, alone or in slot groups.
    /// </summary>
    private static void IdleToOtherFamily()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        ImmutableArray<string> sources = [BodyLocation(Loop3), BodyLocation(Start3)];
        var toOne = new AnimationConversionRequest(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
        {
            Variants = [LoopRoles.Variant("Chair sitting idle 1", sources, BodyLocation(ChairLoop1), BodyLocation(ChairStart1))],
            SlotGroupName = "Chair sitting idle",
        };
        Assert.True(!toOne.InSlotGroups, "one slot of another family is a move");
        Assert.True(!toOne.ForMode(ConversionOutputMode.AddToMod).InSlotGroups, "its own slot is no option, even added to the mod");

        var moved = Planner(ChairGame()).Plan(mod.Path, toOne);
        Assert.Unblocked(moved);
        Assert.Equal(new[] { ChairLoop1, ChairStart1 }.Order(StringComparer.Ordinal).ToArray(), Keys(moved));
        Assert.Equal("cbem_s_pose01_1lp", WrittenAt(moved, ChairLoop1).Entries.Single().Name);
        Assert.Equal("cbem_s_pose01_1st", WrittenAt(moved, ChairStart1).Entries.Single().Name);

        var added = Planner(ChairGame()).Plan(mod.Path, toOne.ForMode(ConversionOutputMode.AddToMod));
        Assert.Unblocked(added);
        Assert.Equal(new[] { ChairLoop1, ChairStart1, Loop3, Start3 }.Order(StringComparer.Ordinal).ToArray(), Keys(added));

        var toTwo = toOne with
        {
            Variants = [.. toOne.Variants, LoopRoles.Variant("Chair sitting idle 2", sources, BodyLocation(ChairLoop2), null)],
        };
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = Planner(ChairGame()).Plan(mod.Path, toTwo.ForMode(mode));
            Assert.Unblocked(plan, $"{mode}");
            var options = SlotOptions(plan.Result.Groups.Single());
            Assert.Equal(new[] { "-", "Chair sitting idle 1", "Chair sitting idle 2" }, options.Keys.ToArray());
            Assert.Equal(new[] { ChairLoop2 }, options["Chair sitting idle 2"].Keys.ToArray());
            Assert.Equal(mode == ConversionOutputMode.AddToMod ? new[] { Loop3, Start3 } : [], Keys(plan));
        }
    }

    /// <summary>
    /// A looped emote ticked in two slots gets a group per race with an option per slot, its loop
    /// and start each going to the slot's. It has no own slot among the options, so its own files
    /// are not taken into the groups: adding to the mod keeps them where they are, converting in
    /// place moves them, and a new mod holds only the groups.
    /// </summary>
    private static void LoopedEmoteToSlotGroups()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{BoxLoop}}}":"anim\\loop.pap","{{{BoxStart}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)]));
        ImmutableArray<string> sources = [BodyLocation(BoxLoop), BodyLocation(BoxStart)];
        var request = new AnimationConversionRequest(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
        {
            Variants =
            [
                LoopRoles.Variant("Standing idle 3", sources, BodyLocation(Loop3), BodyLocation(Start3)),
                LoopRoles.Variant("Standing idle 5", sources, BodyLocation(Loop5), BodyLocation(Start5)),
            ],
            SlotGroupName = "Standing idle",
        };
        Assert.True(request.InSlotGroups, "two slots make slot groups");

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            var plan = Planner(BoxGame()).Plan(mod.Path, request.ForMode(mode));
            Assert.Unblocked(plan, $"{mode}");
            var options = SlotOptions(plan.Result.Groups.Single());
            Assert.Equal(new[] { "-", "Standing idle 3", "Standing idle 5" }, options.Keys.ToArray());
            Assert.Equal(new[] { Loop5, Start5 }.Order().ToArray(), options["Standing idle 5"].Keys.Order().ToArray());
            string Played(string local) => new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                GamePath.NormalizeLocal(f.Destination) == local).Content!).Entries.Single().Name;
            Assert.Equal("cbem_pose05_1lp", Played(options["Standing idle 5"][Loop5]));
            Assert.Equal("cbem_pose03_1st", Played(options["Standing idle 3"][Start3]));
            Assert.Equal(mode == ConversionOutputMode.AddToMod ? new[] { BoxLoop, BoxStart } : [], Keys(plan));
        }
    }

    private static void IdleSwapInPlace()
    {
        using var mod = new TempDir();
        Definition(mod,
            $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"},"FileSwaps":{},"Manipulations":[]}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        var game = Game();

        var request = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5));
        var plan = Planner(game).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        ModPlanWriter.ApplyInPlace(plan, mod.Path);

        var files = PenumbraMod.Load(mod.Path).Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { Loop5, Start5 }, files.Keys.Order().ToArray());
        var loop = new PapFile(File.ReadAllBytes(Path.Combine(mod.Path, files[Loop5])));
        Assert.Equal("cbem_pose05_1lp", loop.Entries[0].Name);
        Assert.Equal(["cbem_pose05_1lp"], PapTimeline.ReadStrings(loop.ToArray()).Select(s => s.Value));
        Assert.True(!File.Exists(Path.Combine(mod.Path, "anim", "loop.pap")), "The moved source file must be removed.");
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);

        // The default idle has no start: the start leaves with the loop instead of staying behind in slot 5.
        var toIdle = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle (default)", Idle0, null));
        toIdle = toIdle with { SourceLocations = [.. toIdle.SourceLocations.Select(l => l.Replace("pose03", "pose05"))],
            Variants = [new AnimationSwapVariant("Standing idle (default)", ImmutableDictionary<string, string>.Empty
                .Add(toIdle.SourceLocations[0].Replace("pose03", "pose05"), toIdle.Variants[0].Locations.Values.Single()))] };
        plan = Planner(game).Plan(mod.Path, toIdle);
        Assert.Unblocked(plan);
        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        Assert.Equal(new[] { Idle0 }, PenumbraMod.Load(mod.Path).Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
    }

    /// <summary>
    /// Converting in place, an idle goes to every slot it is given and leaves its own, unless it
    /// stays there too. A part one slot has no counterpart for still goes where there is one.
    /// </summary>
    private static void IdleSeveralSlots()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        var request = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle (default)", Idle0, null), ("Standing idle 5", Loop5, Start5));

        var moved = Planner(Game()).Plan(mod.Path, request);
        Assert.Unblocked(moved);
        var files = moved.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        Assert.Equal(new[] { Idle0, Loop5, Start5 }.Order().ToArray(), files.Keys.Order().ToArray());
        string Played(string gamePath) => new PapFile(moved.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == files[gamePath]).Content!).Entries.Single().Name;
        Assert.Equal("cbnm_id0", Played(Idle0));
        Assert.Equal("cbem_pose05_1lp", Played(Loop5));
        Assert.Equal("cbem_pose05_1st", Played(Start5));
        var unpaired = moved.Diagnostics.Single(d => d.Code == "unpaired");
        Assert.True(unpaired.Message.Contains("Standing idle (default) has no start animation of its own") &&
                    unpaired.Message.Contains("left out there"), unpaired.Message);
        Assert.Equal(new[] { "anim/loop.pap", "anim/start.pap" }, moved.Files.Where(f => f.Operation == LocalFileOperation.Delete)
            .Select(f => f.Destination.Replace('\\', '/')).Order().ToArray());

        var kept = Planner(Game()).Plan(mod.Path, request with { StaysAtSource = true });
        Assert.Unblocked(kept);
        Assert.Equal(new[] { Idle0, Loop3, Start3, Loop5, Start5 }.Order().ToArray(),
            kept.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
        Assert.True(kept.Files.All(f => f.Operation != LocalFileOperation.Delete), "the idle stays in its own slot");
        Assert.Equal(3, kept.Files.Count(f => f.Operation == LocalFileOperation.Write));
    }

    /// <summary>
    /// A new mod holds the idle in every slot it plays in: renamed for each, and a copy where it
    /// is when it stays there too. Nothing else of the mod comes along.
    /// </summary>
    private static void IdleSeveralSlotsNewMod()
    {
        using var mod = new TempDir();
        using var output = new TempDir(create: false);
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{Guid.NewGuid()}}}","Name":"Idle",
             "DefaultData":{"Files":{"{{{Loop3}}}":"anim\\loop.pap","chara/other.tex":"x.tex"} } }
            """);
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));

        var request = SlotRequest(ConversionOutputMode.NewMod, ("Standing idle (default)", Idle0, null), ("Standing idle 5", Loop5, Start5)) with
        {
            StaysAtSource = true,
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Idle (slots)");

        var result = PenumbraMod.Load(output.Path);
        Assert.Equal(0, result.Groups.Count);
        var files = result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { Idle0, Loop3, Loop5 }.Order().ToArray(), files.Keys.Order().ToArray());
        string Played(string gamePath) => new PapFile(File.ReadAllBytes(Path.Combine(output.Path, files[gamePath]))).Entries.Single().Name;
        Assert.Equal("cbnm_id0", Played(Idle0));
        Assert.Equal("cbem_pose03_1lp", Played(Loop3));
        Assert.Equal("cbem_pose05_1lp", Played(Loop5));
        Assert.True(plan.Diagnostics.All(d => !d.Message.Contains("cbna_add_dmg_f")),
            "The hit reaction the game keeps beside its default idle is not worth a warning.");
        Assert.Equal(0, AnimationConversionVerifier.Verify(output.Path, plan).Count);
    }

    /// <summary>A local path laid out like the game path, as many mods do.</summary>
    private static string Mirrored(string gamePath) => GamePath.ToLocal("files/" + gamePath);

    private static void SwapLocalNames()
    {
        using var mod = new TempDir();
        var loop = Mirrored(Loop3);
        var start = Mirrored(Start3);
        Definition(mod, System.Text.Json.JsonSerializer.Serialize(new { Files = new Dictionary<string, string> { [Loop3] = loop, [Start3] = start } }));
        mod.File(loop, BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File(start, BuildPap([("cbem_pose03_1st", 0)]));

        var request = SlotRequest(ConversionOutputMode.AddToMod,
            ("Standing idle (default)", Idle0, null), ("Standing idle 3", Loop3, Start3), ("Standing idle 5", Loop5, Start5)) with
        {
            KeepOriginal = true,
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var written = plan.Files.Where(f => f.Operation == LocalFileOperation.Write).Select(f => f.Destination).Order().ToArray();
        Assert.Equal(new[]
        {
            Mirrored(Start5),
            Mirrored(Loop5),
            Mirrored(Idle0),
        }.Order().ToArray(), written);
        Assert.True(plan.Files.All(f => f.Operation != LocalFileOperation.Delete), "The unchanged slot keeps using the source files.");
        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);

        // A file named with a suffix is not laid out like its game path, but its emote\ folder
        // still becomes resident\ for the default idle.
        using var suffixed = new TempDir();
        Definition(suffixed, $$$"""{"Files":{"{{{Loop3}}}":"anim\\emote\\pose03_loop.ie72c8e8c5.pap"} }""");
        suffixed.File("anim/emote/pose03_loop.ie72c8e8c5.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        var idle = Planner(Game()).Plan(suffixed.Path, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle (default)", Idle0, null)));
        Assert.Unblocked(idle);
        Assert.Equal(new[] { Path.Combine("anim", "resident", "idle.pap") },
            idle.Files.Where(f => f.Operation == LocalFileOperation.Write).Select(f => f.Destination).ToArray());
    }

    /// <summary>
    /// An idle inside an option goes to its new slots in that option, beside everything else the
    /// option holds; the group keeps its shape and IDs. Converting in place moves it there.
    /// </summary>
    private static void IdleSlotsInOption()
    {
        using var mod = new TempDir();
        Definition(mod, """{"Files":{}}""",
            $$$"""[{"Name":"Style","Type":"Single","Priority":3,"DefaultSettings":1,"Options":[{"Name":"Off"},{"Id":"keep-me","Name":"A","Files":{"{{{Loop3}}}":"a.pap","chara/other.tex":"other.tex"} } ] } ]""");
        mod.File("a.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("other.tex", [1]);
        var request = SlotRequest(ConversionOutputMode.AddToMod, ("Standing idle (default)", Idle0, null), ("Standing idle 5", Loop5, null)) with
        {
            KeepOriginal = true,
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.Unblocked(plan);

        var style = plan.Result.Groups.Single();
        Assert.Equal(new[] { "Off", "A" }, style.Options.Select(o => Json.GetString(o["Name"])).ToArray());
        Assert.Equal("keep-me", Json.GetString(style.Options.ElementAt(1)["Id"]));
        Assert.Equal(0, style.Containers[0].FileEntries().Count());
        Assert.Equal(new[] { Idle0, Loop3, Loop5, "chara/other.tex" }.Order().ToArray(),
            style.Containers[1].FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());

        plan = Planner(Game()).Plan(mod.Path, request with { Mode = ConversionOutputMode.InPlace, KeepOriginal = false });
        Assert.Unblocked(plan);
        Assert.Equal(2, plan.Result.Groups.Single().Containers.Count);
        Assert.Equal(new[] { Idle0, Loop5, "chara/other.tex" }.Order().ToArray(),
            plan.Result.Groups.Single().Containers[1].FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    /// <summary>
    /// Added to the mod, the idle plays in its new slot and keeps its own, in Default or in its
    /// options; options with a version of their own each place theirs, so they still choose.
    /// </summary>
    private static void IdleSlotsKeepOriginal()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"a.pap"}}""");
        mod.File("a.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        var request = SlotRequest(ConversionOutputMode.AddToMod, ("Standing idle 5", Loop5, null)) with { KeepOriginal = true };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.Equal(new[] { Loop3, Loop5 }.Order().ToArray(),
            plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        Assert.True(File.Exists(Path.Combine(mod.Path, "a.pap")), "the original file stays");

        Definition(mod, """{"Files":{}}""",
            $$$"""[{"Name":"Style","Type":"Single","Options":[{"Name":"A","Files":{"{{{Loop3}}}":"a.pap"} },{"Name":"B","Files":{"{{{Loop3}}}":"b.pap"} } ] } ]""");
        mod.File("b.pap", BuildPap([("cbem_pose03_1lp", 0)], havokSize: 24)); // told apart from a.pap by its size
        plan = Planner(Game()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var style = plan.Result.Groups.Single();
        foreach (var (option, source) in new[] { (0, "a.pap"), (1, "b.pap") })
        {
            var files = style.Containers[option].FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
            Assert.Equal(source, files[Loop3]);
            var placed = plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                                                GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(files[Loop5]));
            Assert.Equal(source, placed.Source);
        }
    }

    /// <summary>
    /// Retargeting on the way, the target races get the source race's idle, rebuilt once for
    /// each, in every slot it goes to and where it stays; a race the game has no file of its own
    /// for in one of them gets none there. A new mod holds the source race's idle too unless told
    /// not to, and converting in place moves it from the source race to the target races.
    /// </summary>
    private static void IdleSlotsRetargeted()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(301)] = [3];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        static string Race(string path, ushort race) => path.Replace("c0101", $"c{race:D4}");
        // Lalafell males have both slots of their own; Highlander males only slot 5.
        game.Files[Race(Loop3, 1101)] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Race(Loop5, 1101)] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        game.Files[Race(Loop5, 301)] = BuildPap([("cbem_pose05_1lp", 0)], model: 301);
        var retargeter = new FakeRetargeter();
        ushort? Parent(ushort race) => race switch { 1201 => 1101, 1101 => 101, 101 => null, _ => 101 };
        var request = SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)) with
        {
            StaysAtSource = true,
            SourceRace = 101,
            TargetRaces = [1101, 301],
        };
        var plan = new AnimationConversionPlanner(game, Parent, retargeter).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.Equal(2, retargeter.Calls);

        var files = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        Assert.Equal(new[] { Loop3, Loop5, Race(Loop3, 1101), Race(Loop5, 1101), Race(Loop5, 301) }.Order().ToArray(),
            files.Keys.Order().ToArray());
        Assert.Equal(@"c1101\loop.pap", files[Race(Loop3, 1101)]);
        PapFile Written(string gamePath) => new(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == files[gamePath]).Content!);
        Assert.Equal((ushort)1101, Written(Race(Loop3, 1101)).ModelId);
        Assert.Equal((ushort)1101, Written(Race(Loop5, 1101)).ModelId);
        Assert.Equal("cbem_pose05_1lp", Written(Race(Loop5, 1101)).Entries.Single().Name);
        Assert.Equal((ushort)301, Written(Race(Loop5, 301)).ModelId);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Highlander")),
            "a race without the source slot of its own gets none there, and is told");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "inherited_by" && d.Message.Contains("Lalafell Female")),
            "Lalafell female inherits the new Lalafell male files.");

        string[] Keys(AnimationConversionPlan result) => [.. result.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order()];
        var others = new[] { Race(Loop3, 1101), Race(Loop5, 1101), Race(Loop5, 301) }.Order().ToArray();
        // Left out of the new mod, the source race gets nothing, wherever the others go.
        var without = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request with { IncludeSourceRace = false });
        Assert.Unblocked(without);
        Assert.Equal(others, Keys(without));

        // Converting in place moves it to the target races, whatever the request says; the source file goes.
        var moved = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request with { Mode = ConversionOutputMode.InPlace });
        Assert.Unblocked(moved);
        Assert.Equal(others, Keys(moved));
        Assert.Equal(new[] { "c0101/loop.pap" },
            moved.Files.Where(f => f.Operation == LocalFileOperation.Delete).Select(f => f.Destination.Replace('\\', '/')).ToArray());

        // Added to this mod, it keeps its own and gets the new slot too, whatever the request says.
        var added = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path,
            request with { Mode = ConversionOutputMode.AddToMod, KeepOriginal = true, IncludeSourceRace = false });
        Assert.Unblocked(added);
        Assert.Equal(new[] { Loop3, Loop5 }.Concat(others).Order().ToArray(), Keys(added));
    }

    /// <summary>
    /// Slot groups are made when the idle plays in more than one slot once converted. Its own
    /// slot counts while ticked, and always when adding to the mod, which keeps it there; one
    /// other slot alone is a plain move otherwise.
    /// </summary>
    private static void IdleSlotGroupsCountTheOwnSlot()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        // As the window asks for slot 5 alone: its own slot is among the variants, unticked.
        var toFive = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 3", Loop3, Start3), ("Standing idle 5", Loop5, Start5)) with
        {
            SlotGroupName = "Standing idle",
        };
        Assert.True(!toFive.InSlotGroups, "one slot in place is a move");
        Assert.True(toFive.ForMode(ConversionOutputMode.AddToMod).InSlotGroups, "added to the mod, its own slot plays too");

        var moved = Planner(Game()).Plan(mod.Path, toFive);
        Assert.Unblocked(moved);
        Assert.Equal(0, moved.Result.Groups.Count);
        Assert.Equal(new[] { Loop5, Start5 }.Order().ToArray(),
            moved.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());

        var added = Planner(Game()).Plan(mod.Path, toFive.ForMode(ConversionOutputMode.AddToMod));
        Assert.Unblocked(added);
        Assert.Equal(0, added.Result.Default.FileEntries().Count());
        var options = SlotOptions(added.Result.Groups.Single());
        Assert.Equal(new[] { "-", "Standing idle 3", "Standing idle 5" }, options.Keys.ToArray());
        Assert.Equal(@"anim\loop.pap", options["Standing idle 3"][Loop3]);

        // Two other slots in place: its own slot, unticked, is no option, and its files go.
        var elsewhere = SlotRequest(ConversionOutputMode.InPlace,
            ("Standing idle (default)", Idle0, null), ("Standing idle 3", Loop3, Start3), ("Standing idle 5", Loop5, Start5)) with
        {
            SlotGroupName = "Standing idle",
        };
        var away = Planner(Game()).Plan(mod.Path, elsewhere);
        Assert.Unblocked(away);
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 5" }, SlotOptions(away.Result.Groups.Single()).Keys.ToArray());
        Assert.Equal(new[] { "anim/loop.pap", "anim/start.pap" }, away.Files.Where(f => f.Operation == LocalFileOperation.Delete)
            .Select(f => f.Destination.Replace('\\', '/')).Order().ToArray());
    }

    /// <summary>
    /// Ticked in several slots, an idle moves into a single-select group with "-" and an option
    /// per slot in slot order, its own in its place, starting on "-"; its own slot reuses its
    /// unchanged files, and the mod's containers no longer play it. A part a slot has no
    /// counterpart for is left out of that option.
    /// </summary>
    private static void IdleSlotGroups()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap","chara/other.tex":"x.tex"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        mod.File("x.tex", [1]);

        var plan = Planner(Game()).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace));
        Assert.Unblocked(plan);
        Assert.Equal(new[] { "chara/other.tex" }, plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());

        var group = plan.Result.Groups.Single();
        Assert.Equal("Standing idle (Midlander Male)", group.Name);
        Assert.Equal("Single", group.Type);
        Assert.Equal(0, Json.GetInt(group.Node["DefaultSettings"], -1));
        var options = SlotOptions(group);
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 3", "Standing idle 5" }, options.Keys.ToArray());
        Assert.Equal(0, options["-"].Count);
        Assert.Equal(new[] { Idle0 }, options["Standing idle (default)"].Keys.ToArray());
        Assert.Equal(new[] { Loop3, Start3 }.Order().ToArray(), options["Standing idle 3"].Keys.Order().ToArray());
        Assert.Equal(@"anim\loop.pap", options["Standing idle 3"][Loop3]);
        Assert.Equal(new[] { Loop5, Start5 }.Order().ToArray(), options["Standing idle 5"].Keys.Order().ToArray());
        string Played(string local) => new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == local).Content!).Entries.Single().Name;
        Assert.Equal("cbnm_id0", Played(options["Standing idle (default)"][Idle0]));
        Assert.Equal("cbem_pose05_1st", Played(options["Standing idle 5"][Start5]));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "unpaired" && d.Message.Contains("left out there")),
            "the default idle has no start, so the start is left out of that option");
        Assert.True(plan.Files.All(f => f.Operation != LocalFileOperation.Delete), "the idle's own files play in its own option");

        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);
    }

    /// <summary>
    /// Retargeting into slot groups, every race written gets a group of its own, holding the
    /// slots the game has a file of its own for that race in; a new mod holds nothing else.
    /// </summary>
    private static void IdleSlotGroupsRetargeted()
    {
        using var mod = new TempDir();
        using var output = new TempDir(create: false);
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{Guid.NewGuid()}}}","Name":"Idle",
             "DefaultData":{"Files":{"{{{Loop3}}}":"c0101\\loop.pap","chara/other.tex":"x.tex"} } }
            """);
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        var lala3 = Loop3.Replace("c0101", "c1101");
        var lala5 = Loop5.Replace("c0101", "c1101");
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[lala5] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        var request = SlotGroupRequest(ConversionOutputMode.NewMod) with { SourceRace = 101, TargetRaces = [1101] };

        var plan = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Idle (slots)");

        var result = PenumbraMod.Load(output.Path);
        Assert.Equal(0, result.Default.FileEntries().Count());
        Assert.Equal(new[] { "Standing idle (Midlander Male)", "Standing idle (Lalafell Male)" }, result.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 3", "Standing idle 5" }, SlotOptions(result.Groups[0]).Keys.ToArray());
        var lalafell = SlotOptions(result.Groups[1]);
        Assert.Equal(new[] { "-", "Standing idle 3", "Standing idle 5" }, lalafell.Keys.ToArray());
        Assert.Equal(new[] { lala3 }, lalafell["Standing idle 3"].Keys.ToArray());
        Assert.Equal(new[] { lala5 }, lalafell["Standing idle 5"].Keys.ToArray());
        Assert.True(result.Groups.All(g => Json.GetInt(g.Node["DefaultSettings"], -1) == 0), "every group starts on \"-\"");
        var rebuilt = new PapFile(File.ReadAllBytes(Path.Combine(output.Path, lalafell["Standing idle 5"][lala5])));
        Assert.Equal((ushort)1101, rebuilt.ModelId);
        Assert.Equal("cbem_pose05_1lp", rebuilt.Entries.Single().Name);
        Assert.Equal(0, AnimationConversionVerifier.Verify(output.Path, plan).Count);

        // Left out of the new mod, the source race gets no group.
        var without = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path, request with { IncludeSourceRace = false });
        Assert.Unblocked(without);
        Assert.Equal(new[] { "Standing idle (Lalafell Male)" }, without.Result.Groups.Select(g => g.Name).ToArray());

        // Converting in place, the source race keeps a group of its own, whatever the request says.
        var moved = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter())
            .Plan(mod.Path, request with { Mode = ConversionOutputMode.InPlace, IncludeSourceRace = false });
        Assert.Unblocked(moved);
        Assert.Equal(new[] { "Standing idle (Midlander Male)", "Standing idle (Lalafell Male)" }, moved.Result.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(@"c0101\loop.pap", SlotOptions(moved.Result.Groups[0])["Standing idle 3"][Loop3]);
        Assert.Equal(new[] { "chara/other.tex" }, moved.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
    }

    /// <summary>
    /// Added to this mod, the idle leaves its own option for the groups all the same: its files
    /// become the option for its own slot, for its own races and the target races alike, and an
    /// expression goes into every option.
    /// </summary>
    private static void IdleSlotGroupsAdded()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        var lala3 = Loop3.Replace("c0101", "c1101");
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        var request = SlotGroupRequest(ConversionOutputMode.AddToMod) with { KeepOriginal = true, SourceRace = 101, TargetRaces = [1101] };

        var plan = new AnimationConversionPlanner(game, race => race == 1101 ? (ushort)101 : null, new FakeRetargeter()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.Equal(0, plan.Result.Default.FileEntries().Count());
        var midlander = plan.Result.Groups.Single(g => g.Name == "Standing idle (Midlander Male)");
        var options = SlotOptions(midlander);
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 3", "Standing idle 5" }, options.Keys.ToArray());
        Assert.Equal(@"c0101\loop.pap", options["Standing idle 3"][Loop3]);
        Assert.Equal(0, Json.GetInt(midlander.Node["DefaultSettings"], -1));
        var lalafell = plan.Result.Groups.Single(g => g.Name == "Standing idle (Lalafell Male)");
        Assert.Equal(new[] { "-", "Standing idle 3" }, SlotOptions(lalafell).Keys.ToArray());
        Assert.Equal(0, Json.GetInt(lalafell.Node["DefaultSettings"], -1));
        Assert.True(plan.Files.All(f => f.Operation != LocalFileOperation.Delete), "the original file plays in its own slot's option");
        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");

        var faced = new AnimationConversionPlanner(game, race => race == 1101 ? (ushort)101 : null, new FakeRetargeter())
            .Plan(mod.Path, request with { Expression = new ExpressionDonor("/Smile", Pose: "smile") });
        Assert.Unblocked(faced);
        Assert.True(faced.Result.Groups.All(g => g.Name != AnimationConversionPlanner.ExpressionGroupName), "the options carry the face");
        var ownGroup = faced.Result.Groups.Single(g => g.Name == "Standing idle (Midlander Male)");
        var own = SlotOptions(ownGroup);
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 3", "Standing idle 5" }, own.Keys.ToArray());
        Assert.Equal(0, Json.GetInt(ownGroup.Node["DefaultSettings"], -1));
        var file = faced.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                                           GamePath.NormalizeLocal(f.Destination) == own["Standing idle 3"][Loop3]);
        Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(new PapFile(file.Content!).Timeline(0)).Faces);
    }

    /// <summary>
    /// One group holds one file per game path: where options of the mod each have their own
    /// version, the plan asks which one, then holds it, and says the others are left out.
    /// </summary>
    private static void IdleSlotGroupsVersions()
    {
        using var mod = new TempDir();
        Definition(mod, """{"Files":{}}""",
            $$$"""[{"Name":"Style","Type":"Single","Options":[{"Name":"A","Files":{"{{{Loop3}}}":"a.pap"} },{"Name":"B","Files":{"{{{Loop3}}}":"b.pap"} } ] } ]""");
        mod.File("a.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("b.pap", BuildPap([("cbem_pose03_1lp", 0)], havokSize: 24));
        var request = SlotGroupRequest(ConversionOutputMode.InPlace);

        var asks = Planner(Game()).Plan(mod.Path, request);
        Assert.True(asks.Diagnostics.Any(d => d.IsBlocker && d.Code == "several_sources"), "the plan asks which version to use");

        var b = PenumbraMod.Load(mod.Path).Groups.Single().Containers[1].Address;
        var plan = Planner(Game()).Plan(mod.Path, request with { SourceContainer = b });
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "versions_left_out" && d.Message.Contains("A'")), "the version left out is named");
        var style = plan.Result.Groups.Single(g => g.Name == "Style");
        Assert.True(style.Containers.All(c => c.FileEntries().All(e => GamePath.Normalize(e.Key) != Loop3)), "the options no longer play it");
        Assert.Equal("b.pap", SlotOptions(plan.Result.Groups.Single(g => g.Name == "Standing idle (Midlander Male)"))["Standing idle 3"][Loop3]);
        Assert.True(plan.Files.Any(f => f.Operation == LocalFileOperation.Delete && f.Destination == "a.pap"), "the unused version is removed");
    }

    /// <summary>
    /// A mod with an option per race in each of two groups has no option holding every race: the
    /// option chosen stands for its group, so the other races take that group's version too.
    /// </summary>
    private static void IdleSlotGroupsVersionsPerRace()
    {
        using var mod = new TempDir();
        var lala3 = Loop3.Replace("c0101", "c1101");
        string Group(string name, string folder)
            => $$$"""{"Name":"{{{name}}}","Type":"Multi","Options":[{"Name":"Hyur","Files":{"{{{Loop3}}}":"{{{folder}}}\\hyur.pap"} },{"Name":"Lalafell","Files":{"{{{lala3}}}":"{{{folder}}}\\lala.pap"} } ] }""";
        Definition(mod, """{"Files":{}}""", $"[{Group("Idle on", "on")},{Group("No IVCS", "plain")}]");
        mod.File("on/hyur.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("on/lala.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101));
        mod.File("plain/hyur.pap", BuildPap([("cbem_pose03_1lp", 0)], havokSize: 24));
        mod.File("plain/lala.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101, havokSize: 24));
        var game = Game();
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Loop5.Replace("c0101", "c1101")] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        var request = SlotGroupRequest(ConversionOutputMode.InPlace) with { SourceContainer = new ContainerAddress(0, 0) };

        var plan = Planner(game).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "versions_left_out" && d.Message.Contains("'No IVCS / Lalafell'")),
            "the other group's version is named as left out");
        var held = plan.Result.Groups.Where(g => g.Name.StartsWith("Standing idle (", StringComparison.Ordinal))
            .SelectMany(g => SlotOptions(g)["Standing idle 3"])
            .ToDictionary(e => e.Key, e => e.Value);
        Assert.Equal(@"on\hyur.pap", held[Loop3]);
        Assert.Equal(@"on\lala.pap", held[lala3]);
        Assert.True(plan.Diagnostics.Single(d => d.Code == "no_race_file").Message.EndsWith("pose03_loop for it is left out there."),
            "the Lalafell idle stays in the option for its own slot");
    }

    private static void SwapSkipsRaceWithoutFile()
    {
        using var mod = new TempDir();
        var loop = Loop3.Replace("c0101", "c0801");
        Definition(mod, $$$"""{"Files":{"{{{loop}}}":"loop.pap","{{{Loop3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        // c0801 has no pose05 of its own: the game plays c0101's and never asks for one, so only
        // c0101 gets the swapped file, and c0801's is removed with the rest.
        var plan = new AnimationConversionPlanner(Game(), race => race == 801 ? (ushort)101 : null, null)
            .Plan(mod.Path, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5)));
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Miqo'te") &&
                                              d.Message.Contains("removed")), "the skipped race is explained");
        Assert.Equal(new[] { Loop5 }, plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
        var write = plan.Files.Single(f => f.Operation == LocalFileOperation.Write);
        Assert.Equal("cbem_pose05_1lp", new PapFile(write.Content!).Entries[0].Name);

        // A new mod leaves the race out of every slot it has no file of its own in.
        var several = new AnimationConversionPlanner(Game(), _ => null, null).Plan(mod.Path,
            SlotRequest(ConversionOutputMode.NewMod, ("Standing idle (default)", Idle0, null), ("Standing idle 5", Loop5, Start5)));
        Assert.Unblocked(several);
        Assert.True(several.Diagnostics.Count(d => d.Code == "no_race_file" && d.Message.Contains("left out")) == 2,
            "explained for each slot");
        Assert.Equal(new[] { Idle0, Loop5 }.Order().ToArray(),
            several.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    private static void SwapWritingNothingIsRefused()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        // The game has no idle 5 files, so no race has anything to convert to.
        var game = Game();
        game.Files.Remove(Loop5);
        game.Files.Remove(Start5);
        var request = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5));

        // Converting in place would delete the mod's only idle and write none: refused.
        var plan = Planner(game).Plan(mod.Path, request);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "nothing_written" && d.IsBlocker), "the empty swap is a blocker");

        // Keeping the original loses nothing, so the plan stands (with its warning).
        var kept = Planner(game).Plan(mod.Path, request with { KeepOriginal = true });
        Assert.True(!kept.Diagnostics.Any(d => d.Code == "nothing_written"), "nothing is removed, so nothing is refused");
    }

    private static void SwapFromDefaultIdle()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Idle0}}}":"idle.pap"}}""");
        mod.File("idle.pap", BuildPap([("cbna_add_dmg_f", 0), ("cbnm_id0", 0)]));
        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var request = new AnimationConversionRequest([Location(Idle0)], AnimationOperation.Swap, ConversionOutputMode.NewMod, "test")
        {
            Variants = [new AnimationSwapVariant("Standing idle 5", ImmutableDictionary<string, string>.Empty.Add(Location(Idle0), Location(Loop5)))],
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var output = new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write).Content!);
        Assert.Equal(["cbna_add_dmg_f", "cbem_pose05_1lp"], output.Entries.Select(e => e.Name));
        Assert.Equal(["cbna_add_dmg_f", "cbem_pose05_1lp"], PapTimeline.ReadStrings(output.ToArray()).Select(s => s.Value));
    }
}
