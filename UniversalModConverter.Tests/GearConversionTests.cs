using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using static TestAssets;

/// <summary>End-to-end tests of the game-path based gear conversion on synthetic mods.</summary>
internal static partial class GearConversionTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Penumbra v4 meta round trip keeps unknown data", MetaV4RoundTrip),
        ("v4 new mod: cross-slot conversion with vanilla dependencies", NewModCrossSlotV4),
        ("In place: shared resources are kept, exclusive ones move", InPlaceSameSlot),
        ("In place: a texture named for no slot moves, one named for another slot stays", InPlaceUntaggedTextureMoves),
        ("In place: a material another slot's game model loads stays, with its textures", InPlaceSharedMaterialKeepsTextures),
        ("Add to mod: the original keeps working beside the converted item", AddToModKeepsSource),
        ("A new mod keeps what a swapped game file loads, not the mod's file there", KeepsWhatASwapLoads),
        ("Accessory to equipment conversion", AccessoryToEquipment),
        ("Smallclothes targets use the player and NPC equipment sets", SmallclothesTargets),
        ("A top converts to the unequipped body model and material", ConvertToSmallclothes),
        ("A body that becomes a necklace renames its part tags to the necklace's", BodyToNeckPartTags),
        ("An earring that becomes a top renames its part tags to the top's", AccessoryToGearPartTags),
        ("A part tag the model already has under its new name is merged, not doubled", PartTagMerge),
        ("Races with a model get an EQDP entry on a target without one", EqdpForRaceModels),
        ("Races that fell back to the mod's model keep doing so on the target", EqdpForFallbackRaces),
        ("Left ring retextures use the right ring's material name both ways", LeftRingMaterials),
        ("Item the mod does not change is rejected", EmptyPlanWithoutModContent),
        ("v4 in place: IMC group, swaps, missing files", InPlaceV4ImcGroupAndSwaps),
        ("In place refuses to overwrite existing target paths", InPlaceTargetConflict),
        ("A model keeps its own material, not another item's of the same name", KeepsTheModelsOwnMaterial),
        ("Gear detection skips a set only another item's model loads", GearBorrowedItems),
        ("Cross-slot new mod: output models list and mesh-group removal", CrossSlotMeshRemoval),
        ("Mesh groups list only the models the conversion made", MeshGroupsListOnlyConvertedModels),
        ("A version 5 model still converts to an accessory", AccessoryFromV5Model),
        ("A longer material name checks the LOD's edge geometry, not its polygon count", EdgeGeometryGuard),
        ("An option's own material folder comes along for the target", OptionMaterialFolders),
        ("A model only an option ships is checked in that option's material folder", OptionModelUsesOptionFolder),
        ("A model file two options share is checked in the folder each of them gives it", SharedModelNeedsEveryOptionsFolder),
        ("Verification follows a swap to the game's file", VerifyFollowsSwaps),
        ("A swapped material loads the game's file, whatever the mod has there", SwapLoadsTheGamesFile),
        ("A texture the material loads by its -- name comes along under that name", FlaggedTextureComesAlong),
        ("Two materials that come to one target path are refused in every mode", TwoSourcesForOneTarget),
        ("VFX options of an item that only an option gives a VFX come along, renamed for an accessory", OptionVfxComesAlong),
        ("Extra skeletons and decals the item's metadata loads come along into a new mod", MetadataLoadedFilesComeAlong),
        .. RaceTests,
        .. MetadataTests,
        .. RunTests,
        .. OwnOptionTests,
        .. ImcTests,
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
        Assert.Unblocked(plan);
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
        Assert.True(plan.Diagnostics.All(d => d.Code != "rewrite_failed"), plan.Diagnostics.Messages());
        Assert.True(plan.Diagnostics.Any(d => d.Code == "accessory_skin_material" && d.Message.Contains("version 5")),
            plan.Diagnostics.Messages());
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
        Assert.Unblocked(plan);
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
            var listed = plan.Diagnostics.Messages();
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
            Assert.Unblocked(plan);
            var keys = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
            Assert.True(keys.Contains("chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl"),
                $"the original colour's material is copied from the game: {string.Join(", ", keys)}");
            using var output = new TempDir(create: false);
            ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Colours");
            var issues = GearConversionVerifier.Verify(output.Path, request.Target, request.Source, game);
            Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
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
            Assert.Unblocked(plan, $"{mode}");
            using var output = new TempDir(create: false);
            if (mode.IsNewMod()) ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Swapped");
            else ModPlanWriter.ApplyInPlace(plan, mod.Path);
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
            Assert.Unblocked(plan, $"{mode}");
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
                $"{mode}, same file {same}: " + plan.Diagnostics.Messages());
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
            Assert.Unblocked(plan);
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
            ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Crown Earrings");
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
        Assert.Unblocked(plan);
        var keys = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
        Assert.True(keys.Contains(skeleton) && keys.Contains(physics), $"the extra skeleton is kept: {string.Join(", ", keys)}");
        Assert.True(keys.Contains(decal), $"the decal is kept: {string.Join(", ", keys)}");
        Assert.True(!keys.Contains(unrelated), "another item's skeleton is left out");
        var est = plan.Result.Default.Manipulations!.OfType<JsonObject>().Single(m => Json.StringEquals(m["Type"], "Est"))["Manipulation"]!;
        Assert.Equal("300|9141", $"{est["SetId"]}|{est["Entry"]}");
    }

    private static void SmallclothesTargets()
    {
        foreach (var slot in Enum.GetValues<EquipSlot>())
        {
            var items = GameItem.SmallclothesTargets(slot).ToArray();
            if (slot is not (EquipSlot.Body or EquipSlot.Hands or EquipSlot.Legs or EquipSlot.Feet))
            {
                Assert.Equal(0, items.Length);
                continue;
            }

            Assert.Equal(new[] { "Smallclothes 0000-1", "NPC Smallclothes 9903-1" },
                items.Select(i => $"{i.Name} {i.ModelIdDisplay}").ToArray());
            Assert.True(items.All(i => i.Slot == slot && !i.IsAccessory && i.RowId == 0));
            Assert.Equal($"Smallclothes (NPC, 9903-1, {slot})", items[1].ChangedItemName);
        }
        Assert.True(GameItem.SmallclothesName(100) == null);
    }

    private static void ConvertToSmallclothes()
    {
        using var mod = new TempDir();
        mod.Json("meta.json", """
            {"FileVersion":4,"Name":"Top","DefaultData":{"Files":{
              "chara/equipment/e0100/model/c0201e0100_top.mdl":"top.mdl",
              "chara/equipment/e0100/material/v0001/mt_c0201e0100_top_a.mtrl":"top.mtrl"} } }
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl("chara/common/texture/white.tex"));
        var game = StandardGame();
        game.Files["chara/common/texture/white.tex"] = [1];
        game.Files["chara/equipment/e0000/e0000.imc"] = game.Files["chara/equipment/e0100/e0100.imc"];
        var item = GameItem.SmallclothesTargets(EquipSlot.Body).Single(i => i.ModelId == 0);
        var request = new GearConversionRequest(new GearItem(GearSlot.Body, 100, 1),
            new GearItem(SlotInfo.ToGearSlot(item.Slot), item.ModelId, item.Variant), ConversionOutputMode.NewMod);
        var plan = new GearConversionPlanner(game).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        var paths = plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet();
        Assert.True(paths.Contains("chara/equipment/e0000/model/c0201e0000_top.mdl"));
        Assert.True(paths.Contains("chara/equipment/e0000/material/v0001/mt_c0201e0000_top_a.mtrl"));
        using var output = new TempDir(create: false);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Smallclothes");
        var issues = GearConversionVerifier.Verify(output.Path, request.Target, request.Source, game);
        Assert.True(issues.Count == 0, string.Join("; ", issues.Select(i => i.Message)));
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
        Assert.Unblocked(plan);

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
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Converted");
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
        Assert.Unblocked(plan);
        Assert.Equal(plan.Fingerprint(), plan.Fingerprint());

        using var output = new TempDir(create: false);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Converted");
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
        Assert.Unblocked(plan);
        ModPlanWriter.ApplyInPlace(plan, mod.Path);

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
        Assert.Unblocked(plan);
        ModPlanWriter.ApplyInPlace(plan, mod.Path);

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
        Assert.Unblocked(plan);
        ModPlanWriter.ApplyInPlace(plan, mod.Path);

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
        Assert.Unblocked(plan);

        // Nothing leaves: an additive plan only ever writes.
        Assert.True(plan.Files.All(f => f.Operation == LocalFileOperation.Write),
            string.Join("; ", plan.Files.Select(f => $"{f.Operation} {f.Destination}")));

        ModPlanWriter.ApplyInPlace(plan, mod.Path);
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
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "metadata_not_transferable"));
        Assert.Equal("chara/equipment/e0060/model/c0101e0060_met.mdl",
            plan.GamePathMap["chara/accessory/a0050/model/c0101a0050_rir.mdl"]);
        using var output = new TempDir(create: false);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Ring Hat");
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
        Assert.Unblocked(plan);
        Assert.Equal(new[] { "atr_tv_a>atr_nv_a", "atr_tv_b>atr_nv_b", "atr_tv_c>atr_nv_c", "atr_tv_d>atr_nv_d" },
            plan.Changes.Where(c => c.Category == "Part tag").Select(c => $"{c.From}>{c.To}").ToArray());
        // The game itself switches only _a on an accessory; the rest relies on Penumbra.
        var note = plan.Diagnostics.Single(d => d.Code == "accessory_part_tags").Message;
        Assert.True(note.Contains("atr_nv_b, atr_nv_c, atr_nv_d") && !note.Contains("atr_nv_a") &&
                    note.Contains("Enable Custom Shape and Attribute Support"), note);

        ModPlanWriter.ApplyInPlace(plan, mod.Path);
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
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.All(d => d.Code is not ("accessory_part_tags" or "part_tags_not_merged")),
            plan.Diagnostics.Messages());
        Assert.Equal(new[] { "atr_ev_a>atr_tv_a", "atr_ev_b>atr_tv_b", "atr_ev_a>atr_tv_a", "atr_ev_b>atr_tv_b" },
            plan.Changes.Where(c => c.Category == "Part tag").Select(c => $"{c.From}>{c.To}").ToArray());

        using var output = new TempDir(create: false);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Earring Top");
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
        Assert.Unblocked(plan);
        var renames = plan.Changes.Where(c => c.Category == "Part tag").Select(c => $"{c.From}>{c.To}")
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "atr_tv_a>atr_nv_a (merged with the atr_nv_a the model already had)", "atr_tv_b>atr_nv_b",
            "atr_tv_b>atr_nv_b" }, renames);
        var kept = plan.Diagnostics.Single(d => d.Code == "part_tags_not_merged").Message;
        Assert.True(kept.Contains("top_m.mdl") && kept.Contains("atr_tv_a") && kept.Contains("version 5"), kept);
        Assert.True(plan.Diagnostics.Single(d => d.Code == "accessory_part_tags").Message.Contains("atr_nv_b"));

        using var output = new TempDir(create: false);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Both Necklace");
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
        Assert.Unblocked(plan);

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
        Assert.Unblocked(plan);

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
        Assert.Unblocked(toLeft);
        Assert.Equal("chara/accessory/a0060/material/v0001/mt_c0101a0060_rir_a.mtrl",
            toLeft.GamePathMap["chara/accessory/a0050/material/v0001/mt_c0101a0050_rir_a.mtrl"]);
        Assert.True(toLeft.Diagnostics.Any(d => d.Code == "left_ring_shared_material"));

        var fromLeft = new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(
            new GearItem(GearSlot.LFinger, 50, 1), new GearItem(GearSlot.Neck, 60, 1), ConversionOutputMode.NewMod));
        Assert.Unblocked(fromLeft);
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
        Assert.Unblocked(modelPlan);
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
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "missing_local_file"), "missing files are reported");
        ModPlanWriter.ApplyInPlace(plan, mod.Path);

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

    private static JsonObject Read(string directory, string file)
        => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(directory, file)))!;
}
