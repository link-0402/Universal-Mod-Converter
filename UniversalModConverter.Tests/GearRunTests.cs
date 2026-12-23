using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using static TestAssets;

internal static partial class GearConversionTests
{
    private static (string Name, Action Run)[] RunTests =>
    [
        ("A run leaves body parts out the way each of its conversions would alone", RunMeshDefaults),
        ("Two conversions merge into one mod", MergeTwoConversions),
        ("A run answers for every file it read and lets go of what it wrote", MergedPlanInputsAndContents),
        ("A run keeps every conversion's metadata, IMC group and shared files", RunKeepsEveryConversion),
        ("Slots of one set converted together share a texture named for no item", RunSharesUntaggedTexture),
        ("Slots of one set converted together share a material named for no item", RunSharesUntaggedMaterial),
        ("Slots of one set converted together share a material only the game has", RunSharesGameMaterial),
        ("A conversion that overlaps another is rejected and rolled back", MergeRejectsOverlap),
    ];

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
            Assert.Unblocked(plan, $"{request.Source}");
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
                Assert.True(!entry.Rejected, entry.Diagnostics.Messages());
            }

            context.RunFinalizers();
            return merger.Build();
        }

        var merged = Plan(bodyFirst: true);
        Assert.Unblocked(merged);

        // One pool of names: no two operations may land on the same file.
        var destinations = merged.Files.Select(f => f.Destination.ToLowerInvariant()).ToList();
        Assert.Equal(destinations.Count, destinations.Distinct().Count());

        // The same conversions in the other order are a different run, and must not be mistaken
        // for a preview of this one.
        Assert.True(merged.Fingerprint() != Plan(bodyFirst: false).Fingerprint(),
            "reordering the run must invalidate its fingerprint");

        ModPlanWriter.ApplyInPlace(merged, mod.Path);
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
        Assert.Unblocked(merged);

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
                Assert.True(!entry.Rejected, $"{mode}, {name}: " + entry.Diagnostics.Messages());
            }

            context.RunFinalizers();
            var merged = merger.Build();
            Assert.Unblocked(merged, $"{mode}");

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
            Assert.True(!entry.Rejected, $"{slot}: " + entry.Diagnostics.Messages());
        }
        context.RunFinalizers();
        const string converted = "chara/equipment/e0300/material/v0001/mt_doggo_a.mtrl";
        Assert.True(context.Result.Default.FileEntries().All(e => GamePath.Normalize(e.Key) != converted),
            "the converted material is not in Default: " + string.Join("; ", merger.Build().Entries.SelectMany(e => e.Diagnostics).Select(d => d.Message)));
        var options = context.Result.Groups.Single(g => g.Name == ConvertedOption.GroupName).Containers;
        Assert.True(options.Count == 2 && options.All(o => o.FileEntries().Any(e => GamePath.Normalize(e.Key) == converted)),
            "each converted item's option loads the converted material");
    }

    /// <summary>The same with a material the mod leaves to the game: the first conversion brings the converted copy.</summary>
    private static void RunSharesGameMaterial()
    {
        const string root = "chara/equipment/e0100";
        using var mod = new TempDir();
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"Shared game material","DefaultData":{"Files":{
              "{{{root}}}/model/c0201e0100_top.mdl":"top.mdl",
              "{{{root}}}/model/c0201e0100_dwn.mdl":"dwn.mdl"} } }
            """);
        mod.File("top.mdl", TestAssets.CreateMdl(material: "/mt_doggo_a.mtrl"));
        mod.File("dwn.mdl", TestAssets.CreateMdl(material: "/mt_doggo_a.mtrl"));
        var game = StandardGame();
        game.Files[$"{root}/material/v0001/mt_doggo_a.mtrl"] = Mtrl("chara/common/texture/doggo_n.tex");
        game.Files["chara/common/texture/doggo_n.tex"] = [1];

        var files = RunTwoSlots(mod, game);
        var material = File.ReadAllBytes(Path.Combine(mod.Path,
            GamePath.ToLocal(files["chara/equipment/e0300/material/v0001/mt_doggo_a.mtrl"])));
        Assert.Equal(new[] { "chara/common/texture/doggo_n.tex" }, MtrlFile.ReadTexturePaths(material).ToArray());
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
            if (built.HasBlockers) refused.Add($"{mode}: " + built.Diagnostics.Messages());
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
            Assert.True(!entry.Rejected, $"{slot}: " + entry.Diagnostics.Messages());
        }

        context.RunFinalizers();
        var merged = merger.Build();
        Assert.Unblocked(merged);
        // Each slot's conversion found the other still loading what they share; with both gone, nothing does.
        var changes = merged.Entries.SelectMany(e => ((GearConversionPlan)e.Plan!).Changes).Select(c => c.To).ToList();
        Assert.True(changes.All(c => !c.Contains("stays as well")), string.Join("; ", changes));
        ModPlanWriter.ApplyInPlace(merged, mod.Path);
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
                    second.Diagnostics.Messages());
            }

            context.RunFinalizers();
            var merged = merger.Build();
            Assert.Equal(withOverlap, merged.HasBlockers);
            return ModFingerprint.DefinitionHash(merged.Result);
        }

        // The rejected conversion left nothing behind: both runs produce the same definition.
        Assert.Equal(Run(withOverlap: false), Run(withOverlap: true));
    }
}
