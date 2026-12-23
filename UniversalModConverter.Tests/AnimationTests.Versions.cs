using System.Collections.Immutable;
using UniversalModConverter.Core;
using static AnimationAssets;

internal static partial class AnimationTests
{
    private static (string Name, Action Run)[] VersionTests =>
    [
        ("A group per version takes the races that played it along in the same option", GroupPerVersionTakesFollowersAlong),
        ("A mod laid out a group per version gets the emotes as options of its own groups", GroupPerVersionExtendsItsGroups),
        ("Versions in several groups become options, laid out either way, for one emote as for several", VersionsInSeveralGroups),
        ("A group per version takes every part of a version for the source emote, so its group goes", GroupPerVersionTakesEveryPart),
        ("A version's options keep what its timeline plays from its own option", GroupPerVersionKeepsCompanions),
        ("Every version's group takes the races that played it along, leaving other races their own", VersionGroupsTakeFollowersAlong),
        ("Every version's group holds every race's files, beside the group they came from", VersionGroupsHoldEveryRace),
        ("Collection settings fit a changed mod by position only while its groups and options stay in place", GroupLayoutsKeepPositions),
        ("A borrowing race leaves the lender's file to the lender only where the lender placed it", VersionGroupsBorrowPerOption),
    ];

    /// <summary>
    /// A group per version takes the races that played the cheer along, in the same option. Green
    /// has a Midlander female cheer of its own, whose dance request plays the Miqo'te female's file:
    /// in Green that file is the Midlander female's; Blue has none, so the followers get it there.
    /// </summary>
    private static void GroupPerVersionTakesFollowersAlong()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var cheer201 = Pap(201, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        using var mod = new TempDir();
        Definition(mod, "{}", CheersGroup(cheer, second: cheer201));
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Green/second.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var request = CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with
        {
            EveryVersion = true,
            GroupPerVersion = true,
        };
        var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var green = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Green"));
        var blue = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Blue"));
        Assert.Equal(new[] { "-", "test", "Bee's Knees" }, green.Keys.ToArray());
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), green["Bee's Knees"].Keys.Order().ToArray());
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), blue["Bee's Knees"].Keys.Order().ToArray());
        PapFile At(string local) => new(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == local).Content!);
        Assert.Equal((ushort)201, At(green["Bee's Knees"][miqote]).ModelId);
        Assert.Equal(blue["Bee's Knees"][midlander], blue["Bee's Knees"][miqote]);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file"), "told");
        Assert.True(!plan.Diagnostics.Any(d => d.Message.Contains(" group there")), "no race group to follow in this layout");
    }

    /// <summary>
    /// Each dance in a single-select group of its own, as a group per version leaves a mod: "-", the
    /// dance as /Box and as /Seven, 80s choosing /Seven, Arcadia /Box. Swapped to /Three and /Five
    /// with a group per version, adding to the mod or in place, no group is added: each takes /Three
    /// and /Five as options in name order among its own, which keep their order, as it keeps its
    /// priority and default option; /Box is an option there already. Collections' choices in it
    /// then no longer fit by position, so they are put back by name. An emote that is already an
    /// option there is left out, which is said. A new mod gets new groups, named apart from the
    /// dances' own; a multi-select group is not extended.
    /// </summary>
    private static void GroupPerVersionExtendsItsGroups()
    {
        const string seven = "chara/human/c0101/animation/a0001/bt_common/emote/pose07_loop.pap";
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
                GroupPerVersion = true,
            };
        AnimationConversionRequest Both(ConversionOutputMode mode)
            => AnimationSwapChoices.Combine([Swap("/Three", Loop3, Start3), Swap("/Five", Loop5, Start5)], mode, "/Box");
        string Dance(string name, string type = "Single", bool three = false, int selected = 1)
            => $$$"""{"Type":"{{{type}}}","Name":"{{{name}}}","Priority":2,"DefaultSettings":{{{selected}}},"Options":[{"Name":"-"},""" +
               $$$"""{"Name":"/Box","Files":{"{{{BoxLoop}}}":"{{{name}}}\\box.pap"}},""" +
               $$$"""{"Name":"/Seven","Files":{"{{{seven}}}":"{{{name}}}\\seven.pap"}}""" +
               (three ? $$$""",{"Name":"/Three","Files":{"{{{seven}}}":"{{{name}}}\\three.pap"}}""" : "") + "]}";
        void Files(TempDir dir)
        {
            dir.File("80s/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
            dir.File("Arcadia/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
            foreach (var name in new[] { "80s", "Arcadia" })
            {
                dir.File($"{name}/seven.pap", BuildPap([("cbem_pose07_1lp", 0)]));
                dir.File($"{name}/three.pap", BuildPap([("cbem_pose07_1lp", 0)], havokSize: 20));
            }
        }

        using var mod = new TempDir();
        Definition(mod, "{}", $"[{Dance("80s", selected: 2)},{Dance("Arcadia")}]");
        Files(mod);
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = Planner(BoxGame()).Plan(mod.Path, Both(mode));
            Assert.Unblocked(plan, $"{mode}");
            Assert.Equal(new[] { "80s", "Arcadia" }, plan.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in plan.Result.Groups)
            {
                Assert.Equal(2, Json.GetInt(group.Node["Priority"], 0));
                // /Five goes before 80s's choice, /Seven, which stays its default; Arcadia's /Box is before both.
                Assert.Equal(group.Name == "80s" ? 3 : 1, Json.GetInt(group.Node["DefaultSettings"], -1));
                var options = SlotOptions(group);
                Assert.Equal(new[] { "-", "/Box", "/Five", "/Seven", "/Three" }, options.Keys.ToArray());
                Assert.Equal($@"{group.Name.ToLowerInvariant()}\box.pap", options["/Box"][BoxLoop]);
                Assert.Equal($@"{group.Name.ToLowerInvariant()}\seven.pap", options["/Seven"][seven]);
                Assert.Equal(new[] { Loop3 }, options["/Three"].Keys.ToArray());
                Assert.Equal(new[] { Loop5 }, options["/Five"].Keys.ToArray());
                Assert.Equal("cbem_pose05_1lp", new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                    GamePath.NormalizeLocal(f.Destination) == options["/Five"][Loop5]).Content!).Entries.Single().Name);
            }
            Assert.True(SlotOptions(plan.Result.Groups[0])["/Three"][Loop3] != SlotOptions(plan.Result.Groups[1])["/Three"][Loop3],
                "each dance keeps a file of its own");
            Assert.True(plan.Changes.Any(c => c is { Category: "Group", Scope: "80s" } && c.To == "2 option(s) added: /Three, /Five"),
                string.Join("; ", plan.Changes.Select(c => $"{c.Scope}: {c.To}")));
            Assert.True(!plan.Changes.Any(c => c.To.StartsWith("removed")), "no group goes");
            Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "no file goes");
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_groups" && d.Message.Contains("keep their own priority")), plan.Diagnostics.Messages());

            // A collection's choice of /Seven in 80s, kept by index, would land on /Five: it is put back by name.
            var before = ModGroupLayout.Of(PenumbraMod.Load(mod.Path));
            var after = ModGroupLayout.Of(plan.Result);
            Assert.True(!ModGroupLayout.KeepsPositions(before, after), "options inserted among the others");
            Assert.Equal("80s", ModGroupLayout.NameNow("80s", before, after));
            Assert.Equal(2, before[0].Options.ToList().IndexOf("/Seven"));
            Assert.Equal(3, after[0].Options.ToList().IndexOf("/Seven"));
        }

        // An emote that shares its animations is labelled with what it shares them with; its option takes its own name,
        // as a swap to it names one, so the /Box options are found.
        const string sharedLabel = "/Box (shared with /Boxing)";
        var sharing = Planner(BoxGame()).Plan(mod.Path, AnimationSwapChoices.Combine(
            [
                Swap("/Three", Loop3, Start3) with { Description = $"{sharedLabel} → /Three", SourceEmoteLabel = "/Box" },
                Swap("/Five", Loop5, Start5) with { Description = $"{sharedLabel} → /Five", SourceEmoteLabel = "/Box" },
            ], ConversionOutputMode.InPlace, sharedLabel));
        Assert.Unblocked(sharing);
        Assert.Equal("/Box", sharing.Request.SourceEmoteLabel);
        foreach (var group in sharing.Result.Groups)
            Assert.Equal(new[] { "-", "/Box", "/Five", "/Seven", "/Three" }, SlotOptions(group).Keys.ToArray());

        // A new mod gets a group per dance, which takes the name of the dance's own group, as that is left out.
        var copied = Planner(BoxGame()).Plan(mod.Path, Both(ConversionOutputMode.NewMod));
        Assert.Unblocked(copied);
        Assert.Equal(new[] { "80s", "Arcadia" }, copied.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var group in copied.Result.Groups)
        {
            Assert.Equal(3, Json.GetInt(group.Node["Priority"], 0));
            Assert.Equal(0, Json.GetInt(group.Node["DefaultSettings"], -1));
            Assert.Equal(new[] { "-", "/Box", "/Three", "/Five" }, SlotOptions(group).Keys.ToArray());
        }

        // An emote that is already an option is left as it is.
        using var three = new TempDir();
        Definition(three, "{}", $"[{Dance("80s", three: true)},{Dance("Arcadia", three: true)}]");
        Files(three);
        var kept = Planner(BoxGame()).Plan(three.Path, Both(ConversionOutputMode.InPlace));
        Assert.Unblocked(kept);
        foreach (var group in kept.Result.Groups)
        {
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "/Box", "/Five", "/Seven", "/Three" }, options.Keys.ToArray());
            Assert.Equal($@"{group.Name.ToLowerInvariant()}\three.pap", options["/Three"][seven]);
            Assert.Equal(new[] { Loop5 }, options["/Five"].Keys.ToArray());
        }
        Assert.True(kept.Diagnostics.Any(d => d is { Code: "options_kept", Message: "'/Three' is already an option in 2 groups; left as it is." }),
            kept.Diagnostics.Messages());

        // A multi-select group gets a group per version instead; in place the version leaves it, the rest stays.
        using var multi = new TempDir();
        Definition(multi, "{}", $"[{Dance("80s")},{Dance("Arcadia", type: "Multi")}]");
        Files(multi);
        var mixed = Planner(BoxGame()).Plan(multi.Path, Both(ConversionOutputMode.InPlace));
        Assert.Unblocked(mixed);
        Assert.Equal(new[] { "80s", "Arcadia", "Arcadia (2)" }, mixed.Result.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(new[] { "-", "/Box", "/Five", "/Seven", "/Three" }, SlotOptions(mixed.Result.Groups[0]).Keys.ToArray());
        var arcadia = SlotOptions(mixed.Result.Groups[1]);
        Assert.Equal(new[] { "-", "/Box", "/Seven" }, arcadia.Keys.ToArray());
        Assert.Equal(0, arcadia["/Box"].Count);
        var moved = SlotOptions(mixed.Result.Groups[2]);
        Assert.Equal(new[] { "-", "/Box", "/Three", "/Five" }, moved.Keys.ToArray());
        Assert.Equal(@"arcadia\box.pap", moved["/Box"][BoxLoop]);
        Assert.True(mixed.Changes.Any(c => c is { Category: "Group", Scope: "Arcadia" } && c.To.StartsWith("stays as it is")),
            string.Join("; ", mixed.Changes.Select(c => $"{c.Scope}: {c.To}")));
        Assert.True(mixed.Diagnostics.Any(d => d.Code == "version_groups" &&
                                               d.Message.StartsWith("The 1 new version group has a priority above the mod's other groups, so it wins") &&
                                               d.Message.Contains("The 1 group that took the emotes as options keeps its own priority")),
            mixed.Diagnostics.Messages());
    }

    /// <summary>
    /// Versions of /Box in two groups: "80s" holds one, "Dances" two. A group per emote names each
    /// version after its group, or after group and option where the group holds several, and the
    /// source groups stay as they are, every version in its option. A swap to one emote needs no
    /// version chosen in either layout; a group per version gives every version a new group, "80s"
    /// too, since its option is not named after /Box, and in place the source groups go.
    /// </summary>
    private static void VersionsInSeveralGroups()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start, bool perVersion)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
                GroupPerVersion = perVersion,
            };
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"80s","Options":[{"Name":"-"},{"Name":"Dance","Files":{"{{{BoxLoop}}}":"80s\\box.pap"}}]},
             {"Type":"Single","Name":"Dances","Options":[
               {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Sway\\box.pap"}},
               {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Spin\\box.pap"}}]}]
            """);
        mod.File("80s/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("Sway/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 20));
        mod.File("Spin/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var request = AnimationSwapChoices.Combine([Swap("/Three", Loop3, Start3, false), Swap("/Five", Loop5, Start5, false)], mode, "/Box");
            var plan = Planner(BoxGame()).Plan(mod.Path, request);
            Assert.Unblocked(plan, $"{mode}");
            Assert.Equal(new[] { "80s", "Dances", "/Three", "/Five" }, plan.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in plan.Result.Groups.Skip(2))
                Assert.Equal(new[] { "-", "80s", "Dances: Sway", "Dances: Spin" }, SlotOptions(group).Keys.ToArray());
            Assert.Equal(@"80s\box.pap", SlotOptions(plan.Result.Groups[0])["Dance"][BoxLoop]);
            Assert.Equal(@"spin\box.pap", SlotOptions(plan.Result.Groups[1])["Spin"][BoxLoop]);
            Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "no version's file goes");
        }

        // One emote alone, in either layout, without a version chosen.
        foreach (var perVersion in new[] { false, true })
        {
            var request = Swap("/Three", Loop3, Start3, perVersion).ForMode(ConversionOutputMode.InPlace);
            Assert.True(request.SourceContainer == null, "no version chosen");
            var alone = Planner(BoxGame()).Plan(mod.Path, request);
            Assert.Unblocked(alone, $"{perVersion}");
            if (!perVersion)
            {
                Assert.Equal(new[] { "80s", "Dances", "/Three" }, alone.Result.Groups.Select(g => g.Name).ToArray());
                Assert.Equal(new[] { "-", "80s", "Dances: Sway", "Dances: Spin" }, SlotOptions(alone.Result.Groups[2]).Keys.ToArray());
                continue;
            }
            // "80s" holds its version alone, but in an option named otherwise: it is no group per version, so it is not extended.
            Assert.Equal(new[] { "80s (2)", "Dances: Sway", "Dances: Spin" }, alone.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in alone.Result.Groups)
                Assert.Equal(new[] { "-", "/Box", "/Three" }, SlotOptions(group).Keys.ToArray());
            Assert.Equal(@"80s\box.pap", SlotOptions(alone.Result.Groups[0])["/Box"][BoxLoop]);
            Assert.Equal(@"sway\box.pap", SlotOptions(alone.Result.Groups[1])["/Box"][BoxLoop]);
        }
    }

    /// <summary>
    /// Sway and Spin each hold /Box's loop and start; /Three and /Five take only the loop. A group
    /// per version takes the start too, into its option for /Box, so converting in place nothing is
    /// left in the group they came from, which goes, and no file is deleted.
    /// </summary>
    private static void GroupPerVersionTakesEveryPart()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop), BodyLocation(BoxStart)];
        AnimationConversionRequest Swap(string label, string loop)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), null)],
                EveryVersion = true,
                GroupPerVersion = true,
            };
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dances","Options":[
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Sway\\loop.pap","{{{BoxStart}}}":"Sway\\start.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Spin\\loop.pap","{{{BoxStart}}}":"Spin\\start.pap"}}]}]
            """);
        mod.File("Sway/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("Sway/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)]));
        mod.File("Spin/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        mod.File("Spin/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)], havokSize: 24));
        var plan = Planner(BoxGame()).Plan(mod.Path,
            AnimationSwapChoices.Combine([Swap("/Three", Loop3), Swap("/Five", Loop5)], ConversionOutputMode.InPlace, "/Box"));
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "unpaired"), "the start has nowhere to go");
        Assert.Equal(new[] { "Sway", "Spin" }, plan.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var group in plan.Result.Groups)
        {
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "/Box", "/Three", "/Five" }, options.Keys.ToArray());
            Assert.Equal(new[] { BoxLoop, BoxStart }.Order().ToArray(), options["/Box"].Keys.Order().ToArray());
            Assert.Equal($@"{group.Name.ToLowerInvariant()}\start.pap", options["/Box"][BoxStart]);
            Assert.Equal(new[] { Loop3 }, options["/Three"].Keys.ToArray());
        }
        Assert.True(plan.Changes.Any(c => c is { Category: "Group", Scope: "Dances" } && c.To.StartsWith("removed")),
            string.Join("; ", plan.Changes.Select(c => $"{c.Scope}: {c.To}")));
        Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "every file is still played");
    }

    /// <summary>
    /// Each dance's /Box timeline plays a sound its option holds. Choosing a new option of a group
    /// per version must not switch it off: every option a version gets holds the sound too, at the
    /// same file. A group of its own taking the emotes keeps it in its /Box option as well; versions
    /// moving to new groups in place take it along, so their source group goes. A new mod holds the new
    /// groups alone: the dances' own would only repeat the sound.
    /// </summary>
    private static void GroupPerVersionKeepsCompanions()
    {
        const string hum = "sound/custom/dance_hum.scd";
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
                GroupPerVersion = true,
            };
        AnimationConversionRequest Both(ConversionOutputMode mode)
            => AnimationSwapChoices.Combine([Swap("/Three", Loop3, Start3), Swap("/Five", Loop5, Start5)], mode, "/Box");
        string Option(string name, string folder)
            => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{folder}}}\\box.pap","{{{hum}}}":"{{{folder}}}\\hum.scd"}}""";
        void Files(TempDir dir, params string[] folders)
        {
            foreach (var (folder, i) in folders.Select((f, i) => (f, i)))
            {
                dir.File($"{folder}/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: name => Timeline(name, sound: hum)));
                dir.File($"{folder}/hum.scd", [(byte)i]);
            }
        }

        // Groups of their own, laid out a group per version.
        using var own = new TempDir();
        Definition(own, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"80s\",\"Options\":[{{\"Name\":\"-\"}},{Option("/Box", "80s")}]}}," +
                              $"{{\"Type\":\"Single\",\"Name\":\"Arcadia\",\"Options\":[{{\"Name\":\"-\"}},{Option("/Box", "Arcadia")}]}}]");
        Files(own, "80s", "Arcadia");
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = Planner(BoxGame()).Plan(own.Path, Both(mode));
            Assert.Unblocked(plan, $"{mode}");
            Assert.Equal(new[] { "80s", "Arcadia" }, plan.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in plan.Result.Groups)
            {
                var options = SlotOptions(group);
                Assert.Equal(new[] { "-", "/Box", "/Five", "/Three" }, options.Keys.ToArray());
                foreach (var name in new[] { "/Box", "/Three", "/Five" })
                    Assert.Equal($@"{group.Name.ToLowerInvariant()}\hum.scd", options[name][hum]);
            }
        }

        // One group of versions: in place they take the sound along to their new groups, and their group goes.
        using var shared = new TempDir();
        Definition(shared, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway", "Sway")},{Option("Spin", "Spin")}]}}]");
        Files(shared, "Sway", "Spin");
        var moved = Planner(BoxGame()).Plan(shared.Path, Both(ConversionOutputMode.InPlace));
        Assert.Unblocked(moved);
        Assert.Equal(new[] { "Sway", "Spin" }, moved.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var group in moved.Result.Groups)
        {
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "/Box", "/Three", "/Five" }, options.Keys.ToArray());
            foreach (var name in new[] { "/Box", "/Three", "/Five" })
                Assert.Equal($@"{group.Name.ToLowerInvariant()}\hum.scd", options[name][hum]);
        }
        Assert.True(moved.Changes.Any(c => c is { Category: "Group", Scope: "Dances" } && c.To.StartsWith("removed")),
            string.Join("; ", moved.Changes.Select(c => $"{c.Scope}: {c.To}")));
        Assert.True(!moved.Files.Any(f => f.Operation == LocalFileOperation.Delete), "every file is still played");

        // A new mod gets the sound in the new groups, so nothing keeps the dances' own.
        var copied = Planner(BoxGame()).Plan(own.Path, Both(ConversionOutputMode.NewMod));
        Assert.Unblocked(copied);
        foreach (var name in new[] { "80s", "Arcadia" })
        foreach (var (emote, option) in SourceOptions(copied, name).Where(o => o.Key != "-"))
            Assert.Equal($@"{name.ToLowerInvariant()}\hum.scd", option.GetValueOrDefault(hum) ?? $"no sound in {name} / {emote}");
        Assert.Equal(new[] { "80s", "Arcadia" }, copied.Result.Groups.Select(g => g.Name).ToArray());
        Assert.True(copied.Changes.All(c => !c.Scope.Contains("(2)")) && copied.Outputs.All(o => !o.Scope.Contains("(2)")),
            "the preview names the groups as they are");
    }

    /// <summary>One run of <paramref name="run"/> per output mode, each a test of its own.</summary>
    private static IEnumerable<(string Name, Action Run)> PerMode(string name, Action<ConversionOutputMode> run)
        => new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod }
            .Select(mode => ($"{name} ({mode})", (Action)(() => run(mode))));

    /// <summary>
    /// Swapped with every version, the emote's group holds the followers' files in each option. A
    /// race with a version of its own that plays one of those files has its own file there.
    /// </summary>
    private static void VersionGroupsTakeFollowersAlong()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var cheer201 = Pap(201, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        var request = CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with { EveryVersion = true };

        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{cheer}}}":"Green\\cheer.pap"}},
              {"Name":"Blue","Files":{"{{{cheer}}}":"Blue\\cheer.pap"}}]}]
            """);
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var options = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        Assert.Equal(new[] { "-", "Green", "Blue" }, options.Keys.ToArray());
        foreach (var version in new[] { "Green", "Blue" })
        {
            Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), options[version].Keys.Order().ToArray());
            Assert.Equal(options[version][midlander], options[version][miqote]);
        }
        Assert.True(options["Green"][midlander] != options["Blue"][midlander], "each version keeps a file of its own");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file"), "told");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "version_copies"), "the plan says how much it writes");

        // Midlander females' own version plays the Miqo'te female's dance: every option holds theirs there.
        using var both = new TempDir();
        Definition(both, "{}", $$$"""
            [{"Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{cheer}}}":"Green\\cheer.pap","{{{cheer201}}}":"Green\\female.pap"}},
              {"Name":"Blue","Files":{"{{{cheer}}}":"Blue\\cheer.pap","{{{cheer201}}}":"Blue\\female.pap"}}]}]
            """);
        both.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        both.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        both.File("Green/female.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
        both.File("Blue/female.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201, havokSize: 24));
        var split = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(both.Path, request);
        Assert.Unblocked(split);
        var dance = SlotOptions(split.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        foreach (var version in new[] { "Green", "Blue" })
        {
            Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), dance[version].Keys.Order().ToArray());
            Assert.True(dance[version][miqote] != dance[version][midlander], $"{version} plays the Midlander female's own file there");
        }
        Assert.True(dance["Green"][miqote] != dance["Blue"][miqote], "each version keeps the female's file of its own");
    }

    /// <summary>
    /// Midlander and Lalafell males each have a cheer in Green and in Blue. Swapped to two dances with
    /// every version, each dance gets one group whose options hold both races' files. Added to the
    /// mod, the cheers' group is named and described after the cheer, starts on "-", and sorts among
    /// the new groups, every group keeping the index the run's plans address it by. The collections'
    /// choices then no longer fit by position, and the cheers' group is found again by its GUID. Past
    /// another group of the mod's of the same priority, it stays where it is.
    /// </summary>
    private static void VersionGroupsHoldEveryRace()
    {
        var (cheer, cheerLala) = (Pap(101, Cheer).GamePath, Pap(1101, Cheer).GamePath);
        const string cheersId = "5d0c1a52-3c43-4f6e-9a55-2f6f4d0b7e11";
        string Cheers(string? other = null) => $$$"""
            [{"Id":"{{{cheersId}}}","Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{cheer}}}":"Green\\m.pap","{{{cheerLala}}}":"Green\\l.pap"}},
              {"Name":"Blue","Files":{"{{{cheer}}}":"Blue\\m.pap","{{{cheerLala}}}":"Blue\\l.pap"}}]}{{{other}}}]
            """;
        void Files(TempDir dir)
        {
            dir.File("Green/m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
            dir.File("Green/l.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101));
            dir.File("Blue/m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
            dir.File("Blue/l.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101, havokSize: 24));
        }
        using var mod = new TempDir();
        Definition(mod, "{}", Cheers());
        Files(mod);
        var request = AnimationSwapChoices.Combine(
            [CheerTo("Ball Dance", Dance) with { EveryVersion = true }, CheerTo("Hum", Dance2) with { EveryVersion = true }],
            ConversionOutputMode.AddToMod, "Cheer Jump: Green");
        var plan = new AnimationConversionPlanner(TwoRaceDanceGame(), _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.Equal(new[] { "Ball Dance", "Cheer Jump: Green", "Hum" }, plan.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var (name, dance) in new[] { ("Ball Dance", Dance), ("Hum", Dance2) })
        {
            var group = plan.Result.Groups.Single(g => g.Name == name);
            Assert.Equal($"Choose the version played as {name}. Created by Universal Mod Converter.", Json.GetString(group.Node["Description"]));
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "Green", "Blue" }, options.Keys.ToArray());
            var (midlander, lalafell) = (Pap(101, dance).GamePath, Pap(1101, dance).GamePath);
            foreach (var version in new[] { "Green", "Blue" })
                Assert.Equal(new[] { midlander, lalafell }.Order().ToArray(), options[version].Keys.Order().ToArray());
            Assert.True(options["Green"][midlander] != options["Blue"][midlander] && options["Green"][lalafell] != options["Blue"][lalafell],
                "each version keeps a file of its own");
        }

        var source = plan.Result.Groups.Single(g => g.Name == "Cheer Jump: Green");
        Assert.Equal("Choose the version played as Cheer Jump: Green. Created by Universal Mod Converter.", Json.GetString(source.Node["Description"]));
        Assert.Equal(new[] { "-", "Green", "Blue" }, source.Options.Select(o => Json.GetString(o["Name"])).ToArray());
        Assert.Equal(1, Json.GetInt(source.Node["DefaultSettings"], 0));
        Assert.Equal(new[] { 1, 0, 2 }, plan.Result.Groups.Select(g => g.Index).ToArray());
        Assert.True(plan.Changes.Any(c => c.Category == "Group" && c.Scope == "Cheers" && c.To.Contains("renamed Cheer Jump: Green") &&
                                          c.To.Contains("described") && c.To.Contains("moved")), string.Join("; ", plan.Changes.Select(c => c.To)));

        // Choices kept by position would land on the wrong groups; by GUID, the cheers' group is found again.
        var before = ModGroupLayout.Of(PenumbraMod.Load(mod.Path));
        var after = ModGroupLayout.Of(plan.Result);
        Assert.True(!ModGroupLayout.KeepsPositions(before, after), "the groups moved");
        Assert.Equal("Cheer Jump: Green", ModGroupLayout.NameNow("Cheers", before, after));
        Assert.Equal("Gone", ModGroupLayout.NameNow("Gone", before, after));

        // Another group of the mod's with the same priority keeps the cheers' group from passing it.
        foreach (var (priority, order) in new[]
                 {
                     (0, new[] { "Cheer Jump: Green", "Other", "Ball Dance", "Hum" }),
                     (5, new[] { "Other", "Ball Dance", "Cheer Jump: Green", "Hum" }),
                 })
        {
            using var other = new TempDir();
            Definition(other, "{}", Cheers($$$""",{"Type":"Multi","Name":"Other","Priority":{{{priority}}},"Options":[{"Name":"On"}]}"""));
            Files(other);
            var placed = new AnimationConversionPlanner(TwoRaceDanceGame(), _ => null, null).Plan(other.Path, request);
            Assert.Unblocked(placed);
            Assert.Equal(order, placed.Result.Groups.Select(g => g.Name).ToArray());
        }
    }

    /// <summary>
    /// Group layouts as collection settings see them: a group or option added after the others keeps
    /// every value in place; a group gone, moved or renamed, or an option inserted first or among
    /// the others, does not.
    /// </summary>
    private static void GroupLayoutsKeepPositions()
    {
        ModGroupLayout Group(string name, params string[] options) => new(null, name, options);
        List<ModGroupLayout> before = [Group("A", "x", "y"), Group("B", "z")];
        Assert.True(ModGroupLayout.KeepsPositions(before, [Group("A", "x", "y"), Group("B", "z"), Group("C")]), "a group added last");
        Assert.True(ModGroupLayout.KeepsPositions(before, [Group("A", "x", "y", "w"), Group("B", "z")]), "an option added last");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("A", "x", "y")]), "a group gone");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("B", "z"), Group("A", "x", "y")]), "groups moved");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("A2", "x", "y"), Group("B", "z")]), "a group renamed");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("A", "-", "x", "y"), Group("B", "z")]), "\"-\" inserted first");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("A", "x", "w", "y"), Group("B", "z")]), "an option inserted among the others");
    }

    /// <summary>
    /// Lalafell females play the Lalafell male's dance. Green has a cheer for both, Blue only for the
    /// female: Green's option holds the male's own file there, Blue's the female's, as no file of the
    /// male's is in Blue to cover her. Where the male's version cannot be renamed, the female's takes
    /// his place in Green too.
    /// </summary>
    private static void VersionGroupsBorrowPerOption()
    {
        var (male, female) = (Pap(1101, Cheer).GamePath, Pap(1201, Cheer).GamePath);
        var dance = Pap(1101, Dance).GamePath;
        var game = new FakeGame();
        game.Files["chara/action/emote_sp/sp49_loop.tmb"] = ActionTimeline("cbem_sp49_1lp");
        game.Files["chara/action/emote/dance16_loop.tmb"] = ActionTimeline("cbem_dance16_1lp");
        game.Files[male] = BuildPap([("cbem_sp49_1lp", 0)], model: 1101);
        game.Files[female] = BuildPap([("cbem_sp49_1lp", 0)], model: 1201);
        game.Files[dance] = BuildPap([("cbem_dance16_1lp", 0)], model: 1101);
        game.Files[PapLoadTable.FilePath] = LoadTable([Cheer, Dance], (1201, Dance, 1101));

        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{male}}}":"Green\\m.pap","{{{female}}}":"Green\\f.pap"}},
              {"Name":"Blue","Files":{"{{{female}}}":"Blue\\f.pap"}}]}]
            """);
        mod.File("Green/m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101));
        mod.File("Green/f.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1201));
        mod.File("Blue/f.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1201, havokSize: 24));
        var request = CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with { EveryVersion = true };
        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var options = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        Assert.Equal(new[] { "-", "Green", "Blue" }, options.Keys.ToArray());
        ushort Model(string local) => new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == local).Content!).ModelId;
        Assert.Equal(new[] { dance }, options["Green"].Keys.ToArray());
        Assert.Equal(new[] { dance }, options["Blue"].Keys.ToArray());
        Assert.Equal((ushort)1101, Model(options["Green"][dance]));
        Assert.Equal((ushort)1201, Model(options["Blue"][dance]));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("the Lalafell Male files in the same option cover it")),
            plan.Diagnostics.Messages());
        Assert.True(!plan.Diagnostics.Any(d => d.Message.Contains("group there")), "no group of the lender's to follow");

        // The male's Green has a face entry, so it cannot be renamed: the female's file fills Green.
        mod.File("Green/m.pap", BuildPap([("cbem_sp49_1lp", 1)], model: 1101));
        var broken = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(broken);
        Assert.True(broken.Diagnostics.Any(d => d.Code == "version_skipped"), string.Join(" ", broken.Diagnostics.Select(d => d.Code)));
        var filled = SlotOptions(broken.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        Assert.Equal(new[] { dance }, filled["Green"].Keys.ToArray());
        Assert.Equal((ushort)1201, new PapFile(broken.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == filled["Green"][dance]).Content!).ModelId);
    }
}
