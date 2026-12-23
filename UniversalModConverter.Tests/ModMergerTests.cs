using System.Text;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;

/// <summary>Merging two modpacks that were split from one mod.</summary>
internal static partial class ModMergerTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Merging modpacks: the top pack wins every overlap", TopPackWins),
        ("Merging modpacks: a group of each pack keeps its own IDs", DuplicateIdsAreReplaced),
        ("Merging modpacks: a renamed file never stands in for one of the same new name", RenamedFileKeepsItsSource),
        ("Merging modpacks: merged groups keep IDs every condition can find, and the top pack's options win", MergedGroupIds),
        ("Merging modpacks: IMC options pair by name and the lower pack's others are kept", ImcOptionsPairByName),
        ("Merging modpacks: a merged group outranks the lower pack's groups where the top pack changed it", MergedGroupOutranksLower),
        ("Merging groups: what the top pack changes wins whichever of its groups go up", RaisedGroupsLetTheTopPackWin),
        ("Merging groups: a raised group's other options are mentioned", NoteOnTheOtherOptions),
        ("Merging groups: the lower pack's other options do not hide the top pack's file", LowerOptionsStayBelowTheTopPack),
        ("Merging groups: a file both packs share hides nothing", ASharedFileHidesNothing),
        ("Merging options that are on together: the top pack's changes win, in its order", OptionsOnTogetherFollowTheTopPack),
        ("Merging options that are on together: nothing moves that gains nothing", OptionsMoveOnlyToWin),
        ("Merging groups: an IMC group for every variant is outranked for each of them", AllVariantsGroupIsOutranked),
        ("Merging modpacks: the top pack's groups keep their own order", TopGroupsKeepOrder),
        ("Merging modpacks: a merged group stays where it is when nothing calls for more", MergedGroupKeepsPlace),
        ("Merging IMC groups: an option switching attributes the top pack's do is left out, its references kept", ImcOptionsNeverShareAttributes),
        ("Merging modpacks: references resolve where the lower pack has no IDs", MissingIdsAreFilled),
        ("Merging modpacks: the top pack's pages keep their names and its features are required", PagesAndFeatures),
        ("Merging modpacks: an IMC group that decides the top pack's default entry is mentioned", HiddenImcEntryIsNoted),
        ("Merging IMC groups: one for every variant is not replaced by one for a single variant", AllVariantsGroupIsKept),
        ("Merging modpacks: a plan is not written once a modpack has changed", ChangedPackIsNoticed),
        .. BranchTests,
    ];

    private const string ImcIdentifier = """{"PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"}""";

    private static string Entry(int material) =>
        $$"""{"MaterialId":{{material}},"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0}""";

    /// <summary>A modpack with only these definition properties, and no files.</summary>
    private static ModMergePlan MergeDefinitions(string lower, string top)
    {
        using var baseMod = new TempDir();
        using var overlay = new TempDir();
        baseMod.Json("meta.json", $$"""{"FileVersion":4,"Name":"Base",{{lower}}}""");
        overlay.Json("meta.json", $$"""{"FileVersion":4,"Name":"Top",{{top}}}""");
        return ModMerger.Plan(baseMod.Path, overlay.Path, "Merged");
    }

    /// <summary>
    /// Penumbra drops an IMC option whose attributes another one has, and refuses a mod with a condition on it. The lower
    /// pack's "Kapuze" is the top pack's "Hood" by attribute, and "Both" overlaps it, so neither is added beside it and
    /// what the lower pack hangs on them follows. "Belt" shares nothing and stays. The two packs use the same IDs for
    /// different things, which must not cross over.
    /// </summary>
    private static void ImcOptionsNeverShareAttributes()
    {
        const string kapuze = "aaaaaaaa-0000-0000-0000-000000000002", both = "aaaaaaaa-0000-0000-0000-000000000003";
        const string belt = "aaaaaaaa-0000-0000-0000-000000000004", hide = "aaaaaaaa-0000-0000-0000-000000000005";
        const string hood = "bbbbbbbb-0000-0000-0000-000000000002", off = "bbbbbbbb-0000-0000-0000-000000000003";
        string Child(string name, string id, string condition) => $$$"""
            {"Type":"Multi","Id":"{{{id}}}","Name":"{{{name}}}","Options":[{"Name":"On","Files":{},"Condition":{"Option":"{{{condition}}}"} }]}
            """;
        var plan = MergeDefinitions($$"""
            "Groups":[{"Type":"Imc","Name":"Parts","Identifier":{{ImcIdentifier}},"DefaultEntry":{{Entry(1)}},"Options":[
                {"Id":"{{kapuze}}","Name":"Kapuze","AttributeMask":1},{"Id":"{{both}}","Name":"Both","AttributeMask":6},
                {"Id":"{{belt}}","Name":"Belt","AttributeMask":8},{"Id":"{{hide}}","Name":"Hide","IsDisableSubMod":true,"AttributeMask":0}]},
              {{Child("On Kapuze", "aaaaaaaa-0000-0000-0000-000000000010", kapuze)}},
              {{Child("On Both", "aaaaaaaa-0000-0000-0000-000000000011", both)}},
              {{Child("On Hide", "aaaaaaaa-0000-0000-0000-000000000012", hide)}}]
            """, $$"""
            "Groups":[{"Type":"Imc","Name":"Parts","Identifier":{{ImcIdentifier}},"DefaultEntry":{{Entry(2)}},"Options":[
                {"Id":"{{hood}}","Name":"Hood","AttributeMask":1},{"Id":"{{both}}","Name":"Cape","AttributeMask":2},
                {"Id":"{{off}}","Name":"Off","IsDisableSubMod":true,"AttributeMask":0}]},
              {{Child("On Cape", "bbbbbbbb-0000-0000-0000-000000000010", both)}}]
            """);

        var groups = plan.Result.Groups;
        var parts = groups.Single(g => g.Name == "Parts");
        Assert.Equal(new[] { "Hood", "Cape", "Off", "Belt" }, parts.Options.Select(o => Json.GetString(o["Name"])!).ToArray());
        var used = 0;
        foreach (var mask in parts.Options.Select(o => Json.GetInt(o["AttributeMask"], 0)))
        {
            Assert.Equal(0, used & mask);
            used |= mask;
        }
        string Named(string group) => Json.GetString(groups.Single(g => g.Name == group).Options.Single()["Condition"]!["Option"])!;
        string IdOf(string option) => Json.GetString(parts.Options.Single(o => Json.StringEquals(o["Name"], option))["Id"])!;
        Assert.Equal(4, parts.Options.Select(o => Json.GetString(o["Id"])).Distinct().Count());
        Assert.Equal(IdOf("Hood"), Named("On Kapuze"));
        Assert.Equal(IdOf("Cape"), Named("On Both"));
        Assert.Equal(IdOf("Off"), Named("On Hide"));
        Assert.Equal(IdOf("Cape"), Named("On Cape"));
        Assert.True(plan.Notes.Any(n => n.Contains("'Both'") && !n.Contains("'Kapuze'")), string.Join("\n", plan.Notes));
    }

    /// <summary>A hand-written lower pack may leave IDs out; the top pack's conditions on what is merged must still find it.</summary>
    private static void MissingIdsAreFilled()
    {
        const string style = "bbbbbbbb-0000-0000-0000-000000000001", red = "bbbbbbbb-0000-0000-0000-000000000002";
        const string parts = "bbbbbbbb-0000-0000-0000-000000000003", hood = "bbbbbbbb-0000-0000-0000-000000000004";
        string Groups(bool ids)
        {
            string Id(string id) => ids ? $"\"Id\":\"{id}\"," : string.Empty;
            return $$"""
                {"Type":"Multi",{{Id(style)}}"Name":"Style","Options":[{ {{Id(red)}}"Name":"Red"}]},
                {"Type":"Imc",{{Id(parts)}}"Name":"Parts","Identifier":{{ImcIdentifier}},"DefaultEntry":{{Entry(1)}},
                 "Options":[{ {{Id(hood)}}"Name":"Hood","AttributeMask":1}]}
                """;
        }
        var result = MergeDefinitions($"\"Groups\":[{Groups(false)}]", $$"""
            "Groups":[{{Groups(true)}},
              {"Type":"Multi","Id":"bbbbbbbb-0000-0000-0000-000000000005","Name":"Extras","ParentSetting":"{{red}}","Options":[
                {"Name":"Glow","Condition":{"Option":"{{hood}}"} }]}]
            """).Result;
        var known = result.Groups.SelectMany(g => g.Options.Prepend(g.Node)).Select(n => Json.GetString(n["Id"])).OfType<string>().ToList();
        Assert.Equal(known.Distinct(StringComparer.OrdinalIgnoreCase).Count(), known.Count);
        var extras = result.Groups.Single(g => g.Name == "Extras");
        var styleGroup = result.Groups.Single(g => g.Name == "Style");
        Assert.Equal(Json.GetString(styleGroup.Options.Single()["Id"])!, Json.GetString(extras.Node["ParentSetting"])!);
        Assert.True(Json.GetString(styleGroup.Node["Id"]) != null, "the merged group takes the top pack's ID");
        Assert.True(known.Contains(Json.GetString(extras.Options.Single()["Condition"]!["Option"])!), "the condition finds the IMC option");
    }

    /// <summary>
    /// The top pack's groups go to a page of their name: the lower pack's where it has one, a new one where the lower pack
    /// uses the number for something else, and a page without a name keeps its number.
    /// </summary>
    private static void PagesAndFeatures()
    {
        string OnPage(string name, int page) => $$"""{"Type":"Multi","Name":"{{name}}","Page":{{page}},"Options":[{"Name":"On"}]}""";
        var result = MergeDefinitions($$"""
            "RequiredFeatures":["Atch"],"PageNames":{"0":"Colours","2":"Extras"},
            "Groups":[{{OnPage("A", 0)}},{{OnPage("B", 1)}},{{OnPage("C", 2)}}]
            """, $$"""
            "RequiredFeatures":["Atch","Shp"],"PageNames":{"0":"extras","1":"Shapes","4":"Sounds"},
            "Groups":[{{OnPage("D", 0)}},{{OnPage("E", 1)}},{{OnPage("F", 3)}},{{OnPage("G", 4)}},{{OnPage("A", 4)}}]
            """).Result;
        int PageOf(string name) => Json.GetInt(result.Groups.Single(g => g.Name == name).Node["Page"], 0);
        var names = (JsonObject)result.Meta["PageNames"]!;
        Assert.Equal(new[] { 0, 1, 2 }, new[] { "A", "B", "C" }.Select(PageOf).ToArray());
        Assert.Equal(new[] { 2, 5, 3, 4 }, new[] { "D", "E", "F", "G" }.Select(PageOf).ToArray());
        Assert.Equal("Colours|Extras|Sounds|Shapes", string.Join("|", new[] { "0", "2", "4", "5" }.Select(p => Json.GetString(names[p]))));
        Assert.Equal(4, names.Count);
        Assert.Equal(2, ((JsonArray)result.Meta["RequiredFeatures"]!).Count);
    }

    /// <summary>An IMC group wins over the default, so the top pack's default entry can only be pointed out as lost.</summary>
    private static void HiddenImcEntryIsNoted()
    {
        string Default(int material)
        {
            var manipulation = (JsonObject)JsonNode.Parse(ImcIdentifier)!;
            manipulation["Entry"] = JsonNode.Parse(Entry(material));
            return $$"""
                "DefaultData":{"Manipulations":[{"Type":"Imc","Manipulation":{{manipulation.ToJsonString()}}}]}
                """;
        }
        var group = $$"""{"Type":"Imc","Name":"Parts","Identifier":{{ImcIdentifier}},"DefaultEntry":{{Entry(1)}},"Options":[{"Name":"Bow","AttributeMask":1}]}""";
        bool Noted(string top) => MergeDefinitions($"\"Groups\":[{group}]", top).Notes.Any(n => n.Contains("'Parts' from 'Base'"));
        Assert.True(Noted(Default(2)), "the top pack's other material folder is hidden");
        Assert.True(!Noted(Default(1)), "the group starts from the same entry");
        Assert.True(!Noted($"{Default(2)},\"Groups\":[{group}]"), "the top pack's own group hides it there too");
    }

    /// <summary>
    /// The top pack's group for variant 1 is added above the lower pack's for every variant: it decides variant 1 and the
    /// others keep their options. The other way round one group covers both.
    /// </summary>
    private static void AllVariantsGroupIsKept()
    {
        string Parts(bool all, int material) => $$"""
            "Groups":[{"Type":"Imc","Name":"Parts","AllVariants":{{(all ? "true" : "false")}},"Identifier":{{ImcIdentifier}},
              "DefaultEntry":{{Entry(material)}},"Options":[{"Name":"Bow","AttributeMask":1}]}]
            """;
        var plan = MergeDefinitions(Parts(true, 1), Parts(false, 2));
        var groups = plan.Result.Groups;
        Assert.Equal(2, groups.Count);
        Assert.True(Json.TryGetBool(groups[0].Node["AllVariants"], out var every) && every, "the lower pack's group keeps every variant");
        Assert.True(Json.GetInt(groups[1].Node["Priority"], 0) > Json.GetInt(groups[0].Node["Priority"], 0), "the top pack's wins its variant");
        Assert.True(plan.Notes.Any(n => n.Contains("every variant")), string.Join("\n", plan.Notes));
        Assert.Equal(1, MergeDefinitions(Parts(false, 1), Parts(true, 2)).Result.Groups.Count);
    }

    /// <summary>
    /// A plan decides which files are shared, renamed or missing, so one made before a modpack changed is refused. The time
    /// Penumbra writes into the definition on every save is no change.
    /// </summary>
    private static void ChangedPackIsNoticed()
    {
        using var baseMod = new TempDir();
        using var overlay = new TempDir();
        using var output = new TempDir(create: false);
        string Meta(string name, string more = "") => $$$"""
            {"FileVersion":4,"Name":"{{{name}}}"{{{more}}},"DefaultData":{"Files":{"{{{Texture}}}":"t.tex"}} }
            """;
        baseMod.Json("meta.json", Meta("Base"));
        baseMod.File("t.tex", "one"u8.ToArray());
        overlay.Json("meta.json", Meta("Top"));
        overlay.File("t.tex", "one"u8.ToArray());

        var plan = ModMerger.Plan(baseMod.Path, overlay.Path, "Merged");
        overlay.File("t.tex", "changed"u8.ToArray());
        Assert.True(Assert.Throws<MergeSourceChangedException>(() => ModMerger.Write(plan, output.Path)).Message.Contains("'Top'"), "the message names the modpack");
        Assert.True(!Directory.Exists(output.Path), "nothing is created");

        plan = ModMerger.Plan(baseMod.Path, overlay.Path, "Merged");
        baseMod.Json("meta.json", Meta("Base", ",\"Author\":\"Alice\""));
        Assert.True(Assert.Throws<MergeSourceChangedException>(() => ModMerger.Write(plan, output.Path)).Message.Contains("'Base'"), "the message names the modpack");

        plan = ModMerger.Plan(baseMod.Path, overlay.Path, "Merged");
        baseMod.Json("meta.json", Meta("Base", ",\"Author\":\"Alice\",\"LastWrite\":\"2026-12-22T10:00:00Z\""));
        ModMerger.Write(plan, output.Path);
        Assert.True(File.Exists(Path.Combine(output.Path, "meta.json")), "a save without a change does not matter");
    }

    /// <summary>
    /// Options of an IMC group pair by name, not by position: a top pack with fewer or reordered
    /// options must not delete the lower pack's, nor give one option another's ID, or the
    /// lower pack's conditions end up pointing at nothing, or at the wrong option.
    /// </summary>
    private static void ImcOptionsPairByName()
    {
        using var baseMod = new TempDir();
        using var overlay = new TempDir();
        const string baseImc = "aaaaaaaa-0000-0000-0000-000000000001", topImc = "bbbbbbbb-0000-0000-0000-000000000001";
        const string baseHood = "aaaaaaaa-0000-0000-0000-000000000002", baseCape = "aaaaaaaa-0000-0000-0000-000000000003";
        const string topCape = "bbbbbbbb-0000-0000-0000-000000000002";
        const string imc = """
            "Identifier":{"PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"},
            "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0}
            """;

        baseMod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Base","Groups":[
              {"Type":"Imc","Id":"{{{baseImc}}}","Name":"Parts",{{{imc}}},
               "Options":[{"Id":"{{{baseHood}}}","Name":"Hood","AttributeMask":1},{"Id":"{{{baseCape}}}","Name":"Cape","AttributeMask":2}]},
              {"Type":"Multi","Id":"aaaaaaaa-0000-0000-0000-000000000004","Name":"Extras","Options":[
                {"Name":"Glow","Files":{},"Condition":{"Group":"{{{baseImc}}}","Options":["{{{baseHood}}}"]} } ] } ] }
            """);
        overlay.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Top","Groups":[
              {"Type":"Imc","Id":"{{{topImc}}}","Name":"Parts",{{{imc.Replace("\"MaterialId\":1", "\"MaterialId\":2")}}},
               "Options":[{"Id":"{{{topCape}}}","Name":"Cape","AttributeMask":2}]} ] }
            """);

        var result = ModMerger.Plan(baseMod.Path, overlay.Path, "Merged").Result;
        var parts = result.Groups.Single(g => g.Name == "Parts");
        var byName = parts.Options.ToDictionary(o => Json.GetString(o["Name"])!, o => Json.GetString(o["Id"]));
        Assert.Equal(new[] { "Cape", "Hood" }, byName.Keys.Order().ToArray());
        Assert.Equal(baseCape, byName["Cape"]);   // not Hood's ID, which sits first in the lower pack
        Assert.Equal(baseHood, byName["Hood"]);   // not dropped: the lower pack's condition names it
        Assert.Equal(2, Json.GetInt(parts.Node["DefaultEntry"]?["MaterialId"], 0));

        var ids = result.Groups.SelectMany(g => g.Options.Select(o => Json.GetString(o["Id"]))).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var glow = result.Groups.Single(g => g.Name == "Extras").Options.Single();
        Assert.True(glow["Condition"]?["Options"]?.AsArray().All(x => ids.Contains(Json.GetString(x) ?? "")) == true,
            "the lower pack's condition still finds its option");
    }

    /// <summary>
    /// A merged group keeps the lower pack's IDs, which its conditions refer to, and a condition
    /// of the top pack that named its own copy is pointed at the merged one: every reference must
    /// still resolve, or Penumbra refuses the mod. Options the top pack adds to a multi-select
    /// group win where both packs' are on, and start on when they did in their own pack.
    /// </summary>
    private static void MergedGroupIds()
    {
        using var baseMod = new TempDir();
        using var overlay = new TempDir();
        const string baseImc = "aaaaaaaa-0000-0000-0000-000000000001", baseImcOption = "aaaaaaaa-0000-0000-0000-000000000002";
        const string topImc = "bbbbbbbb-0000-0000-0000-000000000001", topImcOption = "bbbbbbbb-0000-0000-0000-000000000002";
        const string baseExtras = "aaaaaaaa-0000-0000-0000-000000000003", topExtras = "bbbbbbbb-0000-0000-0000-000000000003";
        const string imc = """
            "Identifier":{"PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"}
            """;

        baseMod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Base","Groups":[
              {"Type":"Imc","Id":"{{{baseImc}}}","Name":"Parts",{{{imc}}},
               "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0},
               "Options":[{"Id":"{{{baseImcOption}}}","Name":"Hood","AttributeMask":1}]},
              {"Type":"Multi","Id":"{{{baseExtras}}}","Name":"Extras","DefaultSettings":1,"Options":[
                {"Name":"Glow","Files":{"{{{Texture}}}":"t\\glow.tex"},
                 "Condition":{"Group":"{{{baseImc}}}","Options":["{{{baseImcOption}}}"]} } ] } ] }
            """);
        baseMod.File("t/glow.tex", "glow"u8.ToArray());
        overlay.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Top","Groups":[
              {"Type":"Imc","Id":"{{{topImc}}}","Name":"Parts",{{{imc}}},
               "DefaultEntry":{"MaterialId":2,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0},
               "Options":[{"Id":"{{{topImcOption}}}","Name":"Hood","AttributeMask":1}]},
              {"Type":"Multi","Id":"{{{topExtras}}}","Name":"Extras","DefaultSettings":2,"Options":[
                {"Name":"Glow","Files":{} },
                {"Name":"Shine","Files":{"{{{Texture}}}":"t\\shine.tex"},
                 "Condition":{"Group":"{{{topImc}}}","Options":["{{{topImcOption}}}"],"Parent":"{{{topExtras}}}"} } ] } ] }
            """);
        overlay.File("t/shine.tex", "shine"u8.ToArray());

        var result = ModMerger.Plan(baseMod.Path, overlay.Path, "Merged").Result;
        var parts = result.Groups.Single(g => g.Name == "Parts");
        Assert.Equal(baseImc, Json.GetString(parts.Node["Id"]));
        Assert.Equal(baseImcOption, Json.GetString(parts.Options.First()["Id"]));
        Assert.Equal(2, Json.GetInt(parts.Node["DefaultEntry"]?["MaterialId"], 0));

        var ids = result.Groups.SelectMany(g => g.Options.Select(o => Json.GetString(o["Id"])).Append(Json.GetString(g.Node["Id"])))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extras = result.Groups.Single(g => g.Name == "Extras");
        foreach (var option in extras.Options)
            foreach (var reference in option["Condition"]?.AsObject().Select(p => p.Value)
                         .SelectMany(v => v is JsonArray a ? a.Select(x => Json.GetString(x)) : [Json.GetString(v)]) ?? [])
                Assert.True(reference != null && ids.Contains(reference), $"'{Json.GetString(option["Name"])}' refers to {reference}, which is gone");

        var names = extras.Options.Select(o => Json.GetString(o["Name"])).ToArray();
        Assert.Equal(new[] { "Glow", "Shine" }, names);
        var priorities = extras.Options.Select(o => Json.GetInt(o["Priority"], 0)).ToArray();
        Assert.True(priorities[1] > priorities[0],
            "the top pack's option wins where both are on");
        Assert.True(Json.TryGetULong(extras.Node["DefaultSettings"], out var defaults) && defaults == 0b11,
            $"Glow stays on and Shine starts on as it did in its own pack: {extras.Node["DefaultSettings"]}");
    }

    /// <summary>
    /// A file of the top pack that clashes with the base's is renamed, here to <c>a_2.tex</c>.
    /// When the top pack has a file of that name as well, it must be compared with the renamed
    /// file's own bytes, not with itself, or it is taken for a copy and never written.
    /// </summary>
    private static void RenamedFileKeepsItsSource()
    {
        using var baseMod = new TempDir();
        using var overlay = new TempDir();
        const string first = "chara/equipment/e0100/texture/v01_c0101e0100_top_d.tex";
        const string second = "chara/equipment/e0100/texture/v01_c0101e0100_top_n.tex";

        baseMod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Base","DefaultData":{"Files":{"{{{first}}}":"t\\a.tex"} } }
            """);
        baseMod.File("t/a.tex", "base a"u8.ToArray());
        overlay.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Top","DefaultData":{"Files":{"{{{first}}}":"t\\a.tex"}},
             "Groups":[{"Name":"Normals","Type":"Single","Options":[{"Name":"On","Files":{"{{{second}}}":"t\\a_2.tex"}}]}]}
            """);
        overlay.File("t/a.tex", "top a"u8.ToArray());
        overlay.File("t/a_2.tex", "top a_2"u8.ToArray());

        var plan = ModMerger.Plan(baseMod.Path, overlay.Path, "Merged");
        var firstLocal = Json.GetString(plan.Result.Default.Files![first])!;
        var secondLocal = Json.GetString(plan.Result.Groups.Single(g => g.Name == "Normals").Containers[0].Files![second])!;
        Assert.True(!string.Equals(firstLocal, secondLocal, StringComparison.OrdinalIgnoreCase),
            $"two different files share {firstLocal}");
        Assert.Equal(0, plan.SharedFiles);

        string CopiedFrom(string local) => plan.Copies
            .Single(c => string.Equals(c.Destination, local, StringComparison.OrdinalIgnoreCase)).SourceLocal;
        Assert.Equal("t\\a.tex", CopiedFrom(firstLocal));
        Assert.Equal("t\\a_2.tex", CopiedFrom(secondLocal));
    }

    /// <summary>What Penumbra loads at <paramref name="path"/> with every group on its first option: the highest priority wins, the later group on a tie.</summary>
    private static string? Loaded(PenumbraMod mod, string path) => mod.Groups
        .Select((group, index) => (group, index))
        .OrderByDescending(g => Json.GetInt(g.group.Node["Priority"], 0)).ThenByDescending(g => g.index)
        .Select(g => Json.GetString(g.group.Containers[0].Files?[path]))
        .FirstOrDefault(local => local != null);

    /// <summary>A single-select group with one option, which maps <paramref name="files"/> (path, then file).</summary>
    private static string Group(string name, int priority, params string[] files) => new JsonObject
    {
        ["Name"] = name, ["Type"] = "Single", ["Priority"] = priority,
        ["Options"] = new JsonArray(new JsonObject
        {
            ["Name"] = "On", ["Files"] = new JsonObject(files.Chunk(2).Select(f => KeyValuePair.Create(f[0], (JsonNode?)f[1]))),
        }),
    }.ToJsonString();

    private static ModMergePlan MergeGroups(string[] lower, string[] top)
    {
        using var baseMod = new TempDir();
        using var overlay = new TempDir();
        foreach (var (directory, name, groups) in new[] { (baseMod, "Base", lower), (overlay, "Top", top) })
        {
            directory.Json("meta.json", $$"""{"FileVersion":4,"Name":"{{name}}","Groups":[{{string.Join(",", groups)}}]}""");
            foreach (var file in new[] { "colour.tex", "style.tex", "extra.tex" }) directory.File(file, Encoding.UTF8.GetBytes($"{name} {file}"));
            directory.File("same.tex", "same"u8.ToArray());
        }
        return ModMerger.Plan(baseMod.Path, overlay.Path, "Merged");
    }

    /// <summary>A single-select group with an option per set of files (path, then file), the first one chosen.</summary>
    private static string Choices(string name, int priority, params string[][] options)
    {
        var group = (JsonObject)JsonNode.Parse(Group(name, priority, options[0]))!;
        foreach (var (files, i) in options.Skip(1).Select((o, i) => (o, i)))
        {
            var option = JsonNode.Parse(Group(name, priority, files))!["Options"]![0]!.DeepClone();
            option["Name"] = $"Other {i + 1}";
            ((JsonArray)group["Options"]!).Add(option);
        }
        return group.ToJsonString();
    }

    /// <summary>
    /// A merged group that goes up takes the lower pack's own files along: they must not end up over what another of the top
    /// pack's groups changes, whatever the order of the groups in the top pack.
    /// </summary>
    private static void RaisedGroupsLetTheTopPackWin()
    {
        var plan = MergeGroups([Group("Colour", 0, Texture, "colour.tex", Material, "colour.tex"), Group("Style", 0, Texture, "style.tex")],
            [Group("Extra", 0, Material, "extra.tex"), Group("Colour", 0, Texture, "colour.tex")]);
        Assert.Equal("colour_2.tex", Loaded(plan.Result, Texture));
        Assert.Equal("extra.tex", Loaded(plan.Result, Material));

        // Here Colour wins over Extra in the top pack, and Extra has to win over what the lower pack's Colour holds. No order
        // does both: the top pack's file wins over the lower one's, and that its own order changes is said.
        plan = MergeGroups([Group("Colour", 0, Texture, "colour.tex", Material, "colour.tex")],
            [Group("Extra", 0, Texture, "extra.tex", Material, "extra.tex"), Group("Colour", 0, Texture, "colour.tex")]);
        Assert.Equal("extra.tex", Loaded(plan.Result, Material));
        Assert.True(plan.Notes.Any(n => n.Contains("'Colour' loses to 'Extra'")), string.Join("\n", plan.Notes));
    }

    /// <summary>
    /// Raising "Colour" for the option the top pack changes puts the lower pack's own file of its other option over "Style",
    /// which is said even though the top pack changes that same path in the first.
    /// </summary>
    private static void NoteOnTheOtherOptions()
    {
        var plan = MergeGroups([Choices("Colour", 0, [Texture, "colour.tex"], [Texture, "extra.tex"]), Group("Style", 1, Texture, "style.tex")],
            [Group("Colour", 0, Texture, "colour.tex")]);
        Assert.Equal("colour_2.tex", Loaded(plan.Result, Texture));
        Assert.True(plan.Notes.Any(n => n.Contains("'Colour' now wins over 'Style'")), string.Join("\n", plan.Notes));
    }

    /// <summary>
    /// The top pack has "Colour" over "Style", but changes only the first option of "Colour". The lower pack's file in the
    /// other one must not win over the top pack's "Style"; what that costs is said.
    /// </summary>
    private static void LowerOptionsStayBelowTheTopPack()
    {
        var plan = MergeGroups([Choices("Colour", 0, [Texture, "colour.tex"], [Texture, "extra.tex"])],
            [Group("Style", 0, Texture, "style.tex"), Group("Colour", 0, Texture, "colour.tex")]);
        var groups = plan.Result.Groups;
        int Priority(string name) => Json.GetInt(groups.Single(g => g.Name == name).Node["Priority"], 0);
        Assert.True(Priority("Style") >= Priority("Colour"), $"Style is at {Priority("Style")}, Colour at {Priority("Colour")}");
        Assert.True(plan.Notes.Any(n => n.Contains("'Colour' loses to 'Style'")), string.Join("\n", plan.Notes));
    }

    /// <summary>Both packs ship the same bytes in "Colour": they are the top pack's too, so its order holds and nothing is noted.</summary>
    private static void ASharedFileHidesNothing()
    {
        using var lower = new TempDir();
        using var top = new TempDir();
        foreach (var directory in new[] { lower, top })
        {
            directory.File("colour.tex", "same"u8.ToArray());
            directory.File("style.tex", "style"u8.ToArray());
        }
        lower.Json("meta.json", $$"""{"FileVersion":4,"Name":"Base","Groups":[{{Group("Colour", 0, Texture, "colour.tex", Material, "colour.tex")}}]}""");
        top.Json("meta.json", $$"""{"FileVersion":4,"Name":"Top","Groups":[{{Group("Style", 0, Texture, "style.tex")}},{{Group("Colour", 0, Texture, "colour.tex")}}]}""");
        var plan = ModMerger.Plan(lower.Path, top.Path, "Merged");
        Assert.Equal("colour.tex", Loaded(plan.Result, Texture));
        Assert.True(plan.Notes.All(n => !n.Contains("loses to")), string.Join("\n", plan.Notes));
    }

    /// <summary>
    /// Options of a multi-select group are on together, and the highest priority wins, of equal ones the first. What the top
    /// pack changes wins over the lower pack's options and keeps the top pack's own order; without a clash nothing moves.
    /// </summary>
    private static void OptionsOnTogetherFollowTheTopPack()
    {
        // The lower pack's Glow stands first, so it would win over the Dirt the top pack changes.
        var options = Extras(MergeGroups([Multi(("Glow", 0, [Texture, "extra.tex"]), ("Dirt", 0, [Texture, "colour.tex"]))], [Multi(("Dirt", 0, [Texture, "colour.tex"]))]));
        Assert.Equal("colour_2.tex", Wins(options, Texture));

        // In the top pack Dirt is over Glow, which only it has.
        options = Extras(MergeGroups([Multi(("Dirt", 0, [Material, "colour.tex"]))], [Multi(("Dirt", 5, [Texture, "colour.tex"]), ("Glow", 0, [Texture, "style.tex"]))]));
        Assert.Equal("colour_2.tex", Wins(options, Texture));

        options = Extras(MergeGroups([Multi(("Glow", 3, [Material, "extra.tex"]), ("Dirt", 1, [Texture, "colour.tex"]))], [Multi(("Dirt", 0, [Texture, "colour.tex"]))]));
        Assert.Equal(new[] { 3, 1 }, options.Select(o => Json.GetInt(o["Priority"], 0)).ToArray());
    }

    /// <summary>
    /// The same file in two options is no clash, and an option that would lose all the same is not raised: either would turn
    /// around options that win for a reason.
    /// </summary>
    private static void OptionsMoveOnlyToWin()
    {
        // Both packs have the same file at Texture, so only Material decides, where the top pack has L over T.
        var plan = MergeGroups([Multi(("L", 0, [Texture, "same.tex"]), ("T", 0, []))],
            [Multi(("L", 1, [Material, "colour.tex"]), ("T", 0, [Texture, "same.tex", Material, "style.tex"]))]);
        Assert.Equal("colour.tex", Wins(Extras(plan), Material));
        Assert.True(plan.Notes.All(n => !n.Contains("loses to")), string.Join("\n", plan.Notes));

        // The top pack has one file in A and B, so neither has to be above the other, and Low stays above A.
        var options = Extras(MergeGroups([Multi(("Low", 1, [Material, "extra.tex"]), ("B", 0, []), ("A", 0, [Material, "colour.tex"]))],
            [Multi(("A", 0, [Texture, "same.tex"]), ("B", 0, [Texture, "same.tex"]))]));
        Assert.Equal(new[] { 1, 0, 0 }, options.Select(o => Json.GetInt(o["Priority"], 0)).ToArray());

        // W has to be above Z for one file and below it for another. Z loses either way, so it stays under Low.
        const string third = "chara/equipment/e0100/texture/third.tex";
        plan = MergeGroups([Multi(("Low", 1, [Material, "extra.tex"]), ("Z", 0, [Texture, "colour.tex", Material, "style.tex"]))],
            [Multi(("Z", 1, [third, "colour.tex"]), ("W", 0, [Texture, "style.tex", third, "extra.tex"]))]);
        Assert.Equal("extra.tex", Wins(Extras(plan), Material));
        Assert.True(plan.Notes.Any(n => n.Contains("'Extras / Z' loses to 'Extras / W'")), string.Join("\n", plan.Notes));
        Assert.True(plan.Notes.All(n => !n.Contains("now wins over")), string.Join("\n", plan.Notes));
    }

    /// <summary>A multi-select group whose options each have a priority and files (path, then file).</summary>
    private static string Multi(params (string Name, int Priority, string[] Files)[] options) => new JsonObject
    {
        ["Name"] = "Extras", ["Type"] = "Multi", ["Priority"] = 0,
        ["Options"] = new JsonArray([.. options.Select(o => (JsonNode)new JsonObject
        {
            ["Name"] = o.Name, ["Priority"] = o.Priority,
            ["Files"] = new JsonObject(o.Files.Chunk(2).Select(f => KeyValuePair.Create(f[0], (JsonNode?)f[1]))),
        })]),
    }.ToJsonString();

    private static JsonObject[] Extras(ModMergePlan plan) => [.. plan.Result.Groups.Single().Options];

    /// <summary>What Penumbra loads at <paramref name="path"/> with all of these options on.</summary>
    private static string? Wins(JsonObject[] options, string path) => options
        .Where(o => o["Files"]?[path] != null).OrderByDescending(o => Json.GetInt(o["Priority"], 0))
        .Select(o => Json.GetString(o["Files"]![path])).FirstOrDefault();

    /// <summary>
    /// An IMC group for every variant hides the top pack's entry of any of them, not only of the variant it is named after.
    /// </summary>
    private static void AllVariantsGroupIsOutranked()
    {
        const string identifier = """{"PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"}""";
        const string entry = """{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":63,"SoundId":0}""";
        var third = (JsonObject)JsonNode.Parse(identifier)!;
        third["Variant"] = 3;
        third["Entry"] = JsonNode.Parse(entry);
        var colour = (JsonObject)JsonNode.Parse(Group("Colour", 0, Texture, "colour.tex"))!;
        colour["Options"]![0]!["Manipulations"] = new JsonArray(new JsonObject { ["Type"] = "Imc", ["Manipulation"] = third });
        foreach (var all in new[] { true, false })
        {
            var parts = $$"""
                {"Type":"Imc","Name":"Parts","Priority":1,"AllVariants":{{(all ? "true" : "false")}},"Identifier":{{identifier}},
                 "DefaultEntry":{{entry}},"Options":[{"Name":"Bow","AttributeMask":1}]}
                """;
            var groups = MergeGroups([parts, Group("Colour", 0, Material, "style.tex")], [colour.ToJsonString()]).Result.Groups;
            var raised = Json.GetInt(groups.Single(g => g.Name == "Colour").Node["Priority"], 0);
            Assert.True(all ? raised >= 1 : raised == 0, $"every variant {all}: Colour is at {raised}");
        }
    }

    /// <summary>The top pack's file in a group both packs have must not lose to another group of the lower pack.</summary>
    private static void MergedGroupOutranksLower()
    {
        var plan = MergeGroups([Group("Colour", 0, Texture, "colour.tex", Material, "colour.tex"), Group("Style", 1, Texture, "style.tex", Material, "style.tex")],
            [Group("Colour", 0, Texture, "colour.tex")]);
        Assert.Equal("colour_2.tex", Loaded(plan.Result, Texture));
        // The lower pack's own material changes hands with it, which is said.
        Assert.True(plan.Notes.Any(n => n.Contains("'Colour'") && n.Contains("'Style'")), string.Join("\n", plan.Notes));
    }

    private static void TopGroupsKeepOrder()
    {
        // By priority: Colour over Extra in the top pack, though the lower pack has Colour low.
        var plan = MergeGroups([Group("Colour", 1, Material, "colour.tex")],
            [Group("Colour", 5, Texture, "colour.tex"), Group("Extra", 0, Texture, "extra.tex")]);
        Assert.Equal("colour_2.tex", Loaded(plan.Result, Texture));
        // By place: with one priority the later group wins, and Colour takes the earlier place of the lower pack's.
        plan = MergeGroups([Group("Colour", 0, Material, "colour.tex")],
            [Group("Extra", 0, Texture, "extra.tex"), Group("Colour", 0, Texture, "colour.tex")]);
        Assert.Equal("colour_2.tex", Loaded(plan.Result, Texture));
        // Two merged groups the lower pack has the other way round.
        plan = MergeGroups([Group("Colour", 0, Material, "colour.tex"), Group("Style", 0, Model, "style.tex")],
            [Group("Style", 0, Texture, "style.tex"), Group("Colour", 0, Texture, "colour.tex")]);
        Assert.Equal("colour_2.tex", Loaded(plan.Result, Texture));
    }

    /// <summary>Raising a group changes which of the lower pack's own files wins, so it only happens where the top pack needs it.</summary>
    private static void MergedGroupKeepsPlace()
    {
        var plan = MergeGroups([Group("Colour", 0, Texture, "colour.tex"), Group("Style", 1, Texture, "style.tex")],
            [Group("Colour", 7, Model, "colour.tex"), Group("Extra", 0, Material, "extra.tex")]);
        Assert.Equal("style.tex", Loaded(plan.Result, Texture));
        Assert.Equal(0, Json.GetInt(plan.Result.Groups.Single(g => g.Name == "Colour").Node["Priority"], 0));
        Assert.Equal(2, Json.GetInt(plan.Result.Groups.Single(g => g.Name == "Extra").Node["Priority"], 0));
    }

    private const string Model = "chara/equipment/e0100/model/c0101e0100_top.mdl";
    private const string Material = "chara/equipment/e0100/material/v0001/mt_c0101e0100_top_a.mtrl";
    private const string Texture = "chara/equipment/e0100/texture/v01_c0101e0100_top_d.tex";
    private const string GroupId = "22222222-2222-2222-2222-222222222222";

    private static void TopPackWins()
    {
        using var baseMod = new TempDir();
        using var overlay = new TempDir();
        using var output = new TempDir(create: false);

        baseMod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Base","Author":"Alice","ModTags":["gear"],
             "DefaultData":{"Files":{"{{{Model}}}":"a\\x.mdl","{{{Material}}}":"a\\m.mtrl"}},
             "Groups":[{"Name":"Colour","Type":"Single","Priority":3,"Options":[
                {"Name":"Red","Files":{"{{{Texture}}}":"t\\red.tex","{{{Model}}}":"a\\red.mdl"}},
                {"Name":"Blue","Files":{"{{{Texture}}}":"t\\blue.tex"}}]}]}
            """);
        baseMod.File("a/x.mdl", "base model"u8.ToArray());
        baseMod.File("a/red.mdl", "red model"u8.ToArray());
        baseMod.File("a/m.mtrl", "material"u8.ToArray());
        baseMod.File("t/red.tex", "red"u8.ToArray());
        baseMod.File("t/blue.tex", "blue"u8.ToArray());

        overlay.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Upscale","Author":"Bob","ModTags":["upscale"],
             "DefaultData":{"Files":{"{{{Model}}}":"a\\x.mdl"}},
             "Groups":[
               {"Name":"Colour","Type":"Single","Priority":0,"Options":[
                 {"Name":"red","Files":{"{{{Texture}}}":"t\\red.tex"}},
                 {"Name":"Green","Files":{"{{{Texture}}}":"t\\green.tex"}}]},
               {"Name":"Extras","Type":"Multi","Priority":0,"Options":[{"Name":"Glow","Files":{}}]}]}
            """);
        overlay.File("a/x.mdl", "upscaled model"u8.ToArray());
        overlay.File("t/red.tex", "red"u8.ToArray());
        overlay.File("t/green.tex", "green"u8.ToArray());

        var plan = ModMerger.Plan(baseMod.Path, overlay.Path, "Merged");
        var result = plan.Result;

        Assert.Equal("Merged", result.Name);
        Assert.Equal("Alice, Bob", Json.GetString(result.Meta["Author"]));
        Assert.Equal(2, ((JsonArray)result.Meta["ModTags"]!).Count);

        // The upscaled model replaces the base's, under a new name since both used a\x.mdl.
        var modelLocal = Json.GetString(result.Default.Files![Model])!;
        Assert.Equal("a\\x_2.mdl", modelLocal);
        Assert.True(Json.GetString(result.Default.Files[Material]) == "a\\m.mtrl", "The base's material stays.");
        Assert.Equal(1, plan.RenamedFiles);

        // The base's Red option set the model too, and would have outranked the new default.
        var colour = result.Groups.Single(g => g.Name == "Colour");
        Assert.Equal(3, colour.Containers.Count);
        Assert.True(!colour.Containers[0].Files!.ContainsKey(Model), "The base option no longer overrides the model.");
        Assert.True(plan.Conflicts.Any(c => c.What == Model && c.Where.Contains("Red")), "The dropped entry is reported.");

        // Identical files are shared, different ones added.
        Assert.Equal(1, plan.SharedFiles);
        Assert.Equal("t\\green.tex", Json.GetString(colour.Containers[2].Files![Texture]));

        // Groups only the top pack has go above the base's.
        var extras = result.Groups.Single(g => g.Name == "Extras");
        Assert.Equal(4, Json.GetInt(extras.Node["Priority"], 0));
        Assert.Equal(1, plan.GroupsMerged);
        Assert.Equal(1, plan.GroupsAdded);

        ModMerger.Write(plan, output.Path);
        var written = PenumbraMod.Load(output.Path);
        Assert.Equal(2, written.Groups.Count);
        Assert.Equal("upscaled model", File.ReadAllText(Path.Combine(output.Path, "a", "x_2.mdl")));
        // Nothing loads the base's own models any more, so they are neither copied nor counted.
        Assert.True(!File.Exists(Path.Combine(output.Path, "a", "x.mdl")) && !File.Exists(Path.Combine(output.Path, "a", "red.mdl")),
            "Replaced files are left behind.");
        Assert.Equal(5, plan.Copies.Count);
        Assert.True(File.Exists(Path.Combine(output.Path, "t", "green.tex")), "The top pack's own files are copied.");
    }

    private static void DuplicateIdsAreReplaced()
    {
        using var baseMod = new TempDir();
        using var overlay = new TempDir();

        baseMod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Base",
             "Groups":[{"Id":"{{{GroupId}}}","Name":"Style","Type":"Single","Options":[{"Name":"A"}]}]}
            """);
        overlay.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Other",
             "Groups":[{"Id":"{{{GroupId}}}","Name":"Style","Type":"Multi","Options":[{"Name":"B"}]},
                       {"Name":"Child","Type":"Single","Options":[{"Name":"C","Condition":{"Group":"{{{GroupId}}}"}}]}]}
            """);

        var plan = ModMerger.Plan(baseMod.Path, overlay.Path, "Merged");
        var groups = plan.Result.Groups;
        Assert.Equal(3, groups.Count);
        var added = groups.Single(g => g.Type == "Multi");
        var id = Json.GetString(added.Node["Id"])!;
        Assert.True(id != GroupId, "The appended group gets a GUID of its own.");
        Assert.True(added.Name != "Style", "The appended group is renamed beside the base's group of that name.");

        var condition = groups.Single(g => g.Name == "Child").Options.Single()["Condition"]!;
        Assert.Equal(id, Json.GetString(condition["Group"]));
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir(bool create = true)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umc-merge-" + Guid.NewGuid().ToString("N"));
            if (create) Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Json(string relative, string text) => File(relative, Encoding.UTF8.GetBytes(text));

        public void File(string relative, byte[] bytes)
        {
            var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllBytes(full, bytes);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch (IOException) { }
        }
    }
}
