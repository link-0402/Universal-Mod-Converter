using System.Text.Json.Nodes;
using UniversalModConverter.Core;

/// <summary>
/// Merging two modpacks: combining groups, metadata both packs set, and the rarer shapes a definition can have; and the
/// reasons a run of conversions refuses one of them.
/// </summary>
internal static partial class ModMergerTests
{
    private static (string Name, Action Run)[] BranchTests =>
    [
        ("Merging combining groups: the same options make one group, combination by combination", CombiningGroupsMerge),
        ("Merging combining groups: different options or combinations keep the top pack's group apart", CombiningGroupsStayApart),
        ("Merging metadata: an entry both packs set by default is the top pack's", DefaultEntriesOverlap),
        ("Merging metadata: the top pack's default entry is taken out of the lower pack's options", DefaultEntryLeavesOptions),
        ("Merging modpacks: what a lower option sets as the top pack's default does stays, and is no conflict", SameAsTheTopDefault),
        ("Merging metadata: an entry both packs set in a merged option is the top pack's", OptionEntriesOverlap),
        ("Merging groups: more than 32 multi-select options stay two groups", TooManyOptions),
        ("Merging groups: a lower group without options takes the top pack's", GroupWithoutOptions),
        ("Merging groups: the added group's name is one no group has", AddedGroupName),
        ("Merging IMC groups: one of another item is added as its own group", ImcGroupOfAnotherItem),
        ("Merging IMC groups: the lower pack's page and options stay where the top pack has none", ImcGroupWithoutOptions),
        ("Merging IMC groups: an option without an ID takes that of the one left out for it", ImcOptionsWithoutIds),
        ("Merging modpacks: references inside a list of conditions are remapped", ReferencesInLists),
        ("Merging modpacks: files neither pack ships are listed, the lower pack's first", MissingFilesAreListed),
        ("Merging modpacks: a file the lower pack lists but lacks is no clash and stays missing", FileTheLowerPackLacks),
        ("Merging modpacks: descriptions, tags and page names of only one pack", MetaOfOnePack),
        ("Merging modpacks: a modpack with itself and a used output folder are refused", RefusedMerges),
        ("A run refuses a conversion of the same item, path, file or IMC group and takes it back", RunConflicts),
        ("A run refuses to take over a path a second time", RunConflictOnRemovedPath),
        ("A run takes back a conversion that fails or blocks, and keeps the reason with it", RunTakesBackFailures),
        ("A run is refused when its file operations get in each other's way", RunChecksItsOperations),
    ];

    // ── Combining groups ────────────────────────────────────────────────────

    /// <summary>
    /// Combination 2 has a file of both packs, 3 something only the top pack has, 4 the same file. The options are the lower
    /// pack's, so what the top pack hangs on its own must point at those.
    /// </summary>
    private static void CombiningGroupsMerge()
    {
        const string lowerGroup = "aaaaaaaa-0000-0000-0000-000000000001", lowerA = "aaaaaaaa-0000-0000-0000-000000000002";
        const string topGroup = "bbbbbbbb-0000-0000-0000-000000000001", topA = "bbbbbbbb-0000-0000-0000-000000000002";
        const string topB = "bbbbbbbb-0000-0000-0000-000000000003";
        var child = (JsonObject)JsonNode.Parse(Group("Child", 0))!;
        child["ParentSetting"] = topGroup;
        child["Options"]![0]!["Condition"] = new JsonObject { ["Option"] = topA, ["Other"] = topB };
        var plan = MergeGroups(
            [Combining([("A", lowerA), ("B", null)], [], [Texture, "colour.tex"], [Material, "style.tex"], [Texture, "same.tex"]).With("Id", lowerGroup)],
            [
                Combining([("a", topA), ("B", topB)], [], [Texture, "colour.tex"], [Model, "extra.tex"], [Texture, "same.tex"]).With("Id", topGroup),
                child.ToJsonString(),
            ]);

        Assert.Equal(1, plan.GroupsMerged);
        Assert.Equal(1, plan.GroupsAdded);
        var mix = plan.Result.Groups[0];
        Assert.Equal(new[]
        {
            "", $"{Texture}|colour_2.tex", $"{Material}|style.tex, {Model}|extra.tex", $"{Texture}|same.tex",
        }, mix.Containers.Select(c => string.Join(", ", c.FileEntries().Select(e => $"{e.Key}|{e.Local}"))).ToArray());
        Assert.Equal(new[] { new MergeConflict(Texture, "Mix / #2", "Top") }, plan.Conflicts.ToArray());
        // The lower pack's IDs and names stay; an option of its without an ID takes the top pack's.
        Assert.Equal($"{lowerGroup} A|{lowerA} B|{topB}",
            $"{Json.GetString(mix.Node["Id"])} " + string.Join(' ', mix.Options.Select(o => $"{Json.GetString(o["Name"])}|{Json.GetString(o["Id"])}")));
        var added = plan.Result.Groups[1];
        Assert.Equal(lowerGroup, Json.GetString(added.Node["ParentSetting"]));
        Assert.Equal($$"""{"Option":"{{lowerA}}","Other":"{{topB}}"}""", added.Options.Single()["Condition"]!.ToJsonString());
        Assert.Equal("Merged the 'Mix' combinations of both modpacks.", plan.Notes[0]);
    }

