using System.Text;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using static TestAssets;

internal static partial class GearConversionTests
{
    private static (string Name, Action Run)[] ImcTests =>
    [
        ("An IMC group that only sets attributes takes the source's look to the target", ImcGroupTakesTheSourceLook),
        ("What an IMC group shows instead of Default's IMC entry comes along", ImcGroupLookBesideDefaultEntry),
        ("Verification reads the material folders IMC groups give the target", VerifyReadsImcGroups),
        ("The converted item's IMC group stays below the options that won over the original's", ImcGroupCopyKeepsItsPlace),
    ];

    /// <summary>
    /// With OnlyAttributes, Penumbra gives an item the game's own IMC entry and replaces only the
    /// mask. Pointed at the target like that, the group would give each of its variants the folder,
    /// decal and effect of the target, where nothing of the converted item is. It carries the
    /// source's instead, but for the target's sound, with its own mask, which the options are applied to.
    /// </summary>
    private static void ImcGroupTakesTheSourceLook()
    {
        const string root = "chara/equipment/e0100";
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Toggles","DefaultData":{"Files":{
                  "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
                  "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl"} },
                 "Groups":[{{{PartToggles(100, 5)}}}]}
                """);
            mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
            mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));
            // The source's folder 0 counts as 1; the target's two variants use folders 2 and 3.
            var game = StandardGame();
            game.Files[$"{root}/e0100.imc"] = Imc(1, 5, (_, _) => new ImcEntry(0, 4, 0x3FF, 0, 2, 0));
            game.Files["chara/common/texture/white.tex"] = [1];

            var source = PenumbraMod.Serialize(PenumbraMod.Load(mod.Path).Groups.Single().Node);
            var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1), mode);
            var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
            Assert.Unblocked(plan);

            var group = plan.Result.Groups.Single(g => Json.GetInt(g.Node["Identifier"]?["PrimaryId"], 0) == 300).Node;
            Assert.True(!(Json.TryGetBool(group["OnlyAttributes"], out var only) && only), $"{mode}: the group sets the whole entry");
            Assert.Equal(new ImcEntry(1, 4, 63, 7, 2, 0), ImcEntry.FromJson(group["DefaultEntry"])!.Value);
            Assert.True(Json.TryGetBool(group["AllVariants"], out var all) && all, $"{mode}: it covers both of the target's variants");
            Assert.Equal(1, Json.GetInt(group["Options"]![0]!["AttributeMask"], 0));
            if (mode == ConversionOutputMode.AddToMod)
                Assert.Equal(source, PenumbraMod.Serialize(plan.Result.Groups[0].Node));

            using var output = new TempDir(create: false);
            if (mode.IsNewMod()) ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Toggles");
            else ModPlanWriter.ApplyInPlace(plan, mod.Path);
            var issues = GearConversionVerifier.Verify(mode.IsNewMod() ? output.Path : mod.Path, request.Target, null, game);
            Assert.True(issues.Count == 0, $"{mode}: " + string.Join("; ", issues.Select(i => i.Message)));
        }
    }

    /// <summary>
    /// A group wins over Default's IMC entry, so with OnlyAttributes the source shows the game's
    /// folder and effect whatever Default says. That is what the target's group gets, and the game's
    /// files for it come along; Default's own entry is still converted beside it.
    /// </summary>
    private static void ImcGroupLookBesideDefaultEntry()
    {
        const string root = "chara/equipment/e0100";
        using var mod = new TempDir();
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Toggles","DefaultData":{"Files":{
              "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
              "{{{root}}}/material/v0002/mt_c0201e0100_top_a.mtrl":"top.mtrl"},
              "Manipulations":[{"Type":"Imc","Manipulation":{
               "Entry":{"MaterialId":2,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":7,"SoundId":0},
               "PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"}}]},
             "Groups":[{{{PartToggles(100, 5)}}}]}
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));
        var game = StandardGame();
        game.Files[$"{root}/e0100.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 2, 0));
        game.Files[$"{root}/material/v0001/mt_c0201e0100_top_a.mtrl"] = Mtrl("chara/common/texture/white.tex");
        game.Files[$"{root}/vfx/eff/ve0002.avfx"] = Encoding.ASCII.GetBytes("glow");
        game.Files["chara/common/texture/white.tex"] = [1];

        var plan = new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1), ConversionOutputMode.InPlace));
        Assert.Unblocked(plan);
        var keys = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
        foreach (var path in new[] { "material/v0001/mt_c0201e0300_top_a.mtrl", "material/v0002/mt_c0201e0300_top_a.mtrl", "vfx/eff/ve0002.avfx" })
            Assert.True(keys.Contains("chara/equipment/e0300/" + path), $"{path} is there for the target: {string.Join(", ", keys)}");
        Assert.Equal(new ImcEntry(1, 0, 63, 7, 2, 0), ImcEntry.FromJson(plan.Result.Groups.Single().Node["DefaultEntry"])!.Value);
        Assert.Equal(new[] { 2, 2 }, plan.Result.Default.Manipulations!.OfType<JsonObject>().Where(m => Json.StringEquals(m["Type"], "Imc"))
            .Select(m => Json.GetInt(m["Manipulation"]!["Entry"]!["MaterialId"], 0)).ToArray());
    }

    /// <summary>
    /// Verification takes the target's material folder from where Penumbra does: an IMC group's
    /// before Default's, and an option's or another group's by priority, then position. A group
    /// that can be switched off leaves what it covers in use too.
    /// </summary>
    private static void VerifyReadsImcGroups()
    {
        const string root = "chara/equipment/e0300";
        static string Imc(int variant, int folder) => $$$"""
            {"Type":"Imc","Manipulation":{"Entry":{"MaterialId":{{{folder}}},"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0},
             "PrimaryId":300,"SecondaryId":0,"Variant":{{{variant}}},"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"}}
            """;
        const string model = $"\"{root}/model/c0201e0300_top.mdl\":\"top.mdl\"";
        const string off = """{"Name":"Off","IsDisableSubMod":true}""";
        string Option(string priority) => $$$"""
            {"Type":"Multi","Name":"Top"{{{priority}}},"Options":[{"Name":"On","Files":{{{{model}}}},"Manipulations":[{{{Imc(1, 1)}}},{{{Imc(2, 1)}}}]}]}
            """;
        // Default converts both variants to folder 1, the only one with a material; the game has 2 and 3.
        var whole = PartToggles(300, 5, onlyAttributes: false);
        foreach (var (name, inDefault, groups, missing) in new[]
                 {
                     ("no group", true, "", Array.Empty<int>()),
                     ("attributes only", true, PartToggles(300, 1), [2, 3]),
                     ("a whole entry", true, whole, [5]),
                     ("a whole entry in the right folder", true, PartToggles(300, 1, onlyAttributes: false), []),
                     ("another item's group", true, PartToggles(301, 5, onlyAttributes: false), []),
                     ("a group before the option", false, $"{whole},{Option("")}", []),
                     ("a group after the option", false, $"{Option("")},{whole}", [5]),
                     ("a group after an option of higher priority", false, $"{Option(",\"Priority\":1")},{whole}", []),
                 })
        {
            Assert.Equal(missing, Missing(inDefault, groups, 1));
        }
        // Switched off, the group leaves Default's folder in use.
        Assert.Equal(new[] { 1 }, Missing(true, PartToggles(300, 5, onlyAttributes: false, extraOption: off), 5));
        Assert.Equal(Array.Empty<int>(), Missing(true, whole, 5));

        int[] Missing(bool inDefault, string groups, int shipped)
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Converted","DefaultData":{"Files":{{{{(inDefault ? model + "," : "")}}}
                  "{{{root}}}/material/v{{{shipped:D4}}}/mt_c0201e0300_top_a.mtrl":"top.mtrl"},
                  "Manipulations":[{{{Imc(1, 1)}}},{{{Imc(2, 1)}}}]},
                 "Groups":[{{{groups}}}]}
                """);
            mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0300_top_a.mtrl"));
            mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));
            var game = StandardGame();
            game.Files["chara/common/texture/white.tex"] = [1];
            var issues = GearConversionVerifier.Verify(mod.Path, new GearItem(GearSlot.Body, 300, 1), null, game);
            return Enumerable.Range(1, 9).Where(f => issues.Any(i => i.IsError && i.Message.Contains($"/v{f:D4}/"))).ToArray();
        }
    }

    /// <summary>
    /// Of groups with the same priority the later one wins. A colour option after the item's IMC
    /// group decides the original's look, so it decides the converted item's as well, although the
    /// copy of the group comes last. With one on each side no place is right, which is pointed out.
    /// </summary>
    private static void ImcGroupCopyKeepsItsPlace()
    {
        const string model = "\"chara/equipment/e0100/model/c0201e0100_top.mdl\":\"top.mdl\"";
        var parts = PartToggles(100, 1, onlyAttributes: false);
        static string Colour(string name) => $$"""
            {"Type":"Single","Name":"{{name}}","Options":[{"Name":"No {{name}}"},{"Name":"Red {{name}}","Manipulations":[{{BodyImc(5)}}]},{"Name":"Blue {{name}}","Manipulations":[{{BodyImc(6)}}]}]}
            """;
        foreach (var own in new[] { false, true })
        foreach (var (form, groups, places) in new[]
                 {
                     ("after", $"{parts},{Colour("A")}", true),
                     ("before", $"{Colour("A")},{parts}", true),
                     ("both", $"{Colour("A")},{parts},{Colour("B")}", false),
                 })
        {
            using var mod = LookMod(model, groups, "top.mdl");
            var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1),
                new GearItem(GearSlot.Body, 300, 1), ConversionOutputMode.AddToMod)
                { ConvertedOption = own ? new ConvertedOptionRequest("Target body", "Converted.") : null });
            Assert.Unblocked(plan);
            Assert.Equal(!places, plan.Diagnostics.Any(d => d.Code == "imc_group_order"));
            if (!places) continue;
            foreach (var colour in new[] { "No A", "Red A", "Blue A" })
            {
                bool IsOn(string name) => name == colour || !name.EndsWith(" A", StringComparison.Ordinal);
                var (source, target) = (Look(plan.Result, 100, IsOn)!.Value, Look(plan.Result, 300, IsOn)!.Value);
                Assert.True(source.MaterialId == target.MaterialId && source.AttributeMask == target.AttributeMask,
                    $"{form}, own option {own}, {colour}: the original shows {source}, the converted item {target}");
            }
        }
    }

    /// <summary>
    /// The IMC entry Penumbra gives variant 1 of body <paramref name="set"/>, null when the mod sets none: its groups by falling
    /// priority, of equal ones the later first, then Default. An option is on when <paramref name="isOn"/> says so of its name.
    /// </summary>
    private static ImcEntry? Look(PenumbraMod mod, int set, Func<string, bool> isOn)
    {
        var item = new GearItem(GearSlot.Body, (ushort)set, 1);
        var on = mod.Groups.SelectMany(g => g.Options).Where(o => isOn(Json.GetString(o["Name"])!)).ToList();
        bool Holds(JsonNode? condition) => condition == null || (Json.StringEquals(condition["Type"], "And")
            ? ((JsonArray)condition["Conditions"]!).All(Holds)
            : on.Exists(o => Json.GetString(o["Id"]) is { } id && Json.StringEquals(condition["Setting"], id)));
        ImcEntry? Entry(ModContainer container) => (container.Manipulations?.OfType<JsonObject>() ?? [])
            .Where(m => GearManipulations.IsImcFor(m, item, 1)).Select(m => ImcEntry.FromJson(m["Manipulation"]!["Entry"])).FirstOrDefault();

        foreach (var group in mod.Groups.AsEnumerable().Reverse().OrderByDescending(g => Json.GetInt(g.Node["Priority"], 0)))
        {
            if (!Holds(group.Node["Condition"])) continue;
            if (!group.IsImc)
            {
                if (group.Containers.Where(c => on.Contains(c.Node)).Select(Entry).FirstOrDefault(e => e != null) is { } chosen) return chosen;
            }
            else if (GearManipulations.ImcGroupMatches(group.Node, item, 1) &&
                     !group.Options.Any(o => on.Contains(o) && Json.TryGetBool(o["IsDisableSubMod"], out var disable) && disable))
                return GearManipulations.ImcGroupEntry(group.Node, null);
        }
        return Entry(mod.Default);
    }

    /// <summary>
    /// An IMC group of body <paramref name="set"/> for every variant, mask 63, one option switching
    /// part a. With <paramref name="onlyAttributes"/> Penumbra ignores its own <paramref name="folder"/>.
    /// </summary>
    private static string PartToggles(int set, int folder, bool onlyAttributes = true, string? extraOption = null) => $$$"""
        {"Type":"Imc","Name":"Parts","AllVariants":true,"OnlyAttributes":{{{(onlyAttributes ? "true" : "false")}}},
         "Identifier":{"PrimaryId":{{{set}}},"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"},
         "DefaultEntry":{"MaterialId":{{{folder}}},"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":63,"SoundId":0},
         "Options":[{"Name":"Bow","AttributeMask":1}{{{(extraOption == null ? "" : "," + extraOption)}}}]}
        """;
}
