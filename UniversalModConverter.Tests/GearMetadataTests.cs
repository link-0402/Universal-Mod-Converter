using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using static TestAssets;

/// <summary>
/// The gear planner's less travelled decisions: metadata taken from the game, entries that do not fit the target, files
/// both items load under one path, what cannot be read, and mod-local paths that leave the mod.
/// </summary>
internal static partial class GearConversionTests
{
    private static (string Name, Action Run)[] MetadataTests =>
    [
        ("Game metadata: a hat's visibility flags, visor and extra skeletons go to the target hat", GameMetadataHeadToHead),
        ("Game metadata: a top's visibility flags and extra skeletons go to the target top", GameMetadataBodyToBody),
        ("Game metadata: what the target has the same of its own is not added", GameMetadataSameForBoth),
        ("Game metadata: the mod's own entries win over the game's", GameMetadataModEntriesWin),
        ("Game metadata: a slot that cannot take a top's flags and skeleton says so", GameMetadataNotTransferable),
        ("Game metadata: an unreadable extra skeleton table adds nothing and says nothing", GameMetadataBrokenSkeletonTable),
        ("Game metadata: the mod's files of the extra skeleton the game names come along", GameMetadataSkeletonFiles),
        ("Game metadata: the option holding the model keeps its own EQDP entry", GameMetadataOptionEqdpStays),
        ("Game metadata: a game file that cannot be read counts as missing", GameFilesThatThrow),
        ("Retargeting an entry: EQP, EQDP, EST and GMP", RetargetSetEntries),
        ("Retargeting an entry: IMC goes to every target variant, another source variant is told apart", RetargetImcEntries),
        ("Retargeting an entry: shapes, attributes and global EQP", RetargetSlotNamedEntries),
        ("Metadata without content: entries and IMC groups that say nothing", MetadataWithoutContent),
        ("Game metadata tables cut short read as holding nothing", TruncatedTables),
        ("Mod metadata: the converted entry replaces the one the mod has for the target", MetadataReplaced),
        ("Mod metadata: an entry of another source variant stays in place and is left out of a new mod", MetadataOtherVariant),
        ("Mod metadata: entries the target slot cannot use are named, kept in place and left out of a new mod", MetadataNotTransferable),
        ("Accessory: a material no part uses is dropped from the model", AccessoryUnusedMaterialDropped),
        ("Accessory: a model that cannot be rebuilt keeps its unused material and says so", AccessoryUnusedMaterialKept),
        ("Accessory: a model that cannot be read is only renamed", AccessoryUnreadableModel),
        ("Accessory: a version 5 model whose only part tag would be merged keeps it", AccessoryOnlyTagClashesInV5),
        ("Add to mod: a material both items load under one path keeps the original's references", AdditiveSharedPath),
        ("In place: a material both items load under one path is edited where it is", InPlaceSharedPath),
        ("Add to mod: game files in Default are pointed out", AdditiveDefaultDependency),
        ("A swap both items load under one path becomes a converted copy only in place", SwapUnderOnePath),
        ("A swap under one path that loads nothing renamed stays a swap", SwapUnderOnePathStays),
        ("A swap a file of the same option hides moves on as a swap", SwapHiddenByFile),
        ("Options that swap one path to one game file share the converted copy", SwapCopySharedByOptions),
        ("Slots of one set converted together share the converted copy of a swapped file", SwapCopySharedByRun),
        ("Slots of one set converted together take a swap only they loaded along", SwapSharedBySlotsMoves),
        ("A game file whose target the default option already redirects blocks an edit of the mod", GeneratedTargetConflict),
        ("Slots of one set converted into a new mod share a game file they both need", GeneratedFileSharedByRun),
        ("In place: an unreadable model of another slot holds nothing back", InPlaceUnreadableOtherSlot),
        ("In place: what another slot loads through the mod's IMC entry or by a complete path stays", InPlaceOtherSlotLoads),
        ("The game's effect of the source comes along, a material animation is only mentioned", SourceEffectAndAnimation),
        ("A material that cannot be parsed blocks the conversion", UnreadableResource),
        ("A model that cannot be rewritten blocks the conversion", RewriteFailed),
        ("Materials a model names by complete path come along and are the model's own", CompleteMaterialPaths),
        ("A model outside a model folder is not checked for its materials", ModelOutsideModelFolder),
        ("The copy of an IMC group takes a name no group has", ImcGroupCopyName),
        ("An option whose file is missing gets no converted entry, and an unrelated swap no place in a new mod", MissingFileOfOneOption),
        ("Requests that cannot be planned are refused before anything is read", RefusedRequests),
        ("Race conversion: races that are not playable or the same are refused", RaceRequestRefusals),
        ("Race conversion: without a usable human.pbd nothing is reshaped", RaceWithoutPbd),
        ("Race conversion: a model that cannot be reshaped blocks with its reason", RaceUnusableModels),
        ("Race conversion: bones the race tree does not know are named", RaceUnresolvedBones),
        ("Race conversion: an unreadable or incomplete extra skeleton is pointed out", RaceSkeletonProblems),
        ("Race conversion: an EQDP entry without the model bit gets it", RaceEntryGetsModelBit),
        ("Race conversion: an option left without metadata loses the empty list", RaceEmptyManipulations),
        ("Race conversion: two in one new mod keep each other's metadata", RaceRunKeepsMetadata),
        ("Paths: a junction inside a mod folder is refused", JunctionIsRefused),
        ("Paths: an empty path and a required one that is missing are refused", EmptyAndMissingPaths),
        ("Paths: a mod folder is found through a junction to Penumbra's folder", JunctionToRootIsFollowed),
        ("Paths: a mod whose own folder is a junction is read, but not changed", JunctionAsModFolder),
        ("Metadata: an IMC entry without the fields gear does not use is not doubled", ShortImcEntryIsNotDoubled),
        ("Paths: the planner reports redirects that leave the mod folder, per container", UnsafeLocalPaths),
    ];

    private const string TopRoot = "chara/equipment/e0100";
    private const string TopModel = TopRoot + "/model/c0201e0100_top.mdl";
    private const string TopMaterial = TopRoot + "/material/v0001/mt_c0201e0100_top_a.mtrl";
    private const string SharedMaterial = TopRoot + "/material/v0001/mt_doggo_a.mtrl";
    private const string TopTexture = TopRoot + "/texture/v01_c0201e0100_top_n.tex";
    private const string White = "chara/common/texture/white.tex";

    private static readonly GearItem Top = new(GearSlot.Body, 100, 1);
    private static readonly GearItem OtherTop = new(GearSlot.Body, 300, 1);

    // ── Metadata taken from the game ────────────────────────────────────────

