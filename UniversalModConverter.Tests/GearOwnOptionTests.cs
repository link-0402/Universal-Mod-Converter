using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using static TestAssets;

internal static partial class GearConversionTests
{
    private static (string Name, Action Run)[] OwnOptionTests =>
    [
        ("Add to mod with its own option: the new files and metadata go into it", OwnOptionTakesTheNewFiles),
        ("Add to mod with its own option: models that differ per option stay in them", OwnOptionLeavesVariantsInTheirOptions),
        ("The converted item's own option: group reuse, metadata, nothing new", OwnOptionRules),
        ("The converted item's own option keeps what the mod's options choose", OwnOptionKeepsWhatTheOptionsChoose),
        ("The converted item's own option leaves the IMC entries its IMC group decides", OwnOptionLeavesImcEntriesToTheirGroup),
        ("The converted item's own option switches its IMC group and its look", OwnOptionSwitchesItsImcGroup),
        ("The converted item's own option takes the metadata of the option its model was in", OwnOptionTakesTheModelsMetadata),
        ("The converted item's IMC groups keep their order under the mod's options", OwnOptionKeepsTheOrderOfTheLook),
        ("A converted model that stays keeps its materials and metadata", OwnOptionLeavesAStayingModelItsParts),
        ("A converted model that moves has its material although another stays", OwnOptionHoldsWhatItsModelLoads),
        ("The converted item's own option holds the textures its model's option had", OwnOptionHoldsReusedFiles),
        ("The converted item's IMC groups still tell the options of its model apart", OwnOptionKeepsTheStylesApart),
    ];

