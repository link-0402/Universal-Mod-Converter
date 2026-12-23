using System.Numerics;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using static TestAssets;

/// <summary>Gear race conversions: an item's model for one race becomes another race's.</summary>
internal static partial class GearConversionTests
{
    private static (string Name, Action Run)[] RaceTests =>
    [
        ("Race conversion: a hat becomes another race's in a new mod, with its EQDP and EST entries", RaceConversionNewModHead),
        ("Race conversion: a skeleton the target race has of its own needs no copy and no entry", RaceConversionOwnSkeleton),
        ("Race conversion: the mod's own extra skeleton and EST entry go to the target race too", RaceConversionModSkeleton),
        ("Race conversion: an earring moves to another race in place, its EQDP entry with it", RaceConversionInPlaceAccessory),
        ("Race conversion: added to the mod, both races keep a model and an entry", RaceConversionAddToMod),
        ("Race conversion: another item, a body piece or a race without a model is refused", RaceConversionRefusals),
        ("Race conversion: the model keeps the material names it gives, a left ring's _rir and a hat's _top", RaceConversionKeepsMaterialNames),
        ("Race conversion: a new mod of only what's converted keeps the item's IMC groups", RaceConversionNewModKeepsImcGroups),
        ("Race conversion: an entry the mod had and the conversion changed goes into the own option", RaceConversionOwnOptionTakesChangedEntries),
        ("Race conversion: an option's changed entry goes into the own option, which wins over it", RaceConversionOwnOptionOutranksChangedEntries),
        ("Race conversion: an extra skeleton the mod ships for the target race comes along", RaceConversionShippedTargetSkeleton),
        ("Race conversion: a new mod keeps the materials of the item's other variants", RaceConversionOtherVariantMaterials),
        ("Race conversion: an IMC group that only sets attributes stays as it is", RaceConversionLeavesImcGroup),
        ("Race conversion: a new mod keeps the effects, decals and IMC groups of every variant", RaceConversionKeepsEveryVariantsLook),
        ("Race conversion: a new mod keeps the target race's own skeleton", RaceConversionKeepsTheTargetsSkeleton),
        ("Race conversion: in place, a skeleton another item loads stays for the source race", RaceConversionLeavesASharedSkeleton),
    ];

    private const string HatRoot = "chara/equipment/e0350";

    /// <summary>
    /// The mod's Midlander man hat goes to Au Ra women: the model is reshaped the way human.pbd
    /// deforms one into the other and renamed for the race, its material stays where both load it,
    /// and the race gets the model bit in its EQDP entry and the extra skeleton (with a copy of the
    /// Midlander one, which the race does not have) the hat's EST entry gives Midlanders.
    /// </summary>
    private static void RaceConversionNewModHead()
    {
        using var mod = HatMod();
        var game = HatGame();
        game.Files["chara/xls/charadb/extra_met.est"] = TestAssets.CreateEst((350, 101, 7));
        game.Files["chara/human/c0101/skeleton/met/m0007/skl_c0101m0007.sklb"] = [5];
        game.Files["chara/human/c0101/skeleton/met/m0007/phy_c0101m0007.phyb"] = [6];

        var plan = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.Unblocked(plan);

        var files = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.True(files.ContainsKey($"{HatRoot}/model/c1401e0350_met.mdl"), $"the model is the race's: {string.Join(", ", files.Keys)}");
        Assert.True(!files.ContainsKey($"{HatRoot}/model/c0101e0350_met.mdl"), "a new mod holds only the converted race's model");
        Assert.True(files.ContainsKey($"{HatRoot}/material/v0001/mt_c0101e0350_met_a.mtrl"), "the material it loads comes along unchanged");

        // The model is deformed exactly as the race tree says, and nothing else about it changes.
        var written = plan.Files.Single(f => f.Destination.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase));
        var expected = MdlFile.Read(HatModel());
        MdlRaceConverter.Convert(expected, RacialDeformationPlan.Create(new HumanPbd(game.Files["chara/xls/boneDeformer/human.pbd"]), 101, 1401)
            .Materialize(expected.Bones));
        Assert.True(written.Content!.AsSpan().SequenceEqual(expected.Write()), "the model is reshaped for Au Ra women");
        Assert.True(!written.Content!.AsSpan().SequenceEqual(HatModel()), "the reshape moves the model");

        var manipulations = plan.Result.Default.Manipulations!.OfType<JsonObject>().ToList();
        var eqdp = manipulations.Where(m => Json.StringEquals(m["Type"], "Eqdp")).Select(m => m["Manipulation"]!).ToList();
        Assert.Equal("AuRa|Female|3", string.Join(";", eqdp.Select(e => $"{e["Race"]}|{e["Gender"]}|{e["Entry"]}")));
        var est = manipulations.Single(m => Json.StringEquals(m["Type"], "Est"))["Manipulation"]!;
        Assert.Equal("AuRa|Female|350|7", $"{est["Race"]}|{est["Gender"]}|{est["SetId"]}|{est["Entry"]}");
        Assert.True(manipulations.Any(m => Json.StringEquals(m["Type"], "Imc")), "the item's own IMC entry comes along");

