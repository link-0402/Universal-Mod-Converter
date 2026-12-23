using UniversalModConverter.Core;
using static AnimationAssets;

internal static partial class AnimationTests
{
    private static (string Name, Action Run)[] FollowerTests =>
    [
        ("Races that played the file at the source get it where they play the destination", SwapFollowersGoAlong),
        ("A version only followers got stays in its option, and followers alone write nothing", FollowersDoNotTakeAVersionAway),
        ("Followers leave a file the mod has in any container alone", FollowersKeepTheModsOwnFiles),
        ("A version without a race's own file lets the followers keep that file", FollowersKeepAFileOtherVersionsHold),
        ("Followers in an option leave another race's own animation of Default alone", FollowersLeaveOtherContainersAlone),
    ];

    /// <summary>
    /// A game like the real one for Cheer Jump Green swapped to Bee's Knees (2026-12-09): only
    /// Midlander males have the cheer, which Miqo'te females and Au Ra males play too; the dance has
    /// a file for each of the three, and Midlander females play the Miqo'te female's. Au Ra males name
    /// their dance differently, so their renamed copy differs.
    /// </summary>
    private static FakeGame FollowingGame()
    {
        var game = new FakeGame();
        game.Files["chara/action/emote_sp/sp49_loop.tmb"] = ActionTimeline("cbem_sp49_1lp");
        game.Files["chara/action/emote/dance16_loop.tmb"] = ActionTimeline("cbem_dance16_1lp");
        game.Files[Pap(101, Cheer).GamePath] = BuildPap([("cbem_sp49_1lp", 0)], model: 101);
        game.Files[Pap(101, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: 101);
        game.Files[Pap(801, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: 801);
        game.Files[Pap(1301, Dance).GamePath] = BuildPap([("cbem_dance16_au", 0)], model: 1301);
        game.Files[PapLoadTable.FilePath] = LoadTable([Cheer, Dance], (801, Cheer, 101), (1301, Cheer, 101), (201, Dance, 801));
        return game;
    }

    /// <summary>
    /// At the source the load table sends Miqo'te females and Au Ra males to the Midlander male's
    /// file; at the destination each plays a file of its own, so the swap writes there too.
    /// </summary>
    private static void SwapFollowersGoAlong()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{cheer}}}":"anim\\cheer.pap"}}""");
        mod.File("anim/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));

        var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, CheerToDance(ConversionOutputMode.InPlace));
        Assert.Unblocked(plan);
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), Keys(plan));
        var locals = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        // The same renamed content shares one file; the Au Ra's, named differently, has its own.
        Assert.Equal(locals[midlander], locals[miqote]);
        Assert.Equal(@"anim\c1301\dance16_loop.pap", locals[aura]);
        Assert.Equal(2, plan.Files.Count(f => f.Operation == LocalFileOperation.Write));
        Assert.Equal("cbem_dance16_1lp", WrittenAt(plan, miqote).Entries.Single().Name);
        Assert.Equal("cbem_dance16_au", WrittenAt(plan, aura).Entries.Single().Name);
        Assert.Equal((ushort)101, WrittenAt(plan, aura).ModelId);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file" && d.Message.StartsWith("Miqo'te Female played the Midlander Male file")),
            plan.Diagnostics.Messages());
        Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file" && d.Message.StartsWith("Midlander Female play the Miqo'te Female file")),
            "a race that did not play the cheer gets the dance too");
        Assert.True(!plan.Diagnostics.Any(d => d.Code == "destination_replaced"), "nothing was replaced");
        Assert.Equal(0, AnimationConversionVerifierIssues(mod, new AnimationConversionPlanner(FollowingGame(), _ => null, null)
            .Plan(mod.Path, CheerToDance(ConversionOutputMode.NewMod))));

        // Without a load table every race plays its own path: one destination, as before.
        var bare = FollowingGame();
        bare.Files.Remove(PapLoadTable.FilePath);
        var alone = new AnimationConversionPlanner(bare, _ => null, null).Plan(mod.Path, CheerToDance(ConversionOutputMode.InPlace));
        Assert.Unblocked(alone);
        Assert.Equal(new[] { midlander }, Keys(alone));
        Assert.Equal(1, alone.Files.Count(f => f.Operation == LocalFileOperation.Write));
        Assert.True(!alone.Diagnostics.Any(d => d.Code == "followed_file"), "nobody followed");

        // The mod's own file for a race that plays the Miqo'te female's dance itself wins over a follower.
        using var own = new TempDir();
        var cheer201 = Pap(201, Cheer).GamePath;
        Definition(own, $$$"""{"Files":{"{{{cheer}}}":"anim\\cheer.pap","{{{cheer201}}}":"anim\\female.pap"}}""");
        own.File("anim/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        own.File("anim/female.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
        var direct = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(own.Path, CheerToDance(ConversionOutputMode.InPlace));
        Assert.Unblocked(direct);
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), Keys(direct));
        Assert.Equal((ushort)201, WrittenAt(direct, miqote).ModelId);
        Assert.Equal((ushort)101, WrittenAt(direct, aura).ModelId);
        Assert.True(!direct.Diagnostics.Any(d => d.Code == "destination_replaced"), "nothing was replaced");

        // So does a file the mod already has at that destination.
        using var kept = new TempDir();
        Definition(kept, $$$"""{"Files":{"{{{cheer}}}":"anim\\cheer.pap","{{{miqote}}}":"mine.pap"}}""");
        kept.File("anim/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        kept.File("mine.pap", BuildPap([("cbem_dance16_1lp", 0)], model: 801));
        var added = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(kept.Path, CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod));
        Assert.Unblocked(added);
        var addedLocals = added.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        Assert.Equal("mine.pap", addedLocals[miqote]);
        Assert.True(addedLocals.ContainsKey(aura), "the Au Ra still get theirs");
        Assert.True(!added.Diagnostics.Any(d => d.Code == "destination_replaced"), "the mod's own file stays");

        // A face the game has only for Midlander males: the followers keep the game's dance, with a warning.
        var faced = FollowingGame();
        faced.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        var smiling = new AnimationConversionPlanner(faced, _ => null, null).Plan(mod.Path,
            CheerToDance(ConversionOutputMode.InPlace) with { Expression = new ExpressionDonor("/Smile", Pose: "smile") });
        Assert.Unblocked(smiling);
        Assert.Equal(new[] { midlander }, Keys(smiling));
        Assert.True(smiling.Diagnostics.Any(d => d.Code == "follower_skipped"), string.Join(" ", smiling.Diagnostics.Select(d => d.Code)));
    }

    /// <summary>
    /// The Midlander male's own dance plays two animations, so no version can be renamed for it and
    /// only the followers get them. Converting in place, a group per emote keeps every version in
    /// its option, so the cheer still plays them. A group per version, with nothing else written,
    /// is refused rather than move the versions away for followers alone.
    /// </summary>
    private static void FollowersDoNotTakeAVersionAway()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var cheer1101 = Pap(1101, Cheer).GamePath;
        var game = FollowingGame();
        game.Files[Pap(101, Dance).GamePath] = BuildPap([("cbem_dance16_a", 0), ("cbem_dance16_b", 0)], model: 101);
        game.Files[Pap(1101, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: 1101);
        var request = CheerToDance(ConversionOutputMode.InPlace) with { EveryVersion = true };

        using var mod = new TempDir();
        Definition(mod, "{}", CheersGroup(cheer, second: cheer1101));
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Green/second.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "version_skipped"), "the Midlander male's dance cannot take it");
        var dance = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        // Green holds the Lalafell male's own dance beside the followers'; Blue only the followers'.
        Assert.Equal(new[] { Pap(801, Dance).GamePath, Pap(1101, Dance).GamePath, Pap(1301, Dance).GamePath }.Order().ToArray(),
            dance["Green"].Keys.Order().ToArray());
        Assert.Equal(new[] { Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath }.Order().ToArray(), dance["Blue"].Keys.Order().ToArray());
        var source = SlotOptions(plan.Result.Groups.Single(g => !g.Name.StartsWith("Bee's Knees")));
        Assert.Equal(new[] { cheer, cheer1101 }.Order().ToArray(), source["Green"].Keys.Order().ToArray());
        Assert.Equal(new[] { cheer }, source["Blue"].Keys.ToArray());
        Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "no version's file goes");

        // Followers alone: nothing of the mod's own races is written, so the versions do not move for them.
        using var alone = new TempDir();
        Definition(alone, "{}", CheersGroup(cheer));
        alone.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        alone.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var refused = new AnimationConversionPlanner(game, _ => null, null).Plan(alone.Path, request with { GroupPerVersion = true });
        Assert.True(refused.Diagnostics.Any(d => d.IsBlocker && d.Code == "nothing_written"), string.Join(" ", refused.Diagnostics.Select(d => d.Code)));
        var kept = new AnimationConversionPlanner(game, _ => null, null).Plan(alone.Path, request);
        Assert.True(!kept.HasBlockers, "a group per emote moves nothing: " + kept.Diagnostics.Messages());
    }

    /// <summary>
    /// The mod already has the Miqo'te female's dance in Default. A swapped option, or a new group,
    /// would outrank it, so the followers leave it alone, and the plan says so.
    /// </summary>
    private static void FollowersKeepTheModsOwnFiles()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{miqote}}}":"mine.pap"}}""", CheersGroup(cheer));
        mod.File("mine.pap", BuildPap([("cbem_dance16_1lp", 0)], model: 801));
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));

        foreach (var request in new[]
                 {
                     CheerToDance(ConversionOutputMode.InPlace),
                     CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with { EveryVersion = true },
                 })
        {
            var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, request);
            Assert.Unblocked(plan);
            Assert.Equal(new[] { miqote }, Keys(plan));
            Assert.Equal("mine.pap", GamePath.NormalizeLocal(plan.Result.Default.FileEntries().Single().Local));
            var held = plan.Result.Groups.SelectMany(g => g.Containers).SelectMany(c => c.FileEntries())
                .Select(e => GamePath.Normalize(e.Key)).ToHashSet();
            Assert.True(held.Contains(midlander) && held.Contains(aura) && !held.Contains(miqote), string.Join(", ", held));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file" && d.Message.Contains("has its own file, which stays")),
                plan.Diagnostics.Messages());
        }
    }

    /// <summary>
    /// Only Green has a Midlander female cheer, whose own dance request plays the Miqo'te female's
    /// file. In Green that file is the Midlander female's; in Blue the followers of the Midlander
    /// male keep it, since no race has a Blue of its own to give it.
    /// </summary>
    private static void FollowersKeepAFileOtherVersionsHold()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var cheer201 = Pap(201, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        using var mod = new TempDir();
        Definition(mod, "{}", CheersGroup(cheer, second: cheer201));
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Green/second.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var request = CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with { EveryVersion = true };
        var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var options = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        Assert.Equal(new[] { "-", "Green", "Blue" }, options.Keys.ToArray());
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), options["Green"].Keys.Order().ToArray());
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), options["Blue"].Keys.Order().ToArray());
        Assert.True(options["Green"][miqote] != options["Green"][midlander], "Green plays the Midlander female's own file there");
        Assert.Equal(options["Blue"][midlander], options["Blue"][miqote]);
    }

    /// <summary>
    /// The Midlander female's own cheer plays the Miqo'te female's dance. "Slow" has only the Midlander
    /// male's, whose followers would take that dance over while the option is on. The other way round,
    /// Default's followers keep it, as the option with the Midlander female's wins anyway, and so do
    /// those of an option that is never on together with hers.
    /// </summary>
    private static void FollowersLeaveOtherContainersAlone()
    {
        var (cheer, cheer201) = (Pap(101, Cheer).GamePath, Pap(201, Cheer).GamePath);
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        string Entry(string key, string local) => $"\"{key}\":\"{local}\"";
        string Group(params string[] options)
            => $"[{{\"Type\":\"Single\",\"Name\":\"Style\",\"Options\":[{string.Join(",", options.Select((o, i) => $"{{\"Name\":\"{i}\",\"Files\":{{{o}}}}}"))}]}}]";
        AnimationConversionPlan Planned(TempDir mod, string defaults, string groups, ConversionOutputMode mode)
        {
            Definition(mod, $"{{\"Files\":{{{defaults}}}}}", groups);
            mod.File("m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
            mod.File("f.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
            mod.File("slow.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
            var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, CheerToDance(ConversionOutputMode.InPlace).ForMode(mode));
            Assert.Unblocked(plan);
            return plan;
        }
        string[] Dances(ModContainer container)
            => [.. container.FileEntries().Select(e => GamePath.Normalize(e.Key)).Where(k => k.Contains("dance16")).Order()];
        var all = new[] { midlander, miqote, aura }.Order().ToArray();

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            using var mod = new TempDir();
            var plan = Planned(mod, Entry(cheer, "m.pap") + "," + Entry(cheer201, "f.pap"), Group(Entry(cheer, "slow.pap")), mode);
            Assert.Equal(all, Dances(plan.Result.Default));
            Assert.Equal((ushort)201, WrittenAt(plan, miqote).ModelId);
            Assert.Equal(new[] { midlander, aura }.Order().ToArray(), Dances(plan.Result.Groups[0].Containers[0]));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file" && d.Message.Contains("'Default' has another race's own animation, which stays")),
                plan.Diagnostics.Messages());
        }

        using var below = new TempDir();
        var kept = Planned(below, Entry(cheer, "m.pap"), Group(Entry(cheer201, "f.pap")), ConversionOutputMode.InPlace);
        Assert.Equal(all, Dances(kept.Result.Default));
        Assert.Equal(new[] { miqote }, Dances(kept.Result.Groups[0].Containers[0]));

        using var beside = new TempDir();
        var split = Planned(beside, "", Group(Entry(cheer, "m.pap") + "," + Entry(cheer201, "f.pap"), Entry(cheer, "slow.pap")), ConversionOutputMode.InPlace);
        Assert.Equal(all, Dances(split.Result.Groups[0].Containers[0]));
        Assert.Equal(all, Dances(split.Result.Groups[0].Containers[1]));
    }
}