    /// <summary>
    /// Added to the mod with an option of its own, the converted item's new files (its model and
    /// the material copy it had to patch) and the metadata it added leave the options they were
    /// added beside for an option of their own beside the original's, switched on. The group held
    /// only the original's option, so it becomes multi-select with that one still on. The target's
    /// path to the texture the mod already has stays beside the original's, and the original is
    /// untouched.
    /// </summary>
    private static void OwnOptionTakesTheNewFiles()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        const string model = "chara/equipment/e0300/model/c0201e0300_top.mdl";
        const string material = "chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl";
        const string texture = "chara/equipment/e0300/texture/v01_c0201e0300_top_d.tex";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Own option",
             "DefaultData":{
              "Files":{"{{{root}}}/texture/v01_c0201e0100_top_d.tex":"top_d.tex"},
              "Manipulations":[{"Type":"Eqp","Manipulation":{"Entry":123,"SetId":100,"Slot":"Body"}}]},
             "Groups":[{"Name":"Body","Type":"Single","Id":"{{{G1}}}","Options":[{"Id":"{{{O1}}}","Name":"On","Files":{
               "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
               "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl"}}]}]}
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl($"{root}/texture/v01_c0201e0100_top_d.tex"));
        mod.File("top_d.tex", [1]);

        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1),
            ConversionOutputMode.AddToMod) { ConvertedOption = new ConvertedOptionRequest("Target body", "Converted.") };
        var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.All(d => d.Code != "converted_option_refused"),
            plan.Diagnostics.Messages());

        // The Parts window finds the model in its new option, with the file it came from.
        var output = GearOutputModels.Collect(plan, mod.Path).Single();
        Assert.Equal("Body / Target body", output.Options.Single());
        Assert.Equal(new ConvertedOptionPlacement("Body", "Target body", TurnedMulti: true, NewGroup: false), plan.ConvertedPlacement);
        Assert.True(output.SourceFile != null, "the model's source file follows it into the option");

        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        var result = PenumbraMod.Load(mod.Path);
        Assert.True(result.Groups.All(g => g.Name != ConvertedOption.GroupName), "the option goes beside the original's");
        var group = result.Groups.Single(g => g.Name == "Body");
        Assert.Equal("Multi", group.Type);
        Assert.Equal(3, group.Node["DefaultSettings"]!.GetValue<int>());
        Assert.Equal(new[] { "On", "Target body" }, group.Options.Select(o => o["Name"]!.GetValue<string>()).ToArray());
        var option = group.Containers[1];
        Assert.Equal("Target body", option.Node["Name"]!.GetValue<string>());
        var own = option.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { material, model }, own.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.True(own.Values.All(local => File.Exists(Path.Combine(mod.Path, local))), "the option loads files that exist");
        Assert.True(!own.Values.Any(local => local is "top.mdl" or "top.mtrl"), "the option loads the converted copies");

        // The texture needs no change, so the target's path to it stays beside the original's.
        var defaults = result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal("top_d.tex", defaults[texture]);
        Assert.Equal("top_d.tex", defaults[$"{root}/texture/v01_c0201e0100_top_d.tex"]);

        // The original's option keeps the original, and only that.
        var on = group.Containers[0]
            .FileEntries().Select(e => GamePath.Normalize(e.Key)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { $"{root}/material/v0001/mt_c0201e0100_top_a.mtrl", $"{root}/model/c0201e0100_top.mdl" }, on);

        // The target's metadata goes with it; the source's stays.
        static int[] Eqp(ModContainer container) => (container.Manipulations?.OfType<JsonObject>() ?? [])
            .Where(m => m["Type"]!.GetValue<string>() == "Eqp")
            .Select(m => m["Manipulation"]!["SetId"]!.GetValue<int>()).ToArray();
        Assert.Equal(new[] { 100 }, Eqp(result.Default));
        Assert.Equal(new[] { 300 }, Eqp(option));
    }

    /// <summary>
    /// One option holds one file per path. When the options of the mod each convert into a model
    /// of their own, they choose between them, so everything stays beside the originals and the
    /// plan says why.
    /// </summary>
    private static void OwnOptionLeavesVariantsInTheirOptions()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Variants",
             "Groups":[{"Name":"Style","Type":"Single","Id":"{{{G1}}}","Options":[
               {"Id":"{{{O1}}}","Name":"A","Files":{"{{{root}}}/model/c0201e0100_top.mdl":"a.mdl"}},
               {"Id":"{{{O2}}}","Name":"B","Files":{"{{{root}}}/model/c0201e0100_top.mdl":"b.mdl"}}]}]}
            """);
        mod.File("a.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("b.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_b.mtrl"));

        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1),
            ConversionOutputMode.AddToMod) { ConvertedOption = new ConvertedOptionRequest("Target body", "Converted.") };
        var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "converted_option_refused"), "the plan says why nothing moved");

        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        var result = PenumbraMod.Load(mod.Path);
        Assert.True(result.Groups.All(g => g.Name != ConvertedOption.GroupName), "no group for files that stay");
        foreach (var option in result.Groups.Single().Containers)
            Assert.True(option.FileEntries().Any(e => GamePath.Normalize(e.Key) == "chara/equipment/e0300/model/c0201e0300_top.mdl"),
                $"{option.Label} keeps choosing its own converted model");
    }

    /// <summary>
    /// The rules of the move on their own. A hair whose model is the only option of a single-select
    /// "Races" group gets an option beside it there, and the group becomes multi-select with the
    /// original still on; an option's metadata wins over the fallback Default holds for it. A model
    /// in Default goes into the "Converted" group a conversion made before, under a name of its own.
    /// A conversion that made nothing new makes no option.
    /// </summary>
    private static void OwnOptionRules()
    {
        static PenumbraMod Mod(string json) => PenumbraMod.FromJson((JsonObject)JsonNode.Parse(json)!);
        static string Est(int entry, string race = "Miqote")
            => $$$"""{"Type":"Est","Manipulation":{"Entry":{{{entry}}},"Gender":"Female","Race":"{{{race}}}","SetId":122,"Slot":"Hair"}}""";
        const string model = "chara/human/c1401/obj/hair/h0122/model/c1401h0122_hir.mdl";
        var converted = $$$"""
            {"Type":"Multi","Name":"Converted","Id":"{{{G2}}}","DefaultSettings":1,"Options":[
              {"Id":"{{{O2}}}","Name":"Miqo'te Female","Files":{}}]}
            """;
        var before = $$$"""
            {"FileVersion":4,"Name":"Hair","Groups":[
              {"Type":"Single","Name":"Races","Id":"{{{G1}}}","Options":[{"Id":"{{{O1}}}","Name":"Viera","Files":{"a.mdl":"a.mdl"},
               "Manipulations":[{{{Est(182, "Viera")}}}]}]},
              {{{converted}}}]}
            """;
        // What the conversion added: the converted model and its skeleton beside the original, and
        // the skeleton Default falls back to when no option sets one.
        var after = Mod($$$"""
            {"FileVersion":4,"Name":"Hair","DefaultData":{"Manipulations":[{{{Est(99)}}}]},"Groups":[
              {"Type":"Single","Name":"Races","Id":"{{{G1}}}","Options":[{"Id":"{{{O1}}}","Name":"Viera",
               "Files":{"a.mdl":"a.mdl","{{{model}}}":"a_c1401h0122.mdl","chara/shared.tex":"shared.tex"},
               "Manipulations":[{{{Est(182, "Viera")}}},{{{Est(182)}}}]}]},
              {{{converted}}}]}
            """);
        var outcome = ConvertedOption.Move(Mod(before), after, new HashSet<string> { "a_c1401h0122.mdl" },
            "Miqo'te Female", "Converted.");
        Assert.True(outcome.Moved, outcome.Refusal ?? "nothing moved");
        Assert.Equal("Races / Miqo'te Female", outcome.Label);
        Assert.Equal(new ConvertedOptionPlacement("Races", "Miqo'te Female", TurnedMulti: true, NewGroup: false), outcome.Placement);

        var group = after.Groups[0];
        Assert.Equal("Multi", group.Type);
        Assert.Equal(2, group.Containers.Count);
        Assert.Equal("3", group.Node["DefaultSettings"]!.ToJsonString());
        Assert.Equal(1, after.Groups[1].Containers.Count);
        var option = group.Containers[1];
        // The texture the target's path now loads too stays beside the original's, and the option, which may be on alone, has it as well.
        Assert.Equal(new[] { model, "chara/shared.tex" }, option.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
        Assert.Equal(new[] { 182 }, option.Manipulations!.OfType<JsonObject>()
            .Select(m => m["Manipulation"]!["Entry"]!.GetValue<int>()).ToArray());
        Assert.True(after.Default.IsEmpty, "Default's fallback skeleton is not needed once the option holds its own");

        var viera = group.Containers[0];
        Assert.Equal(new[] { "a.mdl", "chara/shared.tex" },
            viera.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("Viera", viera.Manipulations!.OfType<JsonObject>().Single()["Manipulation"]!["Race"]!.GetValue<string>());

        // Nothing new: the added path loads a file the mod already had.
        var unchanged = Mod(before.Replace("\"a.mdl\":\"a.mdl\"}", "\"a.mdl\":\"a.mdl\",\"chara/shared.tex\":\"a.mdl\"}"));
        var nothing = ConvertedOption.Move(Mod(before), unchanged, new HashSet<string> { "new.mdl" }, "Miqo'te Female", "Converted.");
        Assert.True(!nothing.Moved && nothing.Refusal == null, "a conversion that made nothing new makes no option");
        Assert.Equal(1, unchanged.Groups[1].Containers.Count);
        Assert.Equal("Single", unchanged.Groups[0].Type);

        // In Default nothing switches the model on, so the option goes into the "Converted" group.
        var inDefault = Mod(before.Replace("\"Name\":\"Hair\",", "\"Name\":\"Hair\",\"DefaultData\":{\"Files\":{\"" + model + "\":\"d_c1401h0122.mdl\"}},"));
        var named = ConvertedOption.Move(Mod(before), inDefault, new HashSet<string> { "d_c1401h0122.mdl" }, "Miqo'te Female", "Converted.");
        Assert.Equal("Converted / Miqo'te Female (2)", named.Label);
        Assert.Equal(new ConvertedOptionPlacement("Converted", "Miqo'te Female (2)", TurnedMulti: false, NewGroup: false), named.Placement);
        Assert.Equal("3", inDefault.Groups[1].Node["DefaultSettings"]!.ToJsonString());
        Assert.Equal("Single", inDefault.Groups[0].Type);
    }

    /// <summary>
    /// Only what moving changes nothing else for moves. A material per colour option stays in those
    /// options while the one converted model moves; a model only some of a group's options load
    /// would load whatever is chosen once moved, so it stays, and with it the whole option.
    /// </summary>
    private static void OwnOptionKeepsWhatTheOptionsChoose()
    {
        static PenumbraMod Mod(string json) => PenumbraMod.FromJson((JsonObject)JsonNode.Parse(json)!);
        const string model = "chara/equipment/e0300/model/c0201e0300_top.mdl";
        const string material = "chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl";
        var before = $$$"""
            {"FileVersion":4,"Name":"Colours","DefaultData":{"Files":{"src.mdl":"top.mdl"}},"Groups":[
              {"Type":"Single","Name":"Colour","Id":"{{{G1}}}","Options":[
                {"Id":"{{{O1}}}","Name":"Red","Files":{"src.mtrl":"red.mtrl"}},
                {"Id":"{{{O2}}}","Name":"Blue","Files":{"src.mtrl":"blue.mtrl"}}]}]}
            """;
        var colours = Mod($$$"""
            {"FileVersion":4,"Name":"Colours","DefaultData":{"Files":{"src.mdl":"top.mdl","{{{model}}}":"top_e0300.mdl"}},"Groups":[
              {"Type":"Single","Name":"Colour","Id":"{{{G1}}}","Options":[
                {"Id":"{{{O1}}}","Name":"Red","Files":{"src.mtrl":"red.mtrl","{{{material}}}":"red_e0300.mtrl"}},
                {"Id":"{{{O2}}}","Name":"Blue","Files":{"src.mtrl":"blue.mtrl","{{{material}}}":"blue_e0300.mtrl"}}]}]}
            """);
        var made = new HashSet<string> { "top_e0300.mdl", "red_e0300.mtrl", "blue_e0300.mtrl" };
        var outcome = ConvertedOption.Move(Mod(before), colours, made, "Target", "Converted.");
        Assert.True(outcome.Moved, outcome.Refusal ?? "nothing moved");
        Assert.True(outcome.Kept?.Contains(material) == true, outcome.Kept ?? "no note about the material");
        Assert.Equal(new[] { model }, colours.Groups[1].Containers[0].FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
        foreach (var colour in colours.Groups[0].Containers)
            Assert.True(colour.FileEntries().Any(e => GamePath.Normalize(e.Key) == material), $"{colour.Label} keeps its own material");
        Assert.True(colours.Default.FileEntries().All(e => GamePath.Normalize(e.Key) != model), "the model left Default");

        // The model only Heels loads: moved, it would load with Flats too.
        var heels = $$$"""
            {"FileVersion":4,"Name":"Shoes","Groups":[
              {"Type":"Single","Name":"Style","Id":"{{{G1}}}","Options":[
                {"Id":"{{{O1}}}","Name":"Flats","Files":{}},
                {"Id":"{{{O2}}}","Name":"Heels","Files":{"src.mdl":"heels.mdl"MODEL}}]}]}
            """;
        var shoes = Mod(heels.Replace("MODEL", $",\"{model}\":\"heels_e0300.mdl\""));
        var refused = ConvertedOption.Move(Mod(heels.Replace("MODEL", "")), shoes, new HashSet<string> { "heels_e0300.mdl" },
            "Target", "Converted.");
        Assert.True(!refused.Moved && refused.Refusal?.Contains("only some") == true, refused.Refusal ?? "it moved");
        Assert.Equal(1, shoes.Groups.Count);

        // A multi-select option that toggles the item hands the toggle over, with what loads beside the
        // model; a material another toggle adds stays with that toggle.
        var toggles = $$$"""
            {"FileVersion":4,"Name":"Toggles","Groups":[
              {"Type":"Multi","Name":"Items","Id":"{{{G1}}}","Options":[{"Id":"{{{O1}}}","Name":"Top","Files":{"src.mdl":"top.mdl"MODEL}}]},
              {"Type":"Multi","Name":"Extras","Id":"{{{G2}}}","Options":[{"Id":"{{{O2}}}","Name":"Glow","Files":{"src.mtrl":"glow.mtrl"GLOW}}]}]}
            """;
        var glow = "chara/equipment/e0300/material/v0001/mt_c0201e0300_top_glow.mtrl";
        var toggled = Mod(toggles.Replace("MODEL", $",\"{model}\":\"top_e0300.mdl\",\"{material}\":\"top_e0300.mtrl\"")
            .Replace("GLOW", $",\"{glow}\":\"glow_e0300.mtrl\""));
        var handed = ConvertedOption.Move(Mod(toggles.Replace("MODEL", "").Replace("GLOW", "")), toggled,
            new HashSet<string> { "top_e0300.mdl", "top_e0300.mtrl", "glow_e0300.mtrl" }, "Target", "Converted.");
        Assert.True(handed.Moved, handed.Refusal ?? "nothing moved");
        Assert.Equal("Items / Target", handed.Label);
        Assert.Equal(2, toggled.Groups.Count);
        Assert.Equal(new[] { material, model }, toggled.Groups[0].Containers[1].FileEntries()
            .Select(e => GamePath.Normalize(e.Key)).Order(StringComparer.Ordinal).ToArray());
        Assert.True(toggled.Groups[1].Containers[0].FileEntries().Any(e => GamePath.Normalize(e.Key) == glow), "the glow stays with its toggle");
        Assert.True(handed.Kept?.Contains(glow) == true, handed.Kept ?? "no note about the glow");
    }

    /// <summary>
    /// Penumbra applies a mod's groups by descending priority and Default last, and the first entry
    /// for an identity wins. The converted item's copy of the mod's IMC group decides its IMC
    /// entries, so the ones that move from Default into the converted item's option must end up below
    /// the copy, or they would win over its toggles.
    /// </summary>
    private static void OwnOptionLeavesImcEntriesToTheirGroup()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Toggles",
             "DefaultData":{
              "Files":{"{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
                       "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl"},
              "Manipulations":[{"Type":"Eqp","Manipulation":{"Entry":123,"SetId":100,"Slot":"Body"}}]},
             "Groups":[{"Name":"Parts","Type":"Imc","Id":"{{{G2}}}",
                        "Identifier":{"PrimaryId":100,"SecondaryId":0,"Variant":1,
                                      "ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"},
                        "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,
                                        "AttributeMask":63,"SoundId":0},
                        "Options":[{"Id":"{{{O1}}}","Name":"Bow","AttributeMask":1}]}]}
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));

        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1),
            ConversionOutputMode.AddToMod) { ConvertedOption = new ConvertedOptionRequest("Target body", "Converted.") };
        var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.True(plan.ConvertedPlacement != null, plan.Diagnostics.Messages());

        var result = plan.Result;
        Assert.True(result.Groups.Any(g => g.IsImc && Json.GetInt(g.Node["Identifier"]?["PrimaryId"], 0) == 300),
            "the converted item has its own IMC group");
        static string[] Types(ModContainer container) => (container.Manipulations?.OfType<JsonObject>() ?? [])
            .Where(m => Json.GetInt(m["Manipulation"]?["SetId"] ?? m["Manipulation"]?["PrimaryId"], 0) == 300)
            .Select(m => Json.GetString(m["Type"])!).Order(StringComparer.Ordinal).ToArray();
        var option = result.Groups.Single(g => g.Name == ConvertedOption.GroupName).Containers.Single();
        Assert.True(Types(option).Contains("Eqp"), string.Join(", ", Types(option)));
        Assert.Equal(63, (int)Look(result, 300, _ => true)!.Value.AttributeMask); // the group's own, not the option's
        Assert.True(Types(result.Default).Length == 0, $"Default keeps nothing for the target: {string.Join(", ", Types(result.Default))}");
    }

    /// <summary>
    /// The item's IMC group in each form (always on, with an option that disables it, with a condition of its own, over an
    /// entry of Default's), added to the mod with an option for the converted item. With the option on, the target looks as the
    /// original does under the same choices; with it off, the mod sets nothing for the target. Above and below another group.
    /// </summary>
    private static void OwnOptionSwitchesItsImcGroup()
    {
        const string root = "chara/equipment/e0100";
        const string disable = """{"Id":"33333333-3333-3333-3333-333333333333","Name":"Game's look","IsDisableSubMod":true}""";
        const string other = "44444444-4444-4444-4444-444444444444";
        foreach (var priority in new[] { 0, 7 })
        foreach (var disables in new[] { false, true })
        foreach (var conditional in new[] { false, true })
        foreach (var attributesOnly in new[] { false, true })
        {
            using var mod = new TempDir();
            var parts = (JsonObject)JsonNode.Parse(PartToggles(100, 5, attributesOnly, disables ? disable : null))!;
            parts["Priority"] = priority;
            if (conditional) parts["Condition"] = JsonNode.Parse($$"""{"Type":"Setting","Setting":"{{other}}"}""");
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Toggles",
                 "DefaultData":{
                  "Files":{"{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
                           "{{{root}}}/material/v0005/mt_c0201e0100_top_a.mtrl":"top.mtrl",
                           "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl"},
                  "Manipulations":[{"Type":"Imc","Manipulation":{"PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment",
                    "EquipSlot":"Body","BodySlot":"Unknown","Entry":{"MaterialId":5,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,
                    "AttributeMask":1023,"SoundId":0} } }]},
                 "Groups":[{{{parts.ToJsonString()}}},
                   {"Type":"Single","Name":"Mode","Priority":3,"Options":[{"Id":"{{{other}}}","Name":"Toggles"},{"Name":"Plain"}]}]}
                """);
            mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
            mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));

            var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1),
                ConversionOutputMode.AddToMod) { ConvertedOption = new ConvertedOptionRequest("Target body", "Converted.") };
            var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, request);
            var form = $"priority {priority}, disables {disables}, conditional {conditional}, attributes only {attributesOnly}";
            Assert.True(!plan.HasBlockers && plan.ConvertedPlacement != null, form + ": " + plan.Diagnostics.Messages());

            foreach (var off in disables ? new[] { false, true } : [false])
            foreach (var plain in conditional ? new[] { false, true } : [false])
            {
                bool IsOn(string option, bool converted) => option switch
                {
                    "Target body" => converted,
                    "Game's look" => off,
                    "Toggles" => !plain,
                    "Plain" => plain,
                    _ => true,
                };
                var where = $"{form}; group disabled {off}, mode plain {plain}";
                var source = Look(plan.Result, 100, o => IsOn(o, true))!.Value;
                var target = Look(plan.Result, 300, o => IsOn(o, true)) ?? throw new InvalidOperationException($"{where}: the target has no look");
                // The original's entry in the game, where the group leaves it in use, comes with the game's own mask.
                Assert.Equal(source.AttributeMask, target.AttributeMask);
                if (!attributesOnly || off || plain) Assert.Equal((int)source.MaterialId, (int)target.MaterialId);
                Assert.True(Look(plan.Result, 300, o => IsOn(o, false)) == null, $"{where}: the target changes with the option off");
            }
        }
    }

    /// <summary>A body 100 mod with its materials, its model at <paramref name="model"/> and the groups given.</summary>
    private static TempDir LookMod(string defaults, string groups, params string[] models)
    {
        const string root = "chara/equipment/e0100";
        var mod = new TempDir();
        var materials = string.Join(",", new[] { 1, 5, 6 }.SelectMany(folder => new[] { 'a', 'b' }
            .Select(letter => $"\"{root}/material/v{folder:D4}/mt_c0201e0100_top_{letter}.mtrl\":\"top.mtrl\"")));
        mod.Json("meta.json", $$"""
            {"FileVersion":4,"Name":"Look","DefaultData":{"Files":{ {{(defaults.Length > 0 ? defaults + "," : "")}}{{materials}} } },"Groups":[{{groups}}]}
            """);
        foreach (var (model, i) in models.Select((m, i) => (m, i)))
            mod.File(model, TestAssets.CreateMdl(material: i % 2 == 0 ? "/mt_c0201e0100_top_a.mtrl" : "/mt_c0201e0100_top_b.mtrl"));
        mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));
        return mod;
    }

    private static string BodyImc(int folder) => $$"""
        {"Type":"Imc","Manipulation":{"PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown",
         "Entry":{"MaterialId":{{folder}},"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0} } }
        """;

    private static GearConversionPlan AddBodyOption(TempDir mod, FakeGame? game = null)
    {
        var plan = new GearConversionPlanner(game ?? StandardGame()).Plan(mod.Path, new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1),
            new GearItem(GearSlot.Body, 300, 1), ConversionOutputMode.AddToMod) { ConvertedOption = new ConvertedOptionRequest("Target body", "Converted.") });
        Assert.True(!plan.HasBlockers && plan.ConvertedPlacement != null, plan.Diagnostics.Messages());
        return plan;
    }

    /// <summary>
    /// The model is an option's, with an IMC entry beside it, and the item's part toggles work only while that option is on.
    /// The converted item's option takes all of it over: with it off nothing is left for the target, and with only it on the
    /// toggles work. An EQDP entry another option holds, written in another order, is the same entry.
    /// </summary>
    private static void OwnOptionTakesTheModelsMetadata()
    {
        const string top = "55555555-5555-5555-5555-555555555555";
        var parts = (JsonObject)JsonNode.Parse(PartToggles(100, 5, onlyAttributes: false))!;
        parts["Priority"] = 2;
        parts["Condition"] = JsonNode.Parse($$"""{"Type":"Setting","Setting":"{{top}}"}""");
        using var mod = LookMod("", $$$"""
            {"Type":"Single","Name":"Main","Options":[{"Name":"Main","Manipulations":[
              {"Type":"Eqdp","Manipulation":{"Slot":"Body","SetId":100,"Race":"Midlander","Gender":"Female","Entry":12} }]}]},
            {"Type":"Multi","Name":"Install","Options":[{"Id":"{{{top}}}","Name":"Top",
              "Files":{"chara/equipment/e0100/model/c0201e0100_top.mdl":"top.mdl"},"Manipulations":[{{{BodyImc(1)}}}]}]},
            {{{parts.ToJsonString()}}}
            """, "top.mdl");
        var result = AddBodyOption(mod).Result;
        Assert.True(Look(result, 300, name => name != "Target body") == null, "with the converted option off nothing sets the target's look");
        var look = Look(result, 300, name => name is "Target body" or "Bow")!.Value;
        Assert.True(look is { MaterialId: 5, AttributeMask: 63 }, $"with the original's option off the converted one's toggles work: {look}");
        foreach (var container in result.Containers.Where(c => !c.Label.EndsWith("Target body", StringComparison.Ordinal)))
            Assert.True((container.Manipulations?.OfType<JsonObject>() ?? []).All(m => !GearManipulations.IsEqdpFor(m, new GearItem(GearSlot.Body, 300, 1), null)),
                $"{container.Label} says the target has a model with the option off");
    }

    /// <summary>
    /// What decides the original's look decides the converted one's: a colour option above the IMC group, an entry beside the
    /// model in a group above it, and the later of two IMC groups.
    /// </summary>
    private static void OwnOptionKeepsTheOrderOfTheLook()
    {
        const string model = "\"chara/equipment/e0100/model/c0201e0100_top.mdl\":\"top.mdl\"";
        var parts = PartToggles(100, 1, onlyAttributes: false);
        var later = (JsonObject)JsonNode.Parse(PartToggles(100, 6, onlyAttributes: false))!;
        later["Name"] = "Later";
        later["DefaultEntry"]!["AttributeMask"] = 7;
        foreach (var (form, defaults, groups) in new[]
                 {
                     ("a colour above", model, $$"""{{parts}},{"Type":"Single","Name":"Colour","Priority":1,"Options":[{"Name":"None"},{"Name":"Red","Manipulations":[{{BodyImc(5)}}]},{"Name":"Blue","Manipulations":[{{BodyImc(6)}}]}]}"""),
                     ("beside the model, above", "", $$"""{{parts}},{"Type":"Multi","Name":"Install","Priority":1,"Options":[{"Name":"Top","Files":{ {{model}} },"Manipulations":[{{BodyImc(5)}}]}]}"""),
                     ("two IMC groups", model, $"{parts},{later.ToJsonString()}"),
                 })
        {
            using var mod = LookMod(defaults, groups, "top.mdl");
            var result = AddBodyOption(mod).Result;
            foreach (var colour in new[] { "None", "Red", "Blue" })
            {
                bool IsOn(string name) => name == colour || name is not ("None" or "Red" or "Blue");
                var (source, target) = (Look(result, 100, IsOn)!.Value, Look(result, 300, IsOn)!.Value);
                Assert.True(source.MaterialId == target.MaterialId && source.AttributeMask == target.AttributeMask,
                    $"{form}, {colour}: the original shows {source}, the converted item {target}");
            }
        }
    }

    /// <summary>
    /// The female model is another one per option, so it stays in them; the male one moves into the converted item's option.
    /// The materials and the IMC group both use stay on for the one that stays.
    /// </summary>
    private static void OwnOptionLeavesAStayingModelItsParts()
    {
        const string female = "chara/equipment/e0100/model/c0201e0100_top.mdl";
        using var mod = LookMod("\"chara/equipment/e0100/model/c0101e0100_top.mdl\":\"male.mdl\"",
            $$$"""{"Type":"Single","Name":"Cut","Options":[{"Name":"Long","Files":{"{{{female}}}":"long.mdl"} },{"Name":"Short","Files":{"{{{female}}}":"short.mdl"} }]},""" +
            PartToggles(100, 5, onlyAttributes: false), "long.mdl", "short.mdl", "male.mdl");
        // The game gives both Highlanders a model of the target's; the conversion makes them borrow the Midlanders'.
        var game = StandardGame();
        foreach (var race in new[] { "c0301", "c0401" }) game.Files[$"chara/xls/charadb/equipmentdeformerparameter/{race}.eqdp"] = Eqdp((300, 0b1100));
        var result = AddBodyOption(mod, game).Result;
        var option = result.Containers.Single(c => c.Label.EndsWith("Target body", StringComparison.Ordinal));
        Assert.Equal(new[] { "chara/equipment/e0300/model/c0101e0300_top.mdl" }, option.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
        static ushort[] Races(ModContainer container) => [.. container.Manipulations!.OfType<JsonObject>().Select(GearManipulations.EqdpAbout).OfType<(GearItem, ushort Race, bool)>().Select(e => e.Race).Order()];
        Assert.Equal(new ushort[] { 101, 301 }, Races(option));
        Assert.Equal(Races(option).Length, option.Manipulations!.Count);
        var left = result.Containers.Where(c => c.Node != option.Node && c.Manipulations != null).SelectMany(Races).Distinct().Order().ToArray();
        Assert.True(left.Contains((ushort)401) && !left.Contains((ushort)301), $"what borrows the model that stays is left beside it: {string.Join(", ", left)}");
        Assert.True(result.Default.FileEntries().Any(e => GamePath.Normalize(e.Key).StartsWith("chara/equipment/e0300/material/", StringComparison.Ordinal)),
            "the materials stay for the model that stays");
        Assert.Equal(5, (int)Look(result, 300, name => name != "Target body")!.Value.MaterialId);
    }

    /// <summary>
    /// The female model moves; the male one, another per option, stays. Their material is only in the option that has both, so
    /// it stays there and the converted item's option gets a copy: with the original's options off, its model has it.
    /// </summary>
    private static void OwnOptionHoldsWhatItsModelLoads()
    {
        const string root = "chara/equipment/e0100";
        using var mod = new TempDir();
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Look","DefaultData":{"Files":{"{{{root}}}/texture/v01_c0201e0100_top_n.tex":"n.tex"} },"Groups":[
              {"Type":"Multi","Name":"Items","Options":[
                {"Name":"Suit","Files":{"{{{root}}}/model/c0201e0100_top.mdl":"women.mdl","{{{root}}}/model/c0101e0100_top.mdl":"men.mdl",
                  "{{{root}}}/material/v0005/mt_c0201e0100_top_a.mtrl":"top.mtrl"},"Manipulations":[{{{BodyImc(5)}}}]},
                {"Name":"Slim men","Files":{"{{{root}}}/model/c0101e0100_top.mdl":"slim.mdl"} }]}]}
            """);
        foreach (var model in new[] { "women.mdl", "men.mdl", "slim.mdl" }) mod.File(model, TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl", boneName: model[..^4]));
        mod.File("top.mtrl", Mtrl($"{root}/texture/v01_c0201e0100_top_n.tex"));
        mod.File("n.tex", [1]);
        var result = AddBodyOption(mod).Result;
        string[] Files(string option) => [.. result.Containers.Single(c => c.Label.EndsWith(option, StringComparison.Ordinal)).FileEntries()
            .Select(e => GamePath.Normalize(e.Key)).Where(k => k.StartsWith("chara/equipment/e0300/", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
        var folder = Look(result, 300, name => name == "Target body")!.Value.MaterialId;
        var material = $"chara/equipment/e0300/material/v{folder:D4}/mt_c0201e0300_top_a.mtrl";
        Assert.Equal(new[] { material, "chara/equipment/e0300/model/c0201e0300_top.mdl" }, Files("Target body"));
        Assert.True(Files("Suit").Contains(material), $"the model that stays keeps the material: {string.Join(", ", Files("Suit"))}");
    }

    /// <summary>
    /// The option that has the model also has the texture its material loads and one of no item's. The conversion changes
    /// neither, so they stay there, and the converted item's option has them too: it may be on alone.
    /// </summary>
    private static void OwnOptionHoldsReusedFiles()
    {
        const string root = "chara/equipment/e0100";
        const string shared = "chara/common/texture/umc_shared_n.tex";
        foreach (var type in new[] { "Multi", "Single" })
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Top","Groups":[
                  {"Type":"{{{type}}}","Name":"Items","Options":[{"Name":"Top","Files":{"{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
                    "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl","{{{root}}}/texture/v01_c0201e0100_top_d.tex":"d.tex",
                    "{{{shared}}}":"n.tex"} }]}]}
                """);
            mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
            mod.File("top.mtrl", Mtrl($"{root}/texture/v01_c0201e0100_top_d.tex", shared));
            mod.File("d.tex", [1]);
            mod.File("n.tex", [2]);
            var group = AddBodyOption(mod).Result.Groups.Single();
            var own = group.Containers[1].FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
            const string texture = "chara/equipment/e0300/texture/v01_c0201e0300_top_d.tex";
            Assert.True(own.Count == 4 && own.GetValueOrDefault(texture) == "d.tex" && own.GetValueOrDefault(shared) == "n.tex",
                $"{type}: {string.Join(", ", own)}");
            Assert.True(group.Containers[0].FileEntries().Any(e => GamePath.Normalize(e.Key) == shared), $"{type}: the original keeps its texture");
        }
    }

    /// <summary>
    /// Both options load the model, and each has an IMC group of its own on a condition. The converted item's option takes the
    /// model over from both, so the conditions go on telling them apart.
    /// </summary>
    private static void OwnOptionKeepsTheStylesApart()
    {
        const string model = "\"chara/equipment/e0100/model/c0201e0100_top.mdl\":\"top.mdl\"";
        const string plain = "66666666-6666-6666-6666-666666666666", gold = "77777777-7777-7777-7777-777777777777";
        static string Parts(string name, int folder, int mask, string option)
        {
            var parts = (JsonObject)JsonNode.Parse(PartToggles(100, folder, onlyAttributes: false))!;
            parts["Name"] = name;
            parts["DefaultEntry"]!["AttributeMask"] = mask;
            parts["Condition"] = new JsonObject { ["Type"] = "Setting", ["Setting"] = option };
            return parts.ToJsonString();
        }
        using var mod = LookMod("", $$"""
            {"Type":"Single","Name":"Style","Options":[{"Id":"{{plain}}","Name":"Plain","Files":{ {{model}} } },{"Id":"{{gold}}","Name":"Gold","Files":{ {{model}} } }]},
            {{Parts("Plain parts", 1, 63, plain)}},{{Parts("Gold parts", 5, 7, gold)}}
            """, "top.mdl");
        var result = AddBodyOption(mod).Result;
        foreach (var style in new[] { "Plain", "Gold" })
        {
            bool IsOn(string name) => name == style || name == "Target body";
            var (source, target) = (Look(result, 100, IsOn)!.Value, Look(result, 300, IsOn)!.Value);
            Assert.True(source.MaterialId == target.MaterialId && source.AttributeMask == target.AttributeMask,
                $"{style}: the original shows {source}, the converted item {target}");
        }
    }
}