        // Au Ra women have no m0007, so the Midlander one is copied to their folder.
        const string skeleton = "chara/human/c1401/skeleton/met/m0007/skl_c1401m0007.sklb";
        const string physics = "chara/human/c1401/skeleton/met/m0007/phy_c1401m0007.phyb";
        Assert.True(files.ContainsKey(skeleton) && files.ContainsKey(physics), $"the skeleton is copied: {string.Join(", ", files.Keys)}");
        Assert.True(plan.Files.Any(f => f.Content is [5]) && plan.Files.Any(f => f.Content is [6]), "the copies hold the game's files");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "race_skeleton_copied"), "the copy is pointed out");
        Assert.Equal(0, plan.Diagnostics.Count(d => d.Code == "race_bones_unresolved"));
    }

    /// <summary>
    /// Where the game gives the target race the hat's skeleton itself, the target loads its own:
    /// no entry and no copy. Neither is needed for a hat whose source race has no skeleton.
    /// </summary>
    private static void RaceConversionOwnSkeleton()
    {
        using var mod = HatMod();
        var game = HatGame();
        game.Files["chara/xls/charadb/extra_met.est"] = TestAssets.CreateEst((350, 101, 7), (350, 1401, 7));
        game.Files["chara/human/c0101/skeleton/met/m0007/skl_c0101m0007.sklb"] = [5];
        game.Files["chara/human/c1401/skeleton/met/m0007/skl_c1401m0007.sklb"] = [7];

        var plan = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.Unblocked(plan);
        Assert.True(!plan.Result.Default.Manipulations!.OfType<JsonObject>().Any(m => Json.StringEquals(m["Type"], "Est")),
            "the race's own entry already names the skeleton");
        Assert.True(!plan.Result.Default.FileEntries().Any(e => e.Key.Contains("/skeleton/")), "nothing is copied");
        Assert.True(plan.Diagnostics.All(d => d.Code != "race_skeleton_copied"), "nothing to point out");
    }

    /// <summary>
    /// A hat the mod gives physics of its own (an EST entry and a skeleton for Midlander men) keeps
    /// them on Au Ra women when added to the mod: the entry is given to the race, and the race's
    /// skeleton path loads the mod's file, which stays where the Midlander one loads it too.
    /// </summary>
    private static void RaceConversionModSkeleton()
    {
        using var mod = new TempDir();
        const string skeleton = "chara/human/c0101/skeleton/met/m0900/skl_c0101m0900.sklb";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Physics hat","DefaultData":{
              "Files":{"{{{HatRoot}}}/model/c0101e0350_met.mdl":"hat.mdl",
                       "{{{HatRoot}}}/material/v0001/mt_c0101e0350_met_a.mtrl":"hat.mtrl",
                       "{{{skeleton}}}":"skel.sklb"},
              "Manipulations":[{"Type":"Est","Manipulation":{"Entry":900,"Gender":"Male","Race":"Midlander","SetId":350,"Slot":"Head"}}]}}
            """);
        mod.File("hat.mdl", HatModel());
        mod.File("hat.mtrl", Mtrl("chara/common/texture/white.tex"));
        mod.File("skel.sklb", [8]);

        var plan = PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, 101, 1401, ConversionOutputMode.AddToMod);
        Assert.Unblocked(plan);

        var files = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal("skel.sklb", files.GetValueOrDefault("chara/human/c1401/skeleton/met/m0900/skl_c1401m0900.sklb"));
        Assert.Equal("skel.sklb", files.GetValueOrDefault(skeleton));
        var est = plan.Result.Default.Manipulations!.OfType<JsonObject>().Where(m => Json.StringEquals(m["Type"], "Est"))
            .Select(m => m["Manipulation"]!).Select(e => $"{e["Race"]}|{e["Gender"]}|{e["Entry"]}").Order().ToList();
        Assert.Equal("AuRa|Female|900;Midlander|Male|900", string.Join(";", est));
        // Au Ra women get a model of their own to load through the EQDP entry, which the game does not give them.
        var eqdp = plan.Result.Default.Manipulations!.OfType<JsonObject>().Single(m => Json.StringEquals(m["Type"], "Eqdp"))["Manipulation"]!;
        Assert.Equal("AuRa|Female|2", $"{eqdp["Race"]}|{eqdp["Gender"]}|{eqdp["Entry"]}");
    }

    /// <summary>
    /// Converted in place, an earring an option holds moves from Midlander men to Au Ra women:
    /// the option's model and its EQDP entry go to the new race, and the Midlander ones are gone.
    /// Accessories have no extra skeletons.
    /// </summary>
    private static void RaceConversionInPlaceAccessory()
    {
        using var mod = EarringMod();
        var plan = PlanRace(mod.Path, EarringGame(), GearSlot.Ears, 120, 101, 1401, ConversionOutputMode.InPlace);
        Assert.Unblocked(plan);

        var option = plan.Result.Groups.Single().Containers.Single();
        var keys = option.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToList();
        Assert.True(keys.Contains("chara/accessory/a0120/model/c1401a0120_ear.mdl"), $"the option holds the race's model: {string.Join(", ", keys)}");
        Assert.True(!keys.Contains("chara/accessory/a0120/model/c0101a0120_ear.mdl"), "the Midlander model moved away");
        var eqdp = option.Manipulations!.OfType<JsonObject>().Select(m => m["Manipulation"]!).ToList();
        Assert.Equal("AuRa|Female|3", string.Join(";", eqdp.Select(e => $"{e["Race"]}|{e["Gender"]}|{e["Entry"]}")));
        Assert.True(plan.Result.Default.Manipulations == null || !plan.Result.Default.Manipulations.OfType<JsonObject>()
            .Any(m => Json.StringEquals(m["Type"], "Est")), "an accessory gets no extra skeleton");
        Assert.True(plan.Files.Any(f => f.Operation == LocalFileOperation.Move), "the model file is renamed for the race");
    }

    /// <summary>
    /// Added to the mod, the Midlander earring stays as it was and the Au Ra one is added beside it,
    /// in the same option, with an EQDP entry of its own; a target race the game has no earring
    /// model for gets one with the model bit even without an entry to copy.
    /// </summary>
    private static void RaceConversionAddToMod()
    {
        using var mod = EarringMod(withEntry: false);
        var plan = PlanRace(mod.Path, EarringGame(), GearSlot.Ears, 120, 101, 1401, ConversionOutputMode.AddToMod);
        Assert.Unblocked(plan);

        var option = plan.Result.Groups.Single().Containers.Single();
        var keys = option.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToList();
        Assert.True(keys.Contains("chara/accessory/a0120/model/c1401a0120_ear.mdl") &&
                    keys.Contains("chara/accessory/a0120/model/c0101a0120_ear.mdl"), $"both races have a model: {string.Join(", ", keys)}");
        var eqdp = option.Manipulations!.OfType<JsonObject>().Single()["Manipulation"]!;
        Assert.Equal("AuRa|Female|2", $"{eqdp["Race"]}|{eqdp["Gender"]}|{eqdp["Entry"]}");
        Assert.True(plan.Files.Any(f => f.Operation == LocalFileOperation.Write &&
                                         f.Destination.Contains("c1401", StringComparison.OrdinalIgnoreCase)),
            "the reshaped copy gets a file of its own");
    }

    private static void RaceConversionRefusals()
    {
        using var mod = HatMod();
        var game = HatGame();

        var other = new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.Head, 350, 1), new GearItem(GearSlot.Head, 351, 1), ConversionOutputMode.NewMod)
            { Race = new GearRaceChange(101, 1401) });
        Assert.True(other.Diagnostics.Any(d => d.IsBlocker && d.Code == "race_conversion"), "another item is refused");

        var body = PlanRace(mod.Path, game, GearSlot.Body, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.True(body.Diagnostics.Any(d => d.IsBlocker && d.Code == "race_conversion"), "a body piece is refused");

        var missing = PlanRace(mod.Path, game, GearSlot.Head, 350, 201, 1401, ConversionOutputMode.NewMod);
        Assert.True(missing.Diagnostics.Any(d => d.IsBlocker && d.Code == "race_model_missing"), "a race without a model is refused");

        var lalafell = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1101, ConversionOutputMode.NewMod);
        Assert.True(lalafell.Diagnostics.Any(d => d.IsBlocker && d.Code == "race_conversion"), "Lalafell stay among Lalafell");
    }

    /// <summary>
    /// The game loads an equipment model's materials under the names the model gives them, and a
    /// race conversion keeps the item, so the names stay: a left ring names the right ring's
    /// material, as every one of the game's does, and a hat may name its set's top material.
    /// </summary>
    private static void RaceConversionKeepsMaterialNames()
    {
        foreach (var (slot, set, model, material) in new[]
                 {
                     (GearSlot.LFinger, (ushort)1, "chara/accessory/a0001/model/c0101a0001_ril.mdl", "/mt_c0101a0001_rir_a.mtrl"),
                     (GearSlot.Head, (ushort)350, $"{HatRoot}/model/c0101e0350_met.mdl", "/mt_c0101e0350_top_a.mtrl"),
                 })
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Piece","DefaultData":{"Files":{"{{{model}}}":"piece.mdl"} } }
                """);
            mod.File("piece.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: material));
            var game = HatGame();
            game.Files["chara/accessory/a0001/a0001.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));

            var plan = PlanRace(mod.Path, game, slot, set, 101, 1401, ConversionOutputMode.NewMod);
            Assert.Unblocked(plan);
            var written = plan.Files.Single(f => f.Destination.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(material, MdlFile.Read(written.Content!).Strings.First(s => s.EndsWith(".mtrl", StringComparison.Ordinal)));
            Assert.True(plan.Changes.All(c => c.Category != "Reference"),
                $"{slot}: " + string.Join("; ", plan.Changes.Where(c => c.Category == "Reference").Select(c => $"{c.From} -> {c.To}")));
        }
    }

    /// <summary>
    /// Every race of an item shares its IMC entries and the IMC groups that switch its parts, so a
    /// new mod of only the converted race's hat keeps the hat's group as it is. A group about another
    /// item is still left out, and so is the hat's when the run takes the conversion back.
    /// </summary>
    private static void RaceConversionNewModKeepsImcGroups()
    {
        using var mod = HatMod(groups: $""","Groups":[{HatImcGroup("Parts", 350)},{HatImcGroup("Other", 351)}]""");
        var plan = PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.Unblocked(plan);

        var source = PenumbraMod.Load(mod.Path);
        var kept = plan.Result.Groups.Single();
        Assert.Equal("Parts", kept.Name);
        Assert.Equal(PenumbraMod.Serialize(source.Groups[0].Node), PenumbraMod.Serialize(kept.Node));
        var dropped = plan.Changes.Where(c => c.Category == "Group" && c.To.StartsWith("not included", StringComparison.Ordinal))
            .Select(c => c.Scope).ToArray();
        Assert.Equal(new[] { "Other" }, dropped);

        // A conversion the run takes back keeps nothing: the hat's group goes with it.
        using var both = new TempDir();
        both.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Hat and earring","DefaultData":{"Files":{
              "{{{HatRoot}}}/model/c0101e0350_met.mdl":"hat.mdl",
              "chara/accessory/a0120/model/c0101a0120_ear.mdl":"ear.mdl"}},
             "Groups":[{{{HatImcGroup("Parts", 350)}}}]}
            """);
        both.File("hat.mdl", HatModel());
        both.File("ear.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: "/mt_c0101a0120_ear_a.mtrl"));
        var game = HatGame();
        game.Files["chara/accessory/a0120/a0120.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        var planner = new GearConversionPlanner(game);
        var context = new ModPlanContext(both.Path, ConversionOutputMode.NewMod, shared: true);
        var merger = new ModPlanMerger(context);
        GearConversionRequest Race(GearSlot slot, ushort set) => new(new GearItem(slot, set, 1), new GearItem(slot, set, 1),
            ConversionOutputMode.NewMod) { Race = new GearRaceChange(101, 1401) };
        var earring = merger.Add("earring", ["shared"], ctx => planner.Plan(ctx, Race(GearSlot.Ears, 120)));
        Assert.True(!earring.Rejected, earring.Diagnostics.Messages());
        Assert.True(merger.Add("hat", ["shared"], ctx => planner.Plan(ctx, Race(GearSlot.Head, 350))).Rejected,
            "the hat is refused beside the earring");
        context.RunFinalizers();
        Assert.Equal(0, context.Result.Groups.Count);
    }

    /// <summary>
    /// With the converted race in an option of its own, switching the option off gives back the mod
    /// as it was. The mod's entry for Au Ra women (no model of their own, so they show the Midlander
    /// one) becomes "has its own model" for the converted one: that goes into the option with the
    /// model, and Default keeps the mod's entry. Entries the conversion left as they were stay.
    /// </summary>
    private static void RaceConversionOwnOptionTakesChangedEntries()
    {
        using var mod = HatMod(manipulations: """,{"Type":"Eqdp","Manipulation":{"Entry":0,"Gender":"Female","Race":"AuRa","SetId":350,"Slot":"Head"}}""");
        var plan = new GearConversionPlanner(HatGame()).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.Head, 350, 1), new GearItem(GearSlot.Head, 350, 1), ConversionOutputMode.AddToMod)
            {
                Race = new GearRaceChange(101, 1401),
                ConvertedOption = new ConvertedOptionRequest("Au Ra Female", "Converted."),
            });
        Assert.Unblocked(plan);
        Assert.True(plan.ConvertedPlacement != null, plan.Diagnostics.Messages());

        static string[] Entries(ModContainer container) => (container.Manipulations?.OfType<JsonObject>() ?? [])
            .Select(m => m["Manipulation"]!)
            .Select(m => $"{m["Race"] ?? "Imc"}|{m["Gender"]}|{m["Entry"]?.ToJsonString()}").Order(StringComparer.Ordinal).ToArray();
        var option = plan.Result.Groups.Single(g => g.Name == ConvertedOption.GroupName).Containers.Single();
        Assert.True(option.FileEntries().Any(e => GamePath.Normalize(e.Key) == $"{HatRoot}/model/c1401e0350_met.mdl"),
            "the converted model is in the option");
        Assert.Equal(new[] { "AuRa|Female|3" }, Entries(option));
        var defaults = Entries(plan.Result.Default);
        Assert.True(defaults.Contains("AuRa|Female|0") && defaults.Contains("Midlander|Male|3") && defaults.Contains("Midlander|Female|3") &&
                    defaults.Any(e => e.StartsWith("Imc|", StringComparison.Ordinal)) && defaults.Length == 4,
            $"Default is as it was: {string.Join(", ", defaults)}");
    }

    /// <summary>
    /// The same with the hat in an option: its entry for Au Ra women is the mod's again, and the converted race's option,
    /// in the same group or in a "Converted" one, has the higher priority, so that its entry counts while it is on.
    /// </summary>
    private static void RaceConversionOwnOptionOutranksChangedEntries()
    {
        const string entry = """{"Type":"Eqdp","Manipulation":{"Entry":0,"Gender":"Female","Race":"AuRa","SetId":350,"Slot":"Head"}}""";
        static string Hat(int priority) => $$$"""
            {"Name":"Hat","Priority":{{{priority}}},"Files":{"{{{HatRoot}}}/model/c0101e0350_met.mdl":"hat.mdl"},"Manipulations":[{{{entry}}}]}
            """;
        static int Shown(ModContainer container) => Json.GetInt(container.ManipulationEntries()
            .Single(m => GearManipulations.IsEqdpFor(m, new GearItem(GearSlot.Head, 350, 1), 1401))["Manipulation"]!["Entry"], -1);
        foreach (var (groups, home, priority) in new[]
                 {
                     ($$"""{"Type":"Multi","Name":"Items","Options":[{{Hat(4)}}]}""", "Items", 5),
                     // Two groups hold it, so the option goes into a group of its own, above both.
                     ($$"""{"Type":"Multi","Name":"Items","Priority":3,"Options":[{{Hat(4)}}]},{"Type":"Multi","Name":"More","Options":[{{Hat(0)}}]}""",
                         ConvertedOption.GroupName, 0),
                 })
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$"""{"FileVersion":4,"Name":"Hat","Groups":[{{groups}}]}""");
            mod.File("hat.mdl", HatModel());
            var game = HatGame();
            game.Files[$"{HatRoot}/material/v0001/mt_c0101e0350_met_a.mtrl"] = Mtrl("chara/common/texture/white.tex");
            var plan = new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(
                new GearItem(GearSlot.Head, 350, 1), new GearItem(GearSlot.Head, 350, 1), ConversionOutputMode.AddToMod)
                {
                    Race = new GearRaceChange(101, 1401),
                    ConvertedOption = new ConvertedOptionRequest("Au Ra Female", "Converted."),
                });
            Assert.Unblocked(plan);
            var group = plan.Result.Groups.Single(g => g.Name == home);
            var option = group.Containers.Single(c => c.Label.EndsWith("Au Ra Female", StringComparison.Ordinal));
            Assert.Equal((2, priority), (Shown(option), Json.GetInt(option.Node["Priority"], -1)));
            foreach (var original in plan.Result.Containers.Where(c => c.Label.EndsWith("Hat", StringComparison.Ordinal)))
                Assert.Equal(0, Shown(original));
            Assert.True(home == "Items" || Json.GetInt(group.Node["Priority"], 0) > 3, "the new group goes above the others");
        }
    }

    /// <summary>
    /// The mod has a skeleton of its own for each race, though Au Ra women show the Midlander model.
    /// Their entry names it in the new mod, so all of its files come along. One is swapped, which
    /// loads the game's file, so what the mod has at that path does not; nor does another skeleton
    /// of the race's.
    /// </summary>
    private static void RaceConversionShippedTargetSkeleton()
    {
        const string folder = "chara/human/c1401/skeleton/met/m0900/";
        const string swapped = "chara/human/c0101/skeleton/met/m0900/skl_c0101m0900.skp";
        const string other = "chara/human/c1401/skeleton/met/m0901/skl_c1401m0901.sklb";
        using var mod = new TempDir();
        static string Est(string race, string gender)
            => $$$"""{"Type":"Est","Manipulation":{"Entry":900,"Gender":"{{{gender}}}","Race":"{{{race}}}","SetId":350,"Slot":"Head"}}""";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Physics hat","DefaultData":{
              "Files":{"{{{HatRoot}}}/model/c0101e0350_met.mdl":"hat.mdl",
                       "{{{HatRoot}}}/material/v0001/mt_c0101e0350_met_a.mtrl":"hat.mtrl",
                       "chara/human/c0101/skeleton/met/m0900/skl_c0101m0900.sklb":"skel.sklb",
                       "{{{swapped}}}":"skel.skp",
                       "{{{folder}}}skl_c1401m0900.sklb":"aura.sklb",
                       "{{{folder}}}phy_c1401m0900.phyb":"aura.phyb",
                       "{{{other}}}":"other.sklb"},
              "FileSwaps":{"{{{folder}}}skl_c1401m0900.skp":"{{{swapped}}}"},
              "Manipulations":[{{{Est("Midlander", "Male")}}},{{{Est("AuRa", "Female")}}}]}}
            """);
        mod.File("hat.mdl", HatModel());
        mod.File("hat.mtrl", Mtrl("chara/common/texture/white.tex"));
        foreach (var name in new[] { "skel.sklb", "skel.skp", "aura.sklb", "aura.phyb", "other.sklb" }) mod.File(name, [8]);

        var plan = PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.Unblocked(plan);
        Assert.Equal(900, Json.GetInt(plan.Result.Default.Manipulations!.OfType<JsonObject>()
            .Single(m => Json.StringEquals(m["Type"], "Est"))["Manipulation"]!["Entry"], 0));
        var keys = plan.Result.Default.FileEntries().Concat(plan.Result.Default.SwapEntries())
            .Select(e => GamePath.Normalize(e.Item1)).ToHashSet();
        foreach (var path in new[] { folder + "skl_c1401m0900.sklb", folder + "phy_c1401m0900.phyb", folder + "skl_c1401m0900.skp" })
            Assert.True(keys.Contains(path), $"{path} comes along: {string.Join(", ", keys)}");
        Assert.True(!keys.Contains(swapped), "the mod's file at the swapped path is not what the swap loads");
        Assert.Equal(swapped, plan.Result.Default.SwapEntries().Single().Target);
        Assert.True(!keys.Contains(other), "a skeleton the hat does not name is left out");
    }

    /// <summary>
    /// Every variant of the hat shows the converted race's model, so the effect and decal of the
    /// second one and the group that switches its parts come along into a new mod.
    /// </summary>
    private static void RaceConversionKeepsEveryVariantsLook()
    {
        const string decal = "chara/common/texture/decal_equip/-decal_005.tex";
        using var mod = HatMod(manipulations: """
            ,{"Type":"Imc","Manipulation":{"ObjectType":"Equipment","PrimaryId":350,"SecondaryId":0,"Variant":2,"EquipSlot":"Head",
              "BodySlot":"Unknown","Entry":{"MaterialId":1,"DecalId":5,"VfxId":3,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0} } }
            """, groups: $",\"Groups\":[{HatImcGroup("Second", 350).Replace("\"Variant\":1", "\"Variant\":2")}]",
            files: $",\"{HatRoot}/vfx/eff/ve0003.avfx\":\"glow.avfx\",\"{HatRoot}/vfx/eff/ve0009.avfx\":\"other.avfx\",\"{decal}\":\"decal.tex\"");
        foreach (var name in new[] { "glow.avfx", "other.avfx", "decal.tex" }) mod.File(name, [1]);

        var plan = PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.Unblocked(plan);
        var keys = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
        Assert.True(keys.Contains($"{HatRoot}/vfx/eff/ve0003.avfx") && keys.Contains(decal), $"effect and decal come along: {string.Join(", ", keys)}");
        Assert.True(!keys.Contains($"{HatRoot}/vfx/eff/ve0009.avfx"), "an effect no entry names is left out");
        Assert.Equal("Second", string.Join(", ", plan.Result.Groups.Select(g => g.Name)));
    }

    /// <summary>
    /// What Au Ra women load for the hat apart from what the conversion gives them goes on applying
    /// in a new mod: the skeleton the mod's own entry names, and the files the mod has for the one
    /// the game's entry does.
    /// </summary>
    private static void RaceConversionKeepsTheTargetsSkeleton()
    {
        const string own = "chara/human/c1401/skeleton/met/m0900/skl_c1401m0900.sklb";
        const string physics = "chara/human/c1401/skeleton/met/m0007/phy_c1401m0007.phyb";
        foreach (var withEntry in new[] { true, false })
        {
            using var mod = HatMod(manipulations: withEntry
                ? """,{"Type":"Est","Manipulation":{"Entry":900,"Gender":"Female","Race":"AuRa","SetId":350,"Slot":"Head"}}""" : "",
                files: $",\"{own}\":\"own.sklb\",\"{physics}\":\"own.phyb\"");
            mod.File("own.sklb", [8]);
            mod.File("own.phyb", [9]);
            var game = HatGame();
            game.Files["chara/xls/charadb/extra_met.est"] = TestAssets.CreateEst((350, 101, 7), (350, 1401, 7));
            game.Files["chara/human/c0101/skeleton/met/m0007/skl_c0101m0007.sklb"] = [5];
            game.Files["chara/human/c1401/skeleton/met/m0007/skl_c1401m0007.sklb"] = [7];

            var plan = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
            Assert.Unblocked(plan);
            var skeletons = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Where(k => k.Contains("/skeleton/")).ToArray();
            Assert.Equal(new[] { withEntry ? own : physics }, skeletons);
            Assert.Equal(withEntry ? "AuRa|900" : "", string.Join(";", plan.Result.Default.Manipulations!.OfType<JsonObject>()
                .Where(m => Json.StringEquals(m["Type"], "Est")).Select(m => $"{m["Manipulation"]!["Race"]}|{m["Manipulation"]!["Entry"]}")));
        }
    }

    /// <summary>
    /// Midlander men load the hat's skeleton for another hat too when the mod's or the game's entry
    /// of that one names it: then its files stay for them, and are added for Au Ra women.
    /// </summary>
    private static void RaceConversionLeavesASharedSkeleton()
    {
        const string source = "chara/human/c0101/skeleton/met/m0900/skl_c0101m0900.sklb";
        const string target = "chara/human/c1401/skeleton/met/m0900/skl_c1401m0900.sklb";
        static string Est(int set) => $$$""",{"Type":"Est","Manipulation":{"Entry":900,"Gender":"Male","Race":"Midlander","SetId":{{{set}}},"Slot":"Head"}}""";
        foreach (var (user, stays) in new[] { ("nobody", false), ("the mod", true), ("the game", true) })
        {
            using var mod = HatMod(manipulations: Est(350) + (user == "the mod" ? Est(351) : ""), files: $",\"{source}\":\"skel.sklb\"");
            mod.File("skel.sklb", [8]);
            var game = HatGame();
            if (user == "the game") game.Files["chara/xls/charadb/extra_met.est"] = TestAssets.CreateEst((350, 101, 900), (351, 101, 900));

            var plan = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1401, ConversionOutputMode.InPlace);
            Assert.Unblocked(plan);
            var keys = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
            Assert.True(keys.Contains(target), $"shared with {user}: Au Ra women have the skeleton: {string.Join(", ", keys)}");
            Assert.Equal(stays, keys.Contains(source));
        }
    }

    /// <summary>
    /// The hat's two variants use a material folder each. Every variant shows the converted race's
    /// model, so a new mod keeps the material of the variant that was not chosen as well.
    /// </summary>
    private static void RaceConversionOtherVariantMaterials()
    {
        using var mod = HatMod(manipulations: """
            ,{"Type":"Imc","Manipulation":{"ObjectType":"Equipment","PrimaryId":350,"SecondaryId":0,"Variant":2,"EquipSlot":"Head",
              "BodySlot":"Unknown","Entry":{"MaterialId":2,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0} } }
            """, files: $",\"{HatRoot}/material/v0002/mt_c0101e0350_met_a.mtrl\":\"hat2.mtrl\"" +
                        $",\"{HatRoot}/material/v0002/mt_c0101e0350_met_z.mtrl\":\"unused.mtrl\"");
        mod.File("hat2.mtrl", Mtrl("chara/common/texture/white.tex"));
        mod.File("unused.mtrl", Mtrl("chara/common/texture/white.tex"));
        var game = HatGame();
        game.Files[$"{HatRoot}/e0350.imc"] = Imc(2, 5, (v, _) => new ImcEntry((byte)v, 0, 0x3FF, 0, 0, 0));

        var plan = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.Unblocked(plan);
        var keys = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
        Assert.True(keys.Contains($"{HatRoot}/material/v0002/mt_c0101e0350_met_a.mtrl"),
            $"the second variant's material comes along: {string.Join(", ", keys)}");
        Assert.True(!keys.Contains($"{HatRoot}/material/v0002/mt_c0101e0350_met_z.mtrl"), "a material the model does not name is left out");
        using var output = new TempDir(create: false);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Hat");
        var issues = GearConversionVerifier.Verify(output.Path, new GearItem(GearSlot.Head, 350, 1), null, game, 1401);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
    }

    /// <summary>The item stays the same, and so does the entry the game has for it: its groups need no other.</summary>
    private static void RaceConversionLeavesImcGroup()
    {
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            var toggles = HatImcGroup("Parts", 350).Replace("\"Name\":\"Parts\"", "\"Name\":\"Parts\",\"OnlyAttributes\":true");
            using var mod = HatMod(groups: $",\"Groups\":[{toggles}]");
            var plan = PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, 101, 1401, mode);
            Assert.Unblocked(plan);
            var group = plan.Result.Groups.Single().Node;
            Assert.True(Json.TryGetBool(group["OnlyAttributes"], out var only) && only, $"{mode}: the group still only sets attributes");
            Assert.Equal(PenumbraMod.Serialize(PenumbraMod.Load(mod.Path).Groups.Single().Node), PenumbraMod.Serialize(group));
        }
    }

    // ── Fixtures ────────────────────────────────────────────────────────────

    private static GearConversionPlan PlanRace(string directory, FakeGame game, GearSlot slot, ushort set,
        ushort from, ushort to, ConversionOutputMode mode)
        => new GearConversionPlanner(game).Plan(directory, new GearConversionRequest(
            new GearItem(slot, set, 1), new GearItem(slot, set, 1), mode) { Race = new GearRaceChange(from, to) });

    private static byte[] HatModel() => TestAssets.CreateMdl(boneName: "j_kao", material: "/mt_c0101e0350_met_a.mtrl");

    /// <summary>
    /// A Midlander man hat with an IMC entry and EQDP entries for both Midlanders, then the
    /// <paramref name="manipulations"/> and <paramref name="files"/> (each after a comma) and top-level
    /// <paramref name="groups"/> given.
    /// </summary>
    private static TempDir HatMod(string manipulations = "", string groups = "", string files = "")
    {
        var mod = new TempDir();
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Hat","DefaultData":{
              "Files":{"{{{HatRoot}}}/model/c0101e0350_met.mdl":"hat.mdl",
                       "{{{HatRoot}}}/material/v0001/mt_c0101e0350_met_a.mtrl":"hat.mtrl"{{{files}}}},
              "Manipulations":[
               {"Type":"Imc","Manipulation":{"ObjectType":"Equipment","PrimaryId":350,"SecondaryId":0,"Variant":1,"EquipSlot":"Head",
                "BodySlot":"Unknown","Entry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0} } },
               {"Type":"Eqdp","Manipulation":{"Entry":3,"Gender":"Male","Race":"Midlander","SetId":350,"Slot":"Head"}},
               {"Type":"Eqdp","Manipulation":{"Entry":3,"Gender":"Female","Race":"Midlander","SetId":350,"Slot":"Head"}}{{{manipulations}}}]}{{{groups}}} }
            """);
        mod.File("hat.mdl", HatModel());
        mod.File("hat.mtrl", Mtrl("chara/common/texture/white.tex"));
        return mod;
    }

    /// <summary>An IMC group switching a part of head gear <paramref name="set"/>, variant 1.</summary>
    private static string HatImcGroup(string name, int set) => $$$"""
        {"Type":"Imc","Name":"{{{name}}}","Identifier":{"PrimaryId":{{{set}}},"SecondaryId":0,"Variant":1,"ObjectType":"Equipment",
          "EquipSlot":"Head","BodySlot":"Unknown"},
         "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0},
         "Options":[{"Name":"Visor","AttributeMask":1}]}
        """;

    /// <summary>Game data for hat e0350: Au Ra women have no model of their own, and their race tree moves the head.</summary>
    private static FakeGame HatGame()
    {
        var game = new FakeGame();
        game.Files[$"{HatRoot}/e0350.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/xls/charadb/equipmentdeformerparameter/c0101.eqdp"] = Eqdp((350, 3));
        game.Files["chara/xls/charadb/equipmentdeformerparameter/c1401.eqdp"] = Eqdp((350, 0));
        game.Files["chara/xls/boneDeformer/human.pbd"] = TestAssets.CreatePbd(1401, "j_kao", Matrix4x4.CreateTranslation(0, 1, 0));
        game.Files["chara/common/texture/white.tex"] = [1];
        return game;
    }

    /// <summary>A Midlander man earring in a single-select option, with (or without) its EQDP entry there.</summary>
    private static TempDir EarringMod(bool withEntry = true)
    {
        var mod = new TempDir();
        var manipulations = withEntry
            ? ""","Manipulations":[{"Type":"Eqdp","Manipulation":{"Entry":3,"Gender":"Male","Race":"Midlander","SetId":120,"Slot":"Ears"}}]"""
            : string.Empty;
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Earring","DefaultData":{},
             "Groups":[{"Name":"Earring","Type":"Single","Options":[{"Name":"On"{{{manipulations}}},"Files":{
               "chara/accessory/a0120/model/c0101a0120_ear.mdl":"c0101a0120_ear.mdl",
               "chara/accessory/a0120/material/v0001/mt_c0101a0120_ear_a.mtrl":"ear.mtrl"}}]}]}
            """);
        mod.File("c0101a0120_ear.mdl", TestAssets.CreateMdl(boneName: "j_mimi_l", material: "/mt_c0101a0120_ear_a.mtrl"));
        mod.File("ear.mtrl", Mtrl("chara/common/texture/white.tex"));
        return mod;
    }

    private static FakeGame EarringGame()
    {
        var game = new FakeGame();
        game.Files["chara/accessory/a0120/a0120.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/xls/charadb/accessorydeformerparameter/c1401.eqdp"] = Eqdp((120, 0));
        game.Files["chara/xls/boneDeformer/human.pbd"] = TestAssets.CreatePbd(1401, "j_mimi_l", Matrix4x4.CreateScale(1.1f));
        game.Files["chara/common/texture/white.tex"] = [1];
        return game;
    }
}