    private static void CombiningGroupsStayApart()
    {
        var lower = Combining([("A", null), ("B", null)], [], [Texture, "colour.tex"], [], []);
        foreach (var top in new[]
                 {
                     Combining([("A", null), ("C", null)], [], [Texture, "colour.tex"], [], []),
                     Combining([("B", null), ("A", null)], [], [Texture, "colour.tex"], [], []),
                     Combining([("A", null), ("B", null)], [], [Texture, "colour.tex"]),
                 })
        {
            var plan = MergeGroups([lower], [top]);
            Assert.Equal(new[] { "Mix", "Mix (Top)" }, plan.Result.Groups.Select(g => g.Name).ToArray());
            Assert.Equal(new[]
            {
                "'Mix' combines different options in each modpack, so the one from 'Top' was added as its own group.",
                "'Mix' from 'Top' was added as 'Mix (Top)', since 'Base' has a different group of that name.",
                "Groups from 'Top' were given a higher priority than those of 'Base', so its options win when options of both are enabled.",
            }, plan.Notes.ToArray());
            Assert.Equal("colour.tex", Json.GetString(plan.Result.Groups[0].Containers[1].Files![Texture]));
            Assert.Equal("colour_2.tex", Json.GetString(plan.Result.Groups[1].Containers[1].Files![Texture]));
            Assert.Equal(1, Json.GetInt(plan.Result.Groups[1].Node["Priority"], 0));
            Assert.Equal(0, plan.GroupsMerged);
            Assert.Equal(0, plan.Conflicts.Count);
        }
    }

    // ── Metadata ────────────────────────────────────────────────────────────

    private static void DefaultEntriesOverlap()
    {
        var plan = MergeDefinitions($"\"DefaultData\":{Entries(Eqp(100, 1), Imc(1), Eqp(200, 2))}",
            $"\"DefaultData\":{Entries(Eqp(100, 5), Eqp(200, 2), Imc(3), Eqp(300, 3))}");
        Assert.Equal(new[] { Eqp(200, 2), Eqp(100, 5), Imc(3), Eqp(300, 3) }, EntriesOf(plan.Result.Default));
        // The equal one is no conflict; the others are named with what is kept.
        Assert.Equal(new[]
        {
            new MergeConflict("Eqp[Slot=Body, SetId=100] 5", "Default", "Top"),
            new MergeConflict(GearManipulations.Describe((JsonObject)JsonNode.Parse(Imc(3))!), "Default", "Top"),
        }, plan.Conflicts.ToArray());
    }

