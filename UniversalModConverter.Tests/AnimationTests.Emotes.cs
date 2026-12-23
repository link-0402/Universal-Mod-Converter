using System.Collections.Immutable;
using UniversalModConverter.Core;
using static AnimationAssets;

internal static partial class AnimationTests
{
    private static (string Name, Action Run)[] EmoteTests =>
    [
        ("Swaps of one animation to several emotes become one choice", SwapsToSeveralEmotesBecomeAChoice),
        ("Every version of an emote becomes an option of each emote's group", EveryVersionBecomesAnOptionPerEmote),
        ("Every version of an emote gets a group, the emotes its options, every race in each", EveryVersionGetsAGroupOfEmotes),
        ("Every version is offered for two options, a group per version first where the mod is laid out so", EveryVersionDefaults),
        ("An animation with no counterpart is explained in plain words", UnpairedIsExplained),
        ("An emote choice holds every race's files in each option", EmoteChoiceHoldsEveryRace),
        ("A race chosen without a file for the slot groups plays Default's, not another option's", ChosenVersionFallsBackToDefault),
        ("A group that also chooses other emotes keeps its name", MixedGroupKeepsItsName),
        ("One file for several races is written and copied once", SharedSourceIsWrittenOnce),
        ("A new mod numbers a group only while another keeps its name", NewModNumbersOnlyTakenNames),
    ];

