using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;

/// <summary>End-to-end tests of the game-path based gear conversion on synthetic mods.</summary>
internal static partial class GearConversionTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Penumbra v4 meta round trip keeps unknown data", MetaV4RoundTrip),
        ("Pre-1.7 mods are rejected with a readable message", OutdatedFormatRejected),
        ("Backup retention expires by age and count, never a revertable one", BackupRetentionRules),
        ("Race codes are described by name", RaceNaming),
        ("Game metadata parsers (IMC, EQDP, EQP)", MetadataParsers),
        ("MDL v5 same-length material rewrite", MdlV5Rewrite),
        ("v4 new mod: cross-slot conversion with vanilla dependencies", NewModCrossSlotV4),
        ("In place: shared resources are kept, exclusive ones move", InPlaceSameSlot),
        ("In place: a texture named for no slot moves, one named for another slot stays", InPlaceUntaggedTextureMoves),
        ("In place: a material another slot's game model loads stays, with its textures", InPlaceSharedMaterialKeepsTextures),
        ("Add to mod: the original keeps working beside the converted item", AddToModKeepsSource),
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
        ("The converted item's IMC groups still tell the options of its model apart", OwnOptionKeepsTheStylesApart),
        ("A new mod keeps what a swapped game file loads, not the mod's file there", KeepsWhatASwapLoads),
        ("Two conversions merge into one mod", MergeTwoConversions),
        ("A run answers for every file it read and lets go of what it wrote", MergedPlanInputsAndContents),
        ("A conversion that overlaps another is rejected and rolled back", MergeRejectsOverlap),
        ("A run keeps every conversion's metadata, IMC group and shared files", RunKeepsEveryConversion),
        ("Slots of one set converted together share a texture named for no item", RunSharesUntaggedTexture),
        ("Slots of one set converted together share a material named for no item", RunSharesUntaggedMaterial),
        ("Accessory to equipment conversion", AccessoryToEquipment),
        ("A body that becomes a necklace renames its part tags to the necklace's", BodyToNeckPartTags),
        ("An earring that becomes a top renames its part tags to the top's", AccessoryToGearPartTags),
        ("A part tag the model already has under its new name is merged, not doubled", PartTagMerge),
        ("Races with a model get an EQDP entry on a target without one", EqdpForRaceModels),
        ("Races that fell back to the mod's model keep doing so on the target", EqdpForFallbackRaces),
        ("Left ring retextures use the right ring's material name both ways", LeftRingMaterials),
        ("Item the mod does not change is rejected", EmptyPlanWithoutModContent),
        ("v4 in place: IMC group, swaps, missing files", InPlaceV4ImcGroupAndSwaps),
        ("In place refuses to overwrite existing target paths", InPlaceTargetConflict),
        ("Customization detection skips roots that only hold borrowed textures", CustomizationBorrowedTextures),
        ("Customization detection skips a shared material root a model loads", CustomizationSharedMaterialRoot),
        ("A new mod of only a converted hair keeps its redirects, metadata and files", CustomizationKeepOnly),
        ("A model keeps its own material, not another item's of the same name", KeepsTheModelsOwnMaterial),
        ("Gear detection skips a set only another item's model loads", GearBorrowedItems),
        ("Malformed paths and files are refused with an InvalidDataException", MalformedInputIsRefused),
        ("A binary path rewrite changes whole strings, whatever their casing", BinaryRewriteWholeStrings),
        ("Skin textures are a root of their own and fan out to other races", SkinTextureRoots),
        ("Cross-slot new mod: output models list and mesh-group removal", CrossSlotMeshRemoval),
        ("A run leaves body parts out the way each of its conversions would alone", RunMeshDefaults),
        ("Mesh groups list only the models the conversion made", MeshGroupsListOnlyConvertedModels),
        ("A version 5 model still converts to an accessory", AccessoryFromV5Model),
        ("A longer material name checks the LOD's edge geometry, not its polygon count", EdgeGeometryGuard),
        ("An option's own material folder comes along for the target", OptionMaterialFolders),
        ("A model only an option ships is checked in that option's material folder", OptionModelUsesOptionFolder),
        ("A model file two options share is checked in the folder each of them gives it", SharedModelNeedsEveryOptionsFolder),
        ("An IMC group that only sets attributes takes the source's look to the target", ImcGroupTakesTheSourceLook),
        ("What an IMC group shows instead of Default's IMC entry comes along", ImcGroupLookBesideDefaultEntry),
        ("Verification reads the material folders IMC groups give the target", VerifyReadsImcGroups),
        ("Verification follows a swap to the game's file", VerifyFollowsSwaps),
        ("A swapped material loads the game's file, whatever the mod has there", SwapLoadsTheGamesFile),
        ("A texture the material loads by its -- name comes along under that name", FlaggedTextureComesAlong),
        ("Two materials that come to one target path are refused in every mode", TwoSourcesForOneTarget),
        ("The converted item's IMC group stays below the options that won over the original's", ImcGroupCopyKeepsItsPlace),
        ("The converted item's own option holds the textures its model's option had", OwnOptionHoldsReusedFiles),
        ("VFX options of an item that only an option gives a VFX come along, renamed for an accessory", OptionVfxComesAlong),
        ("Extra skeletons and decals the item's metadata loads come along into a new mod", MetadataLoadedFilesComeAlong),
        .. RaceTests,
    ];

    /// <summary>
    /// The Parts window edits what the conversion wrote. Another item the mod has under the
    /// target's set (its top, beside the gloves the body converts into) is not part of that.
    /// </summary>
    private static void MeshGroupsListOnlyConvertedModels()
    {
        using var mod = new TempDir();
        const string top = "chara/equipment/e0100/model/c0201e0100_top.mdl";
        const string topMtrl = "chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl";
        const string topTex = "chara/equipment/e0100/texture/v01_c0201e0100_top_d.tex";
        const string theirs = "chara/equipment/e0300/model/c0201e0300_top.mdl";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Two sets","DefaultData":{"Files":{
              "{{{top}}}":"m\\top.mdl","{{{topMtrl}}}":"m\\a.mtrl","{{{topTex}}}":"m\\d.tex","{{{theirs}}}":"m\\other.mdl"} } }
            """);
        mod.File("m/top.mdl", TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl", "/mt_c0201b0001_a.mtrl"]));
        mod.File("m/a.mtrl", Mtrl(topTex));
        mod.File("m/d.tex", [1]);
        mod.File("m/other.mdl", TestAssets.CreateMultiMeshMdl(["/mt_c0201e0300_top_a.mtrl", "/mt_c0201b0001_a.mtrl"]));

        var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Hands, 300, 1), ConversionOutputMode.InPlace));
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "chara/equipment/e0300/model/c0201e0300_glv.mdl" },
            GearOutputModels.Collect(plan, mod.Path).SelectMany(m => m.GamePaths).ToArray());
    }

    /// <summary>
    /// A version 5 model cannot be taken apart, but it can still become an accessory: its
    /// references are rewritten as usual, and a body material it lists is reported.
    /// </summary>
    private static void AccessoryFromV5Model()
    {
        using var mod = new TempDir();
        mod.Json("meta.json", """
            {"FileVersion":4,"Name":"Old","DefaultData":{"Files":{"chara/equipment/e0100/model/c0201e0100_top.mdl":"top.mdl"} } }
            """);
        var model = TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl", "/mt_c0201b0001_a.mtrl"]);
        BinaryPrimitives.WriteUInt32LittleEndian(model, MdlFile.Version5);
        mod.File("top.mdl", model);

        var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Neck, 20, 1), ConversionOutputMode.NewMod));
        Assert.True(plan.Diagnostics.All(d => d.Code != "rewrite_failed"), string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "accessory_skin_material" && d.Message.Contains("version 5")),
            string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
    }

    /// <summary>A LOD's edge geometry sits at +28; +36 is its polygon count, which a longer name does not affect.</summary>
    private static void EdgeGeometryGuard()
    {
        var model = TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl");
        var lod = MdlFile.Read(model).Lods[0];
        var buffers = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(buffers, lod.VertexDataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buffers.AsSpan(4), lod.IndexDataOffset);
        var lodStart = model.AsSpan(0x44).IndexOf(buffers) + 0x44 - 52;
        Assert.True(lodStart > 0x44, "the LOD table is found by its buffer offsets");
        var longer = new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201e0300_top_glv_a.mtrl" };

        BinaryPrimitives.WriteUInt32LittleEndian(model.AsSpan(lodStart + 36), 1234);
        Assert.Equal("/mt_c0201e0300_top_glv_a.mtrl",
            ResourceReferences.ReadMdlMaterials(ResourceReferences.RewriteMdlStrings(model, longer)).Single());
        BinaryPrimitives.WriteUInt32LittleEndian(model.AsSpan(lodStart + 28), 16);
        Assert.Throws<InvalidDataException>(() => ResourceReferences.RewriteMdlStrings(model, longer));
    }

    /// <summary>
    /// An option that switches the source variant to another material folder is retargeted with
    /// it, so the target needs that folder as well: the game's materials are copied for it.
    /// </summary>
    private static void OptionMaterialFolders()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Colours",
             "DefaultData":{"Files":{
               "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
               "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl"} },
             "Groups":[{"Name":"Colour","Type":"Single","Options":[
               {"Name":"Default"},
               {"Name":"Dark","Manipulations":[{"Type":"Imc","Manipulation":{
                 "Entry":{"MaterialId":2,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0},
                 "PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"}}]}]}]}
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl($"{root}/texture/v01_c0201e0100_top_d.tex"));
        var game = StandardGame();
        game.Files[$"{root}/texture/v01_c0201e0100_top_d.tex"] = [4];
        game.Files[$"{root}/material/v0002/mt_c0201e0100_top_a.mtrl"] = Mtrl($"{root}/texture/v02_c0201e0100_top_d.tex");
        game.Files[$"{root}/texture/v02_c0201e0100_top_d.tex"] = [5];

        var plan = new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1), ConversionOutputMode.NewMod));
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        var keys = plan.Result.Containers.SelectMany(c => c.FileEntries()).Select(e => GamePath.Normalize(e.Key)).ToHashSet();
        Assert.True(keys.Contains("chara/equipment/e0300/material/v0002/mt_c0201e0300_top_a.mtrl"),
            $"the Dark option's folder is there for the target: {string.Join(", ", keys)}");
    }

    /// <summary>
    /// A model only an option ships, where that same option points the item at a material folder
    /// of its own, is never shown with the item's default folder, so no material is missing there
    /// (GitHub issue 2: stockings worn as feet, loading the top's material from v0003). The same
    /// model in Default is shown with the default folder whenever the option is off.
    /// </summary>
    private static void OptionModelUsesOptionFolder()
    {
        const string root = "chara/equipment/e0100";
        foreach (var inOption in new[] { true, false })
        {
            using var mod = new TempDir();
            var model = $"\"{root}/model/c0201e0100_sho.mdl\":\"sho.mdl\"";
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Stockings",
                 "DefaultData":{"Files":{{{{(inOption ? "" : model + ",")}}}
                   "{{{root}}}/material/v0003/mt_c0201e0100_top_a.mtrl":"top.mtrl"} },
                 "Groups":[{"Name":"Other pieces","Type":"Multi","Options":[
                   {"Name":"Stockings","Files":{{{{(inOption ? model : "")}}}},"Manipulations":[{"Type":"Imc","Manipulation":{
                     "Entry":{"MaterialId":3,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0},
                     "PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Feet","BodySlot":"Unknown"}}]}]}]}
                """);
            mod.File("sho.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
            mod.File("top.mtrl", Mtrl($"{root}/texture/v01_c0201e0100_top_d.tex"));

            var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, new GearConversionRequest(
                new GearItem(GearSlot.Feet, 100, 1), new GearItem(GearSlot.Feet, 300, 1), ConversionOutputMode.NewMod));
            var listed = string.Join("; ", plan.Diagnostics.Select(d => d.Message));
            Assert.True(!plan.HasBlockers, listed);
            Assert.True(plan.Diagnostics.Any(d => d.Code == "missing_material") != inOption,
                $"{(inOption ? "in the option" : "in Default")}: {listed}");
            var keys = plan.Result.Containers.SelectMany(c => c.FileEntries()).Select(e => GamePath.Normalize(e.Key)).ToHashSet();
            Assert.True(keys.Contains("chara/equipment/e0300/material/v0003/mt_c0201e0300_top_sho_a.mtrl"),
                $"the option's folder is there for the target: {string.Join(", ", keys)}");
        }
    }

    /// <summary>
    /// Two options ship the very same model file, and only one also switches the material folder.
    /// With the other one chosen the item uses its default folder, whose game material the target
    /// needs, whichever option comes first.
    /// </summary>
    private static void SharedModelNeedsEveryOptionsFolder()
    {
        const string root = "chara/equipment/e0100";
        const string red = $$$"""
            {"Name":"Red","Files":{"{{{root}}}/model/c0201e0100_top.mdl":"top.mdl","{{{root}}}/material/v0003/mt_c0201e0100_top_a.mtrl":"red.mtrl"},
             "Manipulations":[{"Type":"Imc","Manipulation":{
               "Entry":{"MaterialId":3,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0},
               "PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"}}]}
            """;
        const string original = $$$"""{"Name":"Original colour","Files":{"{{{root}}}/model/c0201e0100_top.mdl":"top.mdl"}}""";
        foreach (var options in new[] { $"{red},{original}", $"{original},{red}" })
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Colours","Groups":[{"Name":"Colour","Type":"Single","Options":[{{{options}}}]}]}
                """);
            mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
            mod.File("red.mtrl", Mtrl("chara/common/texture/white.tex"));
            var game = StandardGame();
            game.Files[$"{root}/material/v0001/mt_c0201e0100_top_a.mtrl"] = Mtrl("chara/common/texture/white.tex");
            game.Files["chara/common/texture/white.tex"] = [1];

            var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1),
                ConversionOutputMode.NewMod);
            var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
            Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
            var keys = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
            Assert.True(keys.Contains("chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl"),
                $"the original colour's material is copied from the game: {string.Join(", ", keys)}");
            using var output = new TempDir(create: false);
            GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Colours");
            var issues = GearConversionVerifier.Verify(output.Path, request.Target, request.Source, game);
            Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
        }
    }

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
            Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));

            var group = plan.Result.Groups.Single(g => Json.GetInt(g.Node["Identifier"]?["PrimaryId"], 0) == 300).Node;
            Assert.True(!(Json.TryGetBool(group["OnlyAttributes"], out var only) && only), $"{mode}: the group sets the whole entry");
            Assert.Equal(new ImcEntry(1, 4, 63, 7, 2, 0), ImcEntry.FromJson(group["DefaultEntry"])!.Value);
            Assert.True(Json.TryGetBool(group["AllVariants"], out var all) && all, $"{mode}: it covers both of the target's variants");
            Assert.Equal(1, Json.GetInt(group["Options"]![0]!["AttributeMask"], 0));
            if (mode == ConversionOutputMode.AddToMod)
                Assert.Equal(source, PenumbraMod.Serialize(plan.Result.Groups[0].Node));

            using var output = new TempDir(create: false);
            if (mode.IsNewMod()) GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Toggles");
            else GearConversionExecutor.ApplyInPlace(plan, mod.Path);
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
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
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

    /// <summary>A swapped material is checked the way the game loads it: its own file at the swap's target, not the mod's there.</summary>
    private static void VerifyFollowsSwaps()
    {
        using var mod = new TempDir();
        mod.Json("meta.json", """
            {"FileVersion":4,"Name":"Swapped","DefaultData":{
              "Files":{"chara/equipment/e0300/model/c0201e0300_top.mdl":"top.mdl","chara/common/umc/swap_a.mtrl":"swap.mtrl"},
              "FileSwaps":{"chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl":"chara/common/umc/swap_a.mtrl"} } }
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0300_top_a.mtrl"));
        mod.File("swap.mtrl", Mtrl("chara/common/umc/nowhere_d.tex"));

        var game = new FakeGame();
        game.Files["chara/common/umc/swap_a.mtrl"] = Mtrl("chara/common/umc/missing_d.tex");
        var issues = GearConversionVerifier.Verify(mod.Path, new GearItem(GearSlot.Body, 300, 1), null, game);
        Assert.True(issues.Count == 1 && issues[0].IsError && issues[0].Message.Contains("chara/common/umc/missing_d.tex"),
            string.Join("; ", issues.Select(i => i.Message)));
        // The game has nothing there, so neither has the swap.
        Assert.True(GearConversionVerifier.Verify(mod.Path, new GearItem(GearSlot.Body, 300, 1), null, new FakeGame())
            .Any(i => i.IsError && i.Message.Contains("mt_c0201e0300_top_a.mtrl")), "a swap to a file the game does not have is reported");
    }

    /// <summary>
    /// The top's material is swapped to another item's. The swap loads the game's file, which names
    /// the top's textures: the target gets a converted copy of that, not of the mod's own file for
    /// the other item. A swap to one of the top's own paths goes on loading the game's file there.
    /// </summary>
    private static void SwapLoadsTheGamesFile()
    {
        const string root = "chara/equipment/e0100";
        const string target = "chara/equipment/e0300";
        const string other = "chara/equipment/e0200/material/v0001/mt_c0201e0200_top_a.mtrl";
        const string diffuse = $"{root}/texture/v01_c0201e0100_top_d.tex";
        const string normal = $"{root}/texture/v01_c0201e0100_top_n.tex";
        foreach (var mode in new[] { ConversionOutputMode.NewMod, ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Swapped","DefaultData":{
                  "Files":{"{{{root}}}/model/c0201e0100_top.mdl":"top.mdl","{{{diffuse}}}":"d.tex","{{{other}}}":"other.mtrl"},
                  "FileSwaps":{"{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"{{{other}}}","{{{normal}}}":"{{{diffuse}}}"} } }
                """);
            mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
            mod.File("d.tex", [1]);
            mod.File("other.mtrl", Mtrl("chara/common/umc/nowhere_d.tex"));
            var game = StandardGame();
            game.Files[other] = Mtrl(diffuse, normal);
            game.Files[diffuse] = [2];

            var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1), mode);
            var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
            Assert.True(!plan.HasBlockers, $"{mode}: " + string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
            using var output = new TempDir(create: false);
            if (mode.IsNewMod()) GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Swapped");
            else GearConversionExecutor.ApplyInPlace(plan, mod.Path);
            var written = mode.IsNewMod() ? output.Path : mod.Path;

            var result = PenumbraMod.Load(written).Default;
            var files = result.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
            var swaps = result.SwapEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Target);
            var material = $"{target}/material/v0001/mt_c0201e0300_top_a.mtrl";
            Assert.True(files.ContainsKey(material) && !swaps.ContainsKey(material), $"{mode}: a converted copy: {string.Join(", ", files.Keys)}");
            Assert.Equal(new[] { $"{target}/texture/v01_c0201e0300_top_d.tex", $"{target}/texture/v01_c0201e0300_top_n.tex" },
                MtrlFile.ReadTexturePaths(File.ReadAllBytes(Path.Combine(written, GamePath.ToLocal(files[material])))).ToArray());
            Assert.Equal(diffuse, swaps[$"{target}/texture/v01_c0201e0300_top_n.tex"]);
            Assert.Equal(!mode.IsNewMod(), files.ContainsKey(other));
            Assert.Equal(mode.KeepsSource(), swaps.ContainsKey(normal));
            var issues = GearConversionVerifier.Verify(written, request.Target, null, game);
            Assert.True(issues.Count == 0, $"{mode}: " + string.Join("; ", issues.Select(i => i.Message)));
        }
    }

    /// <summary>
    /// A material flags a texture to load the file with "--" before its name, which is the path the
    /// mod redirects. That path is converted, and the material goes on asking for it by the flag.
    /// </summary>
    private static void FlaggedTextureComesAlong()
    {
        const string root = "chara/equipment/e0100";
        const string converted = "chara/equipment/e0300/texture/--v01_c0201e0300_top_d.tex";
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.NewMod })
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Flagged","DefaultData":{"Files":{
                  "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl","{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl",
                  "{{{root}}}/texture/--v01_c0201e0100_top_d.tex":"d.tex"} } }
                """);
            mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
            var material = Mtrl($"{root}/texture/v01_c0201e0100_top_d.tex");
            BinaryPrimitives.WriteUInt16LittleEndian(material.AsSpan(18), 0x8000);
            mod.File("top.mtrl", material);
            mod.File("d.tex", [1]);

            var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, new GearConversionRequest(
                new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1), mode));
            Assert.True(!plan.HasBlockers, $"{mode}: " + string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
            var keys = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
            Assert.True(keys.Contains(converted), $"{mode}: {string.Join(", ", keys)}");
            Assert.True(!keys.Contains($"{root}/texture/--v01_c0201e0100_top_d.tex"), $"{mode}: the source's path is gone");
            var written = plan.Files.Single(f => f.Content != null && f.Destination.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)).Content!;
            Assert.Equal(new[] { converted }, MtrlFile.ReadTexturePaths(written).ToArray());
            Assert.Equal((ushort)0x8000, BinaryPrimitives.ReadUInt16LittleEndian(written.AsSpan(18)));
        }
    }

    /// <summary>
    /// A top that loads a material named for legs beside its own becomes the set's legs, where both
    /// have the same name. One would replace the other, unless they are the same file anyway.
    /// </summary>
    private static void TwoSourcesForOneTarget()
    {
        const string root = "chara/equipment/e0100";
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        foreach (var same in new[] { false, true })
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Two","DefaultData":{"Files":{
                  "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl","{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl",
                  "{{{root}}}/material/v0001/mt_c0201e0100_dwn_a.mtrl":"{{{(same ? "top.mtrl" : "dwn.mtrl")}}}"} } }
                """);
            mod.File("top.mdl", TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl", "/mt_c0201e0100_dwn_a.mtrl"]));
            mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));
            mod.File("dwn.mtrl", Mtrl("chara/common/texture/black.tex"));
            var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, new GearConversionRequest(
                new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Legs, 100, 1), mode));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "target_conflict" && d.IsBlocker) == !same,
                $"{mode}, same file {same}: " + string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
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
            Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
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
    /// Issue #3: a head whose own option switches on VFX 1, with the effect's colours in a group of
    /// their own. No file references the effect, only the option's IMC entry, so a new mod of just
    /// the converted item used to leave the colour group behind. As earrings, the effect is the
    /// accessory's va0001 file, which is the one the game loads for them.
    /// </summary>
    private static void OptionVfxComesAlong()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0306";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Crown",
             "Groups":[
              {"Type":"Multi","Id":"{{{G1}}}","Name":"Horns","Options":[{"Id":"{{{O1}}}","Name":"Ultima Horns",
               "Files":{
                "{{{root}}}/model/c0101e0306_met.mdl":"horns\\met.mdl",
                "{{{root}}}/material/v0001/mt_c0101e0306_met_b.mtrl":"horns\\met.mtrl"},
               "Manipulations":[{"Type":"Imc","Manipulation":{"ObjectType":"Equipment","PrimaryId":306,"Variant":1,"EquipSlot":"Head",
                "Entry":{"MaterialId":1,"DecalId":0,"VfxId":1,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0} } } ]} ]},
              {"Type":"Single","Id":"{{{G2}}}","Name":"VFX","Options":[
               {"Name":"Disabled"},
               {"Name":"White","Files":{"{{{root}}}/vfx/eff/ve0001.avfx":"vfx\\white\\ve0001.avfx","sound/crown/hum.scd":"vfx\\white\\hum.scd"}},
               {"Name":"Blue","Files":{"{{{root}}}/vfx/eff/ve0001.avfx":"vfx\\blue\\ve0001.avfx"}}]}]}
            """);
        mod.File("horns/met.mdl", TestAssets.CreateMdl(material: "/mt_c0101e0306_met_b.mtrl"));
        mod.File("horns/met.mtrl", Mtrl("chara/common/texture/white.tex"));
        mod.File("vfx/white/ve0001.avfx", Encoding.ASCII.GetBytes("white\0sound/crown/hum.scd\0"));
        mod.File("vfx/white/hum.scd", [7]);
        mod.File("vfx/blue/ve0001.avfx", Encoding.ASCII.GetBytes("blue"));
        var game = StandardGame();
        game.Files[$"{root}/e0306.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/accessory/a0053/a0053.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/common/texture/white.tex"] = [1];
        const string effect = "chara/accessory/a0053/vfx/eff/va0001.avfx";

        foreach (var mode in new[] { ConversionOutputMode.NewMod, ConversionOutputMode.InPlace })
        {
            var plan = new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(
                new GearItem(GearSlot.Head, 306, 1), new GearItem(GearSlot.Ears, 53, 1), mode));
            Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
            var colours = plan.Result.Groups.SingleOrDefault(g => g.Name == "VFX");
            Assert.True(colours != null, $"{mode}: the VFX group is kept");
            foreach (var colour in new[] { "White", "Blue" })
            {
                var keys = colours!.Containers.Single(c => c.Label.EndsWith(colour, StringComparison.Ordinal)).FileEntries()
                    .Select(e => GamePath.Normalize(e.Key)).ToArray();
                Assert.True(keys.Contains(effect), $"{mode}: {colour} redirects the earrings' effect: {string.Join(", ", keys)}");
            }
            var horns = plan.Result.Groups.Single(g => g.Name == "Horns").Containers.Single().Manipulations!.OfType<JsonObject>()
                .Single(m => Json.StringEquals(m["Type"], "Imc"))["Manipulation"]!;
            Assert.Equal("Accessory|Ears|53|1", $"{horns["ObjectType"]}|{horns["EquipSlot"]}|{horns["PrimaryId"]}|{horns["Entry"]!["VfxId"]}");

            if (!mode.IsNewMod()) continue;
            using var output = new TempDir(create: false);
            GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Crown Earrings");
            var written = PenumbraMod.Load(output.Path).Groups.Single(g => g.Name == "VFX").Containers
                .Single(c => c.Label.EndsWith("Blue", StringComparison.Ordinal)).FileEntries()
                .Single(e => GamePath.Normalize(e.Key) == effect).Local;
            Assert.Equal("blue", File.ReadAllText(Path.Combine(output.Path, GamePath.ToLocal(written))));
            // The white effect plays a sound the mod ships, which it needs as much as the effect itself.
            var white = plan.Result.Groups.Single(g => g.Name == "VFX").Containers
                .Single(c => c.Label.EndsWith("White", StringComparison.Ordinal));
            Assert.True(white.FileEntries().Any(e => GamePath.Normalize(e.Key) == "sound/crown/hum.scd"), "the effect's sound is kept");
        }
    }

    /// <summary>
    /// An EST entry names the extra skeleton a body loads, and an IMC entry its decal; the mod
    /// ships both, and no file references them. A new mod of only the converted body keeps them,
    /// but not another item's skeleton.
    /// </summary>
    private static void MetadataLoadedFilesComeAlong()
    {
        using var mod = new TempDir();
        const string skeleton = "chara/human/c0201/skeleton/top/t9141/skl_c0201t9141.sklb";
        const string physics = "chara/human/c0201/skeleton/top/t9141/phy_c0201t9141.phyb";
        const string unrelated = "chara/human/c0201/skeleton/top/t0555/skl_c0201t0555.sklb";
        const string decal = "chara/common/texture/decal_equip/-decal_003.tex";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Physics top","DefaultData":{
              "Files":{
               "chara/equipment/e0100/model/c0201e0100_top.mdl":"top.mdl",
               "chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl",
               "{{{skeleton}}}":"skel\\skl.sklb","{{{physics}}}":"skel\\phy.phyb","{{{unrelated}}}":"skel\\other.sklb",
               "{{{decal}}}":"decal.tex"},
              "Manipulations":[
               {"Type":"Est","Manipulation":{"Gender":"Female","Race":"Midlander","SetId":100,"Slot":"Body","Entry":9141}},
               {"Type":"Imc","Manipulation":{"ObjectType":"Equipment","PrimaryId":100,"Variant":1,"EquipSlot":"Body",
                "Entry":{"MaterialId":1,"DecalId":3,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0} } } ]} }
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));
        mod.File("skel/skl.sklb", [1]);
        mod.File("skel/phy.phyb", [2]);
        mod.File("skel/other.sklb", [3]);
        mod.File("decal.tex", [4]);
        var game = StandardGame();
        game.Files["chara/common/texture/white.tex"] = [1];

        var plan = new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1), ConversionOutputMode.NewMod));
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        var keys = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
        Assert.True(keys.Contains(skeleton) && keys.Contains(physics), $"the extra skeleton is kept: {string.Join(", ", keys)}");
        Assert.True(keys.Contains(decal), $"the decal is kept: {string.Join(", ", keys)}");
        Assert.True(!keys.Contains(unrelated), "another item's skeleton is left out");
        var est = plan.Result.Default.Manipulations!.OfType<JsonObject>().Single(m => Json.StringEquals(m["Type"], "Est"))["Manipulation"]!;
        Assert.Equal("300|9141", $"{est["SetId"]}|{est["Entry"]}");
    }

    private static void CrossSlotMeshRemoval()
    {
        using var mod = new TempDir();
        const string top = "chara/equipment/e0100/model/c0201e0100_top.mdl";
        const string topMtrl = "chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl";
        const string topTex = "chara/equipment/e0100/texture/v01_c0201e0100_top_d.tex";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Top","Author":"me",
             "DefaultData":{"Files":{"{{{top}}}":"m\\top.mdl","{{{topMtrl}}}":"m\\a.mtrl","{{{topTex}}}":"m\\d.tex"} } }
            """);
        mod.File("m/top.mdl", TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl", "/mt_c0201b0001_a.mtrl"]));
        mod.File("m/a.mtrl", Mtrl(topTex));
        mod.File("m/d.tex", [1]);

        var game = StandardGame();
        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Hands, 300, 1),
            ConversionOutputMode.NewMod);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));

        var models = GearOutputModels.Collect(plan, mod.Path);
        var converted = models.Single(m => m.GamePaths.Contains("chara/equipment/e0300/model/c0201e0300_glv.mdl"));
        Assert.True(converted.Editable, converted.EditError ?? "not editable");
        Assert.Equal(2, converted.Groups.Count);
        Assert.Equal("/mt_c0201e0300_glv_a.mtrl", converted.Groups[0].Material);
        Assert.True(converted.Groups[1].IsSkin);
        Assert.True(converted.SourceFile?.EndsWith("top.mdl", StringComparison.OrdinalIgnoreCase) == true,
            "The model knows the mod file it came from, for the preview on a character.");
        Assert.Equal(top, converted.SourceGamePaths.Single());
        Assert.Equal((ushort?)201, converted.GenderRace);
        Assert.True(models.All(m => m.GenderRace != 101), "no vanilla model is added for a race the mod does not cover");

        using var output = new TempDir(create: false);
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Converted");
        GearOutputModels.ApplyRemovals(output.Path,
            new Dictionary<string, MeshRemoval> { [converted.Local] = new([1], converted.Groups.Count) });

        var written = MdlFile.Read(File.ReadAllBytes(Path.Combine(output.Path, converted.Local)));
        Assert.Equal(1, written.Meshes.Length);
        Assert.Equal("/mt_c0201e0300_glv_a.mtrl", written.Materials[written.Meshes[0].MaterialIndex]);
        // The removed part's skin material goes too: the game would still try to load it.
        Assert.Equal(1, written.Materials.Length);
        var issues = GearConversionVerifier.Verify(output.Path, request.Target, request.Source, game);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
        // The source mod is untouched.
        Assert.Equal(2, MdlFile.Read(File.ReadAllBytes(Path.Combine(mod.Path, "m", "top.mdl"))).Meshes.Length);
    }

    /// <summary>
    /// A model that changes slots starts without the old slot's body parts, and one that becomes
    /// an accessory can never keep a body material. A run ships the models of all its conversions,
    /// and each must follow its own conversion exactly as it would planned on its own.
    /// </summary>
    private static void RunMeshDefaults()
    {
        using var mod = new TempDir();
        const string topTex = "chara/equipment/e0100/texture/v01_c0201e0100_top_d.tex";
        const string dwnTex = "chara/equipment/e0200/texture/v01_c0201e0200_dwn_d.tex";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Two",
             "DefaultData":{"Files":{
               "chara/equipment/e0100/model/c0201e0100_top.mdl":"top.mdl",
               "chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl",
               "{{{topTex}}}":"top.tex",
               "chara/equipment/e0200/model/c0201e0200_dwn.mdl":"dwn.mdl",
               "chara/equipment/e0200/material/v0001/mt_c0201e0200_dwn_a.mtrl":"dwn.mtrl",
               "{{{dwnTex}}}":"dwn.tex"} } }
            """);
        mod.File("top.mdl", TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl", "/mt_c0201b0001_a.mtrl"]));
        mod.File("top.mtrl", Mtrl(topTex));
        mod.File("top.tex", [1]);
        mod.File("dwn.mdl", TestAssets.CreateMultiMeshMdl(["/mt_c0201e0200_dwn_a.mtrl", "/mt_c0201b0001_a.mtrl"]));
        mod.File("dwn.mtrl", Mtrl(dwnTex));
        mod.File("dwn.tex", [2]);

        var game = StandardGame();
        GearConversionRequest[] requests =
        [
            new(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Hands, 300, 1), ConversionOutputMode.NewMod),
            new(new GearItem(GearSlot.Legs, 200, 1), new GearItem(GearSlot.Neck, 20, 1), ConversionOutputMode.NewMod),
        ];

        var alone = requests.Select(request =>
        {
            var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
            Assert.True(!plan.HasBlockers, $"{request.Source}: " + string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
            return GearOutputModels.Collect(plan, mod.Path).Single();
        }).ToList();

        var context = new ModPlanContext(mod.Path, ConversionOutputMode.NewMod, shared: true);
        var merger  = new ModPlanMerger(context);
        var entries = requests.Select(request => merger.Add(request.Source.ToString(), [request.Source.Root, request.Target.Root],
            ctx => new GearConversionPlanner(game).Plan(ctx, request))).ToList();
        context.RunFinalizers();
        var merged = merger.Build();
        Assert.True(!merged.HasBlockers, string.Join("; ", merged.Diagnostics.Concat(entries.SelectMany(e => e.Diagnostics))
            .Select(d => d.Message)));
        var together = entries.Select(e => GearOutputModels.Collect((GearConversionPlan)e.Plan!, mod.Path).Single()).ToList();

        static string Rules(GearOutputModel model)
            => string.Join(",", model.Groups.Select(g => $"{(model.IsForcedOff(g.Index) ? "forced" : model.StartsOff(g.Index) ? "off" : "on")}"));

        for (var i = 0; i < requests.Length; i++)
        {
            Assert.Equal(requests[i], together[i].Conversion);
            Assert.Equal(Rules(alone[i]), Rules(together[i]));
        }

        // The body becoming gloves: its skin part starts off, and may be ticked back on.
        Assert.Equal("on,off", Rules(together[0]));
        // The legs becoming a necklace: an accessory cannot load a body material at all.
        Assert.Equal("on,forced", Rules(together[1]));

        // A body material on a group without vertices draws nothing, so it is not forced off.
        var empty = together[1] with { Groups = [.. together[1].Groups.Select(g => g.IsSkin ? g with { Vertices = 0 } : g)] };
        Assert.Equal("on,off", Rules(empty));
    }

    private static void CustomizationBorrowedTextures()
    {
        using var mod = new TempDir();
        const string borrowed = "chara/human/c0801/obj/face/f0001/texture/c0801f0001_fac_mask.tex";
        const string own = "chara/human/c0801/obj/face/f0002/texture/c0801f0002_fac_base.tex";
        const string retexture = "chara/human/c0801/obj/face/f0003/texture/c0801f0003_fac_base.tex";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Face","Author":"me",
             "DefaultData":{"Files":{
               "chara/human/c0801/obj/face/f0002/model/c0801f0002_fac.mdl":"m\\face.mdl",
               "chara/human/c0801/obj/face/f0002/material/mt_c0801f0002_fac_a.mtrl":"m\\fac_a.mtrl",
               "{{{own}}}":"m\\base.tex","{{{borrowed}}}":"m\\mask.tex","{{{retexture}}}":"m\\other.tex"} } }
            """);
        mod.File("m/face.mdl", TestAssets.CreateMdl(material: "/mt_c0801f0002_fac_a.mtrl"));
        mod.File("m/fac_a.mtrl", Mtrl(own, borrowed));
        foreach (var texture in new[] { "m/base.tex", "m/mask.tex", "m/other.tex" })
            mod.File(texture, Encoding.ASCII.GetBytes(texture));

        var roots = CustomizationDetection.FindRoots(PenumbraMod.Load(mod.Path), mod.Path);
        // Face 1 only supplies a texture face 2's material loads; face 3's texture is its own retexture.
        Assert.Equal("Face c0801 #2, Face c0801 #3",
            string.Join(", ", roots.Select(r => $"{r.Kind} c{r.GenderRace:D4} #{r.ModelId}")));
    }

    /// <summary>
    /// A model names its material without a folder. The redirect that is kept already is its own; another hair's of the same
    /// name is left out. With none of its own kept, any redirect with that name may be the one it loads.
    /// </summary>
    private static void KeepsTheModelsOwnMaterial()
    {
        const string model = "chara/human/c0201/obj/hair/h0005/model/c0201h0005_hir.mdl";
        const string own = "chara/human/c0201/obj/hair/h0005/material/v0001/mt_c0201h0001_hir_a.mtrl";
        const string other = "chara/human/c0201/obj/hair/h0103/material/v0001/mt_c0201h0001_hir_a.mtrl";
        foreach (var withOwn in new[] { true, false })
        {
            using var directory = new TempDir();
            directory.Json("meta.json", $$$"""
                {"FileVersion":4,"Name":"Hair","DefaultData":{"Files":{"{{{model}}}":"hair.mdl","{{{own}}}":"a.mtrl","{{{other}}}":"a.mtrl"} } }
                """);
            directory.File("hair.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0001_hir_a.mtrl"));
            directory.File("a.mtrl", [1]);
            CustomizationOutput.KeepOnly(directory.Path, withOwn ? [model, own] : [model], new CustomizationPathEndpoint(AssetKind.Hair, 201, 5));
            Assert.Equal(withOwn ? new[] { own, model } : [own, model, other], PenumbraMod.Load(directory.Path).Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order(StringComparer.Ordinal).ToArray());
        }
    }

    /// <summary>
    /// A hair converted in a copy of its mod, with the rest of the mod still in it: the new mod
    /// keeps the converted hair's paths in the options they are in, the source's textures its
    /// unchanged material still loads, its own extra skeleton (entry and files) and shape switch, and the files
    /// those paths load. Another hair, its metadata, a group holding only that, an IMC group and
    /// the files nothing loads any more go.
    /// </summary>
    private static void CustomizationKeepOnly()
    {
        using var mod = new TempDir();
        const string model = "chara/human/c1401/obj/hair/h0135/model/c1401h0135_hir.mdl";
        const string material = "chara/human/c0201/obj/hair/h0135/material/v0001/mt_c0201h0135_c1401_hir_b.mtrl";
        const string texture = "chara/human/c0201/obj/hair/h0135/texture/c0201h0135_hir_b_norm.tex";
        const string other = "chara/human/c1801/obj/hair/h0144/model/c1801h0144_hir.mdl";
        const string otherMaterial = "chara/human/c0201/obj/hair/h0144/material/v0001/mt_c0201h0144_hir_b.mtrl";
        const string shared = "chara/human/c0201/obj/hair/h0144/texture/c0201h0144_hir_b_norm.tex";
        // The extra skeleton the hair's EST entry names, and the one the other hair's names.
        const string skeleton = "chara/human/c1401/skeleton/hair/h0005/skl_c1401h0005.sklb";
        const string otherSkeleton = "chara/human/c1801/skeleton/hair/h0007/skl_c1801h0007.sklb";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Hairs","DefaultData":{
              "Files":{"{{{model}}}":"m/hair.mdl","{{{material}}}":"m/b.mtrl","{{{other}}}":"v/hair.mdl",
                       "{{{otherMaterial}}}":"m/b.mtrl","{{{skeleton}}}":"s/hair.sklb","{{{otherSkeleton}}}":"s/viera.sklb"},
              "FileSwaps":{"chara/human/c1801/obj/hair/h0144/texture/x.tex":"{{{texture}}}"},
              "Manipulations":[
                {"Type":"Est","Manipulation":{"Entry":5,"Gender":"Female","Race":"AuRa","SetId":135,"Slot":"Hair"}},
                {"Type":"Est","Manipulation":{"Entry":7,"Gender":"Female","Race":"Viera","SetId":144,"Slot":"Hair"}},
                {"Type":"Shp","Manipulation":{"Entry":true,"Slot":"Hair","Id":135,"Shape":"shp_a","GenderRaceCondition":1401}},
                {"Type":"Shp","Manipulation":{"Entry":true,"Slot":"Hair","Id":135,"Shape":"shp_b","GenderRaceCondition":1801}},
                {"Type":"Rsp","Manipulation":{"Entry":1.0,"SubRace":"Raen","Attribute":"BustMaxX"}}]},
             "Groups":[
               {"Name":"Colour","Type":"Single","Options":[
                 {"Name":"Dark","Files":{"{{{texture}}}":"t/dark.tex"}},
                 {"Name":"Viera only","Files":{"chara/human/c1801/obj/hair/h0144/texture/n.tex":"t/viera.tex"}}]},
               {"Name":"Highlights","Type":"Single","Options":[
                 {"Name":"Ombre","Files":{"{{{shared}}}":"t/ombre.tex"}},{"Name":"Roots","Files":{"{{{shared}}}":"t/roots.tex"}}]},
               {"Name":"Viera","Type":"Multi","Options":[
                 {"Name":"Ears","Files":{"chara/human/c1801/obj/zear/z0001/model/c1801z0001_zer.mdl":"v/ear.mdl"}}]},
               {"Name":"Variant","Type":"Imc","Identifier":{"PrimaryId":1,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Head","BodySlot":"Unknown"},
                "DefaultEntry":{"MaterialId":1},"Options":[{"Name":"On","AttributeMask":1}]}]}
            """);
        foreach (var file in new[] { "m/hair.mdl", "v/hair.mdl", "v/ear.mdl", "t/dark.tex", "t/viera.tex", "t/ombre.tex", "t/roots.tex", "readme.txt", "s/hair.sklb", "s/viera.sklb" })
            mod.File(file, Encoding.ASCII.GetBytes(file));
        mod.File("m/b.mtrl", Mtrl(shared));

        CustomizationOutput.KeepOnly(mod.Path, [model, material, texture], new CustomizationPathEndpoint(AssetKind.Hair, 1401, 135));

        var result = PenumbraMod.Load(mod.Path);
        Assert.Equal($"{model}, {material}, {skeleton}", string.Join(", ", result.Default.FileEntries().Select(e => e.Key)));
        Assert.True(result.Default.FileSwaps == null, "the other hair's swap is left out");
        Assert.Equal("Est|Shp", string.Join("|", result.Default.Manipulations!.OfType<JsonObject>().Select(m => Json.GetString(m["Type"]))));
        Assert.Equal("Colour, Highlights", string.Join(", ", result.Groups.Select(g => g.Name)));
        Assert.Equal($"{texture} | ", string.Join(" | ", result.Groups[0].Containers.Select(c => string.Join(",", c.FileEntries().Select(e => e.Key)))));
        var files = Directory.EnumerateFiles(mod.Path, "*", SearchOption.AllDirectories)
            .Select(f => System.IO.Path.GetRelativePath(mod.Path, f).Replace(System.IO.Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal);
        Assert.Equal("m/b.mtrl, m/hair.mdl, meta.json, s/hair.sklb, t/dark.tex, t/ombre.tex, t/roots.tex", string.Join(", ", files));
        Assert.True(!Directory.Exists(System.IO.Path.Combine(mod.Path, "v")), "an emptied folder is removed");
    }

    private static void BinaryRewriteWholeStrings()
    {
        // The same path in another casing is the same path to the game; the tail of a longer string is not it.
        var input = Encoding.ASCII.GetBytes("chara/a/x.tex CHARA/A/X.TEX zchara/a/x.tex ");
        var output = BinaryPathRewriter.Rewrite(input,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["chara/a/x.tex"] = "chara/b/x.tex" });
        Assert.Equal("chara/b/x.tex chara/b/x.tex zchara/a/x.tex ", Encoding.ASCII.GetString(output));
    }

    private static void MalformedInputIsRefused()
    {
        using var mod = new TempDir();
        // A NUL in a mod-local path cannot name a file; callers that skip such paths catch InvalidDataException.
        Assert.Throws<InvalidDataException>(() => PathSafety.ResolveRelative(mod.Path, "a b.tex"));
        // Digits of another script are no race code, so the path is not an animation path.
        Assert.True(!PapPath.TryParse("chara/human/c١٢٣٤/animation/a0001/bt_common/emote/pose01_loop.pap", out _),
            "Arabic-Indic digits are no race");
        Assert.True(PapPath.TryParse("chara/human/c0101/animation/a0001/bt_common/emote/pose01_loop.pap", out var path) && path.Race == 101);
        // A property written twice in meta.json is reported as a bad mod, not as a crash.
        mod.File("meta.json", Encoding.UTF8.GetBytes("""{"FileVersion":4,"Name":"A","Name":"B"}"""));
        Assert.Throws<InvalidDataException>(() => PenumbraMod.Load(mod.Path));
    }

    /// <summary>
    /// A Miqo'te hair loads its material from the Midlander root, which the mod fills with that
    /// material and its textures. The Midlander root is the Miqo'te model's dependency, not a
    /// root of its own, whether the model names the material by complete path or by short name.
    /// </summary>
    private static void CustomizationSharedMaterialRoot()
    {
        const string material = "chara/human/c0201/obj/hair/h0144/material/v0001/mt_c0201h0144_hir_b.mtrl";
        const string norm = "chara/human/c0201/obj/hair/h0144/texture/c0201h0144_hir_b_norm.tex";
        const string mask = "chara/human/c0201/obj/hair/h0144/texture/c0201h0144_hir_b_mask.tex";
        const string miqote = "chara/human/c0801/obj/hair/h0144/model/c0801h0144_hir.mdl";
        const string midlander = "chara/human/c0201/obj/hair/h0144/model/c0201h0144_hir.mdl";

        (string Roots, string Affected) Detect(string modelMaterial, bool miqoteModel, bool midlanderModel = false)
        {
            using var mod = new TempDir();
            var files = new List<string>
            {
                $"\"{material}\":\"m\\\\hair.mtrl\"", $"\"{norm}\":\"m\\\\norm.tex\"", $"\"{mask}\":\"m\\\\mask.tex\"",
            };
            if (miqoteModel) files.Add($"\"{miqote}\":\"m\\\\miqote.mdl\"");
            if (midlanderModel) files.Add($"\"{midlander}\":\"m\\\\midlander.mdl\"");
            mod.Json("meta.json", "{\"FileVersion\":4,\"Identifier\":\"" + G1 + "\",\"Name\":\"Hair\",\"Author\":\"me\"," +
                                  "\"DefaultData\":{\"Files\":{" + string.Join(",", files) + "}}}");
            mod.File("m/miqote.mdl", TestAssets.CreateMdl(material: modelMaterial));
            mod.File("m/midlander.mdl", TestAssets.CreateMdl(material: modelMaterial));
            mod.File("m/hair.mtrl", Mtrl(norm, mask));
            foreach (var texture in new[] { "m/norm.tex", "m/mask.tex" })
                mod.File(texture, Encoding.ASCII.GetBytes(texture));

            var loaded = PenumbraMod.Load(mod.Path);
            var roots = CustomizationDetection.FindRoots(loaded, mod.Path);
            return (string.Join(", ", roots.Select(r => $"{r.Kind} c{r.GenderRace:D4} #{r.ModelId}")),
                string.Join("; ", roots.Select(r => CustomizationDetection.Affected(loaded, mod.Path, r))));
        }

        foreach (var name in new[] { material, "/" + material, "/mt_c0201h0144_hir_b.mtrl" })
        {
            var (roots, affected) = Detect(name, miqoteModel: true);
            Assert.Equal("Hair c0801 #144", roots);
            // Converting the model brings the material and its textures along, so the tags say so.
            Assert.Equal("Model, Material, Texture", affected);
        }

        // Nothing loads the material: a retexture of the shared root stays a root of its own.
        Assert.Equal("Hair c0201 #144", Detect(material, miqoteModel: false).Roots);
        // A Midlander model of its own is a root too; the material then belongs to both.
        Assert.Equal("Hair c0201 #144, Hair c0801 #144", Detect(material, miqoteModel: true, midlanderModel: true).Roots);

        // Gear models load skin materials by short name; that never hides a skin root.
        using var skin = new TempDir();
        const string body = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl";
        const string skinTexture = "chara/human/c0201/obj/body/b0001/texture/--c0201b0001_base.tex";
        skin.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Skin","Author":"me",
             "DefaultData":{"Files":{
               "chara/equipment/e0100/model/c0201e0100_top.mdl":"m\\top.mdl",
               "{{{body}}}":"m\\skin.mtrl","{{{skinTexture}}}":"m\\skin.tex"} } }
            """);
        skin.File("m/top.mdl", TestAssets.CreateMdl(material: "/mt_c0201b0001_a.mtrl"));
        skin.File("m/skin.mtrl", Mtrl(skinTexture));
        skin.File("m/skin.tex", [1]);
        Assert.Equal("Body c0201 #1", string.Join(", ", CustomizationDetection.FindRoots(PenumbraMod.Load(skin.Path), skin.Path)
            .Select(r => $"{r.Kind} c{r.GenderRace:D4} #{r.ModelId}")));
    }

    /// <summary>
    /// A model that names a material under another set by its complete path makes that set its
    /// dependency. The set then is not an item of its own, but a retexture nothing loads, a
    /// short material name (which stays in the model's own folder) and a set's own material
    /// loading its own texture hide nothing.
    /// </summary>
    private static void GearBorrowedItems()
    {
        const string material = "chara/equipment/e0790/material/v0001/mt_c0101e0790_top_a.mtrl";
        const string texture = "chara/equipment/e0790/texture/v01_c0101e0790_top_n.tex";
        const string model = "chara/equipment/e0100/model/c0101e0100_top.mdl";

        (bool Borrowed, string Keys) Check(string? modelMaterial, bool withModel = true)
        {
            using var mod = new TempDir();
            var files = new List<string>
            {
                $"\"{material}\":\"m\\\\a.mtrl\"", $"\"{texture}\":\"m\\\\n.tex\"",
            };
            if (withModel) files.Add($"\"{model}\":\"m\\\\top.mdl\"");
            mod.Json("meta.json", "{\"FileVersion\":4,\"Identifier\":\"" + G1 + "\",\"Name\":\"Gear\",\"Author\":\"me\"," +
                                  "\"DefaultData\":{\"Files\":{" + string.Join(",", files) + "}}}");
            mod.File("m/top.mdl", TestAssets.CreateMdl(material: modelMaterial ?? "/mt_c0101e0100_top_a.mtrl"));
            mod.File("m/a.mtrl", Mtrl(texture));
            mod.File("m/n.tex", Encoding.ASCII.GetBytes("n"));
            var index = new ModIndex(PenumbraMod.Load(mod.Path), mod.Path);
            string[] keys = [material, texture];
            return (GearDetection.IsBorrowed(index, keys), string.Join(",", keys));
        }

        // Another set's model names the material by its complete path: e0790 is its dependency.
        Assert.True(Check(material).Borrowed, "a set loaded by complete path is borrowed");
        Assert.True(Check("/" + material).Borrowed, "a leading slash makes no difference");
        // A short name is looked up beside the model, so it never reaches e0790.
        Assert.True(!Check(null).Borrowed, "a short name stays in the model's own folder");
        // No model anywhere: a retexture of vanilla gear, the user's to convert. The set's own material
        // loading its own texture is not another item loading it.
        Assert.True(!Check(null, withModel: false).Borrowed, "a retexture nothing loads is listed");

        // A model of the set's own is never borrowed, whatever else loads its materials.
        using var own = new TempDir();
        own.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Gear","Author":"me",
             "DefaultData":{"Files":{"chara/equipment/e0790/model/c0101e0790_top.mdl":"m\\own.mdl","{{{material}}}":"m\\a.mtrl"} } }
            """);
        own.File("m/own.mdl", TestAssets.CreateMdl(material: material));
        own.File("m/a.mtrl", Mtrl(texture));
        Assert.True(!GearDetection.IsBorrowed(new ModIndex(PenumbraMod.Load(own.Path), own.Path),
            ["chara/equipment/e0790/model/c0101e0790_top.mdl", material]), "a set with a model is an item");
    }

    /// <summary>
    /// A skin mod replaces only textures under obj/body. It must be detected, recognised as a
    /// fan-out (the condition for offering one file under several races), retargeted by path
    /// and file name, and kept within its gender.
    /// </summary>
    private static void SkinTextureRoots()
    {
        using var mod = new TempDir();
        const string skin = "chara/human/c0201/obj/body/b0001/texture/--c0201b0001_base.tex";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Skin","DefaultData":{"Files":{"{{{skin}}}":"skin.tex"} } }
            """);
        mod.File("skin.tex", [1]);

        var loaded = PenumbraMod.Load(mod.Path);
        var root = CustomizationDetection.FindRoots(loaded, mod.Path).Single();
        Assert.Equal(new CustomizationPathEndpoint(AssetKind.Body, 201, 1), root);
        Assert.True(CustomizationDetection.CanFanOut(loaded, root), "a skin retexture can fan out");

        // Each extra race gets the same file under its own path; the file name follows the race.
        var highlander = CustomizationPaths.Rewrite(skin, root, root with { GenderRace = 401 });
        Assert.Equal("chara/human/c0401/obj/body/b0001/texture/--c0401b0001_base.tex", highlander);

        // The Xaela skin is body 101, which only Au Ra have: offered to another race it becomes
        // that race's body 1, and the other way round it can become Xaela's.
        var xaela = new CustomizationPathEndpoint(AssetKind.Body, 1401, 101);
        Assert.Equal("chara/human/c0201/obj/body/b0001/texture/--c0201b0001_base.tex",
            CustomizationPaths.Rewrite("chara/human/c1401/obj/body/b0101/texture/--c1401b0101_base.tex", xaela, root));
        Assert.Equal("chara/human/c1401/obj/body/b0101/material/v0001/mt_c1401b0101_a.mtrl",
            CustomizationPaths.Rewrite("chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl", root, xaela));
        Assert.Equal(new ushort[] { 1, 101 }, CustomizationPaths.SkinBodies(1401).ToArray());
        Assert.Equal(new ushort[] { 1 }, CustomizationPaths.SkinBodies(201).ToArray());

        // Bodies are shaped per gender, so skins stay on their side of it.
        Assert.True(CustomizationTargets.BlockReason(AssetKind.Body, 201, AssetKind.Body, 101) != null);
        Assert.True(CustomizationTargets.BlockReason(AssetKind.Body, 201, AssetKind.Body, 401) == null);

        // A root with a model has to be converted, so it never offers the fan-out.
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Skin","DefaultData":{"Files":{"{{{skin}}}":"skin.tex",
              "chara/human/c0201/obj/body/b0001/model/c0201b0001_top.mdl":"body.mdl"} } }
            """);
        Assert.True(!CustomizationDetection.CanFanOut(PenumbraMod.Load(mod.Path), root));
    }

    private const string G1 = "11111111-1111-1111-1111-111111111111";
    private const string G2 = "22222222-2222-2222-2222-222222222222";
    private const string G3 = "33333333-3333-3333-3333-333333333333";
    private const string G4 = "44444444-4444-4444-4444-444444444444";
    private const string O1 = "a1111111-1111-1111-1111-111111111111";
    private const string O2 = "a2222222-2222-2222-2222-222222222222";
    private const string O3 = "a3333333-3333-3333-3333-333333333333";
    private const string O4 = "a4444444-4444-4444-4444-444444444444";
    private const string O5 = "a5555555-5555-5555-5555-555555555555";

    // ── Format ──────────────────────────────────────────────────────────────

    private static void MetaV4RoundTrip()
    {
        using var dir = new TempDir();
        dir.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Ünïcode + 'mod'","PageNames":{"1":"Second"},
             "DefaultData":{"Files":{"a/b.tex":"x\\b.tex"}},
             "Groups":[{"Type":"Single","Id":"{{{G2}}}","Name":"G","Page":1,"Layout":["DefaultClosed"],
                        "Options":[{"Id":"{{{O1}}}","Name":"A","Color":3,"Files":{"c/d.tex":"y\\d.tex"}}]},
                       {"Type":"Combining","Id":"{{{G3}}}","Name":"C","Options":[{"Id":"{{{O2}}}","Name":"X"}],
                        "Containers":[{"Name":"none"},{"Name":"x","Files":{"e/f.tex":"z\\f.tex"}}]}]}
            """);
        var mod = PenumbraMod.Load(dir.Path);
        Assert.Equal(1 + 1 + 2, mod.Containers.Count());
        Assert.Equal("z\\f.tex", mod.Groups[1].Containers[1].FileEntries().Single().Local);

        using var output = new TempDir();
        mod.Save(output.Path);
        Assert.True(!File.Exists(Path.Combine(output.Path, "default_mod.json")));
        var saved = Read(output.Path, "meta.json");
        Assert.Equal("Ünïcode + 'mod'", saved["Name"]!.GetValue<string>());
        Assert.True(File.ReadAllText(Path.Combine(output.Path, "meta.json")).Contains("Ünïcode + 'mod'"));
        Assert.Equal("Second", saved["PageNames"]!["1"]!.GetValue<string>());
        Assert.Equal("DefaultClosed", saved["Groups"]![0]!["Layout"]![0]!.GetValue<string>());
        Assert.Equal(3, saved["Groups"]![0]!["Options"]![0]!["Color"]!.GetValue<int>());
        Assert.Equal("x\\b.tex", saved["DefaultData"]!["Files"]!["a/b.tex"]!.GetValue<string>());
    }

    /// <summary>
    /// Plan messages name races; mod JSON spells them Penumbra's way. Mixing the two would
    /// either produce unreadable warnings or JSON that does not round-trip.
    /// </summary>
    private static void RaceNaming()
    {
        Assert.Equal("Midlander Female", RaceNames.Name(201));
        Assert.Equal("Midlander Female (c0201)", RaceNames.Describe(201));
        Assert.Equal("Au Ra Male (c1301)", RaceNames.Describe(1301));
        Assert.Equal("Miqo'te Female (c0801)", RaceNames.Describe(801));

        // Not a playable code: the description collapses to the code rather than inventing a name.
        Assert.Equal("c0202", RaceNames.Name(202));
        Assert.Equal("c0202", RaceNames.Describe(202));

        // Penumbra's own spellings stay as Penumbra writes them.
        Assert.Equal("Miqote", GenderRaces.Names(801).Race);
        Assert.Equal("AuRa", GenderRaces.Names(1301).Race);
    }

    /// <summary>
    /// Deleting the wrong backup loses the only untouched copy of somebody's mod, so both caps
    /// and the protection rule are pinned here.
    /// </summary>
    private static void BackupRetentionRules()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        BackupFolder At(string name, int daysAgo) => new(name, now.AddDays(-daysAgo));

        // Newest three are inside both caps; the fourth is only pushed out by the count cap.
        var folders = new[] { At("a", 0), At("b", 1), At("c", 2), At("d", 3) };
        Assert.Equal(new[] { "d" },
            BackupRetention.Expired(folders, new HashSet<string>(), keepDays: 14, keepCount: 3, now).ToArray());

        // Age alone expires a backup even when the count has room to spare.
        Assert.Equal(new[] { "old" },
            BackupRetention.Expired([At("new", 1), At("old", 20)], new HashSet<string>(), 14, 10, now).ToArray());

        // A backup a revert still depends on survives both caps however old it is, and the
        // newest two still survive the count cap: a pinned old backup must not cost the user
        // their most recent ones.
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "old" };
        Assert.Equal(new[] { "c" },
            BackupRetention.Expired([At("a", 0), At("b", 1), At("c", 2), At("old", 99)], kept, 14, 2, now).ToArray());

        // Inside the newest N, a protected backup does take one of the slots, so the folder
        // holds at most N backups plus whatever protection forces it to keep.
        var pinnedNewest = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" };
        Assert.Equal(new[] { "c" },
            BackupRetention.Expired([At("a", 0), At("b", 1), At("c", 2)], pinnedNewest, 14, 2, now).ToArray());

        // Nonsense limits are clamped rather than deleting everything.
        Assert.Equal(new[] { "b" },
            BackupRetention.Expired([At("a", 0), At("b", 0)], new HashSet<string>(), keepDays: 0, keepCount: 0, now).ToArray());

        // A backup is dated by its name: it is the mod folder moved aside, which keeps the
        // folder's own timestamp however old the mod is.
        var taken = new DateTime(2026, 9, 25, 13, 55, 57, DateTimeKind.Utc);
        var name = BackupRetention.FolderName("My Mod", taken, "db2702d3aa55");
        Assert.Equal("My Mod-20260925-135557-db2702d3", name);
        Assert.Equal(taken, BackupRetention.TakenUtc(name));
        Assert.Equal(DateTimeKind.Utc, BackupRetention.TakenUtc(name)!.Value.Kind);
        Assert.Equal(taken, BackupRetention.TakenUtc(BackupRetention.FolderName("My Mod-reverted", taken, "0123456789")));

        // Anything else in a shared backup directory is not ours to delete.
        foreach (var other in new[] { "My Mod", "Backups 2026", "-20260925-135557-db2702d3", "Mod-20261399-135557-db2702d3",
                                      "Mod-20260925-135557-DB2702D3", "Mod-20260925-135557-db2702d3-copy" })
            Assert.True(BackupRetention.TakenUtc(other) == null, $"'{other}' is not a backup name");
    }

    /// <summary>Penumbra migrated every mod to FileVersion 4 on the 1.7 release, so the
    /// converter reads only that layout and says so in words the user can act on.</summary>
    private static void OutdatedFormatRejected()
    {
        using var dir = new TempDir();
        dir.Json("meta.json", """{"FileVersion":3,"Name":"Old","Custom":1}""");
        dir.Json("default_mod.json", """{"Name":"","Priority":0,"Files":{"a/b.tex":"b.tex"},"FileSwaps":{},"Manipulations":[]}""");
        dir.Json("group_001_colors.json", """{"Name":"Colors","Type":"Multi","Options":[{"Name":"A","Files":{"c.tex":"c.tex"}}]}""");

        var thrown = Assert.Throws<OutdatedModFormatException>(() => PenumbraMod.Load(dir.Path));
        Assert.True(thrown.Message.Contains("Open it in Penumbra"), thrown.Message);

        // A version newer than we understand is a different failure, and must not claim to be old.
        dir.Json("meta.json", """{"FileVersion":5,"Name":"New"}""");
        Assert.True(Assert.Throws<InvalidDataException>(() => PenumbraMod.Load(dir.Path)).Message.Contains("newer"));
    }

    private static void MetadataParsers()
    {
        var imc = Imc(3, 5, (v, part) => new ImcEntry((byte)v, 0, (ushort)(0x10 + part), 5, 0, 0));
        var rows = GameMetadata.ReadImc(imc, 1);
        Assert.Equal(3, rows.Count);
        Assert.Equal(new ImcEntry(2, 0, 0x11, 5, 0, 0), rows[1].Entry);

        var eqdp = Eqdp((300, 0b1100_0000), (7, 3));
        Assert.Equal((ushort)0b1100_0000, GameMetadata.ReadEqdp(eqdp, 300));
        Assert.Equal((ushort)3, GameMetadata.ReadEqdp(eqdp, 7));
        Assert.Equal((ushort)0, GameMetadata.ReadEqdp(eqdp, 8));
        Assert.True(GameMetadata.EqdpHasModel(0b1100_0000, GearSlot.Legs));
        Assert.Equal((ushort)0b11_0000, GameMetadata.RepositionEqdp(0b1100, GearSlot.Body, GearSlot.Hands));

        var eqp = Eqp((1, 0x1234), (300, 0xABCDEF));
        Assert.Equal(0x1234UL, GameMetadata.ReadExpandedEntry(eqp, 1, 0));
        Assert.Equal(0xABCDEFUL, GameMetadata.ReadExpandedEntry(eqp, 300, 0));
        Assert.Equal(0x1234UL, GameMetadata.ReadExpandedEntry(eqp, 0, 0));
        Assert.Equal(99UL, GameMetadata.ReadExpandedEntry(eqp, 9000, 99));

        var gmp = GameMetadata.GmpToJson(0b11 | (5UL << 2) | (6UL << 12) | (7UL << 22) | (0x9UL << 32) | (0x4UL << 36));
        Assert.Equal(5, gmp["RotationA"]!.GetValue<ushort>());
        Assert.Equal(7, gmp["RotationC"]!.GetValue<ushort>());
        Assert.Equal(4, gmp["UnknownB"]!.GetValue<byte>());
    }

    private static void MdlV5Rewrite()
    {
        var bytes = TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl");
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, MdlFile.Version5);
        Assert.Equal("/mt_c0201e0100_top_a.mtrl", ResourceReferences.ReadMdlMaterials(bytes).Single());
        var rewritten = ResourceReferences.RewriteMdlStrings(bytes,
            new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201e0300_glv_a.mtrl" });
        Assert.Equal(bytes.Length, rewritten.Length);
        Assert.Equal("/mt_c0201e0300_glv_a.mtrl", ResourceReferences.ReadMdlMaterials(rewritten).Single());
        // Length changes rebuild the string table: the new name takes the old one's place (v5 and v6).
        var longerV5 = ResourceReferences.RewriteMdlStrings(bytes,
            new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201e0300_top_glv_a.mtrl" });
        Assert.Equal("/mt_c0201e0300_top_glv_a.mtrl", ResourceReferences.ReadMdlMaterials(longerV5).Single());
        Assert.Equal(0, (longerV5.Length - bytes.Length) % 16);
        Assert.True(!Encoding.ASCII.GetString(longerV5).Contains("mt_c0201e0100_top_a"), "the old name is not left in a v5 model");

        var v6 = TestAssets.CreateMdl(faceData: true, material: "/mt_c0201e0100_top_a.mtrl");
        var longer = ResourceReferences.RewriteMdlStrings(v6,
            new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201e0300_dwn_glv_a.mtrl" });
        // The strict parser validates every section and buffer offset of the result.
        var parsed = MdlFile.Read(longer);
        Assert.Equal("/mt_c0201e0300_dwn_glv_a.mtrl", parsed.Materials.Single());
        Assert.Equal("j_root", parsed.Bones.Single());
        Assert.True(!parsed.Strings.Contains("/mt_c0201e0100_top_a.mtrl"), "the old name is not left in a v6 model");
        // A shorter name shrinks the table again, and the model still reads.
        var shorter = MdlFile.Read(ResourceReferences.RewriteMdlStrings(longer,
            new Dictionary<string, string> { ["/mt_c0201e0300_dwn_glv_a.mtrl"] = "/mt_a.mtrl" }));
        Assert.Equal("/mt_a.mtrl|j_root", $"{shorter.Materials.Single()}|{shorter.Bones.Single()}");
        Assert.True(shorter.Strings.All(n => !n.Contains("e0300")), "nothing of the longer name is left");
        // Names after the material in the table (a shape's) move with it.
        var shaped = TestAssets.CreateMdl(shape: true, material: "/mt_c0201e0100_top_a.mtrl");
        var shapeName = MdlFile.Read(shaped).Shapes.Single().Name;
        var reshaped = MdlFile.Read(ResourceReferences.RewriteMdlStrings(shaped,
            new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201e0300_dwn_glv_a.mtrl" }));
        Assert.Equal($"/mt_c0201e0300_dwn_glv_a.mtrl|{shapeName}", $"{reshaped.Materials.Single()}|{reshaped.Shapes.Single().Name}");
        var shift = longer.Length - v6.Length;
        Assert.True(longer.AsSpan(parsed.DataOffset).SequenceEqual(v6.AsSpan(MdlFile.Read(v6).DataOffset)),
            "vertex and index data are unchanged");
        Assert.Equal(MdlFile.Read(v6).DataOffset + shift, parsed.DataOffset);
    }

    // ── Conversions ─────────────────────────────────────────────────────────

    private static void NewModCrossSlotV4()
    {
        using var mod = new TempDir();
        const string top = "chara/equipment/e0100/model/c0201e0100_top.mdl";
        const string topMtrl = "chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl";
        const string topTex = "chara/equipment/e0100/texture/v01_c0201e0100_top_d.tex";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Test Top","Author":"me","DefaultPreferredItems":[5],
             "DefaultData":{
               "Files":{"{{{top}}}":"stuff\\top.mdl","{{{topMtrl}}}":"stuff\\a.mtrl","{{{topTex}}}":"stuff\\d.tex",
                        "chara/equipment/e0200/model/c0201e0200_dwn.mdl":"stuff\\legs.mdl"},
               "Manipulations":[
                 {"Type":"Eqdp","Manipulation":{"Entry":12,"Gender":"Female","Race":"Midlander","SetId":"100","Slot":"Body"}},
                 {"Type":"Rsp","Manipulation":{"Entry":1.0,"SubRace":"Raen","Attribute":"MaleMinSize"}},
                 {"Type":"Shp","Manipulation":{"Entry":true,"Slot":"Body","Id":100,"Shape":"shpx_test"}}]},
             "Groups":[
               {"Type":"Single","Id":"{{{G1}}}","Name":"Color","DefaultSettings":1,"Options":[
                 {"Id":"{{{O1}}}","Name":"Red","Files":{"{{{topTex}}}":"red\\d.tex"}},
                 {"Id":"{{{O2}}}","Name":"Blue","Files":{"{{{topTex}}}":"blue\\d.tex"},
                  "Condition":{"Type":"AnySetting","Group":"{{{G2}}}","Options":["{{{O3}}}"]}}]},
               {"Type":"Multi","Id":"{{{G2}}}","Name":"Legs","Options":[
                 {"Id":"{{{O3}}}","Name":"Short","Files":{"chara/equipment/e0200/model/c0201e0200_dwn.mdl":"stuff\\short.mdl"}}]},
               {"Type":"Multi","Id":"{{{G3}}}","Name":"Other","Options":[
                 {"Id":"{{{O4}}}","Name":"x","Files":{"chara/equipment/e0200/texture/foo.tex":"stuff\\foo.tex"}}]},
               {"Type":"Combining","Id":"{{{G4}}}","Name":"Combo","Options":[{"Id":"{{{O5}}}","Name":"Glow"}],
                "Containers":[{},{"Files":{"{{{topTex}}}":"glow\\d.tex"}}]}]}
            """);
        mod.File("stuff/top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("stuff/a.mtrl", Mtrl(topTex));
        foreach (var texture in new[] { "stuff/d.tex", "red/d.tex", "blue/d.tex", "glow/d.tex", "stuff/foo.tex" })
            mod.File(texture, Encoding.ASCII.GetBytes(texture));
        mod.File("stuff/legs.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0200_dwn_a.mtrl"));
        mod.File("stuff/short.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0200_dwn_a.mtrl"));

        var game = StandardGame();
        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Hands, 300, 1),
            ConversionOutputMode.NewMod);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(plan.Fingerprint(), plan.Fingerprint());

        using var output = new TempDir(create: false);
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Converted");
        var meta = Read(output.Path, "meta.json");
        Assert.Equal(4, meta["FileVersion"]!.GetValue<int>());
        Assert.Equal("Converted", meta["Name"]!.GetValue<string>());
        Assert.True(meta["Identifier"]!.GetValue<string>() != G1, "a new mod must get a new identifier");
        Assert.True(meta["DefaultPreferredItems"] == null);

        var files = (JsonObject)meta["DefaultData"]!["Files"]!;
        var keys = files.Select(p => p.Key).ToHashSet();
        Assert.True(keys.Contains("chara/equipment/e0300/model/c0201e0300_glv.mdl"), string.Join(", ", keys));
        Assert.True(keys.Contains("chara/equipment/e0300/material/v0001/mt_c0201e0300_glv_a.mtrl"));
        Assert.True(keys.Contains("chara/equipment/e0300/texture/v01_c0201e0300_glv_d.tex"));
        // Only the models the mod ships: the male race keeps the target's own model.
        Assert.True(!keys.Contains("chara/equipment/e0300/model/c0101e0300_glv.mdl"), "no vanilla model is added");
        Assert.True(!keys.Contains("chara/equipment/e0300/material/v0001/mt_c0101e0300_glv_a.mtrl"), "no vanilla material is added");
        Assert.True(!keys.Any(k => k.Contains("e0100") || k.Contains("e0200")), string.Join(", ", keys));

        // Contents reference the retargeted resources.
        var model = File.ReadAllBytes(Path.Combine(output.Path, files["chara/equipment/e0300/model/c0201e0300_glv.mdl"]!.GetValue<string>()));
        Assert.Equal("/mt_c0201e0300_glv_a.mtrl", ResourceReferences.ReadMdlMaterials(model).Single());
        var material = File.ReadAllBytes(Path.Combine(output.Path,
            files["chara/equipment/e0300/material/v0001/mt_c0201e0300_glv_a.mtrl"]!.GetValue<string>()));
        Assert.Equal("chara/equipment/e0300/texture/v01_c0201e0300_glv_d.tex", MtrlFile.ReadTexturePaths(material).Single());

        // Metadata: explicit EQDP moved to the hands bits, unrelated entries dropped, IMC for every variant.
        var manipulations = meta["DefaultData"]!["Manipulations"]!.AsArray().OfType<JsonObject>().ToList();
        var eqdp = manipulations.Where(m => m["Type"]!.GetValue<string>() == "Eqdp").ToList();
        var female = eqdp.Single(m => m["Manipulation"]!["Gender"]!.GetValue<string>() == "Female")["Manipulation"]!;
        Assert.Equal("300", female["SetId"]!.GetValue<string>());
        Assert.Equal("Hands", female["Slot"]!.GetValue<string>());
        Assert.Equal(48, female["Entry"]!.GetValue<int>());
        Assert.True(eqdp.All(m => m["Manipulation"]!["Gender"]!.GetValue<string>() == "Female"),
            "races the mod ships no model for keep the target's EQDP");
        Assert.True(!manipulations.Any(m => m["Type"]!.GetValue<string>() == "Rsp"));
        var shp = manipulations.Single(m => m["Type"]!.GetValue<string>() == "Shp")["Manipulation"]!;
        Assert.Equal("Hands", shp["Slot"]!.GetValue<string>());
        Assert.Equal(300, shp["Id"]!.GetValue<int>());
        var imc = manipulations.Where(m => m["Type"]!.GetValue<string>() == "Imc").Select(m => m["Manipulation"]!).ToList();
        Assert.Equal(2, imc.Count);
        Assert.True(imc.All(m => Json.GetInt(m["Entry"]!["MaterialId"], 0) == 1 && m["EquipSlot"]!.GetValue<string>() == "Hands"));
        Assert.Equal(0x3FF, Json.GetInt(imc[0]["Entry"]!["AttributeMask"], 0));

        // Groups: option IDs and conditions survive; the referenced (now empty) group is kept.
        var groups = meta["Groups"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal(new[] { "Color", "Legs", "Combo" }, groups.Select(g => g["Name"]!.GetValue<string>()).ToArray());
        Assert.Equal(1, groups[0]["DefaultSettings"]!.GetValue<int>());
        Assert.Equal(O2, groups[0]["Options"]![1]!["Id"]!.GetValue<string>());
        Assert.Equal("chara/equipment/e0300/texture/v01_c0201e0300_glv_d.tex",
            ((JsonObject)groups[0]["Options"]![1]!["Files"]!).Single().Key);
        Assert.True(groups[1]["Options"]![0]!["Files"] == null, "unrelated leg files are not carried over");
        Assert.Equal("chara/equipment/e0300/texture/v01_c0201e0300_glv_d.tex",
            ((JsonObject)groups[2]["Containers"]![1]!["Files"]!).Single().Key);

        var issues = GearConversionVerifier.Verify(output.Path, request.Target, request.Source, game);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
        Assert.True(!File.Exists(Path.Combine(output.Path, "stuff", "legs.mdl")));
    }

    /// <summary>
    /// What stays behind is what something else loads, whatever the file is called: a part's
    /// <c>c0201e0100_lining_n</c> and a misnamed <c>_glv_</c> texture nothing else loads move, a
    /// texture the game's own legs material loads stays.
    /// </summary>
    private static void InPlaceUntaggedTextureMoves()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Untagged",
             "DefaultData":{
              "Files":{
               "{{{root}}}/model/c0201e0100_top.mdl":"chara\\equipment\\e0100\\model\\c0201e0100_top.mdl",
               "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"chara\\equipment\\e0100\\material\\v0001\\mt_c0201e0100_top_a.mtrl",
               "{{{root}}}/texture/v01_c0201e0100_lining_n_123.tex":"chara\\equipment\\e0100\\texture\\v01_c0201e0100_lining_n_123.tex",
               "{{{root}}}/texture/v01_c0201e0100_dwn_n.tex":"chara\\equipment\\e0100\\texture\\v01_c0201e0100_dwn_n.tex",
               "{{{root}}}/texture/v01_c0201e0100_glv_s.tex":"chara\\equipment\\e0100\\texture\\v01_c0201e0100_glv_s.tex"},
             "FileSwaps":{},"Manipulations":[]}}
            """);
        mod.File("chara/equipment/e0100/model/c0201e0100_top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl",
            Mtrl($"{root}/texture/v01_c0201e0100_lining_n_123.tex", $"{root}/texture/v01_c0201e0100_dwn_n.tex",
                $"{root}/texture/v01_c0201e0100_glv_s.tex"));
        mod.File("chara/equipment/e0100/texture/v01_c0201e0100_lining_n_123.tex", [1]);
        mod.File("chara/equipment/e0100/texture/v01_c0201e0100_dwn_n.tex", [2]);
        mod.File("chara/equipment/e0100/texture/v01_c0201e0100_glv_s.tex", [3]);

        var game = StandardGame();
        game.Files[$"{root}/model/c0201e0100_dwn.mdl"] = TestAssets.CreateMdl(material: "/mt_c0201e0100_dwn_a.mtrl");
        game.Files[$"{root}/material/v0001/mt_c0201e0100_dwn_a.mtrl"] = Mtrl($"{root}/texture/v01_c0201e0100_dwn_n.tex");
        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1),
            ConversionOutputMode.InPlace);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);

        var files = PenumbraMod.Load(mod.Path).Default.FileEntries().ToDictionary(e => e.Key, e => e.Local);
        Assert.True(!files.ContainsKey($"{root}/texture/v01_c0201e0100_lining_n_123.tex"), "the untagged texture's source path is gone");
        Assert.Equal("chara\\equipment\\e0300\\texture\\v01_c0201e0300_lining_n_123.tex",
            files["chara/equipment/e0300/texture/v01_c0201e0300_lining_n_123.tex"]);
        Assert.True(File.Exists(Path.Combine(mod.Path, "chara", "equipment", "e0300", "texture", "v01_c0201e0300_lining_n_123.tex")));
        Assert.True(!File.Exists(Path.Combine(mod.Path, "chara", "equipment", "e0100", "texture", "v01_c0201e0100_lining_n_123.tex")));
        Assert.True(!files.ContainsKey($"{root}/texture/v01_c0201e0100_glv_s.tex"), "a texture nothing else loads moves, whatever its name");
        Assert.True(files.Keys.Any(k => k.StartsWith("chara/equipment/e0300/texture/v01_c0201e0300_glv", StringComparison.Ordinal)));
        // The game's legs material loads this one: kept, and added for the target.
        Assert.True(files.ContainsKey($"{root}/texture/v01_c0201e0100_dwn_n.tex"), "the texture the game's legs load stays");
        Assert.True(files.ContainsKey("chara/equipment/e0300/texture/v01_c0201e0300_dwn_top_n.tex"));

        var issues = GearConversionVerifier.Verify(mod.Path, request.Target, null, game);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
    }

    /// <summary>
    /// The game's left ring models load the right ring's material, so a right ring's material
    /// stays where it is, unchanged, and so must every texture it still loads.
    /// </summary>
    private static void InPlaceSharedMaterialKeepsTextures()
    {
        using var mod = new TempDir();
        const string root = "chara/accessory/a0100";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Ring",
             "DefaultData":{
              "Files":{
               "{{{root}}}/model/c0201a0100_rir.mdl":"ring.mdl",
               "{{{root}}}/material/v0001/mt_c0201a0100_rir_a.mtrl":"ring.mtrl",
               "{{{root}}}/texture/v01_c0201a0100_rir_n.tex":"ring.tex"},
             "FileSwaps":{},"Manipulations":[]}}
            """);
        mod.File("ring.mdl", TestAssets.CreateMdl(material: "/mt_c0201a0100_rir_a.mtrl"));
        mod.File("ring.mtrl", Mtrl($"{root}/texture/v01_c0201a0100_rir_n.tex"));
        mod.File("ring.tex", [1]);

        var game = new FakeGame();
        game.Files[$"{root}/a0100.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files[$"{root}/model/c0201a0100_ril.mdl"] = TestAssets.CreateMdl(material: "/mt_c0201a0100_rir_a.mtrl");
        var request = new GearConversionRequest(new GearItem(GearSlot.RFinger, 100, 1), new GearItem(GearSlot.RFinger, 300, 1),
            ConversionOutputMode.InPlace);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);

        var files = PenumbraMod.Load(mod.Path).Default.FileEntries().ToDictionary(e => e.Key, e => e.Local);
        Assert.Equal("ring.mtrl", files[$"{root}/material/v0001/mt_c0201a0100_rir_a.mtrl"]);
        Assert.Equal("ring.tex", files[$"{root}/texture/v01_c0201a0100_rir_n.tex"]);
        Assert.True(files.ContainsKey("chara/accessory/a0300/material/v0001/mt_c0201a0300_rir_a.mtrl"));
        Assert.True(files.ContainsKey("chara/accessory/a0300/texture/v01_c0201a0300_rir_n.tex"));
        Assert.Equal(new[] { $"{root}/texture/v01_c0201a0100_rir_n.tex" },
            MtrlFile.ReadTexturePaths(File.ReadAllBytes(Path.Combine(mod.Path, "ring.mtrl"))).ToArray());
    }

    private static void InPlaceSameSlot()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Shared",
             "DefaultData":{
              "Files":{
               "{{{root}}}/model/c0201e0100_top.mdl":"chara\\equipment\\e0100\\model\\c0201e0100_top.mdl",
               "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"chara\\equipment\\e0100\\material\\v0001\\mt_c0201e0100_top_a.mtrl",
               "{{{root}}}/texture/v01_c0201e0100_top_d.tex":"chara\\equipment\\e0100\\texture\\v01_c0201e0100_top_d.tex",
               "{{{root}}}/texture/v01_c0201e0100_dwn_n.tex":"shared\\n.tex",
               "{{{root}}}/model/c0201e0100_dwn.mdl":"legs.mdl",
               "{{{root}}}/material/v0001/mt_c0201e0100_dwn_a.mtrl":"legs.mtrl"},
             "FileSwaps":{},
             "Manipulations":[
               {"Type":"Eqp","Manipulation":{"Entry":123,"SetId":100,"Slot":"Body"}},
               {"Type":"Imc","Manipulation":{"Entry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":63,"SoundId":0},
                 "PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"}},
               {"Type":"Imc","Manipulation":{"Entry":{"MaterialId":2,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1,"SoundId":0},
                 "PrimaryId":100,"SecondaryId":0,"Variant":2,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"}}]},
             "Groups":[{"Name":"Extra","Type":"Multi","Id":"{{{G2}}}",
                        "Options":[{"Id":"{{{O1}}}","Name":"Detail",
                                    "Files":{"{{{root}}}/texture/v01_c0201e0100_top_s.tex":"detail.tex"}}]}]}
            """);
        mod.File("chara/equipment/e0100/model/c0201e0100_top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl",
            Mtrl($"{root}/texture/v01_c0201e0100_top_d.tex", $"{root}/texture/v01_c0201e0100_dwn_n.tex"));
        mod.File("chara/equipment/e0100/texture/v01_c0201e0100_top_d.tex", [1]);
        mod.File("shared/n.tex", [2]);
        mod.File("detail.tex", [3]);
        mod.File("legs.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_dwn_a.mtrl"));
        mod.File("legs.mtrl", Mtrl($"{root}/texture/v01_c0201e0100_dwn_n.tex"));

        var game = StandardGame();
        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 2),
            ConversionOutputMode.InPlace);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);

        var result = PenumbraMod.Load(mod.Path);
        var files = result.Default.FileEntries().ToDictionary(e => e.Key, e => e.Local);
        Assert.True(!files.ContainsKey($"{root}/model/c0201e0100_top.mdl"), "the exclusive model moved");
        Assert.Equal("chara\\equipment\\e0300\\model\\c0201e0300_top.mdl", files["chara/equipment/e0300/model/c0201e0300_top.mdl"]);
        Assert.True(File.Exists(Path.Combine(mod.Path, "chara", "equipment", "e0300", "model", "c0201e0300_top.mdl")));
        Assert.True(!Directory.Exists(Path.Combine(mod.Path, "chara", "equipment", "e0100", "model")), "empty folders are pruned");
        // The leg texture is shared with the unconverted legs: kept, and duplicated for the target.
        Assert.Equal("shared\\n.tex", files[$"{root}/texture/v01_c0201e0100_dwn_n.tex"]);
        Assert.Equal("shared\\n.tex", files["chara/equipment/e0300/texture/v01_c0201e0300_dwn_top_n.tex"]);
        Assert.True(files.ContainsKey($"{root}/model/c0201e0100_dwn.mdl"));
        var material = File.ReadAllBytes(Path.Combine(mod.Path,
            GamePath.ToLocal(files["chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl"])));
        Assert.Equal(new[] { "chara/equipment/e0300/texture/v01_c0201e0300_top_d.tex", "chara/equipment/e0300/texture/v01_c0201e0300_dwn_top_n.tex" },
            MtrlFile.ReadTexturePaths(material).ToArray());

        // Groups keep their identity; option content is retargeted.
        Assert.Equal("Extra", result.Groups[0].Name);
        Assert.Equal("chara/equipment/e0300/texture/v01_c0201e0300_top_s.tex", result.Groups[0].Containers[0].FileEntries().Single().Key);

        var manipulations = result.Default.Manipulations!.OfType<JsonObject>().ToList();
        var eqp = manipulations.Single(m => m["Type"]!.GetValue<string>() == "Eqp")["Manipulation"]!;
        Assert.Equal(300, eqp["SetId"]!.GetValue<int>());
        var imc = manipulations.Where(m => m["Type"]!.GetValue<string>() == "Imc").Select(m => m["Manipulation"]!).ToList();
        // Variant 1 (the converted one) now covers both target variants; variant 2 stays with the source.
        Assert.Equal(2, imc.Count(m => m["PrimaryId"]!.GetValue<int>() == 300));
        Assert.True(imc.Where(m => m["PrimaryId"]!.GetValue<int>() == 300).All(m => m["Entry"]!["AttributeMask"]!.GetValue<int>() == 63));
        Assert.Equal(1, imc.Count(m => m["PrimaryId"]!.GetValue<int>() == 100));

        var issues = GearConversionVerifier.Verify(mod.Path, request.Target, null, game);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
    }

    /// <summary>A mod with two independent items, used to test running conversions together.</summary>
    private static TempDir TwoItemMod()
    {
        var mod = new TempDir();
        mod.Json("meta.json", """
            {"FileVersion":4,"Name":"Two",
             "DefaultData":{"Files":{
               "chara/equipment/e0100/model/c0201e0100_top.mdl":"top.mdl",
               "chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl",
               "chara/equipment/e0200/model/c0201e0200_glv.mdl":"glv.mdl",
               "chara/equipment/e0200/material/v0001/mt_c0201e0200_glv_a.mtrl":"glv.mtrl"}}}
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl("chara/equipment/e0100/texture/v01_c0201e0100_top_d.tex"));
        mod.File("glv.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0200_glv_a.mtrl"));
        mod.File("glv.mtrl", Mtrl("chara/equipment/e0200/texture/v01_c0201e0200_glv_d.tex"));
        return mod;
    }

    private static GearConversionRequest Swap(GearSlot slot, ushort from, ushort to)
        => new(new GearItem(slot, from, 1), new GearItem(slot, to, 1), ConversionOutputMode.InPlace);

    /// <summary>
    /// Two conversions planned together share one mod definition and one pool of file names.
    /// Planned apart they would each rewrite the whole definition, and the second would undo
    /// the first.
    /// </summary>
    private static void MergeTwoConversions()
    {
        using var mod = TwoItemMod();
        var game = StandardGame();

        MergedModPlan Plan(bool bodyFirst)
        {
            var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
            var merger  = new ModPlanMerger(context);
            var order = bodyFirst
                ? new[] { ("body", "chara/equipment/e0100", GearSlot.Body, (ushort)100, (ushort)300),
                          ("hands", "chara/equipment/e0200", GearSlot.Hands, (ushort)200, (ushort)400) }
                : [("hands", "chara/equipment/e0200", GearSlot.Hands, (ushort)200, (ushort)400),
                   ("body", "chara/equipment/e0100", GearSlot.Body, (ushort)100, (ushort)300)];
            foreach (var (name, root, slot, from, to) in order)
            {
                var entry = merger.Add(name, [root], ctx => new GearConversionPlanner(game).Plan(ctx, Swap(slot, from, to)));
                Assert.True(!entry.Rejected, string.Join("; ", entry.Diagnostics.Select(d => d.Message)));
            }

            context.RunFinalizers();
            return merger.Build();
        }

        var merged = Plan(bodyFirst: true);
        Assert.True(!merged.HasBlockers, string.Join("; ", merged.Diagnostics.Select(d => d.Message)));

        // One pool of names: no two operations may land on the same file.
        var destinations = merged.Files.Select(f => f.Destination.ToLowerInvariant()).ToList();
        Assert.Equal(destinations.Count, destinations.Distinct().Count());

        // The same conversions in the other order are a different run, and must not be mistaken
        // for a preview of this one.
        Assert.True(merged.Fingerprint() != Plan(bodyFirst: false).Fingerprint(),
            "reordering the run must invalidate its fingerprint");

        GearConversionExecutor.ApplyInPlace(merged, mod.Path);
        var files = PenumbraMod.Load(mod.Path).Default.FileEntries()
            .ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.True(files.ContainsKey("chara/equipment/e0300/model/c0201e0300_top.mdl"), "the first conversion survived");
        Assert.True(files.ContainsKey("chara/equipment/e0400/model/c0201e0400_glv.mdl"), "the second conversion survived");
    }

    /// <summary>
    /// A run's plan answers for every file its conversions read, so a change to any of them after
    /// the preview is caught, and once written it lets go of what every conversion wrote.
    /// </summary>
    private static void MergedPlanInputsAndContents()
    {
        using var mod = TwoItemMod();
        var game = StandardGame();
        var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
        var merger  = new ModPlanMerger(context);
        var entries = new[]
        {
            merger.Add("body", ["chara/equipment/e0100"], ctx => new GearConversionPlanner(game).Plan(ctx, Swap(GearSlot.Body, 100, 300))),
            merger.Add("hands", ["chara/equipment/e0200"], ctx => new GearConversionPlanner(game).Plan(ctx, Swap(GearSlot.Hands, 200, 400))),
        };
        context.RunFinalizers();
        var merged = merger.Build();
        Assert.True(!merged.HasBlockers, string.Join("; ", merged.Diagnostics.Select(d => d.Message)));

        foreach (var entry in entries)
        {
            Assert.True(entry.Plan!.InputFiles.Count > 0, $"'{entry.Description}' read files of the mod");
            Assert.True(entry.Plan.InputFiles.All(merged.InputFiles.Contains), $"the run answers for what '{entry.Description}' read");
        }

        Assert.True(merged.Files.Any(f => f.Content != null), "the run carries the models it rewrites");
        merged.ReleaseContents();
        Assert.True(merged.Files.All(f => f.Content == null), "the run keeps no contents once written");
        Assert.True(entries.All(e => e.Plan!.Files.All(f => f.Content == null)), "nor does any of its conversions");
    }

    /// <summary>
    /// Each conversion of a run builds on what the earlier ones left in the shared definition.
    /// The second one must not rebuild the metadata from the untouched original (which dropped
    /// the first one's entries), mistake an IMC group the first retargeted for a change of its
    /// own, or copy a file both need a second time under another name.
    /// </summary>
    private static void RunKeepsEveryConversion()
    {
        const string shared = "chara/common/texture/umc_shared_n.tex";
        var game = StandardGame();
        game.Files["chara/equipment/e0200/e0200.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/equipment/e0400/e0400.imc"] = Imc(2, 5, (v, _) => new ImcEntry((byte)(v + 1), 0, 0x001, 7, 0, 0));
        game.Files["chara/xls/charadb/equipmentdeformerparameter/c0101.eqdp"] = Eqdp((100, 0b1100), (200, 0b11_0000));
        game.Files["chara/xls/charadb/equipmentdeformerparameter/c0201.eqdp"] = Eqdp((100, 0b1100), (200, 0b11_0000));

        foreach (var mode in new[] { ConversionOutputMode.NewMod, ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            using var mod = new TempDir();
            mod.Json("meta.json", $$$"""
                {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Two",
                 "DefaultData":{"Files":{
                   "chara/equipment/e0100/model/c0201e0100_top.mdl":"top.mdl",
                   "chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl",
                   "chara/equipment/e0200/model/c0201e0200_glv.mdl":"glv.mdl",
                   "chara/equipment/e0200/material/v0001/mt_c0201e0200_glv_a.mtrl":"glv.mtrl",
                   "{{{shared}}}":"shared\\n.tex"},
                  "Manipulations":[{"Type":"Eqp","Manipulation":{"Entry":123,"SetId":100,"Slot":"Body"}},
                                   {"Type":"Eqp","Manipulation":{"Entry":456,"SetId":200,"Slot":"Hands"}}]},
                 "Groups":[{"Type":"Imc","Id":"{{{G2}}}","Name":"Parts",
                   "Identifier":{"PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"},
                   "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0},
                   "Options":[{"Id":"{{{O1}}}","Name":"Hood","AttributeMask":1}]}]}
                """);
            mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
            mod.File("top.mtrl", Mtrl("chara/equipment/e0100/texture/v01_c0201e0100_top_d.tex", shared));
            mod.File("glv.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0200_glv_a.mtrl"));
            mod.File("glv.mtrl", Mtrl("chara/equipment/e0200/texture/v01_c0201e0200_glv_d.tex", shared));
            mod.File("shared/n.tex", [7, 7, 7]);

            var context = new ModPlanContext(mod.Path, mode, shared: true);
            var merger  = new ModPlanMerger(context);
            foreach (var (name, root, slot, from, to) in new[]
                     {
                         ("body", "chara/equipment/e0100", GearSlot.Body, (ushort)100, (ushort)300),
                         ("hands", "chara/equipment/e0200", GearSlot.Hands, (ushort)200, (ushort)400),
                     })
            {
                var request = new GearConversionRequest(new GearItem(slot, from, 1), new GearItem(slot, to, 1), mode);
                var entry = merger.Add(name, [root], ctx => new GearConversionPlanner(game).Plan(ctx, request));
                Assert.True(!entry.Rejected, $"{mode}, {name}: " + string.Join("; ", entry.Diagnostics.Select(d => d.Message)));
            }

            context.RunFinalizers();
            var merged = merger.Build();
            Assert.True(!merged.HasBlockers, $"{mode}: " + string.Join("; ", merged.Diagnostics.Select(d => d.Message)));

            var metadata = (merged.Result.Default.Manipulations?.OfType<JsonObject>() ?? [])
                .Select(GearManipulations.Describe).ToList();
            var listed = string.Join(", ", metadata);
            Assert.True(metadata.Any(m => m.Contains("Id=300")), $"{mode}: the body's metadata survives the second conversion: {listed}");
            Assert.True(metadata.Any(m => m.Contains("Id=400")), $"{mode}: the hands' metadata is there: {listed}");
            if (mode == ConversionOutputMode.InPlace)
                Assert.True(!metadata.Any(m => m.StartsWith("Eqp[Slot=Body, SetId=100]", StringComparison.Ordinal)),
                    $"in place, the body's own entry moved away and stays gone: {listed}");

            Assert.True(merged.Result.Groups.Any(g => g.IsImc && Json.GetInt(g.Node["Identifier"]?["PrimaryId"], 0) == 300),
                $"{mode}: the IMC group follows the body");
            if (mode.IsNewMod())
                Assert.Equal(1, merged.Files.Count(f => f.Source?.Replace('\\', '/') == "shared/n.tex"));
        }
    }

    /// <summary>
    /// A top, legs and so on of one set whose materials load the same texture, under a game path
    /// with no item in its name (GitHub issue 2), all go to one target set in one run. The first
    /// conversion adds the target's path for that texture; the next ones add the very same
    /// redirect, which is no conflict.
    /// </summary>
    private static void RunSharesUntaggedTexture()
    {
        const string root = "chara/equipment/e0100";
        using var mod = new TempDir();
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Shared texture","DefaultData":{"Files":{
              "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
              "{{{root}}}/model/c0201e0100_dwn.mdl":"dwn.mdl",
              "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"material\\top.mtrl",
              "{{{root}}}/material/v0001/mt_c0201e0100_dwn_a.mtrl":"material\\dwn.mtrl",
              "{{{root}}}/texture/doggo_n.tex":"textures\\doggo_n.tex"} } }
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("dwn.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_dwn_a.mtrl"));
        mod.File("material/top.mtrl", Mtrl($"{root}/texture/doggo_n.tex"));
        mod.File("material/dwn.mtrl", Mtrl($"{root}/texture/doggo_n.tex"));
        mod.File("textures/doggo_n.tex", [1]);

        var files = RunTwoSlots(mod, StandardGame());
        Assert.Equal("textures\\doggo_n.tex", files["chara/equipment/e0300/texture/doggo_n.tex"]);
    }

    /// <summary>
    /// The same with a material: the models name it with no item in it, so both slots look it up
    /// under the one path, and each conversion makes the same converted copy of it.
    /// </summary>
    private static void RunSharesUntaggedMaterial()
    {
        const string root = "chara/equipment/e0100";
        using var mod = new TempDir();
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Shared material","DefaultData":{"Files":{
              "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
              "{{{root}}}/model/c0201e0100_dwn.mdl":"dwn.mdl",
              "{{{root}}}/material/v0001/mt_doggo_a.mtrl":"material\\main.mtrl",
              "{{{root}}}/texture/doggo_n.tex":"textures\\doggo_n.tex"} } }
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_doggo_a.mtrl"));
        mod.File("dwn.mdl", TestAssets.CreateMdl(material: "/mt_doggo_a.mtrl"));
        mod.File("material/main.mtrl", Mtrl($"{root}/texture/doggo_n.tex"));
        mod.File("textures/doggo_n.tex", [1]);

        var files = RunTwoSlots(mod, StandardGame());
        var material = File.ReadAllBytes(Path.Combine(mod.Path,
            GamePath.ToLocal(files["chara/equipment/e0300/material/v0001/mt_doggo_a.mtrl"])));
        Assert.Equal(new[] { "chara/equipment/e0300/texture/doggo_n.tex" }, MtrlFile.ReadTexturePaths(material).ToArray());

        // Each in an option of its own (which needs models the conversion changes): the second
        // one's redirect to the shared copy goes into its option too, not into Default where it
        // would stay with both options off.
        using var own = new TempDir();
        own.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Shared material","DefaultData":{"Files":{
              "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
              "{{{root}}}/model/c0201e0100_dwn.mdl":"dwn.mdl",
              "{{{root}}}/material/v0001/mt_doggo_a.mtrl":"material\\main.mtrl",
              "{{{root}}}/material/v0001/mt_c0201e0100_top_b.mtrl":"material\\top.mtrl",
              "{{{root}}}/material/v0001/mt_c0201e0100_dwn_b.mtrl":"material\\dwn.mtrl",
              "{{{root}}}/texture/doggo_n.tex":"textures\\doggo_n.tex"} } }
            """);
        own.File("top.mdl", TestAssets.CreateMultiMeshMdl(["/mt_doggo_a.mtrl", "/mt_c0201e0100_top_b.mtrl"]));
        own.File("dwn.mdl", TestAssets.CreateMultiMeshMdl(["/mt_doggo_a.mtrl", "/mt_c0201e0100_dwn_b.mtrl"]));
        own.File("material/main.mtrl", Mtrl($"{root}/texture/doggo_n.tex"));
        own.File("material/top.mtrl", Mtrl($"{root}/texture/doggo_n.tex"));
        own.File("material/dwn.mtrl", Mtrl($"{root}/texture/doggo_n.tex"));
        own.File("textures/doggo_n.tex", [1]);
        var game = StandardGame();
        var context = new ModPlanContext(own.Path, ConversionOutputMode.AddToMod, shared: true);
        var merger  = new ModPlanMerger(context);
        foreach (var slot in new[] { GearSlot.Body, GearSlot.Legs })
        {
            var request = new GearConversionRequest(new GearItem(slot, 100, 1), new GearItem(slot, 300, 1), ConversionOutputMode.AddToMod)
                { ConvertedOption = new ConvertedOptionRequest($"{slot}", "Converted.") };
            var entry = merger.Add($"{slot}", [$"e0100 {slot}"], ctx => new GearConversionPlanner(game).Plan(ctx, request));
            Assert.True(!entry.Rejected, $"{slot}: " + string.Join("; ", entry.Diagnostics.Select(d => d.Message)));
        }
        context.RunFinalizers();
        const string converted = "chara/equipment/e0300/material/v0001/mt_doggo_a.mtrl";
        Assert.True(context.Result.Default.FileEntries().All(e => GamePath.Normalize(e.Key) != converted),
            "the converted material is not in Default: " + string.Join("; ", merger.Build().Entries.SelectMany(e => e.Diagnostics).Select(d => d.Message)));
        var options = context.Result.Groups.Single(g => g.Name == ConvertedOption.GroupName).Containers;
        Assert.True(options.Count == 2 && options.All(o => o.FileEntries().Any(e => GamePath.Normalize(e.Key) == converted)),
            "each converted item's option loads the converted material");
    }

    /// <summary>
    /// Converts the top and the legs of set 100 to set 300 in one run, in every output mode;
    /// applies the in-place run and returns its Default files.
    /// </summary>
    private static Dictionary<string, string> RunTwoSlots(TempDir mod, FakeGame game)
    {
        var refused = new List<string>();
        foreach (var mode in new[] { ConversionOutputMode.NewMod, ConversionOutputMode.AddToMod, ConversionOutputMode.InPlace })
        {
            var planned = new ModPlanContext(mod.Path, mode, shared: true);
            var run = new ModPlanMerger(planned);
            foreach (var slot in new[] { GearSlot.Body, GearSlot.Legs })
            {
                var entry = run.Add($"{slot}", [$"e0100 {slot}"], ctx => new GearConversionPlanner(game).Plan(ctx,
                    new GearConversionRequest(new GearItem(slot, 100, 1), new GearItem(slot, 300, 1), mode)));
                if (entry.Rejected)
                    refused.Add($"{mode}, {slot}: " + string.Join("; ", entry.Diagnostics.Where(d => d.IsBlocker).Select(d => d.Message)));
            }
            planned.RunFinalizers();
            var built = run.Build();
            if (built.HasBlockers) refused.Add($"{mode}: " + string.Join("; ", built.Diagnostics.Select(d => d.Message)));
            // The second conversion writes no copy of its own: every file the new mod gets is one it loads.
            if (mode.IsNewMod())
            {
                var used = built.Result.Containers.SelectMany(c => c.FileEntries())
                    .Select(e => GamePath.NormalizeLocal(e.Local)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var written = built.Files.Where(f => f.Operation != LocalFileOperation.Delete)
                    .Select(f => GamePath.NormalizeLocal(f.Destination)).ToList();
                if (written.Count != written.Distinct(StringComparer.OrdinalIgnoreCase).Count() || !written.All(used.Contains))
                    refused.Add($"{mode}: files written that nothing loads: {string.Join(", ", written.Where(w => !used.Contains(w)))}");
            }
        }
        Assert.True(refused.Count == 0, string.Join(" | ", refused));

        var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
        var merger  = new ModPlanMerger(context);
        foreach (var slot in new[] { GearSlot.Body, GearSlot.Legs })
        {
            var entry = merger.Add($"{slot}", [$"e0100 {slot}"],
                ctx => new GearConversionPlanner(game).Plan(ctx, Swap(slot, 100, 300)));
            Assert.True(!entry.Rejected, $"{slot}: " + string.Join("; ", entry.Diagnostics.Select(d => d.Message)));
        }

        context.RunFinalizers();
        var merged = merger.Build();
        Assert.True(!merged.HasBlockers, string.Join("; ", merged.Diagnostics.Select(d => d.Message)));
        // Each slot's conversion found the other still loading what they share; with both gone, nothing does.
        var changes = merged.Entries.SelectMany(e => ((GearConversionPlan)e.Plan!).Changes).Select(c => c.To).ToList();
        Assert.True(changes.All(c => !c.Contains("stays as well")), string.Join("; ", changes));
        GearConversionExecutor.ApplyInPlace(merged, mod.Path);
        var files = PenumbraMod.Load(mod.Path).Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.True(files.Keys.All(k => !k.StartsWith("chara/equipment/e0100/", StringComparison.Ordinal)),
            $"nothing of the source is left: {string.Join(", ", files.Keys)}");
        var loaded = files.Values.Select(GamePath.NormalizeLocal).ToHashSet();
        var unused = Directory.EnumerateFiles(mod.Path, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(mod.Path, f))
            .Where(f => f != "meta.json" && !loaded.Contains(GamePath.NormalizeLocal(f))).ToList();
        Assert.True(unused.Count == 0, $"no file is left that nothing loads: {string.Join(", ", unused)}");
        return files;
    }

    /// <summary>
    /// Two conversions of the same item cannot both happen. The second is rejected, and the
    /// definition must come back to exactly what the first left behind — a half-applied second
    /// conversion would be worse than either outcome.
    /// </summary>
    private static void MergeRejectsOverlap()
    {
        using var mod = TwoItemMod();
        var game = StandardGame();

        string Run(bool withOverlap)
        {
            var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
            var merger  = new ModPlanMerger(context);
            merger.Add("body → 300", ["chara/equipment/e0100"],
                ctx => new GearConversionPlanner(game).Plan(ctx, Swap(GearSlot.Body, 100, 300)));
            if (withOverlap)
            {
                var second = merger.Add("body → 500", ["chara/equipment/e0100"],
                    ctx => new GearConversionPlanner(game).Plan(ctx, Swap(GearSlot.Body, 100, 500)));
                Assert.True(second.Rejected, "converting the same item twice must be rejected");
                Assert.True(second.Diagnostics.Any(d => d.Code == "queue_conflict" && d.IsBlocker),
                    string.Join("; ", second.Diagnostics.Select(d => d.Message)));
            }

            context.RunFinalizers();
            var merged = merger.Build();
            Assert.Equal(withOverlap, merged.HasBlockers);
            return ModFingerprint.DefinitionHash(merged.Result);
        }

        // The rejected conversion left nothing behind: both runs produce the same definition.
        Assert.Equal(Run(withOverlap: false), Run(withOverlap: true));
    }

    /// <summary>
    /// The promise of the additive mode is that the source item still works afterwards and the
    /// mod's existing toggles govern both. That means: no file is moved or deleted, every source
    /// key survives, the target keys land in the same containers, a file that needs no rewrite is
    /// shared by both keys, one that does gets a second copy, and the source metadata stays.
    /// </summary>
    private static void AddToModKeepsSource()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Shared",
             "DefaultData":{
              "Files":{
               "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
               "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl",
               "{{{root}}}/texture/v01_c0201e0100_top_d.tex":"top_d.tex"},
              "Manipulations":[
               {"Type":"Eqp","Manipulation":{"Entry":123,"SetId":100,"Slot":"Body"}}]},
             "Groups":[{"Name":"Imc","Type":"Imc","Id":"{{{G2}}}",
                        "Identifier":{"PrimaryId":100,"SecondaryId":0,"Variant":1,
                                      "ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"},
                        "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,
                                        "AttributeMask":63,"SoundId":0},
                        "Options":[{"Id":"{{{O1}}}","Name":"Bow","AttributeMask":1}]}]}
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl($"{root}/texture/v01_c0201e0100_top_d.tex"));
        mod.File("top_d.tex", [1]);

        var game = StandardGame();
        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1),
            ConversionOutputMode.AddToMod);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));

        // Nothing leaves: an additive plan only ever writes.
        Assert.True(plan.Files.All(f => f.Operation == LocalFileOperation.Write),
            string.Join("; ", plan.Files.Select(f => $"{f.Operation} {f.Destination}")));

        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        var result = PenumbraMod.Load(mod.Path);
        var files  = result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);

        // Both items are present, in the same container.
        Assert.True(files.ContainsKey($"{root}/model/c0201e0100_top.mdl"), "the original model keeps its key");
        Assert.True(files.ContainsKey("chara/equipment/e0300/model/c0201e0300_top.mdl"), "the converted model is added");

        // The texture has no embedded paths, so one file serves both keys.
        Assert.Equal("top_d.tex", files[$"{root}/texture/v01_c0201e0100_top_d.tex"]);
        Assert.Equal("top_d.tex", files["chara/equipment/e0300/texture/v01_c0201e0300_top_d.tex"]);

        // The model does, so the converted copy is a separate file and the original is untouched.
        var convertedModel = files["chara/equipment/e0300/model/c0201e0300_top.mdl"];
        Assert.True(!string.Equals(convertedModel, "top.mdl", StringComparison.OrdinalIgnoreCase),
            "the converted model must not overwrite the original");
        Assert.Equal("/mt_c0201e0100_top_a.mtrl",
            MdlFile.Read(File.ReadAllBytes(Path.Combine(mod.Path, "top.mdl"))).Strings.First(s => s.EndsWith(".mtrl")));

        // The source's own metadata survives next to the converted item's.
        var eqp = result.Default.Manipulations!.OfType<JsonObject>()
            .Where(m => m["Type"]!.GetValue<string>() == "Eqp")
            .Select(m => m["Manipulation"]!["SetId"]!.GetValue<int>())
            .Order().ToArray();
        Assert.Equal(new[] { 100, 300 }, eqp);

        // One IMC group cannot drive two items, so the converted one got its own copy and said so.
        Assert.Equal(2, result.Groups.Count(g => g.IsImc));
        Assert.Equal(100, result.Groups[0].Node["Identifier"]!["PrimaryId"]!.GetValue<int>());
        Assert.Equal(300, result.Groups[1].Node["Identifier"]!["PrimaryId"]!.GetValue<int>());
        Assert.True(!string.Equals(result.Groups[0].Node["Id"]!.GetValue<string>(),
                                   result.Groups[1].Node["Id"]!.GetValue<string>(), StringComparison.Ordinal),
            "the duplicated group needs its own identity");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "additive_imc_group_duplicated"),
            "the one thing additive mode cannot share has to be called out");
    }

    private static void AccessoryToEquipment()
    {
        using var mod = new TempDir();
        mod.Json("meta.json", """
            {"FileVersion":4,"Name":"Ring",
             "DefaultData":{"Files":{
               "chara/accessory/a0050/model/c0101a0050_rir.mdl":"ring.mdl",
               "chara/accessory/a0050/material/v0001/mt_c0101a0050_rir_a.mtrl":"ring.mtrl"},
              "Manipulations":[{"Type":"GlobalEqp","Manipulation":{"Type":"DoNotHideRingR","Condition":50}}]}}
            """);
        mod.File("ring.mdl", TestAssets.CreateMdl(material: "/mt_c0101a0050_rir_a.mtrl"));
        mod.File("ring.mtrl", Mtrl("chara/accessory/a0050/texture/v01_c0101a0050_rir_d.tex"));
        var game = new FakeGame();
        game.Files["chara/accessory/a0050/texture/v01_c0101a0050_rir_d.tex"] = [1];
        game.Files["chara/accessory/a0050/a0050.imc"] = Imc(1, 3, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));

        var request = new GearConversionRequest(new GearItem(GearSlot.RFinger, 50, 1), new GearItem(GearSlot.Head, 60, 1),
            ConversionOutputMode.NewMod);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "metadata_not_transferable"));
        Assert.Equal("chara/equipment/e0060/model/c0101e0060_met.mdl",
            plan.GamePathMap["chara/accessory/a0050/model/c0101a0050_rir.mdl"]);
        using var output = new TempDir(create: false);
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Ring Hat");
        var converted = PenumbraMod.Load(output.Path);
        var imc = converted.Default.Manipulations!.OfType<JsonObject>().Single(m => m["Type"]!.GetValue<string>() == "Imc");
        Assert.Equal("Equipment", imc["Manipulation"]!["ObjectType"]!.GetValue<string>());
        Assert.True(!converted.Default.Manipulations!.OfType<JsonObject>().Any(m => m["Type"]!.GetValue<string>() == "GlobalEqp"));
        var issues = GearConversionVerifier.Verify(output.Path, request.Target, request.Source, game);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
    }

    /// <summary>
    /// A necklace's parts are switched only by atr_nv_ tags, so a cloak's atr_tv_ tags have to follow
    /// it into the Neck slot, or its IMC toggles silently stop working. A tag keeps its suffix and so
    /// its IMC bit: the retargeted IMC group's option masks still line up. Tags of other families,
    /// suffixes past _j, custom atrx_ tags and the game's own names stay, and so do the parts' masks.
    /// The model's atrx_ toggles (Atr entries for the item) follow it to the new slot and set.
    /// </summary>
    private static void BodyToNeckPartTags()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        string[] tags = ["atr_tv_a", "atr_tv_b", "atr_tv_c", "atr_tv_d", "atr_gv_b", "atrx_glow", "atr_nek", "atr_tv_k"];
        uint[] masks = [1, 2, 4, 8, 16 | 1, 32, 64 | 2, 128];
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Cloak",
             "DefaultData":{
              "Files":{
               "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
               "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl"},
              "Manipulations":[
               {"Type":"Atr","Manipulation":{"Entry":false,"Slot":"Body","Id":100,"Attribute":"atrx_glow","GenderRaceCondition":"Unknown"}},
               {"Type":"Atr","Manipulation":{"Entry":false,"Slot":"Body","Id":null,"Attribute":"atrx_all","GenderRaceCondition":"Unknown"}}]},
             "Groups":[
              {"Type":"Imc","Id":"{{{G2}}}","Name":"Parts","AllVariants":true,"OnlyAttributes":true,"DefaultSettings":15,
               "Identifier":{"PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"},
               "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":1},
               "Options":[{"Id":"{{{O1}}}","Name":"A","AttributeMask":1},{"Id":"{{{O2}}}","Name":"B","AttributeMask":2},
                          {"Id":"{{{O3}}}","Name":"C","AttributeMask":4},{"Id":"{{{O4}}}","Name":"D","AttributeMask":8}]},
              {"Type":"Multi","Id":"{{{G3}}}","Name":"Glow","Options":[{"Id":"{{{O5}}}","Name":"On","Manipulations":[
               {"Type":"Atr","Manipulation":{"Entry":true,"Slot":"Body","Id":100,"Attribute":"atrx_glow","GenderRaceCondition":"Unknown"}}]}]}]}
            """);
        mod.File("top.mdl", TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl"], partsPerMesh: tags.Length,
            attributes: tags, partMasks: masks));
        mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));
        var game = StandardGame();
        game.Files["chara/accessory/a0060/a0060.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/common/texture/white.tex"] = [1];

        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Neck, 60, 1),
            ConversionOutputMode.InPlace);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "atr_tv_a>atr_nv_a", "atr_tv_b>atr_nv_b", "atr_tv_c>atr_nv_c", "atr_tv_d>atr_nv_d" },
            plan.Changes.Where(c => c.Category == "Part tag").Select(c => $"{c.From}>{c.To}").ToArray());
        // The game itself switches only _a on an accessory; the rest relies on Penumbra.
        var note = plan.Diagnostics.Single(d => d.Code == "accessory_part_tags").Message;
        Assert.True(note.Contains("atr_nv_b, atr_nv_c, atr_nv_d") && !note.Contains("atr_nv_a") &&
                    note.Contains("Enable Custom Shape and Attribute Support"), note);

        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        var result = PenumbraMod.Load(mod.Path);
        var files = result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        var model = MdlFile.Read(File.ReadAllBytes(Path.Combine(mod.Path,
            GamePath.ToLocal(files["chara/accessory/a0060/model/c0201a0060_nek.mdl"]))));
        Assert.Equal(new[] { "atr_nv_a", "atr_nv_b", "atr_nv_c", "atr_nv_d", "atr_gv_b", "atrx_glow", "atr_nek", "atr_tv_k" },
            model.Attributes.ToArray());
        Assert.Equal(masks, model.Submeshes.Select(s => s.AttributeMask).ToArray());
        Assert.Equal("/mt_c0201a0060_nek_a.mtrl", model.Materials.Single());
        Assert.True(model.Strings.All(s => !s.StartsWith("atr_tv_", StringComparison.Ordinal) || s == "atr_tv_k"),
            string.Join(", ", model.Strings));

        // The IMC group now drives the necklace with the same option masks.
        var parts = result.Groups.Single(g => g.IsImc).Node;
        Assert.Equal("Accessory|Neck|60", $"{parts["Identifier"]!["ObjectType"]}|{parts["Identifier"]!["EquipSlot"]}|{parts["Identifier"]!["PrimaryId"]}");
        Assert.Equal(new[] { 1, 2, 4, 8 }, parts["Options"]!.AsArray().Select(o => o!["AttributeMask"]!.GetValue<int>()).ToArray());

        // Atr entries for the item move with it, in the default data and in options alike; one for
        // every body in the game is not about this item and stays.
        static string[] Atr(ModContainer container)
            => (container.Manipulations?.OfType<JsonObject>() ?? [])
                .Where(m => m["Type"]!.GetValue<string>() == "Atr").Select(m => m["Manipulation"]!)
                .Select(m => $"{m["Slot"]} {(m["Id"] is { } id ? id.ToJsonString() : "any")} {m["Attribute"]} {m["Entry"]}")
                .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Body any atrx_all false", "Neck 60 atrx_glow false" }, Atr(result.Default));
        Assert.Equal(new[] { "Neck 60 atrx_glow true" }, Atr(result.Groups.Single(g => g.Name == "Glow").Containers.Single()));

        var issues = GearConversionVerifier.Verify(mod.Path, request.Target, request.Source, game);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
    }

    /// <summary>
    /// The other way round: an earring's atr_ev_ tags become a top's atr_tv_ tags, in every model the
    /// mod ships. An old version 5 model is renamed too: the names are equally long, so its string
    /// table is edited in place. A top switches all ten suffixes itself, so Penumbra is not needed.
    /// </summary>
    private static void AccessoryToGearPartTags()
    {
        using var mod = new TempDir();
        const string root = "chara/accessory/a0050";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Earring",
             "DefaultData":{"Files":{
              "{{{root}}}/model/c0201a0050_ear.mdl":"ear.mdl",
              "{{{root}}}/material/v0001/mt_c0201a0050_ear_a.mtrl":"ear.mtrl"}},
             "Groups":[
              {"Type":"Imc","Id":"{{{G2}}}","Name":"Parts",
               "Identifier":{"PrimaryId":50,"SecondaryId":0,"Variant":1,"ObjectType":"Accessory","EquipSlot":"Ears","BodySlot":"Unknown"},
               "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1,"SoundId":0},
               "Options":[{"Id":"{{{O1}}}","Name":"Chain","AttributeMask":2}]},
              {"Type":"Single","Id":"{{{G3}}}","Name":"Men","Options":[{"Id":"{{{O2}}}","Name":"On","Files":{
               "{{{root}}}/model/c0101a0050_ear.mdl":"ear_m.mdl"}}]}]}
            """);
        string[] tags = ["atr_ev_a", "atr_ev_b", "atr_rv_a", "atr_ear"];
        uint[] masks = [1, 2, 4 | 1, 8];
        mod.File("ear.mdl", TestAssets.CreateMultiMeshMdl(["/mt_c0201a0050_ear_a.mtrl"], partsPerMesh: tags.Length,
            attributes: tags, partMasks: masks));
        var old = TestAssets.CreateMultiMeshMdl(["/mt_c0201a0050_ear_a.mtrl"], partsPerMesh: tags.Length,
            attributes: tags, partMasks: masks);
        BinaryPrimitives.WriteUInt32LittleEndian(old, MdlFile.Version5);
        mod.File("ear_m.mdl", old);
        mod.File("ear.mtrl", Mtrl("chara/common/texture/white.tex"));
        var game = StandardGame();
        game.Files[$"{root}/a0050.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/common/texture/white.tex"] = [1];

        var request = new GearConversionRequest(new GearItem(GearSlot.Ears, 50, 1), new GearItem(GearSlot.Body, 300, 1),
            ConversionOutputMode.NewMod);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.All(d => d.Code is not ("accessory_part_tags" or "part_tags_not_merged")),
            string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "atr_ev_a>atr_tv_a", "atr_ev_b>atr_tv_b", "atr_ev_a>atr_tv_a", "atr_ev_b>atr_tv_b" },
            plan.Changes.Where(c => c.Category == "Part tag").Select(c => $"{c.From}>{c.To}").ToArray());

        using var output = new TempDir(create: false);
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Earring Top");
        var converted = PenumbraMod.Load(output.Path);
        var model = MdlFile.Read(File.ReadAllBytes(Path.Combine(output.Path, GamePath.ToLocal(converted.Default.FileEntries()
            .Single(e => GamePath.Normalize(e.Key) == "chara/equipment/e0300/model/c0201e0300_top.mdl").Local))));
        Assert.Equal(new[] { "atr_tv_a", "atr_tv_b", "atr_rv_a", "atr_ear" }, model.Attributes.ToArray());
        Assert.Equal(masks, model.Submeshes.Select(s => s.AttributeMask).ToArray());

        var oldModel = File.ReadAllBytes(Path.Combine(output.Path, GamePath.ToLocal(converted.Groups.Single(g => g.Name == "Men")
            .Containers.Single().FileEntries()
            .Single(e => GamePath.Normalize(e.Key) == "chara/equipment/e0300/model/c0101e0300_top.mdl").Local)));
        Assert.Equal(MdlFile.Version5, BinaryPrimitives.ReadUInt32LittleEndian(oldModel));
        Assert.Equal(old.Length, oldModel.Length);
        Assert.Equal(new[] { "atr_tv_a", "atr_tv_b", "atr_rv_a", "atr_ear" },
            ResourceReferences.ReadMdlStrings(oldModel).Where(s => s.StartsWith("atr", StringComparison.Ordinal)).ToArray());

        var parts = converted.Groups.Single(g => g.IsImc).Node;
        Assert.Equal("Equipment|Body|300", $"{parts["Identifier"]!["ObjectType"]}|{parts["Identifier"]!["EquipSlot"]}|{parts["Identifier"]!["PrimaryId"]}");
        Assert.Equal(1, parts["DefaultEntry"]!["AttributeMask"]!.GetValue<int>());
        Assert.Equal(2, parts["Options"]![0]!["AttributeMask"]!.GetValue<int>());
        var issues = GearConversionVerifier.Verify(output.Path, request.Target, request.Source, game);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
    }

    /// <summary>
    /// A model with the target slot's tag beside the source's ends up with it once: every part that
    /// had either carries it, so the IMC bit switches all of them. Only a rebuilt model can merge
    /// two attributes, which a version 5 one cannot be; it keeps that tag and the plan says so.
    /// </summary>
    private static void PartTagMerge()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Both",
             "DefaultData":{"Files":{
              "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
              "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl"}},
             "Groups":[{"Type":"Single","Id":"{{{G2}}}","Name":"Men","Options":[{"Id":"{{{O1}}}","Name":"On","Files":{
              "{{{root}}}/model/c0101e0100_top.mdl":"top_m.mdl"}}]}]}
            """);
        string[] tags = ["atr_tv_a", "atr_nv_a", "atr_tv_b"];
        uint[] masks = [1, 2, 4, 1 | 2 | 4];
        var current = TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl"], partsPerMesh: masks.Length,
            attributes: tags, partMasks: masks);
        mod.File("top.mdl", current);
        var old = TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl"], partsPerMesh: masks.Length,
            attributes: tags, partMasks: masks);
        BinaryPrimitives.WriteUInt32LittleEndian(old, MdlFile.Version5);
        mod.File("top_m.mdl", old);
        mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));
        var game = StandardGame();
        game.Files["chara/accessory/a0060/a0060.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/common/texture/white.tex"] = [1];

        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Neck, 60, 1),
            ConversionOutputMode.NewMod);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        var renames = plan.Changes.Where(c => c.Category == "Part tag").Select(c => $"{c.From}>{c.To}")
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "atr_tv_a>atr_nv_a (merged with the atr_nv_a the model already had)", "atr_tv_b>atr_nv_b",
            "atr_tv_b>atr_nv_b" }, renames);
        var kept = plan.Diagnostics.Single(d => d.Code == "part_tags_not_merged").Message;
        Assert.True(kept.Contains("top_m.mdl") && kept.Contains("atr_tv_a") && kept.Contains("version 5"), kept);
        Assert.True(plan.Diagnostics.Single(d => d.Code == "accessory_part_tags").Message.Contains("atr_nv_b"));

        using var output = new TempDir(create: false);
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Both Necklace");
        var converted = PenumbraMod.Load(output.Path);
        var merged = MdlFile.Read(File.ReadAllBytes(Path.Combine(output.Path, GamePath.ToLocal(converted.Default.FileEntries()
            .Single(e => GamePath.Normalize(e.Key) == "chara/accessory/a0060/model/c0201a0060_nek.mdl").Local))));
        Assert.Equal(new[] { "atr_nv_a", "atr_nv_b" }, merged.Attributes.ToArray());
        Assert.Equal(new uint[] { 1, 1, 2, 3 }, merged.Submeshes.Select(s => s.AttributeMask).ToArray());
        Assert.Equal(1, merged.Strings.Count(s => s == "atr_nv_a"));
        Assert.True(merged.Strings.All(s => !s.StartsWith("atr_tv_", StringComparison.Ordinal)), string.Join(", ", merged.Strings));
        Assert.True(merged.Write().AsSpan(merged.DataOffset).SequenceEqual(current.AsSpan(MdlFile.Read(current).DataOffset)),
            "vertex and index data are unchanged");

        var oldModel = File.ReadAllBytes(Path.Combine(output.Path, GamePath.ToLocal(converted.Groups.Single()
            .Containers.Single().FileEntries()
            .Single(e => GamePath.Normalize(e.Key) == "chara/accessory/a0060/model/c0101a0060_nek.mdl").Local)));
        Assert.Equal(new[] { "atr_tv_a", "atr_nv_a", "atr_nv_b" },
            ResourceReferences.ReadMdlStrings(oldModel).Where(s => s.StartsWith("atr", StringComparison.Ordinal)).ToArray());
    }

    private static void EqdpForRaceModels()
    {
        using var mod = new TempDir();
        const string src = "chara/equipment/e0349";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Skirt",
             "DefaultData":{"Files":{"{{{src}}}/model/c0201e0349_dwn.mdl":"female.mdl"}},
             "Groups":[{"Name":"meow","Type":"Single","Options":[{"Name":"on","Files":{
               "{{{src}}}/model/c1801e0349_dwn.mdl":"viera.mdl",
               "{{{src}}}/material/v0001/mt_c1801e0349_dwn_a.mtrl":"viera.mtrl"}}]}]}
            """);
        mod.File("viera.mdl", TestAssets.CreateMdl(material: "/mt_c1801e0349_dwn_a.mtrl"));
        mod.File("viera.mtrl", Mtrl("chara/common/texture/white.tex"));
        mod.File("female.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0349_dwn_a.mtrl"));

        var game = new FakeGame();
        game.Files[$"{src}/e0349.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        // Midlander women have their own vanilla skirt; the bracelet has no female model at all.
        game.Files["chara/xls/charadb/equipmentdeformerparameter/c0201.eqdp"] = Eqdp((349, 0b11 << 6));
        game.Files["chara/xls/charadb/accessorydeformerparameter/c0201.eqdp"] = Eqdp((130, 0));
        game.Files[$"{src}/material/v0001/mt_c0201e0349_dwn_a.mtrl"] = Mtrl("chara/common/texture/white.tex");
        game.Files["chara/common/texture/white.tex"] = [1];

        var request = new GearConversionRequest(new GearItem(GearSlot.Legs, 349, 1), new GearItem(GearSlot.Wrists, 130, 1),
            ConversionOutputMode.NewMod);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));

        static JsonObject? EqdpFor(ModContainer container, ushort race)
            => container.Manipulations?.OfType<JsonObject>().SingleOrDefault(m =>
                m["Type"]!.GetValue<string>() == "Eqdp" && m["Manipulation"] is JsonObject e &&
                Json.GetInt(e["SetId"], 0) == 130 &&
                GenderRaces.TryParse(Json.GetString(e["Race"]), Json.GetString(e["Gender"]), out var code) && code == race);

        // The mod's female skirt is told to the game as the bracelet's female model; the source's
        // entry (model and material) carries over.
        var defaults = plan.Result.Default;
        Assert.True(defaults.Files!.ContainsKey("chara/accessory/a0130/model/c0201a0130_wrs.mdl"), "The model is converted.");
        Assert.True(!defaults.Files.Any(p => p.Key.Contains("/c0101")), "No model is added for a race the mod does not cover.");
        var female = EqdpFor(defaults, 201) ?? throw new Exception("No EQDP entry for Midlander women.");
        Assert.Equal(3, Json.GetInt(female["Manipulation"]!["Entry"], 0) >> GearSlot.Wrists.EqdpShift() & 3);

        // A model only an option ships gets its entry in that option, material bit included.
        var option = plan.Result.Groups.Single().Containers.Single();
        Assert.True(EqdpFor(defaults, 1801) == null, "The option-only model does not change the default.");
        var viera = EqdpFor(option, 1801) ?? throw new Exception("No EQDP entry for Viera women in the option.");
        Assert.Equal(3, Json.GetInt(viera["Manipulation"]!["Entry"], 0) >> GearSlot.Wrists.EqdpShift() & 3);
    }

    /// <summary>
    /// A race the source has no model for shows the mod's model through its fallback (Miqo'te
    /// women the Midlander women's one). Where the target has a model of its own for that race,
    /// its EQDP entry is switched off so the race keeps seeing the converted model. A race the
    /// source had a model of its own for, and one the target has none for either, are left alone.
    /// </summary>
    private static void EqdpForFallbackRaces()
    {
        using var mod = new TempDir();
        const string src = "chara/equipment/e0168";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Top",
             "DefaultData":{"Files":{
               "{{{src}}}/model/c0201e0168_top.mdl":"top.mdl",
               "{{{src}}}/material/v0001/mt_c0201e0168_top_a.mtrl":"top.mtrl"} } }
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0168_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));

        var game = new FakeGame();
        game.Files[$"{src}/e0168.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/equipment/e0300/e0300.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/common/texture/white.tex"] = [1];
        void Eqdps(ushort race, ushort source, ushort target)
            => game.Files[$"chara/xls/charadb/equipmentdeformerparameter/c{race:D4}.eqdp"] = Eqdp((168, source), (300, target));
        Eqdps(101, 0b1100, 0b1100);
        Eqdps(201, 0b1100, 0b1100);
        Eqdps(801, 0, 0b1100);   // falls back to the mod's model; the target has its own
        Eqdps(1001, 0b1100, 0b1100); // has its own source model, which the mod leaves vanilla
        Eqdps(1401, 0, 0);       // falls back on both

        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 168, 1), new GearItem(GearSlot.Body, 300, 1),
            ConversionOutputMode.NewMod);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));

        var entries = (plan.Result.Default.Manipulations?.OfType<JsonObject>() ?? [])
            .Where(m => m["Type"]!.GetValue<string>() == "Eqdp").Select(m => m["Manipulation"]!)
            .Select(m => $"{m["Race"]} {m["Gender"]} {Json.GetInt(m["Entry"], -1)}").ToArray();
        Assert.Equal(new[] { "Miqote Female 0" }, entries);
        Assert.True(plan.Changes.Any(c => c.From.Contains("shows the mod's") && c.From.Contains("Midlander")),
            string.Join("; ", plan.Changes.Select(c => c.From)));
    }

    /// <summary>
    /// Every one of the game's left ring models loads the right ring's material. A right ring
    /// retexture made a left ring one keeps the _rir name the target's own model asks for (and
    /// says it changes the right ring too); a converted model names its own material, which keeps
    /// the unique _ril name. The other way, a left ring retexture is a _rir material, and it
    /// becomes the target slot's own name rather than _rir_nek.
    /// </summary>
    private static void LeftRingMaterials()
    {
        using var mod = new TempDir();
        mod.Json("meta.json", """
            {"FileVersion":4,"Name":"Ring",
             "DefaultData":{"Files":{
               "chara/accessory/a0050/material/v0001/mt_c0101a0050_rir_a.mtrl":"ring.mtrl"}}}
            """);
        mod.File("ring.mtrl", Mtrl("chara/common/texture/white.tex"));
        var game = new FakeGame();
        game.Files["chara/common/texture/white.tex"] = [1];
        foreach (var set in new[] { 50, 60 })
            game.Files[$"chara/accessory/a{set:D4}/a{set:D4}.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));

        var toLeft = new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.RFinger, 50, 1), new GearItem(GearSlot.LFinger, 60, 1), ConversionOutputMode.NewMod));
        Assert.True(!toLeft.HasBlockers, string.Join("; ", toLeft.Diagnostics.Select(d => d.Message)));
        Assert.Equal("chara/accessory/a0060/material/v0001/mt_c0101a0060_rir_a.mtrl",
            toLeft.GamePathMap["chara/accessory/a0050/material/v0001/mt_c0101a0050_rir_a.mtrl"]);
        Assert.True(toLeft.Diagnostics.Any(d => d.Code == "left_ring_shared_material"));

        var fromLeft = new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.LFinger, 50, 1), new GearItem(GearSlot.Neck, 60, 1), ConversionOutputMode.NewMod));
        Assert.True(!fromLeft.HasBlockers, string.Join("; ", fromLeft.Diagnostics.Select(d => d.Message)));
        Assert.Equal("chara/accessory/a0060/material/v0001/mt_c0101a0060_nek_a.mtrl",
            fromLeft.GamePathMap["chara/accessory/a0050/material/v0001/mt_c0101a0050_rir_a.mtrl"]);

        // With the model shipped, the converted model and its material agree on _ril.
        using var withModel = new TempDir();
        withModel.Json("meta.json", """
            {"FileVersion":4,"Name":"Ring",
             "DefaultData":{"Files":{
               "chara/accessory/a0050/model/c0101a0050_rir.mdl":"ring.mdl",
               "chara/accessory/a0050/material/v0001/mt_c0101a0050_rir_a.mtrl":"ring.mtrl"}}}
            """);
        withModel.File("ring.mdl", TestAssets.CreateMdl(material: "/mt_c0101a0050_rir_a.mtrl"));
        withModel.File("ring.mtrl", Mtrl("chara/common/texture/white.tex"));
        var modelPlan = new GearConversionPlanner(game).Plan(withModel.Path, new GearConversionRequest(
            new GearItem(GearSlot.RFinger, 50, 1), new GearItem(GearSlot.LFinger, 60, 1), ConversionOutputMode.NewMod));
        Assert.True(!modelPlan.HasBlockers, string.Join("; ", modelPlan.Diagnostics.Select(d => d.Message)));
        Assert.Equal("chara/accessory/a0060/material/v0001/mt_c0101a0060_ril_a.mtrl",
            modelPlan.GamePathMap["chara/accessory/a0050/material/v0001/mt_c0101a0050_rir_a.mtrl"]);
        Assert.True(modelPlan.Diagnostics.All(d => d.Code != "left_ring_shared_material"));
    }

    private static void EmptyPlanWithoutModContent()
    {
        using var mod = new TempDir();
        mod.Json("meta.json", """
            {"FileVersion":4,"Name":"Legs","DefaultData":{"Files":{"chara/equipment/e0200/model/c0201e0200_dwn.mdl":"legs.mdl"}}}
            """);
        mod.File("legs.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0200_dwn_a.mtrl"));
        // The game has e0100 body models, but the mod never touches them.
        var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1), ConversionOutputMode.NewMod));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "empty_plan" && d.IsBlocker));
    }

    private static void InPlaceV4ImcGroupAndSwaps()
    {
        using var mod = new TempDir();
        const string root = "chara/equipment/e0100";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Imc Top",
             "DefaultData":{
               "Files":{"{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
                        "{{{root}}}/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl",
                        "{{{root}}}/texture/v01_c0201e0100_top_m.tex":"gone.tex"},
               "FileSwaps":{"{{{root}}}/texture/v01_c0201e0100_top_d.tex":"chara/common/texture/white.tex"}},
             "Groups":[
               {"Type":"Imc","Id":"{{{G2}}}","Name":"Parts",
                "Identifier":{"PrimaryId":100,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"},
                "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0},
                "Options":[{"Id":"{{{O1}}}","Name":"Hood","AttributeMask":1}]},
               {"Type":"Imc","Id":"{{{G3}}}","Name":"Unrelated",
                "Identifier":{"PrimaryId":555,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Body","BodySlot":"Unknown"},
                "DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0},
                "Options":[{"Id":"{{{O2}}}","Name":"x","AttributeMask":1}]}]}
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl($"{root}/texture/v01_c0201e0100_top_d.tex", $"{root}/texture/v01_c0201e0100_top_m.tex"));

        var game = StandardGame();
        game.Files["chara/common/texture/white.tex"] = [1];
        game.Files[$"{root}/texture/v01_c0201e0100_top_m.tex"] = [1];
        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1),
            ConversionOutputMode.InPlace);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "missing_local_file"), "missing files are reported");
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);

        var meta = Read(mod.Path, "meta.json");
        Assert.Equal(4, meta["FileVersion"]!.GetValue<int>());
        Assert.Equal(G1, meta["Identifier"]!.GetValue<string>());
        Assert.True(!File.Exists(Path.Combine(mod.Path, "default_mod.json")));
        var files = (JsonObject)meta["DefaultData"]!["Files"]!;
        Assert.True(files.ContainsKey("chara/equipment/e0300/model/c0201e0300_top.mdl"));
        Assert.True(!files.ContainsKey($"{root}/model/c0201e0100_top.mdl"));
        Assert.True(files.ContainsKey($"{root}/texture/v01_c0201e0100_top_m.tex"), "missing-file entries are left alone");
        var swaps = (JsonObject)meta["DefaultData"]!["FileSwaps"]!;
        Assert.Equal("chara/common/texture/white.tex", swaps["chara/equipment/e0300/texture/v01_c0201e0300_top_d.tex"]!.GetValue<string>());

        var parts = meta["Groups"]![0]!;
        Assert.Equal(300, parts["Identifier"]!["PrimaryId"]!.GetValue<int>());
        Assert.Equal(1, parts["Identifier"]!["Variant"]!.GetValue<int>());
        Assert.True(parts["AllVariants"]!.GetValue<bool>(), "a two-variant target is covered by one group");
        Assert.Equal(555, meta["Groups"]![1]!["Identifier"]!["PrimaryId"]!.GetValue<int>());
        // The material now points at the retargeted swap key and the untouched vanilla mask.
        var material = File.ReadAllBytes(Path.Combine(mod.Path,
            GamePath.ToLocal(files["chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl"]!.GetValue<string>())));
        Assert.Equal(new[] { "chara/equipment/e0300/texture/v01_c0201e0300_top_d.tex", $"{root}/texture/v01_c0201e0100_top_m.tex" },
            MtrlFile.ReadTexturePaths(material).ToArray());
        var issues = GearConversionVerifier.Verify(mod.Path, request.Target, null, game);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
    }

    private static void InPlaceTargetConflict()
    {
        using var mod = new TempDir();
        mod.Json("meta.json", """
            {"FileVersion":4,"Name":"Two tops","DefaultData":{"Files":{
              "chara/equipment/e0100/model/c0201e0100_top.mdl":"a.mdl",
              "chara/equipment/e0300/model/c0201e0300_top.mdl":"b.mdl"}}}
            """);
        mod.File("a.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("b.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0300_top_a.mtrl"));
        var plan = new GearConversionPlanner(StandardGame()).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.Body, 100, 1), new GearItem(GearSlot.Body, 300, 1), ConversionOutputMode.InPlace));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "target_conflict" && d.IsBlocker));
    }

    // ── The converted item's own option ─────────────────────────────────────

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
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.All(d => d.Code != "converted_option_refused"),
            string.Join("; ", plan.Diagnostics.Select(d => d.Message)));

        // The Parts window finds the model in its new option, with the file it came from.
        var output = GearOutputModels.Collect(plan, mod.Path).Single();
        Assert.Equal("Body / Target body", output.Options.Single());
        Assert.Equal(new ConvertedOptionPlacement("Body", "Target body", TurnedMulti: true, NewGroup: false), plan.ConvertedPlacement);
        Assert.True(output.SourceFile != null, "the model's source file follows it into the option");

        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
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
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "converted_option_refused"), "the plan says why nothing moved");

        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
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
        Assert.True(!plan.HasBlockers, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.ConvertedPlacement != null, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));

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
            Assert.True(!plan.HasBlockers && plan.ConvertedPlacement != null, form + ": " + string.Join("; ", plan.Diagnostics.Select(d => d.Message)));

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
        Assert.True(!plan.HasBlockers && plan.ConvertedPlacement != null, string.Join("; ", plan.Diagnostics.Select(d => d.Message)));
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

    /// <summary>
    /// A swap loads the game's file. What the mod has at the swapped path is another item's and is left out of a new mod with
    /// only the converted hair; what the game's file loads in turn comes along.
    /// </summary>
    private static void KeepsWhatASwapLoads()
    {
        const string hair = "chara/human/c0201/obj/hair/h0005";
        const string other = "chara/human/c0201/obj/hair/h0010";
        using var directory = new TempDir();
        directory.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Hair","DefaultData":{
              "Files":{"{{{other}}}/texture/norm.tex":"a.tex","{{{other}}}/texture/mask.tex":"a.tex","{{{other}}}/material/v0001/mt_b.mtrl":"b.mtrl"},
              "FileSwaps":{"{{{hair}}}/texture/norm.tex":"{{{other}}}/texture/norm.tex","{{{hair}}}/material/v0001/mt_a.mtrl":"{{{other}}}/material/v0001/mt_b.mtrl"} } }
            """);
        directory.File("a.tex", [1]);
        directory.File("b.mtrl", Mtrl($"{other}/texture/norm.tex"));
        CustomizationOutput.KeepOnly(directory.Path, [$"{hair}/texture/norm.tex", $"{hair}/material/v0001/mt_a.mtrl"],
            new CustomizationPathEndpoint(AssetKind.Hair, 201, 5), game: path => path == $"{other}/material/v0001/mt_b.mtrl" ? Mtrl($"{other}/texture/mask.tex") : null);
        Assert.Equal(new[] { $"{other}/texture/mask.tex" }, PenumbraMod.Load(directory.Path).Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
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

    // ── Fixtures ────────────────────────────────────────────────────────────

    /// <summary>Game data for e0100 (source body, 1 variant) and e0300 (target, 2 variants).</summary>
    private static FakeGame StandardGame()
    {
        var game = new FakeGame();
        game.Files["chara/equipment/e0100/e0100.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 0, 0));
        game.Files["chara/equipment/e0300/e0300.imc"] = Imc(2, 5, (v, _) => new ImcEntry((byte)(v + 1), 0, 0x001, 7, 0, 0));
        // Both playable Midlanders have their own e0100 body model; the target has nothing.
        game.Files["chara/xls/charadb/equipmentdeformerparameter/c0101.eqdp"] = Eqdp((100, 0b1100));
        game.Files["chara/xls/charadb/equipmentdeformerparameter/c0201.eqdp"] = Eqdp((100, 0b1100));
        game.Files["chara/equipment/e0100/model/c0101e0100_top.mdl"] = TestAssets.CreateMdl(material: "/mt_c0101e0100_top_a.mtrl");
        game.Files["chara/equipment/e0100/material/v0001/mt_c0101e0100_top_a.mtrl"] =
            Mtrl("chara/equipment/e0100/texture/v01_c0101e0100_top_n.tex");
        game.Files["chara/equipment/e0100/texture/v01_c0101e0100_top_n.tex"] = [9];
        return game;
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

    private static byte[] Mtrl(params string[] textures)
        => BuildMultiTexture(textures, "uv", "cs", "character.shpk");

    private static byte[] BuildMultiTexture(string[] textures, string map, string colorSet, string shader)
    {
        using var strings = new MemoryStream();
        var all = textures.Append(map).Append(colorSet).ToArray();
        var offsets = new List<short>();
        foreach (var value in all)
        {
            offsets.Add((short)strings.Position);
            strings.Write(Encoding.UTF8.GetBytes(value + "\0"));
        }
        var shaderOffset = (ushort)strings.Position;
        strings.Write(Encoding.UTF8.GetBytes(shader + "\0"));
        while (strings.Length % 4 != 0) strings.WriteByte(0);

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(0x01030000);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)strings.Length);
        writer.Write(shaderOffset);
        writer.Write((byte)textures.Length);
        writer.Write((byte)1);
        writer.Write((byte)1);
        writer.Write((byte)0);
        foreach (var offset in offsets) { writer.Write(offset); writer.Write((ushort)0); }
        writer.Write(strings.ToArray());
        writer.Write(new byte[] { 1, 2, 3, 4 });
        var bytes = output.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)bytes.Length);
        return bytes;
    }

    private static byte[] Imc(int variants, int parts, Func<int, int, ImcEntry> entry)
    {
        var bytes = new byte[4 + (variants + 1) * parts * 6];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)variants);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)((1 << parts) - 1));
        for (var row = 0; row <= variants; row++)
        for (var part = 0; part < parts; part++)
        {
            var e = entry(row, part);
            var offset = 4 + (row * parts + part) * 6;
            bytes[offset] = e.MaterialId;
            bytes[offset + 1] = e.DecalId;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 2), (ushort)(e.AttributeMask | (e.SoundId << 10)));
            bytes[offset + 4] = e.VfxId;
            bytes[offset + 5] = e.MaterialAnimationId;
        }
        return bytes;
    }

    private static byte[] Eqdp(params (ushort SetId, ushort Entry)[] entries)
    {
        const int blockSize = 160, blockCount = 4;
        var bytes = new byte[6 + blockCount * 2 + blockCount * blockSize * 2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), blockSize);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), blockCount);
        for (var i = 0; i < blockCount; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6 + i * 2), (ushort)(i * blockSize));
        foreach (var (set, entry) in entries)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6 + blockCount * 2 + set * 2), entry);
        return bytes;
    }

    private static byte[] Eqp(params (ushort SetId, ulong Entry)[] entries)
    {
        const int blockSize = 160, blocks = 4;
        var bytes = new byte[blocks * blockSize * 8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, 0b1111);
        foreach (var (set, entry) in entries)
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(set * 8), entry);
        return bytes;
    }

    private static JsonObject Read(string directory, string file)
        => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(directory, file)))!;

    private sealed class FakeGame : IGameFileProvider
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[]? ReadFile(string gamePath) => Files.GetValueOrDefault(GamePath.Normalize(gamePath));
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir(bool create = true)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umc-gear-" + Guid.NewGuid().ToString("N"));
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

internal static class Assert
{
    public static void Equal<T>(T expected, T actual)
    {
        if (expected is System.Collections.IEnumerable e && actual is System.Collections.IEnumerable a && expected is not string)
        {
            var left = e.Cast<object?>().ToArray();
            var right = a.Cast<object?>().ToArray();
            if (left.SequenceEqual(right)) return;
            throw new Exception($"Expected [{string.Join(", ", left)}], got [{string.Join(", ", right)}].");
        }
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Expected {expected}, got {actual}.");
    }

    public static void True(bool value, string message = "Expected true.")
    {
        if (!value) throw new Exception(message);
    }

    /// <summary>Returns the exception so callers can assert on its message or exact type.</summary>
    public static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T caught) { return caught; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }
}