    private static void DefaultEntryLeavesOptions()
    {
        var plan = MergeDefinitions($$"""
            "Groups":[{"Type":"Single","Name":"Colour","Options":[{{Entries(Eqp(100, 1), Eqp(200, 2), Imc(1)).Replace("{\"Manip", "{\"Name\":\"Red\",\"Manip")}},
              {"Name":"Blue"}]}]
            """, $"\"DefaultData\":{Entries(Eqp(100, 5), Imc(3))}");
        Assert.Equal(new[] { Eqp(200, 2) }, EntriesOf(plan.Result.Groups.Single().Containers[0]));
        Assert.Equal(new[] { Eqp(100, 5), Imc(3) }, EntriesOf(plan.Result.Default));
        // Named with what the option loses, the last one first.
        Assert.Equal(new[]
        {
            new MergeConflict(GearManipulations.Describe((JsonObject)JsonNode.Parse(Imc(1))!), "Colour / Red (Base)", "Top"),
            new MergeConflict("Eqp[Slot=Body, SetId=100] 1", "Colour / Red (Base)", "Top"),
        }, plan.Conflicts.ToArray());
    }

    private static void SameAsTheTopDefault()
    {
        static string Swaps(string material) => $$""" "FileSwaps":{"{{Texture}}":"chara/same.tex","{{Material}}":"{{material}}"},""";
        var plan = MergeDefinitions($$"""
            "Groups":[{"Type":"Single","Name":"Colour","Options":[{"Name":"Red",{{Swaps("chara/lower.mtrl")}}{{Entries(Eqp(100, 5), Eqp(200, 2))[1..]}}]}]
            """, $$"""
            "DefaultData":{{{Swaps("chara/top.mtrl")}}{{Entries(Eqp(100, 5), Eqp(200, 3))[1..]}}
            """);
        var red = plan.Result.Groups.Single().Containers.Single();
        Assert.Equal(new[] { $"{Texture} > chara/same.tex" }, red.SwapEntries().Select(e => $"{e.Key} > {e.Target}").ToArray());
        Assert.Equal(new[] { Eqp(100, 5) }, EntriesOf(red));
        Assert.Equal(new[]
        {
            new MergeConflict(Material, "Colour / Red (Base)", "Top"),
            new MergeConflict("Eqp[Slot=Body, SetId=200] 2", "Colour / Red (Base)", "Top"),
        }, plan.Conflicts.ToArray());
    }

    private static void OptionEntriesOverlap()
    {
        static string Red(params string[] entries) => $$"""
            "Groups":[{"Type":"Multi","Name":"Colour","Options":[{{Entries(entries).Replace("{\"Manip", "{\"Name\":\"Red\",\"Manip")}}]}]
            """;
        var plan = MergeDefinitions(Red(Eqp(100, 1), Eqp(200, 2)), Red(Eqp(200, 2), Eqp(100, 5)));
        Assert.Equal(new[] { Eqp(200, 2), Eqp(100, 5) }, EntriesOf(plan.Result.Groups.Single().Containers.Single()));
        Assert.Equal(new[] { new MergeConflict("Eqp[Slot=Body, SetId=100] 5", "Colour / Red", "Top") }, plan.Conflicts.ToArray());
    }

    // ── Groups ──────────────────────────────────────────────────────────────

    private static void TooManyOptions()
    {
        static string Numbered(int from, int count) => Multi([.. Enumerable.Range(from, count).Select(i => ($"Option {i}", 0, Array.Empty<string>()))]);
        // One option is in both packs: 20 and 13 make 32.
        var plan = MergeGroups([Numbered(1, 20)], [Numbered(20, 13)]);
        Assert.Equal(32, plan.Result.Groups.Single().Options.Count());

        plan = MergeGroups([Numbered(1, 20)], [Numbered(20, 14)]);
        Assert.Equal(new[] { "Extras|20", "Extras (Top)|14" }, plan.Result.Groups.Select(g => $"{g.Name}|{g.Options.Count()}").ToArray());
        Assert.Equal("'Extras' could not be merged: together the two would have more than 32 options, so the one from 'Top' was added as its own group.",
            plan.Notes[0]);
    }

