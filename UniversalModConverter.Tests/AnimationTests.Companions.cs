using System.Collections.Immutable;
using System.Text;
using UniversalModConverter.Core;
using static AnimationAssets;

internal static partial class AnimationTests
{
    private static (string Name, Action Run)[] CompanionTests =>
    [
        ("A sound an animation that stays still plays is not taken from it", SoundsStayForWhatElsePlaysThem),
        ("A race that plays another option's sound keeps it", ASoundStaysForTheOtherRace),
        ("A sound reached through another container's effect stays", ASoundBehindAnEffectStays),
        ("A sound reached through a swap to a game effect stays", ASoundBehindASwapStays),
        ("A new mod keeps the group whose sound another version plays", NewModKeepsAGroupStillNeeded),
        ("A new mod of an animation keeps the sounds its timeline plays from the mod", AnimationNewModKeepsTimelineFiles),
    ];

    private const string Glow = "vfx/custom/dance.avfx";
    private const string GlowTexture = "vfx/custom/dance.atex";
    private const string SharedTexture = "vfx/custom/base.atex";
    private const string Tone = "sound/custom/tone.scd";

    /// <summary>
    /// "Dances" holds Sway and Spin, each with /Box and an effect of its own that its timeline plays,
    /// at the same game paths. The effect also loads a texture of Default's and a sound the unrelated
    /// group "Sound" switches.
    /// </summary>
    private static TempDir DancesWithEffects()
    {
        var mod = new TempDir();
        string Option(string name)
            => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}\\box.pap","{{{Glow}}}":"{{{name}}}\\dance.avfx","{{{GlowTexture}}}":"{{{name}}}\\dance.atex"}}""";
        Definition(mod, $$$"""{"Files":{"{{{SharedTexture}}}":"base.atex"}}""",
            $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}," +
            $"{{\"Type\":\"Single\",\"Name\":\"Sound\",\"Options\":[{{\"Name\":\"Off\"}},{{\"Name\":\"On\",\"Files\":{{\"{Tone}\":\"tone.scd\"}}}}]}}]");
        foreach (var (name, i) in new[] { ("Sway", 1), ("Spin", 2) })
        {
            mod.File($"{name}/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: motion => Timeline(motion, sound: Glow)));
            mod.File($"{name}/dance.avfx", Encoding.ASCII.GetBytes($"{GlowTexture}\0{SharedTexture}\0{Tone}\0{name}"));
            mod.File($"{name}/dance.atex", [(byte)i]);
        }
        mod.File("base.atex", [3]);
        mod.File("tone.scd", [4]);
        return mod;
    }

    /// <summary>/Box to /Three and /Five, planned together.</summary>
    private static AnimationConversionRequest BoxToThreeAndFive(ConversionOutputMode mode, bool everyVersion, bool perVersion = false,
        ContainerAddress? from = null)
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = everyVersion,
                GroupPerVersion = perVersion,
                SourceContainer = from,
            };
        return AnimationSwapChoices.Combine([Swap("/Three", Loop3, Start3), Swap("/Five", Loop5, Start5)], mode, "/Box");
    }

    /// <summary>A group's options as <see cref="SlotOptions"/> lists them, a new mod's copies as the files they are copies of.</summary>
    private static Dictionary<string, Dictionary<string, string>> SourceOptions(AnimationConversionPlan plan, string group)
        => SlotOptions(plan.Result.Groups.Single(g => g.Name == group)).ToDictionary(o => o.Key, o => o.Value.ToDictionary(e => e.Key,
            e => plan.Files.FirstOrDefault(f => f.Operation == LocalFileOperation.Copy && GamePath.NormalizeLocal(f.Destination) == e.Value)
                is { Source: { } source } ? GamePath.NormalizeLocal(source) : e.Value));

    /// <summary>The option holds the dance's own effect with its texture, and nothing of Default's or of the group "Sound".</summary>
    private static void HoldsEffects(Dictionary<string, string> option, string dance, string where)
    {
        Assert.Equal($@"{dance.ToLowerInvariant()}\dance.avfx", option.GetValueOrDefault(Glow) ?? $"no effect in {where}");
        Assert.Equal($@"{dance.ToLowerInvariant()}\dance.atex", option.GetValueOrDefault(GlowTexture) ?? $"no texture in {where}");
        Assert.True(!option.ContainsKey(SharedTexture) && !option.ContainsKey(Tone), $"{where}: what Default and \"Sound\" hold stays there");
    }

    /// <summary>
    /// What every plan of <see cref="DancesWithEffects"/> keeps: Default's texture and the group
    /// "Sound" where they were, one copy of each file, no line of the preview twice, and a mod whose
    /// every redirect leads to a file once written.
    /// </summary>
    private static void KeepsTheRest(TempDir mod, AnimationConversionPlan plan)
    {
        Assert.Equal(new[] { SharedTexture }, Keys(plan));
        Assert.Equal("tone.scd", SourceOptions(plan, "Sound")["On"][Tone]);
        WritesWhole(mod, plan);
    }

    private static void WritesWhole(TempDir mod, AnimationConversionPlan plan)
    {
        var copies = plan.Files.Where(f => f.Operation == LocalFileOperation.Copy && !f.Destination.EndsWith(".pap")).ToList();
        Assert.Equal(copies.Count, copies.Select(f => GamePath.NormalizeLocal(f.Source!)).Distinct().Count());
        Assert.Equal(plan.Changes.Count, plan.Changes.Distinct().Count());
        Assert.True(plan.Files.All(f => f.Operation != LocalFileOperation.Delete || f.Destination.EndsWith(".pap")), "no sound or effect goes");

        using var output = new TempDir(create: false);
        var written = mod.Path;
        if (plan.Mode == ConversionOutputMode.NewMod) ModPlanWriter.WriteNewMod(plan, mod.Path, written = output.Path, "Written");
        else ModPlanWriter.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(written, plan).Count);
        foreach (var container in PenumbraMod.Load(written).Containers)
        foreach (var (key, local) in container.FileEntries())
            Assert.True(File.Exists(Path.Combine(written, GamePath.ToLocal(local))), $"{container.Label}: {key} leads to {local}, which is there");
    }

    /// <summary>
    /// A group per emote: choosing Spin as /Three must play Spin's effect whatever "Dances" is on, so
    /// each version's option holds its own. "Dances" keeps its versions whole; a new mod has no such group.
    /// </summary>
    private static void VersionGroupsBringCompanions(ConversionOutputMode mode)
    {
        using var mod = DancesWithEffects();
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: true));
        Assert.Unblocked(plan);
        foreach (var emote in new[] { "/Three", "/Five" })
        foreach (var dance in new[] { "Sway", "Spin" })
            HoldsEffects(SourceOptions(plan, emote)[dance], dance, $"{emote} / {dance}");
        Assert.Equal(mode == ConversionOutputMode.NewMod ? new[] { "/Five", "/Three", "Sound" } : ["/Box", "/Five", "/Three", "Sound"],
            plan.Result.Groups.Select(g => g.Name).Order(StringComparer.Ordinal).ToArray());
        if (mode != ConversionOutputMode.NewMod)
            foreach (var dance in new[] { "Sway", "Spin" })
            {
                HoldsEffects(SourceOptions(plan, "/Box")[dance], dance, $"/Box / {dance}");
                Assert.True(SourceOptions(plan, "/Box")[dance].ContainsKey(BoxLoop), "the source emote still plays it");
            }
        KeepsTheRest(mod, plan);
    }

    /// <summary>
    /// An emote choice made from Spin holds Spin's effect in every option. In place it leaves Spin's
    /// option with the dance; Sway's, which is left out, stays in its own. A new mod has no "Dances",
    /// which would play Sway's effect by default.
    /// </summary>
    private static void EmoteChoiceBringsCompanions(ConversionOutputMode mode)
    {
        using var mod = DancesWithEffects();
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: false, from: new ContainerAddress(0, 1)));
        Assert.Unblocked(plan);
        foreach (var emote in new[] { "/Three", "/Five" }) HoldsEffects(SourceOptions(plan, "/Box")[emote], "Spin", $"/Box / {emote}");
        Assert.Equal(mode == ConversionOutputMode.NewMod ? new[] { "Sound", "/Box" } : ["Dances", "Sound", "/Box"],
            plan.Result.Groups.Select(g => g.Name).ToArray());
        if (mode != ConversionOutputMode.NewMod)
        {
            var dances = SourceOptions(plan, "Dances");
            HoldsEffects(dances["Sway"], "Sway", "Dances / Sway");
            if (mode == ConversionOutputMode.InPlace) Assert.Equal(0, dances["Spin"].Count);
            else HoldsEffects(dances["Spin"], "Spin", "Dances / Spin");
        }
        KeepsTheRest(mod, plan);
    }

    /// <summary>
    /// A group per version holds the version's effect in every option, for /Box too. Only adding to
    /// the mod leaves "Dances", with everything it had.
    /// </summary>
    private static void GroupPerVersionBringsCompanions(ConversionOutputMode mode)
    {
        using var mod = DancesWithEffects();
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: true, perVersion: true));
        Assert.Unblocked(plan);
        foreach (var dance in new[] { "Sway", "Spin" })
        foreach (var emote in new[] { "/Box", "/Three", "/Five" })
            HoldsEffects(SourceOptions(plan, dance)[emote], dance, $"{dance} / {emote}");
        Assert.Equal(mode == ConversionOutputMode.AddToMod ? new[] { "Dances", "Sound", "Sway", "Spin" } : ["Sound", "Sway", "Spin"],
            plan.Result.Groups.Select(g => g.Name).ToArray());
        if (mode == ConversionOutputMode.AddToMod)
            foreach (var dance in new[] { "Sway", "Spin" }) HoldsEffects(SourceOptions(plan, "Dances")[dance], dance, $"Dances / {dance}");
        KeepsTheRest(mod, plan);
    }

    /// <summary>
    /// An idle into slot groups, an option per race: the Midlander male's loop and start each play a
    /// sound, the Lalafell's loop another file at the same path. Each race's options hold all of its
    /// own. The sounds leave with the idle, but for the one another animation of the option plays.
    /// </summary>
    private static void SlotGroupsBringCompanions(ConversionOutputMode mode)
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        const string loopHum = "sound/custom/idle_loop.scd";
        const string startHum = "sound/custom/idle_start.scd";
        var lala3 = Loop3.Replace("c0101", "c1101");
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Multi","Name":"Races","Options":[
              {"Name":"Hyur","Files":{"{{{Loop3}}}":"hyur\\loop.pap","{{{Start3}}}":"hyur\\start.pap","{{{joy}}}":"hyur\\joy.pap",
                                      "{{{loopHum}}}":"hyur\\loop.scd","{{{startHum}}}":"hyur\\start.scd"}},
              {"Name":"Lalafell","Files":{"{{{lala3}}}":"lala\\loop.pap","{{{loopHum}}}":"lala\\loop.scd"}}]}]
            """);
        mod.File("hyur/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: loopHum)));
        mod.File("hyur/start.pap", BuildPap([("cbem_pose03_1st", 0)], timeline: name => Timeline(name, sound: startHum)));
        mod.File("hyur/joy.pap", BuildPap([("cbem_joy", 0)], timeline: name => Timeline(name, sound: startHum)));
        mod.File("lala/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101, timeline: name => Timeline(name, sound: loopHum)));
        foreach (var (file, i) in new[] { ("hyur/loop", 1), ("hyur/start", 2), ("lala/loop", 3) }) mod.File(file + ".scd", [(byte)i]);
        var game = Game();
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Loop5.Replace("c0101", "c1101")] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);

        var plan = Planner(game).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace).ForMode(mode));
        Assert.Unblocked(plan);
        string[] slotGroups = ["Standing idle (Midlander Male)", "Standing idle (Lalafell Male)"];
        Assert.Equal(mode == ConversionOutputMode.NewMod ? slotGroups : ["Races", .. slotGroups], plan.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var (slot, option) in SourceOptions(plan, slotGroups[0]).Where(o => o.Key != "-"))
        {
            Assert.Equal(@"hyur\loop.scd", option.GetValueOrDefault(loopHum) ?? $"no loop sound in {slot}");
            Assert.Equal(@"hyur\start.scd", option.GetValueOrDefault(startHum) ?? $"no start sound in {slot}");
        }
        foreach (var (slot, option) in SourceOptions(plan, slotGroups[1]).Where(o => o.Key != "-"))
        {
            Assert.Equal(@"lala\loop.scd", option.GetValueOrDefault(loopHum) ?? $"no loop sound in {slot}");
            Assert.True(!option.ContainsKey(startHum), "the Lalafell's idle has no start");
        }
        if (mode != ConversionOutputMode.NewMod)
        {
            var races = SourceOptions(plan, "Races");
            Assert.Equal(new[] { joy, startHum }, races["Hyur"].Keys.Order().ToArray());
            Assert.Equal(0, races["Lalafell"].Count);
        }
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// "Sound" silences the dances' own hum with a file that wins over theirs. The new groups outrank
    /// it, so their options leave the hum to it, which is said, and each dance's hum stays in its
    /// option for "Sound" to silence.
    /// </summary>
    private static void CompanionsLeaveASwitchAlone(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        foreach (var (everyVersion, perVersion) in new[] { (true, false), (false, false), (true, true) })
        {
            using var mod = new TempDir();
            string Option(string name) => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}\\box.pap","{{{hum}}}":"{{{name}}}\\hum.scd"}}""";
            Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}," +
                                  $"{{\"Type\":\"Single\",\"Name\":\"Sound\",\"Options\":[{{\"Name\":\"On\"}},{{\"Name\":\"Off\",\"Files\":{{\"{hum}\":\"silent.scd\"}}}}]}}]");
            foreach (var (name, i) in new[] { ("Sway", 1), ("Spin", 2) })
            {
                mod.File($"{name}/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: motion => Timeline(motion, sound: hum)));
                mod.File($"{name}/hum.scd", [(byte)i]);
            }
            mod.File("silent.scd", [0]);

            var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion, perVersion, everyVersion ? null : new ContainerAddress(0, 1)));
            var layout = $"every version {everyVersion}, per version {perVersion}";
            Assert.Unblocked(plan);
            Assert.Equal("silent.scd", SourceOptions(plan, "Sound")["Off"][hum]);
            var top = ModGroupBuilder.TopPriority(plan.Result);
            foreach (var group in plan.Result.Groups.Where(g => Json.GetInt(g.Node["Priority"], 0) == top))
                Assert.True(SlotOptions(group).Values.All(o => !o.ContainsKey(hum)), $"{layout}: '{group.Name}' would keep \"Sound\" from silencing it");
            var held = plan.Result.Groups.Single(g => g.Containers.Any(c => Json.GetString(c.Node["Name"]) == "Spin") && Json.GetInt(g.Node["Priority"], 0) < top);
            Assert.Equal(@"spin\hum.scd", SourceOptions(plan, held.Name)["Spin"][hum]);
            Assert.True(plan.Diagnostics.Any(d => d.Code == "companion_switched" && d.Message.Contains("'Sound / Off'")), $"{layout}: the plan says so");
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// "Waltz", another dance of the mod, has a song of its own at the path the converted ones use.
    /// It chooses what it plays itself, not what they do, so each new option gets its dance's song.
    /// </summary>
    private static void ADanceBesideIsNoSwitch(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        foreach (var (everyVersion, perVersion) in new[] { (true, false), (false, false), (true, true) })
        {
            using var mod = new TempDir();
            string Option(string name) => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}\\box.pap","{{{hum}}}":"{{{name}}}\\hum.scd"}}""";
            Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}," +
                                  $"{{\"Type\":\"Single\",\"Name\":\"Waltz\",\"Options\":[{{\"Name\":\"-\"}},{{\"Name\":\"On\",\"Files\":{{\"{joy}\":\"joy.pap\",\"{hum}\":\"waltz.scd\"}}}}]}}]");
            foreach (var (name, i) in new[] { ("Sway", 1), ("Spin", 2) })
            {
                mod.File($"{name}/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: motion => Timeline(motion, sound: hum)));
                mod.File($"{name}/hum.scd", [(byte)i]);
            }
            mod.File("joy.pap", BuildPap([("cbem_joy", 0)], timeline: motion => Timeline(motion, sound: hum)));
            mod.File("waltz.scd", [3]);

            var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion, perVersion, everyVersion ? null : new ContainerAddress(0, 1)));
            var layout = $"every version {everyVersion}, per version {perVersion}";
            Assert.Unblocked(plan);
            Assert.True(plan.Diagnostics.All(d => d.Code != "companion_switched"), $"{layout}: nothing switches the song");
            var top = ModGroupBuilder.TopPriority(plan.Result);
            var made = plan.Result.Groups.Where(g => g.Name is not ("Dances" or "Waltz") && Json.GetInt(g.Node["Priority"], 0) == top).ToList();
            Assert.True(made.Count > 0, $"{layout}: no new group");
            foreach (var group in made)
            foreach (var (name, option) in SourceOptions(plan, group.Name).Where(o => o.Key != "-"))
            {
                var dance = name is "Sway" or "Spin" ? name : group.Name is "Sway" or "Spin" ? group.Name : "Spin";
                Assert.Equal($@"{dance.ToLowerInvariant()}\hum.scd", option.GetValueOrDefault(hum) ?? $"{layout}: no song in {group.Name} / {name}");
            }
            if (mode != ConversionOutputMode.NewMod) Assert.Equal("waltz.scd", SourceOptions(plan, "Waltz")["On"][hum]);
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// An idle moves into slot groups and takes the sound it plays along. Another animation of the mod plays that sound too,
    /// and has no file for it: in Default, in another group or in an option that can be on beside it, it keeps the sound where
    /// it is; not in an option of the same single-select group, which never had it.
    /// </summary>
    private static void SoundsStayForWhatElsePlaysThem()
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        const string hum = "sound/custom/idle_loop.scd";
        var joyFiles = $$$"""{"Files":{"{{{joy}}}":"joy.pap"}}""";
        var joyOption = $$$"""{"Name":"Joy","Files":{"{{{joy}}}":"joy.pap"}}""";
        var idle = $$$"""{"Name":"Idle","Files":{"{{{Loop3}}}":"loop.pap","{{{hum}}}":"hum.scd"}}""";
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        foreach (var (where, defaults, groups, stays) in new[]
                 {
                     ("Default", joyFiles, $$"""[{"Type":"Single","Name":"Idles","Options":[{{idle}}]}]""", true),
                     ("another group", "{}", $$"""[{"Type":"Single","Name":"Idles","Options":[{{idle}}]},{"Type":"Multi","Name":"More","Options":[{{joyOption}}]}]""", true),
                     ("an option beside it", "{}", $$"""[{"Type":"Multi","Name":"Idles","Options":[{{idle}},{{joyOption}}]}]""", true),
                     ("the other choice", "{}", $$"""[{"Type":"Single","Name":"Idles","Options":[{{idle}},{{joyOption}}]}]""", false),
                 })
        {
            using var mod = new TempDir();
            Definition(mod, defaults, groups);
            mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
            mod.File("joy.pap", BuildPap([("cbem_joy", 0)], timeline: name => Timeline(name, sound: hum)));
            mod.File("hum.scd", [1]);
            var plan = Planner(Game()).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace).ForMode(mode));
            Assert.Unblocked(plan, $"{mode}, {where}");
            var made = plan.Result.Groups.Where(g => g.Name.StartsWith("Standing idle", StringComparison.Ordinal)).ToList();
            Assert.True(made.Count > 0 && made.All(g => SourceOptions(plan, g.Name).Where(o => o.Key != "-").All(o => o.Value.ContainsKey(hum))),
                $"{mode}, {where}: the idle's options play it");
            Assert.True(SourceOptions(plan, "Idles")["Idle"].ContainsKey(hum) == stays, $"{mode}, {where}: the sound {(stays ? "stays" : "goes")}");
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// The Lalafell's idle plays the sound the Midlander's option holds. Each race's idle goes into a group of its own, and
    /// the Lalafell's has to play it with the Midlander's group off, so it stays in the option.
    /// </summary>
    private static void ASoundStaysForTheOtherRace()
    {
        const string hum = "sound/custom/idle_loop.scd";
        var lala3 = Loop3.Replace("c0101", "c1101");
        var game = Game();
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Loop5.Replace("c0101", "c1101")] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            using var mod = new TempDir();
            Definition(mod, "{}", $$$"""
                [{"Type":"Multi","Name":"Races","Options":[
                  {"Name":"Hyur","Files":{"{{{Loop3}}}":"hyur.pap","{{{hum}}}":"hum.scd"}},
                  {"Name":"Lalafell","Files":{"{{{lala3}}}":"lala.pap"}}]}]
                """);
            mod.File("hyur.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
            mod.File("lala.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101, timeline: name => Timeline(name, sound: hum)));
            mod.File("hum.scd", [1]);
            var plan = Planner(game).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace).ForMode(mode));
            Assert.Unblocked(plan, $"{mode}");
            Assert.Equal("hum.scd", SourceOptions(plan, "Races")["Hyur"].GetValueOrDefault(hum) ?? $"{mode}: the sound is gone");
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// "Mute" is an option of the group the dance is in, above it. The new options leave the hum to the two, as they do to a
    /// group that switches it.
    /// </summary>
    private static void AnOptionBesideMutesTheDance(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Multi","Name":"Options","Options":[
              {"Name":"Dance","Priority":0,"Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}},
              {"Name":"Mute","Priority":1,"Files":{"{{{hum}}}":"mute.scd"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("hum.scd", [1]);
        mod.File("mute.scd", [2]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: false, from: new ContainerAddress(0, 0)));
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "companion_switched" && d.Message.Contains("'Options / Mute'")), "the plan says so");
        Assert.True(SourceOptions(plan, "/Box").Values.All(o => !o.ContainsKey(hum)), "the new options would play over \"Mute\"");
        Assert.Equal("hum.scd", SourceOptions(plan, "Options")["Dance"][hum]);
        Assert.Equal("mute.scd", SourceOptions(plan, "Options")["Mute"][hum]);
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// Another animation of the option stays in it and plays the option's hum through an effect that Default holds, so the hum
    /// stays too.
    /// </summary>
    private static void ASoundBehindAnEffectStays()
    {
        const string hum = "sound/custom/dance_hum.scd";
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Glow}}}":"glow.avfx"}}""", $$$"""
            [{"Type":"Single","Name":"Dance","Options":[{"Name":"On","Files":{"{{{BoxLoop}}}":"box.pap","{{{joy}}}":"joy.pap","{{{hum}}}":"hum.scd"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: Glow)));
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)], timeline: name => Timeline(name, sound: Glow)));
        mod.File("glow.avfx", Encoding.ASCII.GetBytes($"{hum}\0"));
        mod.File("hum.scd", [1]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.InPlace, everyVersion: false, from: new ContainerAddress(0, 0)));
        Assert.Unblocked(plan);
        Assert.Equal("hum.scd", SourceOptions(plan, "Dance")["On"].GetValueOrDefault(hum) ?? "the hum is gone");
        WritesWhole(mod, plan);
    }

    /// <summary>Joy plays an effect that its option swaps for one of the game's, and that one plays the hum of the dance beside it.</summary>
    private static void ASoundBehindASwapStays()
    {
        const string hum = "sound/custom/dance_hum.scd";
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        const string swapped = "vfx/game/other_glow.avfx";
        var game = BoxGame();
        game.Files[swapped] = Encoding.ASCII.GetBytes($"{hum}\0");
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Multi","Name":"Dances","Options":[
              {"Name":"Box","Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}},
              {"Name":"Joy","Files":{"{{{joy}}}":"joy.pap"},"FileSwaps":{"{{{Glow}}}":"{{{swapped}}}"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)], timeline: name => Timeline(name, sound: Glow)));
        mod.File("hum.scd", [1]);
        var plan = Planner(game).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.InPlace, everyVersion: false, from: new ContainerAddress(0, 0)));
        Assert.Unblocked(plan);
        Assert.Equal("hum.scd", SourceOptions(plan, "Dances")["Box"].GetValueOrDefault(hum) ?? "the hum is gone");
        WritesWhole(mod, plan);
    }

    /// <summary>"Quiet" replaces the hum and an effect that names it too, but no animation: it is a switch, not a second dance to the hum.</summary>
    private static void AnEffectBesideTheMuteIsNoDance(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dance","Options":[{"Name":"On","Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}}]},
             {"Type":"Multi","Name":"Sound","Options":[{"Name":"Quiet","Files":{"{{{hum}}}":"quiet.scd","{{{Glow}}}":"dim.avfx"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("dim.avfx", Encoding.ASCII.GetBytes($"{hum}\0"));
        mod.File("hum.scd", [1]);
        mod.File("quiet.scd", [2]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: false, from: new ContainerAddress(0, 0)));
        Assert.Unblocked(plan);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "companion_switched" && d.Message.Contains("'Sound / Quiet'")), "the plan says so");
        Assert.True(SourceOptions(plan, "/Box").Values.All(o => !o.ContainsKey(hum)), "the new options would play over \"Quiet\"");
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// "Speed" replaces only the dance and plays the hum "Dance" holds, so a new mod keeps "Dance" for
    /// it, though the option made from "Dance" holds the hum itself.
    /// </summary>
    private static void NewModKeepsAGroupStillNeeded()
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dance","Options":[{"Name":"On","Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}}]},
             {"Type":"Single","Name":"Speed","Options":[{"Name":"-"},{"Name":"Fast","Files":{"{{{BoxLoop}}}":"fast.pap"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("fast.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24, timeline: name => Timeline(name, sound: hum)));
        mod.File("hum.scd", [1]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.NewMod, everyVersion: true));
        Assert.Unblocked(plan);
        Assert.Equal(new[] { "Dance", "/Three", "/Five" }, plan.Result.Groups.Select(g => g.Name).ToArray());
        Assert.Equal("hum.scd", SourceOptions(plan, "/Three")["Dance"].GetValueOrDefault(hum) ?? "no hum");
        Assert.Equal("hum.scd", SourceOptions(plan, "Dance")["On"][hum]);
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// "Music" plays one dance to two songs: the options hold the same animation, so none of them is
    /// the version the emote choice was made from, and "Music" goes on choosing the song.
    /// </summary>
    private static void CompanionsOfASharedAnimationStay(ConversionOutputMode mode)
    {
        const string song = "sound/custom/song.scd";
        using var mod = new TempDir();
        string Option(string name) => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"box.pap","{{{song}}}":"{{{name}}}.scd"}}""";
        Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Music\",\"Options\":[{Option("A")},{Option("B")}]}}]");
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: song)));
        mod.File("A.scd", [1]);
        mod.File("B.scd", [2]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: false));
        Assert.Unblocked(plan);
        Assert.True(SourceOptions(plan, "/Box").Values.All(o => !o.ContainsKey(song)), "the choice would silence \"Music\"");
        Assert.Equal("a.scd", SourceOptions(plan, "Music")["A"][song]);
        Assert.Equal("b.scd", SourceOptions(plan, "Music")["B"][song]);
        WritesWhole(mod, plan);
    }

    /// <summary>Writes a Penumbra 1.7+ meta.json holding the given DefaultData and groups.</summary>
    /// <summary>
    /// The idle's own timeline plays a sound the mod ships in an option. No game path of the
    /// conversion names it, but the moved idle still plays it, so the new mod keeps it, in its
    /// option. A sound nothing plays stays behind.
    /// </summary>
    private static void AnimationNewModKeepsTimelineFiles()
    {
        const string hum = "sound/custom/idle_hum.scd";
        using var mod = new TempDir();
        using var output = new TempDir(create: false);
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap","sound/custom/other.scd":"snd\\other.scd"}}""",
            $$$"""[{"Type":"Single","Name":"Sound","Options":[{"Name":"Off"},{"Name":"On","Files":{"{{{hum}}}":"snd\\hum.scd"}}]}]""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        mod.File("snd/hum.scd", [1]);
        mod.File("snd/other.scd", [2]);

        var plan = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
        Assert.Unblocked(plan);
        ModPlanWriter.WriteNewMod(plan, mod.Path, output.Path, "Idle 5");

        var result = PenumbraMod.Load(output.Path);
        Assert.Equal(new[] { Loop5, Start5 }, result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
        var on = result.Groups.Single(g => g.Name == "Sound").Containers.Single(c => c.Label.EndsWith("On", StringComparison.Ordinal));
        var local = on.FileEntries().Single(e => GamePath.Normalize(e.Key) == hum).Local;
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(output.Path, GamePath.ToLocal(local))));
        var moved = result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == Loop5).Local;
        Assert.True(PapTimeline.ReadStrings(File.ReadAllBytes(Path.Combine(output.Path, GamePath.ToLocal(moved)))).Any(s => s.Value == hum),
            "the moved idle still plays the sound");
    }

    /// <summary>
    /// Sway has a hum of its own; Spin plays Default's. Each new option of Spin's holds Default's, or it
    /// would play Sway's while Sway is on elsewhere. Where "Sound" can silence it, it stays with Default.
    /// </summary>
    private static void DefaultSoundBesideAnotherVersions(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        foreach (var silenced in new[] { false, true })
        foreach (var (everyVersion, perVersion) in new[] { (true, false), (false, false), (true, true) })
        {
            using var mod = new TempDir();
            var sound = $$$""",{"Type":"Single","Name":"Sound","Options":[{"Name":"On"},{"Name":"Off","Files":{"{{{hum}}}":"silent.scd"}}]}""";
            Definition(mod, $$$"""{"Files":{"{{{hum}}}":"hum.scd"}}""", $$$"""
                [{"Type":"Single","Name":"Dances","Options":[
                  {"Name":"Sway","Files":{"{{{BoxLoop}}}":"sway.pap","{{{hum}}}":"sway.scd"}},
                  {"Name":"Spin","Files":{"{{{BoxLoop}}}":"spin.pap"}}]}{{{(silenced ? sound : "")}}}]
                """);
            mod.File("sway.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
            mod.File("spin.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24, timeline: name => Timeline(name, sound: hum)));
            foreach (var (name, i) in new[] { "hum", "sway", "silent" }.Select((n, i) => (n, i))) mod.File(name + ".scd", [(byte)i]);

            var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion, perVersion, everyVersion ? null : new ContainerAddress(0, 1)));
            var layout = $"every version {everyVersion}, per version {perVersion}, silenced {silenced}";
            Assert.Unblocked(plan);
            var spin = everyVersion && !perVersion ? SourceOptions(plan, "/Three")["Spin"] : SourceOptions(plan, everyVersion ? "Spin" : "/Box")["/Three"];
            Assert.Equal(silenced ? "none" : "hum.scd", spin.GetValueOrDefault(hum) ?? "none");
            if (everyVersion && !silenced)
                Assert.Equal("sway.scd", (perVersion ? SourceOptions(plan, "Sway")["/Three"] : SourceOptions(plan, "/Three")["Sway"])[hum]);
            // Default's own stays where it is, but for a new mod whose options hold it.
            Assert.True(plan.Result.Default.FileEntries().Any() == (mode != ConversionOutputMode.NewMod || silenced), layout);
            WritesWhole(mod, plan);
        }
    }
}
