using System.Collections.Immutable;
using UniversalModConverter.Core;
using static AnimationAssets;

/// <summary>PAP editing, idle slots, retarget math and the animation planner on synthetic files.</summary>
internal static partial class AnimationTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("A new mod of an animation leaves the mod's IMC groups behind", AnimationNewModDropsImcGroups),
        ("A new mod leaves out the options nothing converted is in", NewModDropsEmptyOptions),
        ("A new mod that is left with one option has no groups", LoneOptionNeedsNoGroup),
        ("A new mod renames the options named after the slot they were in", OptionsNamedAfterTheirSlot),
        ("A key written in any case moves", SwapKeyCase),
        ("Every animation conversion of a run removes its own unused files", RunRemovesEveryOrphan),
        .. PerMode("A group per emote brings each version's effects along", VersionGroupsBringCompanions),
        .. PerMode("An emote choice brings the chosen version's effects along", EmoteChoiceBringsCompanions),
        .. PerMode("A group per version brings its version's effects along", GroupPerVersionBringsCompanions),
        .. PerMode("Slot groups bring each race's sounds along", SlotGroupsBringCompanions),
        .. PerMode("A group that switches a version's sound off still does", CompanionsLeaveASwitchAlone),
        .. PerMode("Another dance with its own sound at the same path is no switch", ADanceBesideIsNoSwitch),
        .. PerMode("An option of the dance's own group still mutes it", AnOptionBesideMutesTheDance),
        .. PerMode("An option that mutes the dance and its effect still does", AnEffectBesideTheMuteIsNoDance),
        .. PerMode("A choice of songs for one animation stays a choice", CompanionsOfASharedAnimationStay),
        .. PerMode("A version keeps Default's sound where another version has its own", DefaultSoundBesideAnotherVersions),
        .. Branches,
        .. SlotTests,
        .. EmoteTests,
        .. VersionTests,
        .. CompanionTests,
        .. LoadTableTests,
        .. FollowerTests,
        .. ExpressionTests,
    ];

    /// <summary>A mod that writes its keys in another case still has the moved one removed.</summary>
    private static void SwapKeyCase()
    {
        using var mod = new TempDir();
        var shouting = "Chara/Human" + Loop3["chara/human".Length..];
        Definition(mod, $$$"""{"Files":{"{{{shouting}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));

        var moved = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5)));
        Assert.Unblocked(moved);
        Assert.Equal(new[] { Loop5, Start5 }, moved.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    /// <summary>
    /// Converting in place removes the files nothing plays any more, for every conversion of a
    /// run and not only the first.
    /// </summary>
    private static void RunRemovesEveryOrphan()
    {
        const string loop7 = "chara/human/c0101/animation/a0001/bt_common/emote/pose07_loop.pap";
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap","{{{Idle0}}}":"anim\\idle.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        mod.File("anim/idle.pap", BuildPap([("cbnm_id0", 0)]));
        var game = Game();
        game.Files["chara/action/emote/pose07_loop.tmb"] = ActionTimeline("cbem_pose07_1lp");
        game.Files[loop7] = BuildPap([("cbem_pose07_1lp", 0)]);

        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
        var merger = new ModPlanMerger(context);
        var slot = merger.Add("pose 3 → 5", [Location(Loop3), Location(Start3)],
            ctx => Planner(game).Plan(ctx, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5))));
        var idle = merger.Add("idle → 7", [Location(Idle0)], ctx => Planner(game).Plan(ctx,
            new AnimationConversionRequest([Location(Idle0)], AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
            {
                Variants = [new AnimationSwapVariant("Standing idle 7", ImmutableDictionary<string, string>.Empty.Add(Location(Idle0), Location(loop7)))],
            }));
        Assert.True(!slot.Rejected && !idle.Rejected, string.Join(" ", slot.Diagnostics.Concat(idle.Diagnostics).Select(d => d.Message)));
        context.RunFinalizers();

        var deleted = merger.Build().Files.Where(f => f.Operation == LocalFileOperation.Delete)
            .Select(f => f.Destination.Replace('\\', '/')).Order().ToArray();
        Assert.Equal(new[] { "anim/idle.pap", "anim/loop.pap", "anim/start.pap" }, deleted);
    }

    /// <summary>
    /// A new mod made from an animation carries none of the mod's IMC groups: one changes an
    /// item's metadata even without files, and none of them is about the animation.
    /// </summary>
    private static void AnimationNewModDropsImcGroups()
    {
        using var mod = new TempDir();
        using var output = new TempDir(create: false);
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""", """
            [{"Type":"Imc","Id":"33333333-3333-3333-3333-333333333333","Name":"Hood",
              "Identifier":{"PrimaryId":6001,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Head","BodySlot":"Unknown"},
              "DefaultEntry":{"MaterialId":2,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0},
              "Options":[{"Id":"a3333333-3333-3333-3333-333333333333","Name":"Up","AttributeMask":1}]}]
            """);
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));

        var plan = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
        Assert.Unblocked(plan);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Idle 5");

        var result = PenumbraMod.Load(output.Path);
        Assert.Equal(0, result.Groups.Count);
        Assert.Equal(new[] { Loop5, Start5 }, result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    /// <summary>
    /// A new mod leaves out the options nothing converted is in: every one of a multi-select group
    /// that no condition names, and all but one, the way to switch it off, of a single-select
    /// group. What is on by default stays on.
    /// </summary>
    private static void NewModDropsEmptyOptions()
    {
        using var mod = new TempDir();
        using var output = new TempDir(create: false);
        const string named = "a1111111-1111-1111-1111-111111111111";
        Definition(mod, "{}", $$$"""
            [{"Type":"Multi","Name":"Idles","DefaultSettings":13,"Options":[
               {"Name":"Zero","Files":{"{{{Idle0}}}":"anim\\idle.pap"}},
               {"Name":"Placeholder"},
               {"Name":"Three","Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}},
               {"Name":"Named","Id":"{{{named}}}","Files":{"{{{Idle0}}}":"anim\\idle.pap"}}]},
             {"Type":"Single","Name":"Style","DefaultSettings":3,"Condition":{"Setting":"{{{named}}}"},"Options":[
               {"Name":"A","Files":{"{{{Idle0}}}":"anim\\idle.pap"}},
               {"Name":"Off"},
               {"Name":"B","Files":{"{{{Idle0}}}":"anim\\idle.pap"}},
               {"Name":"Three","Files":{"{{{Loop3}}}":"anim\\loop.pap"}}]},
             {"Type":"Single","Name":"Default off","DefaultSettings":1,"Options":[
               {"Name":"A","Files":{"{{{Idle0}}}":"anim\\idle.pap"}},
               {"Name":"Off"},
               {"Name":"Three","Files":{"{{{Loop3}}}":"anim\\loop.pap"}}]}]
            """);
        mod.File("anim/idle.pap", BuildPap([("cbnm_id0", 0)]));
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));

        var plan = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
        Assert.Unblocked(plan);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Idle 5");

        Assert.Equal(new[] { "Idles: Three, Named = 3", "Style: Off, Three = 1", "Default off: Off, Three = 0" },
            PenumbraMod.Load(output.Path).Groups.Select(g =>
                $"{g.Name}: {string.Join(", ", g.Options.Select(o => Json.GetString(o["Name"])))} = {Json.GetInt(g.Node["DefaultSettings"], -1)}").ToArray());
        Assert.True(plan.Changes.Any(c => c.Category == "Group" && c.Scope == "Idles / Placeholder"), "the preview names what is left out");
    }

    /// <summary>
    /// Where all a new mod holds comes from one option, it has no groups, whether that option was
    /// in a multi-select or a single-select group and however it was set by default.
    /// </summary>
    private static void LoneOptionNeedsNoGroup()
    {
        foreach (var type in new[] { "Multi", "Single" })
        {
            using var mod = new TempDir();
            using var output = new TempDir(create: false);
            Definition(mod, "{}", $$$"""
                [{"Type":"{{{type}}}","Name":"Idles","DefaultSettings":0,"Options":[
                   {"Name":"Idle 0","Files":{"{{{Idle0}}}":"anim\\idle.pap"}},
                   {"Name":"Idle 3","Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}]}]
                """);
            mod.File("anim/idle.pap", BuildPap([("cbnm_id0", 0)]));
            mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
            mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));

            var plan = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
            Assert.Unblocked(plan);
            ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Idle 5");

            var result = PenumbraMod.Load(output.Path);
            Assert.Equal(0, result.Groups.Count);
            Assert.Equal(new[] { Loop5, Start5 }, result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
        }
    }

    /// <summary>
    /// An option of a new mod called exactly what its idle slot is takes the name of the new slot,
    /// also where two slots of a run trade places. Other names stay, and so does one whose new
    /// name another option has, or which holds another idle as well.
    /// </summary>
    private static void OptionsNamedAfterTheirSlot()
    {
        static string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        string three = $"\"{Loop3}\":\"anim\\\\three.pap\"", five = $"\"{Loop5}\":\"anim\\\\five.pap\"";
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Multi","Name":"Traded","Options":[
               {"Name":"Idle 3","Files":{{{{three}}}}},{"Name":"idle 5","Files":{{{{five}}}}},
               {"Name":"Standing idle 3","Files":{{{{three}}}}},{"Name":"Idle 3 (VFX)","Files":{{{{three}}}}},{"Name":"Idle 30","Files":{{{{three}}}}}]},
             {"Type":"Multi","Name":"Taken","Options":[
               {"Name":"Idle 3","Files":{{{{three}}}}},{"Name":"Idle 5","Files":{{{{three}}}}}]},
             {"Type":"Multi","Name":"Both","Options":[
               {"Name":"Idle 3","Files":{{{{three}}},{{{five}}}}},{"Name":"Other","Files":{{{{three}}}}}]}]
            """);
        mod.File("anim/three.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/five.pap", BuildPap([("cbem_pose05_1lp", 0)]));

        var context = new ModPlanContext(mod.Path, ConversionOutputMode.NewMod, shared: true);
        var merger = new ModPlanMerger(context);
        foreach (var (from, to, label) in new[] { (Loop3, Loop5, "Standing idle 5"), (Loop5, Loop3, "Standing idle 3") })
        {
            var added = merger.Add(label, [Location(from)], ctx => Planner(Game()).Plan(ctx,
                new AnimationConversionRequest([Location(from)], AnimationOperation.Swap, ConversionOutputMode.NewMod, label)
                {
                    Variants = [new AnimationSwapVariant(label, ImmutableDictionary<string, string>.Empty.Add(Location(from), Location(to)))],
                }));
            Assert.True(!added.Rejected, string.Join(" ", added.Diagnostics.Select(d => d.Message)));
        }
        context.RunFinalizers();

        Assert.Equal(new[]
        {
            "Traded: Idle 5, idle 3, Standing idle 5, Idle 3 (VFX), Idle 30", "Taken: Idle 3, Idle 5", "Both: Idle 3, Other",
        }, context.Result.Groups.Select(g => $"{g.Name}: {string.Join(", ", g.Options.Select(o => Json.GetString(o["Name"])))}").ToArray());
    }

    private const string BoxLoop = "chara/human/c0101/animation/a0001/bt_common/emote/loop_emot14_loop.pap";
    private const string BoxStart = "chara/human/c0101/animation/a0001/bt_common/emote/loop_emot14_start.pap";

    private static string BodyLocation(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);

    /// <summary>A game with /Box's loop and its timeline but, like most looped emotes, no start file.</summary>
    private static FakeGame BoxGame()
    {
        var game = Game();
        game.Files[BoxLoop] = BuildPap([("cbem_loop_emot14_1lp", 0)]);
        game.Files["chara/action/emote/loop_emot14_loop.tmb"] = ActionTimeline("cbem_loop_emot14_1lp");
        return game;
    }

    private static string Female(string path) => path.Replace("/c0101/", "/c0201/");

    private static void Definition(TempDir mod, string defaultData, string? groups = null)
        => mod.Json("meta.json", "{\"FileVersion\":4,\"Name\":\"Idle\",\"DefaultData\":" + defaultData +
                                 (groups == null ? "" : ",\"Groups\":" + groups) + "}");

    /// <summary>The slots of a slot-group request: the default idle, the idle's own slot 3 (ticked) and slot 5.</summary>
    private static AnimationConversionRequest SlotGroupRequest(ConversionOutputMode mode)
        => SlotRequest(mode, ("Standing idle (default)", Idle0, null), ("Standing idle 3", Loop3, Start3), ("Standing idle 5", Loop5, Start5)) with
        {
            SlotGroupName = "Standing idle",
            StaysAtSource = true,
        };

    /// <summary>A slot group's options by name, each with the game paths it maps and their files.</summary>
    private static Dictionary<string, Dictionary<string, string>> SlotOptions(ModGroup group)
        => group.Containers.ToDictionary(c => Json.GetString(c.Node["Name"])!,
            c => c.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local)));

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static AnimationConversionPlanner Planner(IGameFileProvider game) => new(game, _ => null, null);

    private static AnimationConversionRequest SlotRequest(ConversionOutputMode mode, params (string Label, string Loop, string? Start)[] slots)
    {
        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var variants = slots.Select(s =>
        {
            var map = ImmutableDictionary.CreateBuilder<string, string>();
            map[Location(Loop3)] = Location(s.Loop);
            if (s.Start != null) map[Location(Start3)] = Location(s.Start);
            var roles = ImmutableDictionary.CreateBuilder<string, string>();
            roles[Location(Loop3)] = "looping";
            roles[Location(Start3)] = "start";
            return new AnimationSwapVariant(s.Label, map.ToImmutable()) { SourceRoles = roles.ToImmutable() };
        }).ToImmutableArray();
        return new AnimationConversionRequest([Location(Loop3), Location(Start3)], AnimationOperation.Swap, mode, "test")
        {
            Variants = variants,
        };
    }

    private static PapPath Pap(ushort race, string key)
        => new(race, "a0001", "bt_common", key);

    private static string[] Keys(AnimationConversionPlan plan)
        => [.. plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order()];

    /// <summary>The bytes a plan writes for <paramref name="gamePath"/> in the default container.</summary>
    private static PapFile WrittenAt(AnimationConversionPlan plan, string gamePath)
    {
        var local = plan.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == gamePath).Local;
        return new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(local)).Content!);
    }

    private const string Box = "emote/loop_emot14_loop";

    /// <summary>Writes a new mod's plan out and verifies it.</summary>
    private static int AnimationConversionVerifierIssues(TempDir mod, AnimationConversionPlan plan)
    {
        using var output = new TempDir(create: false);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Verified");
        return AnimationConversionVerifier.Verify(output.Path, plan).Count;
    }

    private const string Cheer = "emote_sp/sp49_loop";
    private const string Dance = "emote/dance16_loop";

    private static AnimationConversionRequest CheerToDance(ConversionOutputMode mode)
        => new([Pap(101, Cheer).Location], AnimationOperation.Swap, mode, "test")
        {
            Variants = [new AnimationSwapVariant("Bee's Knees", ImmutableDictionary<string, string>.Empty.Add(Pap(101, Cheer).Location, Pap(101, Dance).Location))],
        };

    private static string CheersGroup(string cheer, string? second = null, string? blueSecond = null)
        => $$$"""
            [{"Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{cheer}}}":"Green\\cheer.pap"{{{(second == null ? "" : $",\"{second}\":\"Green\\\\second.pap\"")}}}}},
              {"Name":"Blue","Files":{"{{{cheer}}}":"Blue\\cheer.pap"{{{(blueSecond == null ? "" : $",\"{blueSecond}\":\"Blue\\\\second.pap\"")}}}}}]}]
            """;

    private const string Dance2 = "emote/dance17_loop";

    /// <summary>A game where Midlander and Lalafell males each have the cheer and two dances of their own, and no race borrows.</summary>
    private static FakeGame TwoRaceDanceGame()
    {
        var game = new FakeGame();
        game.Files["chara/action/emote_sp/sp49_loop.tmb"] = ActionTimeline("cbem_sp49_1lp");
        game.Files["chara/action/emote/dance16_loop.tmb"] = ActionTimeline("cbem_dance16_1lp");
        game.Files["chara/action/emote/dance17_loop.tmb"] = ActionTimeline("cbem_dance17_1lp");
        foreach (var race in new ushort[] { 101, 1101 })
        {
            game.Files[Pap(race, Cheer).GamePath] = BuildPap([("cbem_sp49_1lp", 0)], model: race);
            game.Files[Pap(race, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: race);
            game.Files[Pap(race, Dance2).GamePath] = BuildPap([("cbem_dance17_1lp", 0)], model: race);
        }
        return game;
    }

    private static AnimationConversionRequest CheerTo(string label, string dance)
        => new([Pap(101, Cheer).Location], AnimationOperation.Swap, ConversionOutputMode.InPlace, $"Cheer Jump → {label}")
        {
            Variants = [new AnimationSwapVariant(label, ImmutableDictionary<string, string>.Empty.Add(Pap(101, Cheer).Location, Pap(101, dance).Location))],
        };

    private static FakeGame Game()
    {
        var game = new FakeGame();
        // Like the game's: the default idle also holds an additive hit reaction.
        game.Files[Idle0] = BuildPap([("cbna_add_dmg_f", 0), ("cbnm_id0", 0)]);
        game.Files["chara/action/normal/idle.tmb"] = ActionTimeline("cbnm_id0");
        game.Files["chara/action/emote/pose03_loop.tmb"] = ActionTimeline("cbem_pose03_1lp");
        game.Files["chara/action/emote/pose05_loop.tmb"] = ActionTimeline("cbem_pose05_1lp");
        game.Files[Loop3] = BuildPap([("cbem_pose03_1lp", 0)]);
        game.Files[Start3] = BuildPap([("cbem_pose03_1st", 0)]);
        game.Files[Loop5] = BuildPap([("cbem_pose05_1lp", 0)]);
        game.Files[Start5] = BuildPap([("cbem_pose05_1st", 0)]);
        return game;
    }

    private sealed class FakeRetargeter : IAnimationRetargeter
    {
        public string? Reason { get; init; }
        public string? Source { get; init; }
        public Func<ushort, Exception?> Fails { get; init; } = _ => null;
        public List<RetargetRequest> Requests { get; } = [];
        public int Calls => Requests.Count;
        public string? UnavailableReason => Reason;

        public RetargetedPap Retarget(RetargetRequest request)
        {
            Requests.Add(request);
            if (Fails(request.TargetRace) is { } failure) throw failure;
            return new RetargetedPap(new PapFile(request.Pap).WithModel(request.TargetRace, 0), ["test note"], Source);
        }
    }
}