    private static void GroupWithoutOptions()
    {
        var plan = MergeDefinitions("""
            "Groups":[{"Type":"Multi","Name":"Extras"}]
            """, """
            "Groups":[{"Type":"Multi","Name":"Extras","DefaultSettings":1,"Options":[{"Name":"Glow"}]}]
            """);
        var extras = plan.Result.Groups.Single();
        Assert.Equal("Glow", Json.GetString(extras.Options.Single()["Name"]));
        Assert.Equal(1, extras.Containers.Count);
        Assert.Equal(1, Json.GetInt(extras.Node["DefaultSettings"], 0));
        Assert.Equal(new[] { "Merged the 'Extras' options of both modpacks." }, plan.Notes.ToArray());
    }

    private static void AddedGroupName()
    {
        static string Named(string type, params string[] names)
            => $"\"Groups\":[{string.Join(",", names.Select(n => $$"""{"Type":"{{type}}","Name":"{{n}}","Options":[{"Name":"On"}]}"""))}]";
        var plan = MergeDefinitions(Named("Single", "Style", "style (TOP)", "Style (Top) 2"), Named("Multi", "Style"));
        Assert.Equal("Style (Top) 3", plan.Result.Groups[^1].Name);
        Assert.Equal("'Style' from 'Top' was added as 'Style (Top) 3', since 'Base' has a different group of that name.", plan.Notes[0]);
    }

    private static void ImcGroupOfAnotherItem()
    {
        static string Parts(string identifier) => $$"""
            "Groups":[{"Type":"Imc","Name":"Parts","Identifier":{{identifier}},"DefaultEntry":{{Entry(1)}},"Options":[{"Name":"Bow","AttributeMask":1}]}]
            """;
        var plan = MergeDefinitions(Parts(ImcIdentifier), Parts(ImcIdentifier.Replace("100", "200")));
        Assert.Equal(new[] { "Parts|100", "Parts (Top)|200" },
            plan.Result.Groups.Select(g => $"{g.Name}|{Json.GetInt(g.Node["Identifier"]!["PrimaryId"], 0)}").ToArray());
        Assert.Equal(0, plan.Conflicts.Count);
        Assert.Equal(0, plan.GroupsMerged);
    }

    private static void ImcGroupWithoutOptions()
    {
        var plan = MergeDefinitions($$"""
            "Groups":[{"Type":"Imc","Name":"Parts","Page":3,"Identifier":{{ImcIdentifier}},"DefaultEntry":{{Entry(1)}},"Options":[{"Name":"Belt","AttributeMask":8}]}]
            """, $$"""
            "Groups":[{"Type":"Imc","Name":"Parts","Page":1,"Identifier":{{ImcIdentifier}},"DefaultEntry":{{Entry(2)}}}]
            """);
        var parts = plan.Result.Groups.Single();
        Assert.Equal(3, Json.GetInt(parts.Node["Page"], 0));
        Assert.Equal(2, Json.GetInt(parts.Node["DefaultEntry"]!["MaterialId"], 0));
        Assert.Equal("""{"Name":"Belt","AttributeMask":8}""", parts.Options.Single().ToJsonString());
        Assert.Equal(new[] { new MergeConflict("IMC attributes of 'Parts'", "Parts", "Top") }, plan.Conflicts.ToArray());
        Assert.Equal(new[] { "The 'Parts' IMC options only 'Base' has were kept in the merged group." }, plan.Notes.ToArray());
    }

    /// <summary>"Both" gives way to "Cape", which takes its ID so that the lower pack's condition still finds something; "Plain" has none to give.</summary>
    private static void ImcOptionsWithoutIds()
    {
        const string both = "aaaaaaaa-0000-0000-0000-000000000003";
        static string Parts(int material, string options) => $$"""
            {"Type":"Imc","Name":"Parts","Identifier":{{ImcIdentifier}},"DefaultEntry":{{Entry(material)}},"Options":[{{options}}]}
            """;
        var lower = Parts(1, $$"""{"Id":"{{both}}","Name":"Both","AttributeMask":6},{"Name":"Plain","AttributeMask":24}""");
        var top = Parts(2, """{"Name":"Cape","AttributeMask":2},{"Name":"Sash","AttributeMask":8}""");
        var plan = MergeDefinitions($$"""
            "Groups":[{{lower}},{"Type":"Multi","Name":"Extras","Options":[{"Name":"Glow","Condition":{"Option":"{{both}}"} }]}]
            """, $"\"Groups\":[{top}]");
        Assert.Equal(new[] { $"Cape|{both}", "Sash|" },
            plan.Result.Groups[0].Options.Select(o => $"{Json.GetString(o["Name"])}|{Json.GetString(o["Id"])}").ToArray());
        Assert.Equal(both, Json.GetString(plan.Result.Groups[1].Options.Single()["Condition"]!["Option"]));
        Assert.Equal(new[]
        {
            "'Parts' lost 'Both', 'Plain' of 'Base': options of 'Top' switch the same attributes, and Penumbra allows only one for each.",
        }, plan.Notes.ToArray());
    }

    // ── References, files and the mod's own data ────────────────────────────

    private static void ReferencesInLists()
    {
        const string lower = "aaaaaaaa-0000-0000-0000-000000000001", top = "bbbbbbbb-0000-0000-0000-000000000001";
        static string Style(string id) => $$"""{"Type":"Multi","Id":"{{id}}","Name":"Style","Options":[{"Name":"Red"}]}""";
        var plan = MergeDefinitions($"\"Groups\":[{Style(lower)}]", $$"""
            "Groups":[{{Style(top)}},{"Type":"Multi","Name":"Extras","Options":[
              {"Name":"Glow","Condition":{"Any":[{"Group":"{{top}}","Count":1},["{{top}}","other"],"{{top}}"]} }]}]
            """);
        Assert.Equal($$"""{"Any":[{"Group":"{{lower}}","Count":1},["{{lower}}","other"],"{{lower}}"]}""",
            plan.Result.Groups.Single(g => g.Name == "Extras").Options.Single()["Condition"]!.ToJsonString());
    }

    private static void MissingFilesAreListed()
    {
        var plan = MergeDefinitions($$"""
            "DefaultData":{"Files":{"{{Material}}":"m\\gone.mtrl"} }
            """, $$"""
            "DefaultData":{"Files":{"{{Texture}}":"t\\lost.tex"} },"Groups":[{{Group("Style", 0, Model, "T/Lost.tex")}}]
            """);
        // One file under two names of its path is one missing file.
        Assert.Equal(new[] { @"Base: m\gone.mtrl", @"Top: t\lost.tex" }, plan.MissingFiles.ToArray());
        Assert.Equal(0, plan.Copies.Count);
        Assert.Equal(@"t\lost.tex", Json.GetString(plan.Result.Default.Files![Texture]));
        Assert.Equal(@"t\lost.tex", Json.GetString(plan.Result.Groups.Single().Containers.Single().Files![Model]));
    }

    private static void FileTheLowerPackLacks()
    {
        using var lower = new TempDir();
        using var top = new TempDir();
        lower.Json("meta.json", $$"""{"FileVersion":4,"Name":"Base","DefaultData":{"Files":{"{{Material}}":"t.tex"} } }""");
        top.Json("meta.json", $$"""{"FileVersion":4,"Name":"Top","DefaultData":{"Files":{"{{Texture}}":"t.tex"} } }""");
        top.File("t.tex", [1]);
        var plan = ModMerger.Plan(lower.Path, top.Path, "Merged");
        Assert.Equal("t.tex", Json.GetString(plan.Result.Default.Files![Material]));
        Assert.Equal("t_2.tex", Json.GetString(plan.Result.Default.Files[Texture]));
        Assert.Equal(new[] { "Base: t.tex" }, plan.MissingFiles.ToArray());
        Assert.Equal(new[] { new MergeCopy(top.Path, "t.tex", "t_2.tex") }, plan.Copies.ToArray());
        Assert.Equal(0, plan.RenamedFiles);
        Assert.Equal(0, plan.SharedFiles);
    }

    private static void MetaOfOnePack()
    {
        static JsonObject Meta(string lower, string top) => MergeDefinitions(lower, top).Result.Meta;
        const string a = """
            "Description":"First."
            """, b = """
            "Description":"Second."
            """, none = """
            "Version":"1"
            """;
        Assert.Equal("First.\n\nTop:\nSecond.", Json.GetString(Meta(a, b)["Description"]));
        Assert.Equal("Second.", Json.GetString(Meta(none, b)["Description"]));
        Assert.Equal("First.", Json.GetString(Meta(a, none)["Description"]));
        Assert.Equal("First.", Json.GetString(Meta(a, a)["Description"]));

        // The lower pack has none of these lists.
        var meta = Meta(none, """
            "ModTags":["gear"],"DefaultPreferredItems":[7],"RequiredFeatures":["Atch"],"PageNames":{"1":"Shapes"},
            "Groups":[{"Type":"Multi","Name":"Style","Page":1,"Options":[{"Name":"On"}]}]
            """);
        Assert.Equal("""["gear"] [7] ["Atch"] {"1":"Shapes"}""", string.Join(' ',
            new[] { "ModTags", "DefaultPreferredItems", "RequiredFeatures", "PageNames" }.Select(p => meta[p]!.ToJsonString())));
    }

    private static void RefusedMerges()
    {
        using var lower = new TempDir();
        using var top = new TempDir();
        using var output = new TempDir();
        lower.Json("meta.json", """{"FileVersion":4,"Name":"Base"}""");
        top.Json("meta.json", """{"FileVersion":4,"Name":"Top"}""");
        Assert.Equal("Choose two different modpacks.", Assert.Throws<InvalidOperationException>(
            () => ModMerger.Plan(lower.Path, lower.Path.ToUpperInvariant() + "\\", "Merged")).Message);

        output.File("note.txt", [1]);
        var plan = ModMerger.Plan(lower.Path, top.Path, "Merged");
        Assert.Equal($"The output directory is not empty: {output.Path}",
            Assert.Throws<IOException>(() => ModMerger.Write(plan, output.Path)).Message);
        Assert.True(!File.Exists(Path.Combine(output.Path, "meta.json")), "nothing is written");
    }

    // ── Runs of several conversions ─────────────────────────────────────────

    private const string NewPath = "chara/equipment/e0300/texture/v01_c0101e0300_top_d.tex";

    /// <summary>The second conversion of each run also edits the definition, which must be back as the first one left it.</summary>
    private static void RunConflicts()
    {
        static void Write(StubPlan plan, string file) => plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, file, [1], ""));
        static void Move(StubPlan plan, string from, string to) => plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Move, from, to, null, ""));
        static void Delete(StubPlan plan, string file) => plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Delete, file, file, null, ""));

        Refused("convert the same item (E0100)", _ => { }, _ => { }, ["e0100"], ["x", "E0100"]);
        Refused($"redirect the same game path ({NewPath})", p => p.Result.Default.Files![NewPath] = "one.tex", p => p.Result.Default.Files![NewPath] = "two.tex");
        Refused(@"write the same file (new\one.tex)", p => Write(p, "New/One.tex"), p => Write(p, @"new\one.TEX"));
        // Under which name a file is moved away does not matter, only that both take it.
        Refused("move or delete the same file (a.tex)", p => Move(p, "a.tex", "one.tex"), p => Move(p, "A.tex", "two.tex"));
        Refused("move or delete the same file (a.tex)", p => Delete(p, "a.tex"), p => Move(p, "a.tex", "two.tex"));
        Refused("use the same file, one writing it and one moving it away (a.tex)", p => Move(p, "a.tex", "one.tex"), p => Write(p, "a.tex"));
        Refused("use the same file, one writing it and one moving it away (a.tex)", p => Write(p, "a.tex"), p => Delete(p, "a.tex"));
        Refused("change the same IMC option group ('Parts')", p => p.Result.Groups[0].Node["Priority"] = 1, p => p.Result.Groups[0].Node["Priority"] = 2);
        // Without a name it goes by its place in the mod's list.
        Refused("change the same IMC option group (group 2)", p => p.Result.Groups[1].Node["Priority"] = 1, p => p.Result.Groups[1].Node["Priority"] = 2);

        static void Refused(string reason, Action<StubPlan> first, Action<StubPlan> second, string[]? roots = null, string[]? others = null)
        {
            using var mod = RunMod();
            var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
            var merger = new ModPlanMerger(context);
            var accepted = merger.Add("first", roots ?? ["first"], Planned(first));
            Assert.True(!accepted.Rejected, string.Join("; ", accepted.Diagnostics.Select(d => d.Message)));
            var before = context.Result.ToJson().ToJsonString();

            var refused = merger.Add("second", others ?? ["second"], Planned(plan =>
            {
                second(plan);
                plan.Result.Default.Files!["chara/only/second.tex"] = "second.tex";
                plan.Result.Groups[2].Node["Priority"] = 9;
                plan.Result.Meta["Name"] = "Second";
            }));
            var conflict = new PlanDiagnostic("queue_conflict", $"'second' and 'first' both {reason}, so they cannot be converted together. " +
                                                                "Remove one of them, or convert them one after the other.", true);
            Assert.True(refused.Rejected, $"refused: {reason}");
            Assert.Equal(new[] { conflict }, refused.Diagnostics.ToArray());
            Assert.Equal(before, context.Result.ToJson().ToJsonString());

            var run = merger.Build();
            Assert.Equal(new[] { conflict }, run.Diagnostics.ToArray());
            Assert.True(run.HasBlockers, "the run is refused as a whole");
            Assert.Equal(accepted.Plan!.Files.ToArray(), run.Files.ToArray());
        }
    }

    /// <summary>Only a path that came back in between can be taken a second time.</summary>
    private static void RunConflictOnRemovedPath()
    {
        using var mod = RunMod();
        var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
        var merger = new ModPlanMerger(context);
        Assert.True(!merger.Add("first", ["1"], Planned(p => p.Result.Default.Files!.Remove(Texture))).Rejected);
        Assert.True(!merger.Add("second", ["2"], Planned(p => p.Result.Default.Files![Texture] = "b.tex")).Rejected);
        var third = merger.Add("third", ["3"], Planned(p => p.Result.Default.Files!.Remove(Texture)));
        Assert.Equal($"'third' and 'first' both take over the same game path ({Texture}), so they cannot be converted together. " +
                     "Remove one of them, or convert them one after the other.", third.Diagnostics.Single().Message);
        Assert.Equal("b.tex", Json.GetString(context.Result.Default.Files![Texture]));
    }

    private static void RunTakesBackFailures()
    {
        using var mod = RunMod();
        var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
        var merger = new ModPlanMerger(context);
        var before = context.Result.ToJson().ToJsonString();

        var failed = merger.Add("first", ["item"], ctx =>
        {
            ctx.Result.Default.Files![NewPath] = "one.tex";
            throw new InvalidOperationException("No such item.");
        });
        Assert.True(failed is { Rejected: true, Plan: null }, "a failed conversion has no plan");
        Assert.Equal(new[] { new PlanDiagnostic("planning_failed", "first: No such item.", true) }, failed.Diagnostics.ToArray());
        Assert.Equal(before, context.Result.ToJson().ToJsonString());

        var reason = new PlanDiagnostic("empty_plan", "Nothing to convert.", true);
        var blocked = merger.Add("second", ["item"], Planned(p =>
        {
            p.Result.Default.Files![NewPath] = "two.tex";
            p.Diagnostics.Add(reason);
        }));
        Assert.True(blocked is { Rejected: true, Plan: not null }, "a blocked conversion is taken back");
        Assert.Equal(new[] { reason }, blocked.Diagnostics.ToArray());
        Assert.Equal(before, context.Result.ToJson().ToJsonString());

        // What was taken back claims nothing: the same item and path are free for another one.
        Assert.True(!merger.Add("third", ["item"], Planned(p => p.Result.Default.Files![NewPath] = "three.tex")).Rejected);
        var run = merger.Build();
        Assert.True(run.HasBlockers && run.Diagnostics.Count == 0, "the run is refused, and the reasons stay with their conversions");
        Assert.Equal(new[] { "first", "second", "third" }, run.Entries.Select(e => e.Description).ToArray());
    }

    private static void RunChecksItsOperations()
    {
        using var mod = RunMod();
        var merger = new ModPlanMerger(new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true));
        // Within one conversion, which the comparison between them does not look at.
        Assert.True(!merger.Add("first", ["1"], Planned(p => p.Files.AddRange(
        [
            new PlannedFileOperation(LocalFileOperation.Write, null, "New.tex", [1], ""),
            new PlannedFileOperation(LocalFileOperation.Write, null, "new.tex", [2], ""),
            new PlannedFileOperation(LocalFileOperation.Write, null, "a.tex", [3], ""),
            new PlannedFileOperation(LocalFileOperation.Delete, "A.tex", "A.tex", null, ""),
        ]))).Rejected);
        Assert.Equal(new[]
        {
            new PlanDiagnostic("queue_conflict", "Two conversions in this run both write new.tex.", true),
            new PlanDiagnostic("queue_conflict", "One conversion in this run writes a.tex while another moves or deletes it.", true),
        }, merger.Build().Diagnostics.ToArray());
    }

    // ── Fixtures ────────────────────────────────────────────────────────────

    /// <summary>A plan made by hand, as any of the planners could make it.</summary>
    private sealed class StubPlan(PenumbraMod result, ConversionOutputMode mode) : ModFilePlan(result)
    {
        public override ConversionOutputMode Mode => mode;
    }

    private static Func<ModPlanContext, IModFilePlan> Planned(Action<StubPlan> edit) => context =>
    {
        var plan = new StubPlan(context.Result, context.Mode);
        edit(plan);
        return plan;
    };

    /// <summary>A mod with one file, an IMC group with a name and one without, and an option group.</summary>
    private static TempDir RunMod()
    {
        static string Imc(string name) => $$"""
            {"Type":"Imc",{{name}}"Identifier":{{ImcIdentifier}},"DefaultEntry":{{Entry(1)}},"Options":[]}
            """;
        var mod = new TempDir();
        mod.Json("meta.json", $$"""
            {"FileVersion":4,"Name":"Run","DefaultData":{"Files":{"{{Texture}}":"a.tex"} },
             "Groups":[{{Imc("\"Name\":\"Parts\",")}},{{Imc("")}},{{Group("Style", 0)}}]}
            """);
        mod.File("a.tex", [1]);
        return mod;
    }

    /// <summary>A combining group "Mix" with these options (name, ID) and the files of each combination (path, then file).</summary>
    private static string Combining((string Name, string? Id)[] options, params string[][] containers) => new JsonObject
    {
        ["Type"] = "Combining", ["Name"] = "Mix",
        ["Options"] = new JsonArray([.. options.Select(o => (JsonNode)(o.Id == null ? new JsonObject { ["Name"] = o.Name } : new JsonObject { ["Name"] = o.Name, ["Id"] = o.Id }))]),
        ["Containers"] = new JsonArray([.. containers.Select(c => (JsonNode)new JsonObject
        {
            ["Files"] = new JsonObject(c.Chunk(2).Select(f => KeyValuePair.Create(f[0], (JsonNode?)f[1]))),
        })]),
    }.ToJsonString();

    private static string With(this string json, string property, string value)
    {
        var node = JsonNode.Parse(json)!;
        node[property] = value;
        return node.ToJsonString();
    }

    private static string Eqp(int set, int entry) => $$$"""{"Type":"Eqp","Manipulation":{"Entry":{{{entry}}},"SetId":{{{set}}},"Slot":"Body"}}""";

    /// <summary>The IMC entry of <see cref="ImcIdentifier"/> with this material folder.</summary>
    private static string Imc(int material)
    {
        var manipulation = (JsonObject)JsonNode.Parse(ImcIdentifier)!;
        manipulation["Entry"] = JsonNode.Parse(Entry(material));
        return new JsonObject { ["Type"] = "Imc", ["Manipulation"] = manipulation }.ToJsonString();
    }

    private static string Entries(params string[] entries) => $"{{\"Manipulations\":[{string.Join(",", entries)}]}}";

    private static string[] EntriesOf(ModContainer container) => (container.Manipulations?.OfType<JsonObject>() ?? []).Select(m => m.ToJsonString()).ToArray();
}