    /// <summary>
    /// Plain swaps of one animation to different emotes, planned together, become one swap whose
    /// destinations are the options of one group; anything else about them that differs,
    /// another kind of conversion, slot groups or a face keeps them apart.
    /// </summary>
    private static void SwapsToSeveralEmotesBecomeAChoice()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop), BodyLocation(BoxStart)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
            };
        var toThree = Swap("/Three", Loop3, Start3);
        var toFive = Swap("/Five", Loop5, Start5);
        var face = new AnimationConversionRequest(["f0002/nonresident/smile"], AnimationOperation.Swap, ConversionOutputMode.InPlace, "face")
        {
            Variants = [new AnimationSwapVariant("/Grin", ImmutableDictionary<string, string>.Empty.Add("f0002/nonresident/smile", "f0002/nonresident/grin"))],
        };
        var retarget = new AnimationConversionRequest(sources, AnimationOperation.Retarget, ConversionOutputMode.InPlace, "retarget");
        string Groups(params AnimationConversionRequest?[] requests)
            => string.Join(" ", AnimationSwapChoices.Group(requests, ConversionOutputMode.InPlace).Select(g => string.Join(",", g)));

        Assert.Equal("0,2 1", Groups(toThree, null, toFive));
        Assert.Equal("0,2 1", Groups(toThree, toThree with { Description = "again" }, toFive));
        Assert.Equal("0 1", Groups(toThree, toFive with { Expression = new ExpressionDonor("/Smile", "smile") }));
        Assert.Equal("0 1", Groups(toThree, toFive with { TargetRaces = [201] }));
        Assert.Equal("0 1", Groups(toThree, toFive with { SlotGroupName = "Standing idle" }));
        Assert.Equal("0 1", Groups(toThree, retarget));
        Assert.Equal("0 1", Groups(face, face with { Description = "face 2" }));
        Assert.Equal("0,1", Groups(toThree, toFive with { SourceContainer = new ContainerAddress(0, 1) }));
        Assert.Equal("0 1", Groups(toThree with { SourceContainer = new ContainerAddress(0, 2) }, toFive with { SourceContainer = new ContainerAddress(0, 1) }));

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{BoxLoop}}}":"anim\\loop.pap","{{{BoxStart}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)]));
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var request = AnimationSwapChoices.Combine([toThree, toFive], mode, "/Box");
            Assert.True(request.InSlotGroups, "two emotes make a choice");
            var plan = Planner(BoxGame()).Plan(mod.Path, request);
            Assert.Unblocked(plan, $"{mode}");
            var group = plan.Result.Groups.Single();
            Assert.Equal("Single", Json.GetString(group.Node["Type"]));
            Assert.Equal("/Box", group.Name);
            Assert.Equal("Choose the emote this animation plays as. Created by Universal Mod Converter.", Json.GetString(group.Node["Description"]));
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "/Three", "/Five" }, options.Keys.ToArray());
            Assert.Equal(new[] { Loop5, Start5 }.Order().ToArray(), options["/Five"].Keys.Order().ToArray());
            Assert.Equal(mode == ConversionOutputMode.AddToMod ? new[] { BoxLoop, BoxStart } : [], Keys(plan));
        }
    }

    /// <summary>
    /// A mod whose options each hold their own version of an emote, swapped to several emotes with
    /// every version: each emote gets a group of its own with "-" and an option per version, named
    /// after its option. A version that cannot be renamed is left out with a warning. Converting in
    /// place or adding to the mod, the versions stay in their group, named after its emote, which
    /// still plays each of them.
    /// </summary>
    private static void EveryVersionBecomesAnOptionPerEmote()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
            };
        var toThree = Swap("/Three", Loop3, Start3);
        var toFive = Swap("/Five", Loop5, Start5);
        string Groups(params AnimationConversionRequest?[] requests)
            => string.Join(" ", AnimationSwapChoices.Group(requests, ConversionOutputMode.InPlace).Select(g => string.Join(",", g)));
        Assert.Equal("0,1", Groups(toThree, toFive));
        Assert.Equal("0,1", Groups(toThree, toFive with { EveryVersion = false }));
        Assert.Equal("0 1", Groups(toThree, toFive with { EveryVersion = false, SourceContainer = new ContainerAddress(0, 1) }));

        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dances","Options":[
              {"Name":"Off"},
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Dances\\Sway\\loop.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Dances\\Spin\\loop.pap"}},
              {"Name":"Broken","Files":{"{{{BoxLoop}}}":"Dances\\Broken\\loop.pap"}}]}]
            """);
        mod.File("Dances/Sway/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("Dances/Spin/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        mod.File("Dances/Broken/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 1)]));

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            var request = AnimationSwapChoices.Combine([toThree, toFive], mode, "/Box");
            Assert.True(request.EveryVersion, "every version carries over");
            var plan = Planner(BoxGame()).Plan(mod.Path, request);
            Assert.Unblocked(plan, $"{mode}");
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_skipped" && d.Message.Contains("Broken")),
                string.Join(" ", plan.Diagnostics.Select(d => d.Code)));

            var dances = plan.Result.Groups.SingleOrDefault(g => g.Name == "/Box");
            var created = plan.Result.Groups.Where(g => g != dances).ToList();
            Assert.Equal(new[] { "/Three", "/Five" }, created.Select(g => g.Name).ToArray());
            // The group the versions came from sorts among the new ones.
            Assert.Equal(dances == null ? new[] { "/Three", "/Five" } : ["/Box", "/Three", "/Five"],
                plan.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in created)
            {
                Assert.Equal("Single", group.Type);
                Assert.Equal($"Choose the version played as {group.Name}. Created by Universal Mod Converter.", Json.GetString(group.Node["Description"]));
                var options = SlotOptions(group);
                Assert.Equal(new[] { "-", "Sway", "Spin" }, options.Keys.ToArray());
                var loop = group.Name.StartsWith("/Three") ? Loop3 : Loop5;
                Assert.Equal(new[] { loop }, options["Sway"].Keys.ToArray());
                Assert.True(options["Sway"][loop] != options["Spin"][loop], "each version keeps a file of its own");
                var written = plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                    GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(options["Spin"][loop]));
                Assert.Equal(loop == Loop3 ? "cbem_pose03_1lp" : "cbem_pose05_1lp", new PapFile(written.Content!).Entries.Single().Name);
            }

            // The group the versions came from, where it stays, is named after its emote and starts with "-".
            Assert.True(plan.Result.Groups.All(g => g.Name != "Dances"), "the source group is renamed or gone");
            var left = dances?.Containers.Where(c => !c.IsEmpty).Select(c => Json.GetString(c.Node["Name"])).ToArray() ?? [];
            if (mode == ConversionOutputMode.NewMod)
                Assert.True(dances == null, "a new mod holds only the new groups");
            else
                Assert.Equal(new[] { "Sway", "Spin", "Broken" }, left); // the source emote still plays every version
            if (mode == ConversionOutputMode.InPlace)
                Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "no version's file goes");
            if (dances != null)
            {
                Assert.Equal(new[] { "-", "Off", "Sway", "Spin", "Broken" }, dances.Options.Select(o => Json.GetString(o["Name"])).ToArray());
                Assert.Equal(1, Json.GetInt(dances.Node["DefaultSettings"], 0));
                Assert.Equal("Choose the version played as /Box. Created by Universal Mod Converter.", Json.GetString(dances.Node["Description"]));
            }
        }

        // One emote alone gets its group too, and two emotes sharing a file leave it to the first.
        var alone = Planner(BoxGame()).Plan(mod.Path, toThree.ForMode(ConversionOutputMode.AddToMod));
        Assert.Unblocked(alone);
        Assert.Equal(new[] { "/Box", "/Three" }, alone.Result.Groups.Select(g => g.Name).ToArray());
        var alias = Swap("/Alias", Loop3, Start3);
        var shared = Planner(BoxGame()).Plan(mod.Path, AnimationSwapChoices.Combine([toThree, alias], ConversionOutputMode.AddToMod, "/Box"));
        Assert.Unblocked(shared);
        Assert.True(shared.Result.Groups.All(g => !g.Name.StartsWith("/Alias")), "the second group would fight the first over the file");
        Assert.True(shared.Diagnostics.Any(d => d.Code == "shared_destination"), string.Join(" ", shared.Diagnostics.Select(d => d.Code)));
        Assert.True(shared.Diagnostics.Any(d => d.Code == "version_copies"), "the plan says how much it writes");
    }

    /// <summary><see cref="BoxGame"/> with Midlander females too: /Box, /Three and /Five for both races.</summary>
    private static FakeGame TwoRaceBoxGame()
    {
        var game = BoxGame();
        foreach (var path in new[] { BoxLoop, Loop3, Start3, Loop5, Start5 })
            game.Files[Female(path)] = game.Files[path];
        return game;
    }

    /// <summary>
    /// Every version as an option, a group per version: each version gets one single-select group
    /// for every race, named after its option, with "-", an option for /Box that plays the version as
    /// it is, and an option per emote, all at one priority above the mod's others. Sway's Midlander
    /// female has no start, so Default's fills in; Spin has no Midlander female at all, so its group
    /// plays only the male's. Broken cannot be renamed, so its group plays it only as /Box.
    /// Converting in place, every version leaves the source group, which goes; adding to the mod
    /// keeps it as it is, unrenamed.
    /// </summary>
    private static void EveryVersionGetsAGroupOfEmotes()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop), BodyLocation(BoxStart)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
                GroupPerVersion = true,
            };
        var toThree = Swap("/Three", Loop3, Start3);
        var toFive = Swap("/Five", Loop5, Start5);
        string Groups(params AnimationConversionRequest?[] requests)
            => string.Join(" ", AnimationSwapChoices.Group(requests, ConversionOutputMode.InPlace).Select(g => string.Join(",", g)));
        Assert.Equal("0,1", Groups(toThree, toFive));
        Assert.Equal("0 1", Groups(toThree, toFive with { GroupPerVersion = false }));
        Assert.Equal("0,1", Groups(toThree, toFive with { EveryVersion = false, GroupPerVersion = false }));
        Assert.True(AnimationSwapChoices.Combine([toFive with { EveryVersion = false, GroupPerVersion = false }, toThree],
            ConversionOutputMode.InPlace, "/Box").GroupPerVersion, "the layout carries over");
        Assert.True(!AnimationSwapChoices.Combine([toThree with { EveryVersion = false }], ConversionOutputMode.InPlace, "/Box").GroupPerVersion,
            "only every version has a layout");

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Female(BoxStart)}}}":"Default\\start.pap"}}""", $$$"""
            [{"Type":"Single","Name":"Dances","Priority":3,"Options":[
              {"Name":"Off"},
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Dances\\Sway\\loop.pap","{{{Female(BoxLoop)}}}":"Dances\\Sway\\female.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Dances\\Spin\\loop.pap"}},
              {"Name":"Broken","Files":{"{{{BoxLoop}}}":"Dances\\Broken\\loop.pap"}}]}]
            """);
        mod.File("Default/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)]));
        mod.File("Dances/Sway/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("Dances/Sway/female.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 20));
        mod.File("Dances/Spin/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        mod.File("Dances/Broken/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 1)]));

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            var request = AnimationSwapChoices.Combine([toThree, toFive], mode, "/Box");
            Assert.True(request is { EveryVersion: true, GroupPerVersion: true }, "the layout carries over");
            var plan = Planner(TwoRaceBoxGame()).Plan(mod.Path, request);
            Assert.Unblocked(plan, $"{mode}");
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_skipped" && d.Message.Contains("Broken")),
                string.Join(" ", plan.Diagnostics.Select(d => d.Code)));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_groups" && d.Message.Contains("lower in the list")),
                string.Join(" ", plan.Diagnostics.Select(d => d.Code)));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_copies"), "the plan says how much it writes");

            var created = plan.Result.Groups.Where(g => g.Name is "Sway" or "Spin" or "Broken").ToList();
            Assert.Equal(new[] { "Sway", "Spin", "Broken" }, created.Select(g => g.Name).ToArray());
            var priority = Json.GetInt(created[0].Node["Priority"], 0);
            Assert.True(created.All(g => Json.GetInt(g.Node["Priority"], 0) == priority), "the version groups share one priority");
            Assert.True(plan.Result.Groups.Except(created).All(g => Json.GetInt(g.Node["Priority"], 0) < priority),
                $"{mode}: the version groups outrank the mod's others");
            foreach (var group in created)
            {
                Assert.Equal("Single", group.Type);
                Assert.Equal(0, Json.GetInt(group.Node["DefaultSettings"], -1));
                Assert.True(Json.GetString(group.Node["Description"])!.StartsWith("Choose the emote "), Json.GetString(group.Node["Description"]) ?? "");
                Assert.Equal(group.Name == "Broken" ? new[] { "-", "/Box" } : ["-", "/Box", "/Three", "/Five"], SlotOptions(group).Keys.ToArray());
            }
            var sway = SlotOptions(created[0]);
            var spin = SlotOptions(created[1]);
            // The option for /Box plays each version as it is, at its own game paths, Default's start filling in.
            string Kept(string local) => mode == ConversionOutputMode.NewMod
                ? GamePath.NormalizeLocal(plan.Files.Single(f => f.Operation == LocalFileOperation.Copy &&
                                                                 GamePath.NormalizeLocal(f.Destination) == local).Source!)
                : local;
            Assert.Equal(new[] { BoxLoop, Female(BoxLoop), Female(BoxStart) }.Order().ToArray(), sway["/Box"].Keys.Order().ToArray());
            Assert.Equal(@"dances\sway\loop.pap", Kept(sway["/Box"][BoxLoop]));
            Assert.Equal(@"dances\sway\female.pap", Kept(sway["/Box"][Female(BoxLoop)]));
            Assert.Equal(@"default\start.pap", Kept(sway["/Box"][Female(BoxStart)]));
            Assert.Equal(new[] { BoxLoop }, spin["/Box"].Keys.ToArray());
            Assert.Equal(@"dances\broken\loop.pap", Kept(SlotOptions(created[2])["/Box"][BoxLoop]));
            // One option spans every race the version has, Default filling in the Midlander female's start.
            Assert.Equal(new[] { Loop3, Female(Loop3), Female(Start3) }.Order().ToArray(), sway["/Three"].Keys.Order().ToArray());
            Assert.Equal(new[] { Loop5, Female(Loop5), Female(Start5) }.Order().ToArray(), sway["/Five"].Keys.Order().ToArray());
            Assert.True(sway["/Three"][Loop3] != sway["/Three"][Female(Loop3)], "each race keeps a file of its own");
            var start = plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                GamePath.NormalizeLocal(f.Destination) == sway["/Five"][Female(Start5)]);
            Assert.Equal("cbem_pose05_1st", new PapFile(start.Content!).Entries.Single().Name);
            // Spin has no Midlander female: its group plays the male's alone.
            Assert.Equal(new[] { Loop3 }, spin["/Three"].Keys.ToArray());
            Assert.Equal(new[] { Loop5 }, spin["/Five"].Keys.ToArray());
            Assert.True(sway["/Three"][Loop3] != spin["/Three"][Loop3], "each version keeps a file of its own");

            // The group the versions came from: kept as it is added to the mod, gone in place, nothing lost.
            Assert.True(plan.Result.Groups.All(g => g.Name != "/Box"), "the source group is never named as a choice");
            var dances = plan.Result.Groups.SingleOrDefault(g => g.Name == "Dances");
            if (mode == ConversionOutputMode.AddToMod)
            {
                Assert.Equal(new[] { "Sway", "Spin", "Broken" },
                    dances!.Containers.Where(c => !c.IsEmpty).Select(c => Json.GetString(c.Node["Name"])).ToArray());
                Assert.Equal(new[] { "Off", "Sway", "Spin", "Broken" }, dances.Options.Select(o => Json.GetString(o["Name"])).ToArray());
                Assert.Equal(new[] { Female(BoxStart) }, Keys(plan));
            }
            else
            {
                Assert.True(dances == null, $"{mode}: every version left the source group");
                Assert.Equal(Array.Empty<string>(), Keys(plan)); // Default's start went into Sway's group
            }
            if (mode == ConversionOutputMode.NewMod)
                Assert.Equal(0, AnimationConversionVerifierIssues(mod, plan)); // the kept files are carried over
            if (mode == ConversionOutputMode.InPlace)
            {
                Assert.True(plan.Changes.Any(c => c.Category == "Group" && c.Scope == "Dances" && c.To.StartsWith("removed")),
                    "the plan says the group goes");
                Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "every version's file is still played");
            }
        }

        // Every version placed, converting in place: the source group goes.
        using var whole = new TempDir();
        Definition(whole, "{}", $$$"""
            [{"Type":"Single","Name":"Dances","Options":[
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Sway\\loop.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Spin\\loop.pap"}}]}]
            """);
        whole.File("Sway/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        whole.File("Spin/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        var moved = Planner(TwoRaceBoxGame()).Plan(whole.Path, AnimationSwapChoices.Combine([toThree, toFive], ConversionOutputMode.InPlace, "/Box"));
        Assert.Unblocked(moved);
        Assert.Equal(new[] { "Sway", "Spin" }, moved.Result.Groups.Select(g => g.Name).ToArray());
        Assert.True(moved.Changes.Any(c => c.Category == "Group" && c.To.StartsWith("removed")), "the plan says the group goes");

        // One emote alone gets a group per version too.
        var alone = Planner(TwoRaceBoxGame()).Plan(mod.Path, toThree.ForMode(ConversionOutputMode.AddToMod));
        Assert.Unblocked(alone);
        Assert.Equal(new[] { "-", "/Box", "/Three" }, SlotOptions(alone.Result.Groups.Single(g => g.Name == "Sway")).Keys.ToArray());

        // Two emotes that load the same file are two options of one group: both keep it.
        var alias = Swap("/Alias", Loop3, Start3);
        var shared = Planner(TwoRaceBoxGame()).Plan(mod.Path, AnimationSwapChoices.Combine([toThree, alias], ConversionOutputMode.AddToMod, "/Box"));
        Assert.Unblocked(shared);
        Assert.True(!shared.Diagnostics.Any(d => d.Code == "shared_destination"), string.Join(" ", shared.Diagnostics.Select(d => d.Code)));
        var both = SlotOptions(shared.Result.Groups.Single(g => g.Name == "Sway"));
        Assert.Equal(new[] { "-", "/Box", "/Three", "/Alias" }, both.Keys.ToArray());
        Assert.Equal(both["/Three"][Loop3], both["/Alias"][Loop3]);
    }

    /// <summary>
    /// Every version is offered where two options of the mod at least hold the animation, of one
    /// group or several: one option beside Default (a speed choice) stays a plain swap. A group per
    /// version is the layout chosen first only where every version sits alone in a group of its own,
    /// in an option named after the emote.
    /// </summary>
    private static void EveryVersionDefaults()
    {
        Assert.True(!AnimationSwapChoices.HasVersions([ContainerAddress.Default, new ContainerAddress(0, 1)]), "one option beside Default");
        Assert.True(AnimationSwapChoices.HasVersions([new ContainerAddress(0, 1), new ContainerAddress(1, 0)]), "two options");
        Assert.True(AnimationSwapChoices.InGroupsPerVersion(
            [(ContainerAddress.Default, "Default"), (new ContainerAddress(0, 1), "80s / Ball Dance"), (new ContainerAddress(1, 1), "Arcadia / ball dance")],
            "Ball Dance"), "laid out a group per version");
        Assert.True(!AnimationSwapChoices.InGroupsPerVersion(
            [(new ContainerAddress(0, 1), "Speed / Fast"), (new ContainerAddress(1, 1), "Arcadia / Ball Dance")], "Ball Dance"),
            "an option named otherwise");
        Assert.True(!AnimationSwapChoices.InGroupsPerVersion(
            [(new ContainerAddress(0, 1), "Dances / Ball Dance"), (new ContainerAddress(0, 2), "Dances / Ball Dance 2")], "Ball Dance"),
            "versions sharing a group");
    }

    private static void UnpairedIsExplained()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap","{{{Start3}}}":"start.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("start.pap", BuildPap([("cbem_pose03_1st", 0)]));

        // Standing idle 5 as a destination with a loop but no start of its own.
        var plan = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, null)));

        var unpaired = plan.Diagnostics.SingleOrDefault(d => d.Code == "unpaired");
        Assert.True(unpaired != null, "The unmatched start animation must be reported.");
        Assert.True(unpaired!.Message.Contains("Standing idle 5 has no start animation of its own"), unpaired.Message);
        Assert.True(unpaired.Message.Contains("removed from the mod"), unpaired.Message);
        Assert.True(!unpaired.Message.Contains("counterpart"), unpaired.Message);
    }

    /// <summary>
    /// Midlander and Lalafell males each have the cheer. Swapped to two dances at once, it goes into
    /// one group named after the cheer, each dance an option that holds both races' files.
    /// </summary>
    private static void EmoteChoiceHoldsEveryRace()
    {
        var (cheer, cheerLala) = (Pap(101, Cheer).GamePath, Pap(1101, Cheer).GamePath);
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{cheer}}}":"anim\\m.pap","{{{cheerLala}}}":"anim\\l.pap"}}""");
        mod.File("anim/m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("anim/l.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101));
        var request = AnimationSwapChoices.Combine([CheerTo("Ball Dance", Dance), CheerTo("Hum", Dance2)], ConversionOutputMode.InPlace, "Cheer Jump");
        Assert.True(request.InSlotGroups && !request.EveryVersion, "an emote choice");
        var plan = new AnimationConversionPlanner(TwoRaceDanceGame(), _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var group = plan.Result.Groups.Single();
        Assert.Equal("Cheer Jump", group.Name);
        var options = SlotOptions(group);
        Assert.Equal(new[] { "-", "Ball Dance", "Hum" }, options.Keys.ToArray());
        foreach (var (label, dance) in new[] { ("Ball Dance", Dance), ("Hum", Dance2) })
            Assert.Equal(new[] { Pap(101, dance).GamePath, Pap(1101, dance).GamePath }.Order().ToArray(), options[label].Keys.Order().ToArray());
        Assert.Equal(Array.Empty<string>(), Keys(plan));
    }

    /// <summary>
    /// Default has /Box for both races, "Slow men" only the men's and "Silly women" only the women's.
    /// With "Slow men" chosen the women play Default's, as they do with it on, where the group is
    /// single-select; the options of a multi-select one stand for each other as before.
    /// </summary>
    private static void ChosenVersionFallsBackToDefault()
    {
        foreach (var (type, folder) in new[] { ("Single", "def"), ("Multi", "silly") })
        {
            using var mod = new TempDir();
            Definition(mod, $$$"""{"Files":{"{{{BoxLoop}}}":"def\\m.pap","{{{Female(BoxLoop)}}}":"def\\f.pap"}}""", $$$"""
                [{"Type":"{{{type}}}","Name":"Style","Options":[
                  {"Name":"Slow men","Files":{"{{{BoxLoop}}}":"slow\\m.pap"}},
                  {"Name":"Silly women","Files":{"{{{Female(BoxLoop)}}}":"silly\\f.pap"}}]}]
                """);
            foreach (var (name, i) in new[] { "def/m", "def/f", "slow/m", "silly/f" }.Select((n, i) => (n, i)))
                mod.File(name + ".pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i));
            var plan = Planner(TwoRaceBoxGame()).Plan(mod.Path,
                BoxToThreeAndFive(ConversionOutputMode.AddToMod, everyVersion: false, from: new ContainerAddress(0, 0)));
            Assert.Unblocked(plan);
            var three = SlotOptions(plan.Result.Groups.Single(g => g.Name == "/Box"))["/Three"];
            Assert.True(three[Loop3].StartsWith(@"slow\"), $"the chosen version: {three[Loop3]}");
            Assert.True(three[Female(Loop3)].StartsWith(folder + @"\"), $"{type}: {three[Female(Loop3)]}");
        }
    }

    /// <summary>
    /// "Style" chooses versions of /Box and of /Three. Swapping each with every version, in one run, must
    /// not name it after either: it only gets "-", once.
    /// </summary>
    private static void MixedGroupKeepsItsName()
    {
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Style","Description":"Mine","Options":[
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"sway_box.pap","{{{Loop3}}}":"sway_three.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"spin_box.pap","{{{Loop3}}}":"spin_three.pap"}}]}]
            """);
        mod.File("sway_box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("spin_box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        mod.File("sway_three.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("spin_three.pap", BuildPap([("cbem_pose03_1lp", 0)], havokSize: 24));
        AnimationConversionRequest Swap(string source, string from, string label, string to)
            => new([BodyLocation(from)], AnimationOperation.Swap, ConversionOutputMode.InPlace, $"{source} → {label}")
            {
                Variants = [new AnimationSwapVariant(label, ImmutableDictionary<string, string>.Empty.Add(BodyLocation(from), BodyLocation(to)))],
                EveryVersion = true,
            };
        var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
        foreach (var request in new[] { Swap("/Box", BoxLoop, "/Five", Loop5), Swap("/Three", Loop3, "/Idle", Idle0) })
        {
            var plan = Planner(BoxGame()).Plan(context, request);
            Assert.Unblocked(plan);
        }
        context.RunFinalizers();
        Assert.Equal(new[] { "Style", "/Five", "/Idle" }, context.Result.Groups.Select(g => g.Name).ToArray());
        var style = context.Result.Groups[0];
        Assert.Equal("Mine", Json.GetString(style.Node["Description"]));
        Assert.Equal(new[] { "-", "Sway", "Spin" }, style.Options.Select(o => Json.GetString(o["Name"])).ToArray());
        Assert.Equal(1, Json.GetInt(style.Node["DefaultSettings"], 0));
    }

    /// <summary>
    /// Each dance is one file for both races: every emote gets one file per dance, and a new mod with a
    /// group per version one copy of each dance for /Box.
    /// </summary>
    private static void SharedSourceIsWrittenOnce()
    {
        foreach (var perVersion in new[] { false, true })
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            using var mod = new TempDir();
            string Option(string name)
                => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}.pap","{{{Female(BoxLoop)}}}":"{{{name}}}.pap"}}""";
            Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}]");
            mod.File("Sway.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
            mod.File("Spin.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
            var plan = Planner(TwoRaceBoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: true, perVersion));
            Assert.Unblocked(plan);
            Assert.Equal(4, plan.Files.Count(f => f.Operation == LocalFileOperation.Write));
            Assert.Equal(perVersion && mode == ConversionOutputMode.NewMod ? 2 : 0, plan.Files.Count(f => f.Operation == LocalFileOperation.Copy));
            var three = SlotOptions(plan.Result.Groups.Single(g => g.Name == (perVersion ? "Spin" : "/Three")))[perVersion ? "/Three" : "Spin"];
            Assert.Equal(new[] { Loop3, Female(Loop3) }.Order().ToArray(), three.Keys.Order().ToArray());
            Assert.Equal(three[Loop3], three[Female(Loop3)]);
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// "Fast" has no hum of its own and plays "Dance"'s, so a new mod keeps the group "Dance" for it: the
    /// version group of that name stays numbered. Nothing of the group "Speed" stays, so its is not.
    /// </summary>
    private static void NewModNumbersOnlyTakenNames()
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dance","Options":[{"Name":"On","Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}}]},
             {"Type":"Single","Name":"Speed","Options":[{"Name":"-"},{"Name":"Fast","Files":{"{{{BoxLoop}}}":"fast.pap"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("fast.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24, timeline: name => Timeline(name, sound: hum)));
        mod.File("hum.scd", [1]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.NewMod, everyVersion: true, perVersion: true));
        Assert.Unblocked(plan);
        Assert.Equal(new[] { "Dance", "Dance (2)", "Speed" }, plan.Result.Groups.Select(g => g.Name).ToArray());
        Assert.True(plan.Changes.Any(c => c is { Category: "Option", Scope: "Speed / /Three" }), string.Join("; ", plan.Changes.Select(c => c.Scope)));
        Assert.True(plan.Outputs.Any(o => o.Scope == "Speed / /Box") && plan.Outputs.Any(o => o.Scope == "Dance (2) / /Box"),
            string.Join("; ", plan.Outputs.Select(o => o.Scope)));
        WritesWhole(mod, plan);
    }
}