    /// <summary>
    /// Midlander men get the source's skeleton, Midlander women lose the one the target has (entry 0), and Highlander men,
    /// who have the same for both, get no entry.
    /// </summary>
    private static void GameMetadataHeadToHead()
    {
        using var mod = new TempDir();
        Define(mod, Holding([$"{TopRoot}/model/c0101e0100_met.mdl", "met.mdl", $"{TopRoot}/material/v0001/mt_c0101e0100_met_a.mtrl", "met.mtrl"]));
        mod.File("met.mdl", TestAssets.CreateMdl(material: "/mt_c0101e0100_met_a.mtrl"));
        mod.File("met.mtrl", Mtrl(White));
        var game = StandardGame();
        game.Files[GameMetadata.EqpFile] = Eqp((100, 5), (300, 9));
        game.Files[GameMetadata.GmpFile] = Eqp((100, 1UL | 5UL << 2 | 6UL << 12 | 7UL << 22 | 8UL << 32 | 9UL << 36), (300, 3));
        game.Files["chara/xls/charadb/extra_met.est"] =
            TestAssets.CreateEst((100, 101, 7), (300, 201, 8), (100, 301, 9), (300, 301, 9));

        var plan = PlanItem(mod, game, new GearItem(GearSlot.Head, 100, 1), new GearItem(GearSlot.Head, 300, 1), ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Assert.Equal(new[]
        {
            "Eqdp Midlander Male Head 300 = 3",
            "Eqp Head 300 = 5",
            """Gmp 300 = {"Enabled":true,"Animated":false,"RotationA":5,"RotationB":6,"RotationC":7,"UnknownA":8,"UnknownB":9}""",
            "Est Midlander Male Head 300 = 7",
            "Est Midlander Female Head 300 = 0",
            """Imc Head 300 1 = {"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":7}""",
            """Imc Head 300 2 = {"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":7}""",
        }, MetadataOf(plan.Result.Default));
        Assert.Equal(new[]
        {
            "Midlander Male model shipped by the mod", "source visibility flags", "source visor settings", "source extra skeleton",
            "source extra skeleton", "source variant 1", "source variant 1",
        }, plan.Changes.Where(c => c.Category == "Metadata").Select(c => c.From).ToArray());
        Assert.Equal("Eqp[Slot=Head, SetId=300] 5", plan.Changes.Single(c => c.From == "source visibility flags").To);
    }

    /// <summary>The visor table is only the head's: what it holds for the top's number is another item's.</summary>
    private static void GameMetadataBodyToBody()
    {
        using var mod = TopMod();
        var game = StandardGame();
        game.Files[GameMetadata.EqpFile] = Eqp((100, 5), (300, 9));
        game.Files[GameMetadata.GmpFile] = Eqp((100, 1), (300, 3));
        game.Files["chara/xls/charadb/extra_top.est"] = TestAssets.CreateEst((100, 201, 7));
        game.Files["chara/xls/charadb/extra_met.est"] = TestAssets.CreateEst((100, 101, 8));

        foreach (var mode in new[] { ConversionOutputMode.NewMod, ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = PlanItem(mod, game, Top, OtherTop, mode);
            NothingBlocks(plan);
            Assert.Equal(new[] { "Eqp Body 300 = 5", "Est Midlander Female Body 300 = 7" },
                MetadataOf(plan.Result.Default, "Eqp", "Gmp", "Est"));
        }
    }

    private static void GameMetadataSameForBoth()
    {
        using var mod = new TempDir();
        Define(mod, Holding([$"{TopRoot}/model/c0101e0100_met.mdl", "met.mdl"]));
        mod.File("met.mdl", TestAssets.CreateMdl(material: "/mt_c0101e0100_met_a.mtrl"));
        var game = StandardGame();
        game.Files[GameMetadata.EqpFile] = Eqp((100, 5), (300, 5));
        game.Files[GameMetadata.GmpFile] = Eqp((100, 6), (300, 6));
        game.Files["chara/xls/charadb/extra_met.est"] = TestAssets.CreateEst((100, 101, 7), (300, 101, 7));

        var plan = PlanItem(mod, game, new GearItem(GearSlot.Head, 100, 1), new GearItem(GearSlot.Head, 300, 1), ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Assert.Equal(0, MetadataOf(plan.Result.Default, "Eqp", "Gmp", "Est").Length);
    }

    private static void GameMetadataModEntriesWin()
    {
        using var mod = TopMod(GearManipulations.Eqp(Top, 77), GearManipulations.Est(Top, 201, 88));
        var game = StandardGame();
        game.Files[GameMetadata.EqpFile] = Eqp((100, 5), (300, 9));
        game.Files["chara/xls/charadb/extra_top.est"] = TestAssets.CreateEst((100, 201, 7), (100, 101, 6));

        var plan = PlanItem(mod, game, Top, OtherTop, ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Assert.Equal(new[] { "Eqp Body 300 = 77", "Est Midlander Female Body 300 = 88", "Est Midlander Male Body 300 = 6" },
            MetadataOf(plan.Result.Default, "Eqp", "Est"));
    }

    /// <summary>Two races have the skeleton; it is mentioned once, and not at all for a top without one.</summary>
    private static void GameMetadataNotTransferable()
    {
        foreach (var slot in new[] { GearSlot.Hands, GearSlot.Neck })
        foreach (var set in new ushort[] { 100, 150 })
        {
            using var mod = TopMod();
            var game = StandardGame();
            game.Files[GameMetadata.EqpFile] = Eqp((100, 5));
            game.Files["chara/xls/charadb/extra_top.est"] = TestAssets.CreateEst((set, 101, 7), (set, 201, 7));

            var plan = PlanItem(mod, game, Top, new GearItem(slot, 20, 1), ConversionOutputMode.NewMod);
            NothingBlocks(plan);
            Says(plan, "eqp_not_transferable",
                $"Visibility flags (EQP) of the Body slot do not apply to the {slot} slot; the target keeps its own.");
            Says(plan, "est_not_transferable", set == 100
                ? [$"The source uses an extra skeleton that the {slot} slot cannot load; physics bones may not move."] : []);
            Assert.Equal(0, MetadataOf(plan.Result.Default, "Eqp", "Est").Length);
        }
    }

    private static void GameMetadataBrokenSkeletonTable()
    {
        using var mod = TopMod();
        var game = StandardGame();
        // One entry announced, none there.
        game.Files["chara/xls/charadb/extra_top.est"] = [1, 0, 0, 0];
        var plan = PlanItem(mod, game, Top, OtherTop, ConversionOutputMode.NewMod);
        Assert.Equal(0, plan.Diagnostics.Count);
        Assert.Equal(0, MetadataOf(plan.Result.Default, "Est").Length);
        Assert.True(Keys(plan.Result.Default).Contains("chara/equipment/e0300/model/c0201e0300_top.mdl"), "the top is converted all the same");
    }

    private static void GameMetadataSkeletonFiles()
    {
        const string named = "chara/human/c0201/skeleton/top/t9141/skl_c0201t9141.sklb";
        const string swapped = "chara/human/c0201/skeleton/top/t9141/phy_c0201t9141.phyb";
        const string otherRace = "chara/human/c0101/skeleton/top/t9141/skl_c0101t9141.sklb";
        using var mod = new TempDir();
        Define(mod, Holding([TopModel, "top.mdl", TopMaterial, "top.mtrl", named, "named.sklb", otherRace, "other.sklb"],
            swaps: [swapped, "chara/human/c0101/skeleton/top/t0001/phy_c0101t0001.phyb"]));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl(White));
        mod.File("named.sklb", [1]);
        mod.File("other.sklb", [2]);
        var game = StandardGame();
        game.Files["chara/xls/charadb/extra_top.est"] = TestAssets.CreateEst((100, 201, 9141));

        var skeletons = Keys(PlanItem(mod, game, Top, OtherTop, ConversionOutputMode.NewMod).Result.Default).Where(k => k.Contains("/skeleton/"));
        Assert.Equal(new[] { named, swapped }, skeletons.ToArray());
        // Gloves load no extra skeleton, so its files are no part of them.
        skeletons = Keys(PlanItem(mod, game, Top, new GearItem(GearSlot.Hands, 300, 1), ConversionOutputMode.NewMod).Result.Default)
            .Where(k => k.Contains("/skeleton/"));
        Assert.Equal(0, skeletons.Count());
    }

    /// <summary>The game's entry would have both bits (12); the option's own, retargeted, has only the model's.</summary>
    private static void GameMetadataOptionEqdpStays()
    {
        using var mod = new TempDir();
        Define(mod, new JsonObject(), Choice("Style", "On", Holding([TopModel, "top.mdl"], manipulations: [GearManipulations.Eqdp(Top, 201, 8)])));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.InPlace);
        NothingBlocks(plan);
        Assert.Equal(new[] { "Eqdp Midlander Female Body 300 = 8" }, MetadataOf(plan.Result.Groups.Single().Containers.Single(), "Eqdp"));
        Assert.Equal(0, MetadataOf(plan.Result.Default, "Eqdp").Length);
    }

    private static void GameFilesThatThrow()
    {
        using var mod = TopMod();
        var plan = PlanItem(mod, new UnreadableGame(), Top, OtherTop, ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Assert.Equal(new[] { "source_imc_missing", "target_imc_missing" }, plan.Diagnostics.Select(d => d.Code).ToArray());
    }

    private sealed class UnreadableGame : IGameFileProvider
    {
        public byte[]? ReadFile(string gamePath) => throw new IOException("The game's files are locked.");
    }

    // ── Retargeting single entries ──────────────────────────────────────────

    private static void RetargetSetEntries()
    {
        const string eqp = """{"Type":"Eqp","Manipulation":{"Entry":5,"SetId":"100","Slot":"Body"}}""";
        const string eqdp = """{"Type":"Eqdp","Manipulation":{"Entry":12,"Gender":"Male","Race":"AuRa","SetId":100,"Slot":"Body"}}""";
        const string est = """{"Type":"Est","Manipulation":{"Entry":7,"Gender":"Male","Race":"AuRa","SetId":100,"Slot":"Body"}}""";
        const string gmp = """{"Type":"Gmp","Manipulation":{"Entry":{"Enabled":true},"SetId":100}}""";

        // A number written as text stays text.
        Assert.Equal("Retargeted " + eqp.Replace("\"100\"", "\"300\""), Retargeted(eqp, GearSlot.Body, GearSlot.Body));
        Assert.Equal("NotTransferable Eqp[Slot=Body, SetId=100] 5: visibility flags for Body cannot apply to Hands.",
            Retargeted(eqp, GearSlot.Body, GearSlot.Hands));
        Assert.Equal("NotTransferable Eqp[Slot=Body, SetId=100] 5: visibility flags for Body cannot apply to Neck.",
            Retargeted(eqp, GearSlot.Body, GearSlot.Neck));
        Assert.Equal("Unrelated ", Retargeted(eqp, GearSlot.Hands, GearSlot.Hands));
        // Facewear has no flags of its own; those of head gear with its number are another item's.
        Assert.Equal("Unrelated ", Retargeted(eqp.Replace("Body", "Head"), GearSlot.Glasses, GearSlot.Glasses));

        Assert.Equal("Retargeted " + eqdp.Replace("100", "300").Replace("12", "48").Replace("Body", "Hands"),
            Retargeted(eqdp, GearSlot.Body, GearSlot.Hands));
        Assert.Equal("Unrelated ", Retargeted(eqdp, GearSlot.Hands, GearSlot.Body));

        Assert.Equal("Retargeted " + est.Replace("100", "300"), Retargeted(est, GearSlot.Body, GearSlot.Body));
        Assert.Equal("NotTransferable Est[Slot=Body, SetId=100, Race=AuRa, Gender=Male] 7: extra skeletons for Body cannot apply to Head.",
            Retargeted(est, GearSlot.Body, GearSlot.Head));
        Assert.Equal("Unrelated ", Retargeted(est, GearSlot.Head, GearSlot.Head));
        Assert.Equal("Unrelated ", Retargeted(est, GearSlot.Legs, GearSlot.Legs));

        Assert.Equal("Retargeted " + gmp.Replace("100", "300"), Retargeted(gmp, GearSlot.Head, GearSlot.Head));
        Assert.Equal("NotTransferable Gmp[SetId=100] {\"Enabled\":true}: visor settings cannot apply to Body.",
            Retargeted(gmp, GearSlot.Head, GearSlot.Body));
        Assert.Equal("Unrelated ", Retargeted(gmp, GearSlot.Body, GearSlot.Body));

        foreach (var entry in new[] { eqp, eqdp, est, gmp })
            Assert.Equal("Unrelated ", Retargeted(entry.Replace("100", "101"), entry == gmp ? GearSlot.Head : GearSlot.Body, GearSlot.Body));
        Assert.Equal("Unrelated ", Retargeted("""{"Type":"Rsp","Manipulation":{"Entry":1,"SetId":100,"Slot":"Body"}}""", GearSlot.Body, GearSlot.Body));
        Assert.Equal("Unrelated ", Retargeted("""{"Type":"Eqp"}""", GearSlot.Body, GearSlot.Body));
    }

    private static void RetargetImcEntries()
    {
        const string imc = """{"Type":"Imc","Manipulation":{"Entry":{"MaterialId":2},"ObjectType":"Equipment","PrimaryId":100,"SecondaryId":0,"Variant":1,"EquipSlot":"Body","BodySlot":"Unknown"}}""";
        string Neck(int variant) => imc.Replace("100", "300").Replace("Equipment", "Accessory").Replace("\"Body\"", "\"Neck\"")
            .Replace("\"Variant\":1", $"\"Variant\":{variant}");
        Assert.Equal($"Retargeted {Neck(1)};{Neck(4)}", Retargeted(imc, GearSlot.Body, GearSlot.Neck, 1, 4));
        Assert.Equal("OtherVariant ", Retargeted(imc.Replace("\"Variant\":1", "\"Variant\":2"), GearSlot.Body, GearSlot.Neck));
        Assert.Equal("Unrelated ", Retargeted(imc, GearSlot.Hands, GearSlot.Neck));
    }

    private static void RetargetSlotNamedEntries()
    {
        const string shp = """{"Type":"Shp","Manipulation":{"Entry":true,"Slot":"Glasses","Id":100,"Shape":"shpx_a"}}""";
        const string global = """{"Type":"GlobalEqp","Manipulation":{"Type":"DoNotHideEarrings","Condition":100}}""";
        foreach (var entry in new[] { shp, shp.Replace("Shp", "Atr") })
        {
            Assert.Equal("Retargeted " + entry.Replace("Glasses", "Head").Replace("100", "300"), Retargeted(entry, GearSlot.Glasses, GearSlot.Head));
            // Facewear and head gear share a suffix, not a slot name.
            Assert.Equal("Unrelated ", Retargeted(entry, GearSlot.Head, GearSlot.Head));
            // Without an item the entry is for every one in the slot.
            Assert.Equal("Unrelated ", Retargeted(entry.Replace("\"Id\":100,", ""), GearSlot.Glasses, GearSlot.Head));
        }

        Assert.Equal("Retargeted " + global.Replace("Earrings", "RingL").Replace("100", "300"), Retargeted(global, GearSlot.Ears, GearSlot.LFinger));
        Assert.Equal("NotTransferable GlobalEqp[Type=DoNotHideEarrings, Condition=100]: 'DoNotHideEarrings' has no equivalent for Head.",
            Retargeted(global, GearSlot.Ears, GearSlot.Head));
        Assert.Equal("Unrelated ", Retargeted(global, GearSlot.Neck, GearSlot.Neck));
        Assert.Equal("Unrelated ", Retargeted(global, GearSlot.Head, GearSlot.Head));
        Assert.Equal("Unrelated ", Retargeted(global.Replace("100", "101"), GearSlot.Ears, GearSlot.Ears));
    }

    /// <summary>What becomes of an entry when set 100, variant 1, goes to set 300: the kind, then the reason or the new entries.</summary>
    private static string Retargeted(string entry, GearSlot from, GearSlot to, params ushort[] variants)
    {
        var node = (JsonObject)JsonNode.Parse(entry)!;
        var outcome = GearManipulations.Retarget(node, new GearItem(from, 100, 1), new GearItem(to, 300, 1), 1, variants.Length > 0 ? variants : [1]);
        Assert.Equal(entry, node.ToJsonString());
        return $"{outcome.Kind} {outcome.Reason}{string.Join(";", outcome.Results.Select(r => r.ToJsonString()))}";
    }

    private static void MetadataWithoutContent()
    {
        var empty = (JsonObject)JsonNode.Parse("""{"Type":"Eqp"}""")!;
        Assert.Equal("eqp", GearManipulations.Identity(empty));
        Assert.Equal("Eqp", GearManipulations.Describe(empty));
        // Fields gear has no use for may be missing from an IMC entry, which is then the same one.
        static string ImcIdentity(string fields) => GearManipulations.Identity((JsonObject)JsonNode.Parse(
            $$"""{"Type":"Imc","Manipulation":{"ObjectType":"Equipment","PrimaryId":100,"Variant":1,"EquipSlot":"Body"{{fields}} } }""")!);
        Assert.Equal(ImcIdentity(""","SecondaryId":0,"BodySlot":"Unknown" """), ImcIdentity(""));
        Assert.True(ImcIdentity(""","SecondaryId":3""") != ImcIdentity("") && ImcIdentity(""","BodySlot":"Hair" """) != ImcIdentity(""), "a set one counts");
        Assert.Equal(null, GearManipulations.EqdpAbout((JsonObject)JsonNode.Parse(
            """{"Type":"Eqdp","Manipulation":{"Entry":2,"Gender":"Unknown","Race":"Midlander","SetId":100,"Slot":"Head"}}""")!));

        // Penumbra refuses an IMC group whose own entry names no material folder, whatever the game has.
        var group = (JsonObject)JsonNode.Parse("""{"OnlyAttributes":true,"DefaultEntry":{"MaterialId":0,"AttributeMask":3}}""")!;
        var vanilla = new ImcEntry(2, 0, 0x3FF, 0, 0, 0);
        Assert.Equal(null, GearManipulations.ImcGroupEntry(group, vanilla));
        Assert.Equal(null, GearManipulations.ImcGroupEntry(new JsonObject(), vanilla));
        group["DefaultEntry"]!["MaterialId"] = 1;
        Assert.Equal(vanilla with { AttributeMask = 3 }, GearManipulations.ImcGroupEntry(group, vanilla));
        Assert.Equal(new ImcEntry(1, 0, 3, 0, 0, 0), GearManipulations.ImcGroupEntry(group, null));
    }

    private static void TruncatedTables()
    {
        Assert.Equal(0, GameMetadata.ReadImc([1, 0], 0).Count);
        var imc = Imc(2, 5, (row, _) => new ImcEntry((byte)row, 0, 0, 0, 0, 0));
        Assert.Equal(0, GameMetadata.ReadImc(imc, 5).Count);
        // The second variant's row for the last part ends with the file.
        Assert.Equal(2, GameMetadata.ReadImc(imc, 4).Count);
        Assert.Equal(new[] { (ushort)1 }, GameMetadata.ReadImc(imc.AsSpan(0, imc.Length - 1), 4).Select(r => r.Variant).ToArray());

        var eqp = Eqp((1, 5), (300, 9));
        Assert.Equal(7UL, GameMetadata.ReadExpandedEntry([1, 0], 1, 7));
        Assert.Equal(7UL, GameMetadata.ReadExpandedEntry(eqp, 64 * 160, 7));
        Assert.Equal(7UL, GameMetadata.ReadExpandedEntry(eqp, 5 * 160, 7));
        Assert.Equal(7UL, GameMetadata.ReadExpandedEntry(eqp.AsSpan(0, 300 * 8), 300, 7));
        Assert.Equal(5UL, GameMetadata.ReadExpandedEntry(eqp, 0, 7));

        var eqdp = Eqdp((300, 3));
        Assert.Equal(3, GameMetadata.ReadEqdp(eqdp, 300));
        Assert.Equal(0, GameMetadata.ReadEqdp(eqdp.AsSpan(0, 5), 300));
        Assert.Equal(0, GameMetadata.ReadEqdp(eqdp, 4 * 160));
        var other = eqdp.ToArray();
        other[2] = 0;
        Assert.Equal(0, GameMetadata.ReadEqdp(other, 300));
        // Block 1, which holds the set, is marked as not stored.
        other = [.. eqdp];
        other[8] = other[9] = 0xFF;
        Assert.Equal(0, GameMetadata.ReadEqdp(other, 300));
    }

    // ── Metadata the mod has ────────────────────────────────────────────────

    private static void MetadataReplaced()
    {
        using var mod = TopMod(GearManipulations.Eqp(OtherTop, 9), null, GearManipulations.Eqp(Top, 5));
        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.InPlace);
        NothingBlocks(plan);
        Says(plan, "metadata_replaced", "Default: Eqp[Slot=Body, SetId=300] 9 is replaced by the converted item's entry.");
        Assert.Equal(new[] { "Eqp Body 300 = 5" }, MetadataOf(plan.Result.Default, "Eqp"));

        // Added to the mod, the original keeps its own.
        plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.AddToMod);
        Says(plan, "metadata_replaced", "Default: Eqp[Slot=Body, SetId=300] 9 is replaced by the converted item's entry.");
        Assert.Equal(new[] { "Eqp Body 100 = 5", "Eqp Body 300 = 5" }, MetadataOf(plan.Result.Default, "Eqp"));
    }

    private static void MetadataOtherVariant()
    {
        using var mod = TopMod(GearManipulations.Imc(Top, 2, new ImcEntry(4, 0, 0, 0, 0, 0)));
        const string entry = """{"MaterialId":4,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0}""";
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.NewMod })
        {
            var plan = PlanItem(mod, StandardGame(), Top, OtherTop, mode);
            NothingBlocks(plan);
            var kept = mode == ConversionOutputMode.InPlace;
            Assert.Equal(kept, MetadataOf(plan.Result.Default, "Imc").Contains($"Imc Body 100 2 = {entry}"));
            Assert.Equal(kept ? 0 : 1, plan.Changes.Count(c => c is { Category: "Metadata", Scope: "Default", To: "dropped (other source variant)" } &&
                                                             c.From.StartsWith("Imc[EquipSlot=Body, PrimaryId=100, Variant=2] ", StringComparison.Ordinal)));
        }
    }

    /// <summary>A lost extra skeleton can stop physics, so it has a code of its own.</summary>
    private static void MetadataNotTransferable()
    {
        using var mod = TopMod(GearManipulations.Eqp(Top, 5), GearManipulations.Est(Top, 201, 7));
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.NewMod })
        {
            var plan = PlanItem(mod, StandardGame(), Top, new GearItem(GearSlot.Hands, 300, 1), mode);
            NothingBlocks(plan);
            Says(plan, "metadata_not_transferable",
                "Default: Eqp[Slot=Body, SetId=100] 5: visibility flags for Body cannot apply to Hands.");
            Says(plan, "est_not_transferable",
                "Default: Est[Slot=Body, SetId=100, Race=Midlander, Gender=Female] 7: extra skeletons for Body cannot apply to Hands.");
            Assert.Equal(mode == ConversionOutputMode.InPlace ? ["Eqp Body 100 = 5", "Est Midlander Female Body 100 = 7"] : Array.Empty<string>(),
                MetadataOf(plan.Result.Default, "Eqp", "Est"));
        }
    }

    // ── Models that become an accessory ─────────────────────────────────────

    private static void AccessoryUnusedMaterialDropped()
    {
        using var mod = TopMod();
        mod.File("top.mdl", UnusedMaterialModel());
        var plan = PlanItem(mod, StandardGame(), Top, new GearItem(GearSlot.Neck, 20, 1), ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        var model = MdlFile.Read(WrittenModel(plan));
        Assert.Equal(new[] { "/mt_c0201a0020_nek_a.mtrl" }, model.Materials.ToArray());
        Assert.Equal(new[] { 0, 0 }, model.Meshes.Select(m => (int)m.MaterialIndex).ToArray());
        Assert.True(plan.Changes.Contains(new PlanChange("Model", "Default: top.mdl", "/mt_c0201a0020_nek_b.mtrl", "unused material dropped")),
            string.Join("; ", plan.Changes));
        Says(plan, "unused_material_kept");
    }

    private static void AccessoryUnusedMaterialKept()
    {
        using var mod = TopMod();
        var broken = UnusedMaterialModel();
        // The second LOD's vertex offset: the model has only one, so nothing reads it until the file is laid out afresh.
        broken[20] = 1;
        mod.File("top.mdl", broken);
        var plan = PlanItem(mod, StandardGame(), Top, new GearItem(GearSlot.Neck, 20, 1), ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Says(plan, "unused_material_kept",
            "Default: top.mdl lists materials no part uses (/mt_c0201a0020_nek_b.mtrl), which may keep it from showing, " +
            "but it cannot be rebuilt without them: MDL data pointer precedes the data section.");
        Assert.Equal(new[] { "/mt_c0201a0020_nek_a.mtrl", "/mt_c0201a0020_nek_b.mtrl" }, MdlFile.Read(WrittenModel(plan)).Materials.ToArray());
        Assert.True(plan.Changes.All(c => c.To != "unused material dropped"), string.Join("; ", plan.Changes));
    }

    private static void AccessoryUnreadableModel()
    {
        using var mod = TopMod();
        var broken = OutOfRangeModel("/mt_c0201e0100_top_a.mtrl");
        mod.File("top.mdl", broken);
        var plan = PlanItem(mod, StandardGame(), Top, new GearItem(GearSlot.Neck, 20, 1), ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        var renamed = ResourceReferences.Rewrite(".mdl", broken,
            new Dictionary<string, string> { ["/mt_c0201e0100_top_a.mtrl"] = "/mt_c0201a0020_nek_a.mtrl" });
        Assert.True(WrittenModel(plan).AsSpan().SequenceEqual(renamed), "only the material's name changes");
        Assert.Equal(new[] { "eqp_not_transferable", "target_imc_missing" }, plan.Diagnostics.Select(d => d.Code).Order().ToArray());
    }

    private static void AccessoryOnlyTagClashesInV5()
    {
        using var mod = TopMod();
        var model = TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl"], attributes: ["atr_tv_a", "atr_nv_a"]);
        BinaryPrimitives.WriteUInt32LittleEndian(model, MdlFile.Version5);
        mod.File("top.mdl", model);
        var plan = PlanItem(mod, StandardGame(), Top, new GearItem(GearSlot.Neck, 20, 1), ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Says(plan, "part_tags_not_merged",
            "Default: top.mdl has parts tagged atr_tv_a as well as parts tagged atr_nv_a. Those would have to be merged, but as an MDL " +
            "version 5 model it cannot be edited here, so the parts tagged atr_tv_a keep their old tags and the neck cannot switch them. " +
            "Re-export the model with a current tool, then convert it again.");
        Assert.Equal(new[] { "atr_tv_a", "atr_nv_a" },
            ResourceReferences.ReadMdlStrings(WrittenModel(plan)).Where(s => s.StartsWith("atr_", StringComparison.Ordinal)).ToArray());
        Assert.True(plan.Changes.All(c => c.Category != "Part tag"), string.Join("; ", plan.Changes));
    }

    // ── One game path for both items ────────────────────────────────────────

    /// <summary>
    /// A top that becomes the gloves of its own set: the material is named for no slot, so both load it at one path, and the
    /// texture it names is the top's. Changing it would change the top.
    /// </summary>
    private static void AdditiveSharedPath()
    {
        using var mod = OnePathMod();
        var plan = PlanItem(mod, StandardGame(), Top, new GearItem(GearSlot.Hands, 100, 1), ConversionOutputMode.AddToMod);
        NothingBlocks(plan);
        Says(plan, "additive_shared_path",
            $"{SharedMaterial} is loaded under the same game path by both items, so it keeps the original's references and the converted item reuses them.");
        Assert.Equal("main.mtrl", plan.Result.Default.FileEntries().Single(e => e.Key == SharedMaterial).Local);
        Assert.True(plan.Files.All(f => f.Destination != "main.mtrl" && !f.Destination.EndsWith(".mtrl", StringComparison.Ordinal)),
            string.Join("; ", plan.Files.Select(f => f.Destination)));
    }

    private static void InPlaceSharedPath()
    {
        using var mod = OnePathMod();
        var plan = PlanItem(mod, StandardGame(), Top, new GearItem(GearSlot.Hands, 100, 1), ConversionOutputMode.InPlace);
        NothingBlocks(plan);
        Says(plan, "additive_shared_path");
        var written = plan.Files.Single(f => f.Destination.EndsWith(".mtrl", StringComparison.Ordinal));
        Assert.Equal("Write||main.mtrl|references retargeted", $"{written.Operation}|{written.Source}|{written.Destination}|{written.Reason}");
        Assert.Equal(new[] { TopTexture.Replace("_top", "_glv") }, MtrlFile.ReadTexturePaths(written.Content!).ToArray());
        Assert.Equal(new[] { SharedMaterial, TopModel.Replace("_top", "_glv"), TopTexture.Replace("_top", "_glv") },
            Keys(plan.Result.Default).Order(StringComparer.Ordinal).ToArray());
    }

    private static void AdditiveDefaultDependency()
    {
        using var mod = GameMaterialMod();
        const string material = "chara/equipment/e0300/material/v0001/mt_c0101e0300_top_a.mtrl";
        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.AddToMod);
        NothingBlocks(plan);
        Says(plan, "additive_default_dependency",
            "1 file(s) the game provides were added to the mod's default files so the converted item is complete. They apply whenever the mod " +
            "is enabled, not only when the option holding the converted item is on.");
        Assert.Equal(new[] { $"{material}|{GamePath.ToLocal(material)}" }, plan.Result.Default.FileEntries().Select(e => $"{e.Key}|{e.Local}").ToArray());
        Assert.Equal($"game file {TopRoot}/material/v0001/mt_c0101e0100_top_a.mtrl",
            plan.Files.Single(f => f.Destination == GamePath.ToLocal(material)).Reason);

        Says(PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.InPlace), "additive_default_dependency");
    }

    /// <summary>
    /// The swapped material names the top's texture. In place the converted copy takes the swap's place; added to the mod,
    /// the original still needs the swap.
    /// </summary>
    private static void SwapUnderOnePath()
    {
        const string swapped = "chara/equipment/e0555/material/v0001/mt_c0201e0555_top_a.mtrl";
        using var mod = OnePathMod(swapped);
        var game = StandardGame();
        game.Files[swapped] = Mtrl(TopTexture);
        var gloves = new GearItem(GearSlot.Hands, 100, 1);

        var plan = PlanItem(mod, game, Top, gloves, ConversionOutputMode.InPlace);
        NothingBlocks(plan);
        Assert.Equal(0, plan.Result.Default.SwapEntries().Count());
        Assert.Equal(GamePath.ToLocal(SharedMaterial), plan.Result.Default.FileEntries().Single(e => e.Key == SharedMaterial).Local);
        var copy = plan.Files.Single(f => f.Destination == GamePath.ToLocal(SharedMaterial));
        Assert.Equal($"game file {swapped}, references retargeted", copy.Reason);
        Assert.Equal(new[] { TopTexture.Replace("_top", "_glv") }, MtrlFile.ReadTexturePaths(copy.Content!).ToArray());
        Assert.True(plan.Changes.Contains(new PlanChange("File swap", "Default", SharedMaterial, SharedMaterial)), string.Join("; ", plan.Changes));

        plan = PlanItem(mod, game, Top, gloves, ConversionOutputMode.AddToMod);
        NothingBlocks(plan);
        Assert.Equal((SharedMaterial, swapped), plan.Result.Default.SwapEntries().Single());
        Assert.True(plan.Changes.All(c => c.Category != "File swap") && plan.Files.All(f => !f.Destination.EndsWith(".mtrl", StringComparison.Ordinal)),
            string.Join("; ", plan.Changes));
    }

    private static void SwapUnderOnePathStays()
    {
        const string swapped = "chara/equipment/e0555/material/v0001/mt_c0201e0555_top_a.mtrl";
        using var mod = OnePathMod(swapped);
        var game = StandardGame();
        game.Files[swapped] = Mtrl(White);
        var plan = PlanItem(mod, game, Top, new GearItem(GearSlot.Hands, 100, 1), ConversionOutputMode.InPlace);
        NothingBlocks(plan);
        Assert.Equal((SharedMaterial, swapped), plan.Result.Default.SwapEntries().Single());
        Assert.True(plan.Changes.All(c => c.Category != "File swap"), string.Join("; ", plan.Changes));
    }

    /// <summary>A file wins over a swap of the same path, so the swapped file never loads and no copy of it is made.</summary>
    private static void SwapHiddenByFile()
    {
        const string swapped = "chara/equipment/e0555/material/v0001/mt_c0201e0555_top_a.mtrl";
        const string target = "chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl";
        using var mod = new TempDir();
        Define(mod, Holding([TopModel, "top.mdl", TopMaterial, "top.mtrl", TopTexture, "top.tex"], swaps: [TopMaterial, swapped]));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl(TopTexture));
        mod.File("top.tex", [1]);
        var game = StandardGame();
        game.Files[swapped] = Mtrl(TopTexture);
        var plan = PlanItem(mod, game, Top, OtherTop, ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Assert.Equal((target, swapped), plan.Result.Default.SwapEntries().Single());
        Assert.Equal("top.mtrl", plan.Result.Default.FileEntries().Single(e => e.Key == target).Local);
        Assert.Equal(1, plan.Files.Count(f => f.Destination.EndsWith(".mtrl", StringComparison.Ordinal)));
    }

    private static void SwapCopySharedByOptions()
    {
        const string swapped = "chara/equipment/e0555/material/v0001/mt_c0201e0555_top_a.mtrl";
        const string target = "chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl";
        using var mod = new TempDir();
        Define(mod, Holding([TopModel, "top.mdl", TopTexture, "top.tex"]),
            Choice("Colour", "Red", Holding([], swaps: [TopMaterial, swapped])), Choice("Style", "On", Holding([], swaps: [TopMaterial, swapped])));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.tex", [1]);
        var game = StandardGame();
        game.Files[swapped] = Mtrl(TopTexture);
        var plan = PlanItem(mod, game, Top, OtherTop, ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Assert.Equal(1, plan.Files.Count(f => f.Reason == $"game file {swapped}, references retargeted"));
        foreach (var option in plan.Result.Groups.SelectMany(g => g.Containers))
        {
            Assert.Equal((target, GamePath.ToLocal(target)), option.FileEntries().Single());
            Assert.Equal(0, option.SwapEntries().Count());
        }
    }

    private static void SwapCopySharedByRun()
    {
        const string swapped = "chara/equipment/e0555/material/v0001/mt_c0201e0555_top_a.mtrl";
        const string texture = $"{TopRoot}/texture/doggo_n.tex";
        using var mod = TwoSlotMod([texture, "doggo.tex"], [SharedMaterial, swapped]);
        mod.File("doggo.tex", [1]);
        var game = StandardGame();
        game.Files[swapped] = Mtrl(texture);
        var plan = RunBodyAndLegs(mod, game, ConversionOutputMode.NewMod);
        Assert.Equal(1, plan.Files.Count(f => f.Reason == $"game file {swapped}, references retargeted"));
        Assert.Equal(new[]
        {
            "chara/equipment/e0300/material/v0001/mt_doggo_a.mtrl", "chara/equipment/e0300/model/c0201e0300_dwn.mdl",
            "chara/equipment/e0300/model/c0201e0300_top.mdl", "chara/equipment/e0300/texture/doggo_n.tex",
        }, Keys(plan.Result.Default).Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>Each conversion alone leaves the swap for the other slot; with both gone, nothing loads the old path.</summary>
    private static void SwapSharedBySlotsMoves()
    {
        const string texture = $"{TopRoot}/texture/doggo_n.tex";
        using var mod = TwoSlotMod([SharedMaterial, "doggo.mtrl"], [texture, White]);
        mod.File("doggo.mtrl", Mtrl(texture));
        var plan = RunBodyAndLegs(mod, StandardGame(), ConversionOutputMode.InPlace);
        Assert.Equal(("chara/equipment/e0300/texture/doggo_n.tex", White), plan.Result.Default.SwapEntries().Single());
        Assert.True(Keys(plan.Result.Default).All(k => k.StartsWith("chara/equipment/e0300/", StringComparison.Ordinal)),
            string.Join(", ", Keys(plan.Result.Default)));
    }

    // ── Files the game provides ─────────────────────────────────────────────

    private static void GeneratedTargetConflict()
    {
        const string material = "chara/equipment/e0300/material/v0001/mt_c0101e0300_top_a.mtrl";
        using var mod = new TempDir();
        Define(mod, Holding([$"{TopRoot}/model/c0101e0100_top.mdl", "top.mdl", material, "other.mtrl"]));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0101e0100_top_a.mtrl"));
        mod.File("other.mtrl", Mtrl(White));
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = PlanItem(mod, StandardGame(), Top, OtherTop, mode);
            Says(plan, "target_conflict", $"The default option already redirects {material}.");
            Assert.True(plan.HasBlockers, "it blocks");
            Assert.Equal("other.mtrl", plan.Result.Default.FileEntries().Single(e => e.Key == material).Local);
        }
        // A new mod holds only the converted item, so the mod's own entry for the target is not in the way.
        NothingBlocks(PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.NewMod));
    }

    private static void GeneratedFileSharedByRun()
    {
        const string target = "chara/equipment/e0300/material/v0001/mt_doggo_a.mtrl";
        using var mod = TwoSlotMod([], []);
        var game = StandardGame();
        game.Files[SharedMaterial] = Mtrl(White);
        var plan = RunBodyAndLegs(mod, game, ConversionOutputMode.NewMod);
        Assert.Equal(1, plan.Files.Count(f => f.Reason == $"game file {SharedMaterial}"));
        Assert.Equal(GamePath.ToLocal(target), plan.Result.Default.FileEntries().Single(e => e.Key == target).Local);
    }

    private static void SourceEffectAndAnimation()
    {
        using var mod = TopMod();
        var game = StandardGame();
        game.Files[$"{TopRoot}/e0100.imc"] = Imc(1, 5, (_, _) => new ImcEntry(1, 0, 0x3FF, 0, 5, 2));
        game.Files[$"{TopRoot}/vfx/eff/ve0005.avfx"] = [1, 2, 3];
        var plan = PlanItem(mod, game, Top, OtherTop, ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        const string effect = "chara/equipment/e0300/vfx/eff/ve0005.avfx";
        Assert.Equal(GamePath.ToLocal(effect), plan.Result.Default.FileEntries().Single(e => e.Key == effect).Local);
        Assert.True(plan.Files.Single(f => f.Destination == GamePath.ToLocal(effect)).Content is [1, 2, 3], "the game's effect is copied");
        Assert.True(plan.Changes.Contains(new PlanChange("Game dependency", "Default", $"{TopRoot}/vfx/eff/ve0005.avfx", "copied from the game")),
            string.Join("; ", plan.Changes));
        Says(plan, "material_animation", "The source variant uses material animation 2; animation files are not relocated.");
    }

    // ── What another slot of the set loads ──────────────────────────────────

    private static void InPlaceUnreadableOtherSlot()
    {
        using var mod = new TempDir();
        const string legs = $"{TopRoot}/model/c0201e0100_dwn.mdl";
        Define(mod, Holding([TopModel, "top.mdl", TopMaterial, "top.mtrl", legs, "legs.mdl"]));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl(White));
        mod.File("legs.mdl", [1, 2, 3]);
        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.InPlace);
        Assert.Equal(0, plan.Diagnostics.Count);
        Assert.Equal(new[] { legs, "chara/equipment/e0300/model/c0201e0300_top.mdl", "chara/equipment/e0300/material/v0001/mt_c0201e0300_top_a.mtrl" },
            Keys(plan.Result.Default).ToArray());
    }

    /// <summary>
    /// The game's legs name the top's material b, which they look up in the folder of their IMC entry: the mod's option sends
    /// them to folder 4. They name material c with its complete path. Nothing loads material d but the top.
    /// </summary>
    private static void InPlaceOtherSlotLoads()
    {
        const string inFolder = $"{TopRoot}/material/v0004/mt_c0201e0100_top_b.mtrl";
        const string complete = $"{TopRoot}/material/v0009/mt_c0201e0100_top_c.mtrl";
        const string own = $"{TopRoot}/material/v0009/mt_c0201e0100_top_d.mtrl";
        using var mod = new TempDir();
        Define(mod, Holding([TopModel, "top.mdl", inFolder, "b.mtrl", complete, "c.mtrl", own, "d.mtrl"]),
            Choice("Legs", "On", Holding([], manipulations: [GearManipulations.Imc(new GearItem(GearSlot.Legs, 100, 1), 1, new ImcEntry(4, 0, 0, 0, 0, 0))])));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201b0001_a.mtrl"));
        foreach (var name in new[] { "b", "c", "d" }) mod.File($"{name}.mtrl", Mtrl(White));
        var game = StandardGame();
        game.Files[$"{TopRoot}/model/c0201e0100_dwn.mdl"] = TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_b.mtrl", complete]);

        var plan = PlanItem(mod, game, Top, OtherTop, ConversionOutputMode.InPlace);
        NothingBlocks(plan);
        Assert.Equal(new[] { inFolder, complete }, Keys(plan.Result.Default).Where(k => k.StartsWith(TopRoot, StringComparison.Ordinal)).ToArray());
        string To(string path) => plan.Changes.Single(c => c.Category == "Game path" && c.From == path).To;
        const string kept = " (the source path stays as well: another file of the mod or the game loads it)";
        Assert.Equal("chara/equipment/e0300/material/v0004/mt_c0201e0300_top_b.mtrl" + kept, To(inFolder));
        Assert.Equal("chara/equipment/e0300/material/v0009/mt_c0201e0300_top_c.mtrl" + kept, To(complete));
        Assert.Equal("chara/equipment/e0300/material/v0009/mt_c0201e0300_top_d.mtrl", To(own));
    }

    // ── Files that cannot be worked with ────────────────────────────────────

    private static void UnreadableResource()
    {
        using var mod = TopMod();
        mod.File("top.mtrl", [1, 2, 3]);
        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.InPlace);
        Says(plan, "unreadable_resource", $"Default: top.mtrl ({TopMaterial}) cannot be parsed: MTRL header is truncated.");
        Assert.True(plan.HasBlockers && plan.Files.Count == 0, "nothing is planned");
        Assert.Equal(new[] { TopModel, TopMaterial }, Keys(plan.Result.Default).ToArray());
    }

    private static void RewriteFailed()
    {
        using var mod = TopMod();
        // The name of another slot's material gets longer, and a model with edge geometry cannot be shifted.
        var model = TestAssets.CreateMdl(material: "/mt_c0201e0100_dwn_a.mtrl");
        BinaryPrimitives.WriteUInt32LittleEndian(model.AsSpan(LodTable(model) + 28), 16);
        mod.File("top.mdl", model);
        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.NewMod);
        Says(plan, "rewrite_failed",
            "Default: top.mdl cannot be rewritten: MDL files with edge geometry only support same-length material renames.");
        Assert.True(plan.HasBlockers && plan.Files.Count == 0, "nothing is planned");
    }

    // ── Materials ───────────────────────────────────────────────────────────

    /// <summary>
    /// A left ring's material no model loads takes the right ring's name; one its model names, however it does, keeps the
    /// left's. The one named for no item is only found through the model.
    /// </summary>
    private static void CompleteMaterialPaths()
    {
        const string root = "chara/accessory/a0100", target = "chara/accessory/a0300";
        const string own = $"{root}/material/v0007/mt_c0201a0100_ril_a.mtrl", plain = $"{root}/material/v0007/mt_doggo_a.mtrl";
        const string loose = $"{root}/material/v0007/mt_c0201a0100_ril_b.mtrl";
        using var mod = new TempDir();
        Define(mod, Holding([$"{root}/model/c0201a0100_ril.mdl", "ring.mdl", own, "own.mtrl", plain, "plain.mtrl", loose, "loose.mtrl"]));
        mod.File("ring.mdl", TestAssets.CreateMultiMeshMdl([own, plain]));
        foreach (var name in new[] { "own", "plain", "loose" }) mod.File($"{name}.mtrl", Mtrl(White));
        var plan = PlanItem(mod, StandardGame(), new GearItem(GearSlot.LFinger, 100, 1), new GearItem(GearSlot.LFinger, 300, 1), ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Assert.Equal(new[]
        {
            $"{target}/model/c0201a0300_ril.mdl", $"{target}/material/v0007/mt_c0201a0300_ril_a.mtrl", $"{target}/material/v0007/mt_doggo_a.mtrl",
            $"{target}/material/v0007/mt_c0201a0300_rir_b.mtrl",
        }, Keys(plan.Result.Default).ToArray());
        Assert.Equal(new[] { $"{target}/material/v0007/mt_c0201a0300_ril_a.mtrl", $"{target}/material/v0007/mt_doggo_a.mtrl" },
            ResourceReferences.ReadMdlMaterials(WrittenModel(plan)).ToArray());
    }

    private static void ModelOutsideModelFolder()
    {
        using var mod = new TempDir();
        Define(mod, Holding([$"{TopRoot}/extra/c0201e0100_top.mdl", "extra.mdl"]));
        mod.File("extra.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_z.mtrl"));
        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.NewMod);
        Assert.Equal(0, plan.Diagnostics.Count);
        Assert.Equal(new[] { "chara/equipment/e0300/extra/c0201e0300_top.mdl" }, Keys(plan.Result.Default).ToArray());
    }

    // ── Groups and options ──────────────────────────────────────────────────

    private static void ImcGroupCopyName()
    {
        using var mod = new TempDir();
        Define(mod, Holding([TopModel, "top.mdl"]), (JsonObject)JsonNode.Parse(PartToggles(100, 1))!, Choice("parts (Converted)", "On", new JsonObject()));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.AddToMod);
        NothingBlocks(plan);
        Assert.Equal(new[] { "Parts", "parts (Converted)", "Parts (converted 2)" }, plan.Result.Groups.Select(g => g.Name).ToArray());
        Says(plan, "additive_imc_group_duplicated",
            "'Parts' controls the IMC attributes of a single item, so the converted item got its own copy of it. Everything else stays under " +
            "the original's options, but these attributes are toggled separately.");
    }

    /// <summary>Penumbra ignores a redirect to a missing file, and so does the conversion, although another option supplies the path.</summary>
    private static void MissingFileOfOneOption()
    {
        using var mod = new TempDir();
        var swap = new[] { "chara/equipment/e0777/texture/v01_c0201e0777_top_n.tex", White };
        Define(mod, Holding([], swaps: swap), Choice("Style", "On", Holding([TopModel, "top.mdl"])), Choice("Other", "On", Holding([TopModel, "gone.mdl"])));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201b0001_a.mtrl"));
        const string missing = $"Other / On: gone.mdl (for {TopModel}) does not exist and is ignored.";

        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.NewMod);
        NothingBlocks(plan);
        Says(plan, "missing_local_file", missing);
        // Without the converted model the other group has nothing left, nor has the swap, which is another item's.
        Assert.Equal("Style", string.Join(", ", plan.Result.Groups.Select(g => g.Name)));
        Assert.Equal(0, plan.Result.Default.SwapEntries().Count());

        plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.InPlace);
        Says(plan, "missing_local_file", missing);
        Assert.Equal((TopModel, "gone.mdl"), plan.Result.Groups[1].Containers.Single().FileEntries().Single());
        Assert.Equal((swap[0], swap[1]), plan.Result.Default.SwapEntries().Single());
    }

    private static void RefusedRequests()
    {
        using var mod = TopMod();
        var planner = new GearConversionPlanner(StandardGame());
        var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace);
        Assert.Equal("The request and the planning context disagree about the output mode. (Parameter 'request')", Assert.Throws<ArgumentException>(
            () => planner.Plan(context, new GearConversionRequest(Top, OtherTop, ConversionOutputMode.NewMod))).Message);

        foreach (var (from, to, message) in new[]
                 {
                     (Top, Top with { Variant = 2 }, "Source and target are the same item slot."),
                     (new GearItem(GearSlot.Head, 100, 1), new GearItem(GearSlot.Glasses, 100, 1), "Head and facewear with the same model ID share every game path."),
                     (new GearItem(GearSlot.Glasses, 100, 1), new GearItem(GearSlot.Head, 100, 1), "Head and facewear with the same model ID share every game path."),
                 })
        {
            var plan = PlanItem(mod, StandardGame(), from, to, ConversionOutputMode.InPlace);
            Assert.Equal(new[] { new PlanDiagnostic("identical_roots", message, true) }, plan.Diagnostics.ToArray());
            Assert.Equal(0, plan.Files.Count + plan.Changes.Count);
        }
    }

    // ── Race conversions ────────────────────────────────────────────────────

    private static void RaceRequestRefusals()
    {
        using var mod = HatMod();
        foreach (var (from, to, message) in new (ushort, ushort, string)[]
                 {
                     (101, 9104, "Both races must be playable races."), (104, 1401, "Both races must be playable races."),
                     (101, 101, "Source and target are the same race."),
                 })
            Assert.Equal(new[] { new PlanDiagnostic("race_conversion", message, true) },
                PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, from, to, ConversionOutputMode.NewMod).Diagnostics.ToArray());
    }

    private static void RaceWithoutPbd()
    {
        using var mod = HatMod();
        var game = HatGame();
        game.Files.Remove("chara/xls/boneDeformer/human.pbd");
        var plan = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.Equal(new[] { new PlanDiagnostic("pbd_missing", "human.pbd could not be read, so the model cannot be reshaped for another race.", true) },
            plan.Diagnostics.ToArray());

        game.Files["chara/xls/boneDeformer/human.pbd"] = [1];
        plan = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.Equal(new[]
        {
            new PlanDiagnostic("pbd_invalid", "human.pbd cannot be used (PBD header is truncated.), so the model cannot be reshaped for Au Ra Female.", true),
        }, plan.Diagnostics.ToArray());
    }

    private static void RaceUnusableModels()
    {
        const string material = "/mt_c0101e0350_met_a.mtrl";
        var old = HatModel();
        BinaryPrimitives.WriteUInt32LittleEndian(old, MdlFile.Version5);
        var edges = HatModel();
        BinaryPrimitives.WriteUInt32LittleEndian(edges.AsSpan(LodTable(edges) + 28), 16);
        foreach (var (model, code, message) in new[]
                 {
                     (old, "unsupported_mdl_version", "Default: hat.mdl: MDL version 5 is not supported for race conversion. " +
                                                      "Re-export the model with a current tool to convert it to another race."),
                     (edges, "unsupported_edge_geometry", null),
                     (OutOfRangeModel(material), "malformed_mdl", "Default: hat.mdl cannot be reshaped: MDL vertex buffer range is outside the file."),
                 })
        {
            using var mod = HatMod();
            mod.File("hat.mdl", model);
            var plan = PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
            var found = plan.Diagnostics.Single();
            Assert.True(found.IsBlocker && plan.Files.Count == 0, "it blocks, with nothing planned");
            Assert.Equal(code, found.Code);
            // The converter's own reason, after the file it is about.
            if (message != null) Assert.Equal(message, found.Message);
            else Assert.True(found.Message.StartsWith("Default: hat.mdl: ", StringComparison.Ordinal), found.Message);
        }
    }

    private static void RaceUnresolvedBones()
    {
        foreach (var (model, bones) in new[]
                 {
                     (TestAssets.CreateMdl(boneName: "j_umc", material: "/mt_c0101e0350_met_a.mtrl"),
                         "j_umc is in neither the game's race tree nor below a bone that is, so the parts weighted to it keep their Midlander Male shape."),
                     (TestAssets.CreateMdl(twoBones: true, material: "/mt_c0101e0350_met_a.mtrl"),
                         "a, b are in neither the game's race tree nor below a bone that is, so the parts weighted to them keep their Midlander Male shape."),
                 })
        {
            using var mod = HatMod();
            mod.File("hat.mdl", model);
            var plan = PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
            NothingBlocks(plan);
            Says(plan, "race_bones_unresolved", $"Default: hat.mdl: {bones}");
        }
    }

    private static void RaceSkeletonProblems()
    {
        const string table = "chara/xls/charadb/extra_met.est";
        using var mod = HatMod();
        var game = HatGame();
        game.Files[table] = [1];
        // In place the table is read a second time, for what other hats load; that one stays silent.
        foreach (var mode in new[] { ConversionOutputMode.NewMod, ConversionOutputMode.InPlace })
        {
            var broken = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1401, mode);
            Assert.Equal(new[]
            {
                new PlanDiagnostic("est_invalid", $"{table} cannot be read (EST header is truncated.), so the extra skeleton is not carried over.", false),
            }, broken.Diagnostics.ToArray());
            Assert.Equal(0, MetadataOf(broken.Result.Default, "Est").Length);
        }

        game.Files[table] = TestAssets.CreateEst((350, 101, 7));
        var plan = PlanRace(mod.Path, game, GearSlot.Head, 350, 101, 1401, ConversionOutputMode.NewMod);
        Assert.Equal(new[]
        {
            new PlanDiagnostic("extra_skeleton_missing", "The item loads extra skeleton m0007, which neither the mod nor the game has for Midlander Male " +
                "or Au Ra Female; the model may not show for Au Ra Female.", false),
        }, plan.Diagnostics.ToArray());
        Assert.Equal(new[] { "Est AuRa Female Head 350 = 7" }, MetadataOf(plan.Result.Default, "Est"));
    }

    /// <summary>The source race's entry names only a material of its own (1): given to the target race, it must also name the model.</summary>
    private static void RaceEntryGetsModelBit()
    {
        using var mod = new TempDir();
        var hat = new GearItem(GearSlot.Head, 350, 1);
        Define(mod, Holding([$"{HatRoot}/model/c0101e0350_met.mdl", "hat.mdl"], manipulations: [GearManipulations.Eqdp(hat, 101, 1)]));
        mod.File("hat.mdl", HatModel());
        var plan = PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, 101, 1401, ConversionOutputMode.InPlace);
        NothingBlocks(plan);
        Assert.Equal(new[] { "Eqdp AuRa Female Head 350 = 3" }, MetadataOf(plan.Result.Default, "Eqdp"));
        Assert.True(plan.Changes.Contains(new PlanChange("Metadata", "Default", "Au Ra Female model shipped by the mod",
            "Eqdp[Slot=Head, SetId=350, Race=AuRa, Gender=Female] 3")), string.Join("; ", plan.Changes));
    }

    private static void RaceEmptyManipulations()
    {
        using var mod = new TempDir();
        Define(mod, Holding([$"{HatRoot}/model/c0101e0350_met.mdl", "hat.mdl"]), Choice("Style", "On", Holding([], manipulations: [null])));
        mod.File("hat.mdl", HatModel());
        var plan = PlanRace(mod.Path, HatGame(), GearSlot.Head, 350, 101, 1401, ConversionOutputMode.InPlace);
        NothingBlocks(plan);
        Assert.True(!plan.Result.Groups.Single().Containers.Single().Node.ContainsKey("Manipulations"), "no empty list is written");
    }

    private static void RaceRunKeepsMetadata()
    {
        using var mod = new TempDir();
        GearItem hat = new(GearSlot.Head, 350, 1), earring = new(GearSlot.Ears, 120, 1);
        Define(mod, Holding([$"{HatRoot}/model/c0101e0350_met.mdl", "hat.mdl", "chara/accessory/a0120/model/c0101a0120_ear.mdl", "ear.mdl"],
            manipulations: [GearManipulations.Eqdp(hat, 101, 3), GearManipulations.Eqdp(earring, 101, 2)]));
        mod.File("hat.mdl", HatModel());
        mod.File("ear.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: "/mt_c0101a0120_ear_a.mtrl"));
        var planner = new GearConversionPlanner(HatGame());
        var context = new ModPlanContext(mod.Path, ConversionOutputMode.NewMod, shared: true);
        var merger = new ModPlanMerger(context);
        foreach (var item in new[] { hat, earring })
        {
            var entry = merger.Add($"{item.Slot}", [item.Root], ctx => planner.Plan(ctx,
                new GearConversionRequest(item, item, ConversionOutputMode.NewMod) { Race = new GearRaceChange(101, 1401) }));
            Assert.True(!entry.Rejected, entry.Diagnostics.Messages());
        }
        Assert.Equal(new[] { "Eqdp AuRa Female Head 350 = 3", "Eqdp AuRa Female Ears 120 = 2" }, MetadataOf(context.Result.Default));
    }

    // ── Mod-local paths ─────────────────────────────────────────────────────

    private static void JunctionIsRefused()
    {
        using var outside = new TempDir();
        using var mod = new TempDir();
        outside.File("top.mtrl", [1]);
        mod.File("real/top.mtrl", [1]);
        var link = Path.Combine(mod.Path, "link");
        WithJunction(link, outside.Path, () =>
        {
            Assert.True(File.Exists(Path.Combine(link, "top.mtrl")), "the junction leads to the file");
            var refused = $"Reparse points are not allowed in mod paths: {link}";
            Assert.Equal(refused, Assert.Throws<InvalidDataException>(() => PathSafety.ResolveRelative(mod.Path, "link/top.mtrl")).Message);
            // Also for a file that is not there, which could be written.
            Assert.Equal(refused, Assert.Throws<InvalidDataException>(() => PathSafety.ResolveRelative(mod.Path, @"link\new\file.tex")).Message);
            Assert.Equal(Path.Combine(mod.Path, "real", "top.mtrl"), PathSafety.ResolveRelative(mod.Path, "real/top.mtrl"));
        });
        Assert.True(File.Exists(Path.Combine(outside.Path, "top.mtrl")), "removing the junction leaves its target alone");
    }

    private static void EmptyAndMissingPaths()
    {
        using var mod = new TempDir();
        Assert.Equal("Root and candidate paths are required.", Assert.Throws<InvalidDataException>(() => PathSafety.EnsureContained(" ", mod.Path)).Message);
        Assert.Equal("Root and candidate paths are required.", Assert.Throws<InvalidDataException>(() => PathSafety.EnsureContained(mod.Path, "")).Message);
        var file = Path.Combine(mod.Path, "new", "file.tex");
        Assert.Equal(file, PathSafety.EnsureContained(mod.Path, file));
        Assert.Equal(file, Assert.Throws<FileNotFoundException>(() => PathSafety.EnsureContained(mod.Path, file, requireExisting: true)).FileName);
        Assert.True(!PathSafety.IsDirectChild(mod.Path, "a\0b"), "a path no folder can have is no mod's");
    }

    private static void JunctionToRootIsFollowed()
    {
        using var root = new TempDir();
        using var elsewhere = new TempDir();
        Directory.CreateDirectory(Path.Combine(root.Path, "Foo"));
        var link = Path.Combine(elsewhere.Path, "mods");
        WithJunction(link, root.Path, () =>
        {
            Assert.Equal(Path.Combine(root.Path, "Foo"), PathSafety.Resolved(Path.Combine(link, "Foo")));
            Assert.True(PathSafety.IsDirectChild(root.Path, Path.Combine(link, "Foo")), "the mod opened through the junction");
            Assert.True(PathSafety.IsDirectChild(link, Path.Combine(root.Path, "Foo")), "Penumbra's folder set to the junction");
            Assert.True(!PathSafety.IsDirectChild(elsewhere.Path, Path.Combine(link, "Foo")), "the folder holding the junction is not it");
        });
    }

    private static void JunctionAsModFolder()
    {
        using var real = new TempDir();
        using var mods = new TempDir();
        Define(real, Holding([TopModel, "top.mdl"]));
        real.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201b0001_a.mtrl"));
        var link = Path.Combine(mods.Path, "mod");
        WithJunction(link, real.Path, () =>
        {
            Assert.Equal(Path.Combine(link, "top.mdl"), PathSafety.ResolveRelative(link, "top.mdl"));
            Assert.Throws<InvalidDataException>(() => PathSafety.ResolveRelative(link, @"..\top.mdl"));
            var plan = new GearConversionPlanner(StandardGame()).Plan(link, new GearConversionRequest(Top, OtherTop, ConversionOutputMode.NewMod));
            Assert.Unblocked(plan);
            Assert.Equal(new[] { "chara/equipment/e0300/model/c0201e0300_top.mdl" }, Keys(plan.Result.Default).ToArray());
            Assert.True(PathSafety.LinkedFolder(link)?.Contains(real.Path) == true, "says where it leads");
            Assert.True(PathSafety.LinkedFolder(link + Path.DirectorySeparatorChar) != null, "also when spelled with a separator");
        });
        Assert.Equal(null, PathSafety.LinkedFolder(real.Path));
    }

    private static void ShortImcEntryIsNotDoubled()
    {
        using var mod = new TempDir();
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Top","DefaultData":{"Files":{"{{{TopModel}}}":"top.mdl"},"Manipulations":[
              {"Type":"Imc","Manipulation":{"ObjectType":"Equipment","PrimaryId":100,"Variant":1,"EquipSlot":"Body",
               "Entry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":7} } }]} }
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201b0001_a.mtrl"));
        var plan = PlanItem(mod, StandardGame(), Top, OtherTop, ConversionOutputMode.NewMod);
        Assert.Unblocked(plan);
        var entries = plan.Result.Default.ManipulationEntries().Where(m => Json.StringEquals(m["Type"], "Imc")).Select(m => m["Manipulation"]!).ToList();
        Assert.True(entries.Count > 0 && entries.All(m => Json.GetInt(m["Entry"]!["SoundId"], 0) == 7), "the mod's entry is the one that counts");
        Assert.Equal(entries.Count, entries.Select(m => Json.GetInt(m["Variant"], -1)).Distinct().Count());
    }

    /// <summary>
    /// Files outside the mod are no part of it, although they exist: each container that redirects to one says so once per
    /// file, a new mod leaves the redirect out and an edited one leaves it alone.
    /// </summary>
    private static void UnsafeLocalPaths()
    {
        const string normal = $"{TopRoot}/texture/v01_c0201e0100_top_n.tex", mask = $"{TopRoot}/texture/v01_c0201e0100_top_m.tex";
        using var outside = new TempDir();
        using var parent = new TempDir();
        outside.File("top.mtrl", Mtrl(White));
        parent.File("outside.tex", [1]);
        using var mod = new TempDir();
        var directory = Path.Combine(parent.Path, "mod");
        Define(mod, Holding([TopModel, "top.mdl", TopMaterial, "link/top.mtrl", normal, @"..\outside.tex", mask, @"..\outside.tex"]),
            Choice("Colour", "Red", Holding([normal, @"..\outside.tex", TopMaterial, @"link\top.mtrl"])));
        parent.File("mod/meta.json", File.ReadAllBytes(Path.Combine(mod.Path, "meta.json")));
        parent.File("mod/top.mdl", TestAssets.CreateMdl(material: "/mt_c0201b0001_a.mtrl"));
        var link = Path.Combine(directory, "link");
        WithJunction(link, outside.Path, () =>
        {
            var junction = $"is not a valid mod-local path (Reparse points are not allowed in mod paths: {link}).";
            var escape = $@"'..\outside.tex' is not a valid mod-local path (Path escapes the authorized root: {directory}\..\outside.tex).";
            foreach (var mode in new[] { ConversionOutputMode.NewMod, ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
            {
                var plan = new GearConversionPlanner(StandardGame()).Plan(directory, new GearConversionRequest(Top, OtherTop, mode));
                Assert.Equal(new[]
                {
                    new PlanDiagnostic("unsafe_local_path", $"Default: 'link/top.mtrl' {junction}", false),
                    new PlanDiagnostic("unsafe_local_path", $"Default: {escape}", false),
                    new PlanDiagnostic("unsafe_local_path", $"Colour / Red: {escape}", false),
                    new PlanDiagnostic("unsafe_local_path", $@"Colour / Red: 'link\top.mtrl' {junction}", false),
                }, plan.Diagnostics.ToArray());

                const string converted = "chara/equipment/e0300/model/c0201e0300_top.mdl";
                Assert.Equal(mode switch
                {
                    ConversionOutputMode.NewMod  => [converted],
                    ConversionOutputMode.InPlace => [TopMaterial, normal, mask, converted],
                    _                            => new[] { TopModel, TopMaterial, normal, mask, converted },
                }, Keys(plan.Result.Default).ToArray());
                Assert.Equal(mode.IsNewMod() ? "" : $@"{normal}|..\outside.tex, {TopMaterial}|link\top.mtrl",
                    string.Join(", ", plan.Result.Groups.SelectMany(g => g.Containers).SelectMany(c => c.FileEntries()).Select(e => $"{e.Key}|{e.Local}")));
            }
        });
    }

    /// <summary>Runs <paramref name="test"/> with a junction, which needs no rights a symbolic link would, and takes only the junction away again.</summary>
    private static void WithJunction(string link, string target, Action test)
    {
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                   { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!)
        {
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
        try { test(); }
        finally { Directory.Delete(link); }
    }

    // ── Fixtures ────────────────────────────────────────────────────────────

    private static GearConversionPlan PlanItem(TempDir mod, IGameFileProvider game, GearItem from, GearItem to, ConversionOutputMode mode)
        => new GearConversionPlanner(game).Plan(mod.Path, new GearConversionRequest(from, to, mode));

    private static void NothingBlocks(GearConversionPlan plan)
        => Assert.Unblocked(plan);

    /// <summary>The plan reports exactly these messages under <paramref name="code"/>, in this order.</summary>
    private static void Says(GearConversionPlan plan, string code, params string[] messages)
        => Assert.Equal(messages, plan.Diagnostics.Where(d => d.Code == code).Select(d => d.Message).ToArray());

    private static IEnumerable<string> Keys(ModContainer container)
        => container.FileEntries().Select(e => e.Key).Concat(container.SwapEntries().Select(e => e.Key));

    /// <summary>A container's entries as "type, race, gender, slot, set, variant = entry", only those of <paramref name="types"/> when given.</summary>
    private static string[] MetadataOf(ModContainer container, params string[] types)
        => (container.Manipulations?.OfType<JsonObject>() ?? [])
            .Where(m => types.Length == 0 || types.Contains(Json.GetString(m["Type"])))
            .Select(m => string.Join(' ', new[] { "Race", "Gender", "Slot", "EquipSlot", "SetId", "PrimaryId", "Variant" }
                             .Select(field => m["Manipulation"]![field]?.ToString()).OfType<string>().Prepend(Json.GetString(m["Type"])!)) +
                         " = " + m["Manipulation"]!["Entry"]!.ToJsonString()).ToArray();

    /// <summary>An option's data: files and swaps as path, then what it loads.</summary>
    private static JsonObject Holding(string[] files, string[]? swaps = null, JsonObject?[]? manipulations = null)
    {
        static JsonObject Pairs(string[] pairs) => new(pairs.Chunk(2).Select(p => KeyValuePair.Create(p[0], (JsonNode?)p[1])));
        var container = new JsonObject { ["Files"] = Pairs(files), ["FileSwaps"] = Pairs(swaps ?? []) };
        if (manipulations != null) container["Manipulations"] = new JsonArray([.. manipulations]);
        return container;
    }

    /// <summary>A single-select group with one option.</summary>
    private static JsonObject Choice(string name, string option, JsonObject container)
    {
        container["Name"] = option;
        return new JsonObject { ["Type"] = "Single", ["Name"] = name, ["Options"] = new JsonArray(container) };
    }

    private static void Define(TempDir mod, JsonObject defaults, params JsonObject[] groups)
        => mod.Json("meta.json", new JsonObject
        {
            ["FileVersion"] = 4, ["Name"] = "Mod", ["DefaultData"] = defaults, ["Groups"] = new JsonArray([.. groups]),
        }.ToJsonString());

    /// <summary>Top e0100 for Midlander women with its material, and these entries in Default.</summary>
    private static TempDir TopMod(params JsonObject?[] manipulations)
    {
        var mod = new TempDir();
        Define(mod, Holding([TopModel, "top.mdl", TopMaterial, "top.mtrl"], manipulations: manipulations));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0201e0100_top_a.mtrl"));
        mod.File("top.mtrl", Mtrl(White));
        return mod;
    }

    /// <summary>Top e0100 for Midlander men, whose material only the game has.</summary>
    private static TempDir GameMaterialMod()
    {
        var mod = new TempDir();
        Define(mod, new JsonObject(), Choice("Style", "On", Holding([$"{TopRoot}/model/c0101e0100_top.mdl", "top.mdl"])));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_c0101e0100_top_a.mtrl"));
        return mod;
    }

    /// <summary>Top e0100 with a material named for no slot, a file or a swap to <paramref name="swapped"/>, and the top's texture.</summary>
    private static TempDir OnePathMod(string? swapped = null)
    {
        var mod = new TempDir();
        Define(mod, swapped == null
            ? Holding([TopModel, "top.mdl", SharedMaterial, "main.mtrl", TopTexture, "top.tex"])
            : Holding([TopModel, "top.mdl", TopTexture, "top.tex"], swaps: [SharedMaterial, swapped]));
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_doggo_a.mtrl"));
        mod.File("main.mtrl", Mtrl(TopTexture));
        mod.File("top.tex", [1]);
        return mod;
    }

    /// <summary>The top and legs of set 100, which name the same material, and these files and swaps.</summary>
    private static TempDir TwoSlotMod(string[] files, string[] swaps)
    {
        var mod = new TempDir();
        Define(mod, Holding([TopModel, "top.mdl", $"{TopRoot}/model/c0201e0100_dwn.mdl", "dwn.mdl", .. files], swaps));
        foreach (var name in new[] { "top.mdl", "dwn.mdl" }) mod.File(name, TestAssets.CreateMdl(material: "/mt_doggo_a.mtrl"));
        return mod;
    }

    /// <summary>Converts the top and the legs of set 100 to set 300 in one run, which must refuse neither.</summary>
    private static MergedModPlan RunBodyAndLegs(TempDir mod, FakeGame game, ConversionOutputMode mode)
    {
        var context = new ModPlanContext(mod.Path, mode, shared: true);
        var merger = new ModPlanMerger(context);
        foreach (var slot in new[] { GearSlot.Body, GearSlot.Legs })
        {
            var entry = merger.Add($"{slot}", [$"e0100 {slot}"], ctx => new GearConversionPlanner(game).Plan(ctx,
                new GearConversionRequest(new GearItem(slot, 100, 1), new GearItem(slot, 300, 1), mode)));
            Assert.True(!entry.Rejected, $"{slot}: " + entry.Diagnostics.Messages());
        }
        context.RunFinalizers();
        var plan = merger.Build();
        Assert.Unblocked(plan);
        return plan;
    }

    private static byte[] WrittenModel(GearConversionPlan plan)
        => plan.Files.Single(f => f.Destination.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)).Content!;

    /// <summary>A top with two meshes that both use its first material; it lists a second one.</summary>
    private static byte[] UnusedMaterialModel()
    {
        var model = TestAssets.CreateMultiMeshMdl(["/mt_c0201e0100_top_a.mtrl", "/mt_c0201e0100_top_b.mtrl"]);
        // The second mesh: 1 vertex, 3 indices, material 1, submesh 1, 1 submesh, bone table 0, first index 3.
        var mesh = model.AsSpan().IndexOf(new byte[] { 1, 0, 0, 0, 3, 0, 0, 0, 1, 0, 1, 0, 1, 0, 0, 0, 3, 0, 0, 0 });
        Assert.True(mesh > 0, "the second mesh is found");
        model[mesh + 8] = 0;
        return model;
    }

    /// <summary>A model whose names can be read, but whose vertices are said to lie outside the file.</summary>
    private static byte[] OutOfRangeModel(string material)
    {
        var model = TestAssets.CreateMdl(material: material);
        BinaryPrimitives.WriteUInt32LittleEndian(model.AsSpan(16), 0x7FFFFFFF);
        return model;
    }

    /// <summary>Where a model's LOD table starts, found by its buffer offsets.</summary>
    private static int LodTable(byte[] model)
    {
        var lod = MdlFile.Read(model).Lods[0];
        var buffers = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(buffers, lod.VertexDataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buffers.AsSpan(4), lod.IndexDataOffset);
        return model.AsSpan(0x44).IndexOf(buffers) + 0x44 - 52;
    }
}
