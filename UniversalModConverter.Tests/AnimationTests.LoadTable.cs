using System.Buffers.Binary;
using System.Collections.Immutable;
using UniversalModConverter.Core;
using static AnimationAssets;

internal static partial class AnimationTests
{
    private static (string Name, Action Run)[] LoadTableTests =>
    [
        ("Retarget adds target races, moves them in place and reports inheritance", RetargetPlan),
        ("A file of the mod's own that a retarget replaces is removed, adding to the mod or not", RetargetRemovesReplacedFile),
        ("A retarget that would write nothing is refused instead of removing the source race's animation", RetargetWritingNothingIsRefused),
        ("Retarget hands the mod's skeletons over and names the source once", RetargetHandsOverSkeletons),
        ("The load table finds whose file a race loads", LoadTableResolves),
        ("A broken load table is refused, and the plan says so", LoadTableUnreadable),
        ("A race that borrows gets its copy in the file it loads, built for that file's race", RetargetGoesWhereTheRaceLoads),
        ("Races sharing a file get one copy, and the note names who else plays it", RetargetSharedFile),
        ("A race borrowing the source's file needs no copy, and that file stays", RetargetBorrowsTheSource),
        ("The mod's own file at a borrowed path stays unless that race was chosen", RetargetKeepsTheModsLenderFile),
        ("A swap retargeted on the way goes where each race loads the destination", SwapRetargetGoesWhereTheRaceLoads),
        ("A borrowing race follows the lender's slot group, or holds the file itself", SlotGroupsFollowTheLender),
        ("A plain swap goes where the race loads the destination, as it is", SwapGoesWhereTheRaceLoads),
        ("A race's own file at a destination wins over one that borrows it, in any order", SwapLenderWins),
        ("A plain swap into slot groups goes where each race loads the slot", SwapSlotGroupsGoWhereTheRaceLoads),
        ("A race's slot group holds a borrowed file the lender's group does not", SlotGroupsHoldWhatTheLenderLacks),
        ("A file that cannot be saved while it is rebuilt fails alone", RetargetSaveFailureStaysWithItsFile),
    ];

    private static void RetargetPlan()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(301)] = [3];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        // Lalafell males have the animation of their own; Highlander males play the Midlander one.
        game.Files[Loop3.Replace("c0101", "c1101")] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        var retargeter = new FakeRetargeter();
        var request = new AnimationConversionRequest([PapPath.TryParse(Loop3, out var p) ? p.Location : ""],
            AnimationOperation.Retarget, ConversionOutputMode.InPlace, "test")
        {
            SourceRace = 101,
            TargetRaces = [1101, 301],
        };
        ushort? Parent(ushort race) => race switch { 1201 => 1101, 1101 => 101, 101 => null, _ => 101 };
        var plan = new AnimationConversionPlanner(game, Parent, retargeter).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.Equal(1, retargeter.Calls);
        // The game never asks for a file of the Highlander male's own, so none is written.
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Highlander")),
            "a race without a file of its own is skipped and told");
        // Named, not coded: the message is for someone reading the plan, not the file paths.
        Assert.True(plan.Diagnostics.Any(d => d.Code == "inherited_by" && d.Message.Contains("Lalafell Female")),
            "Lalafell female inherits the new Lalafell male file.");
        var unavailable = new AnimationConversionPlanner(game, Parent, new FakeRetargeter { Reason = "no" }).Plan(mod.Path, request);
        Assert.True(unavailable.Diagnostics.Any(d => d.IsBlocker && d.Code == "retarget_unavailable"));

        // A new mod holds the source race's animation too, unless told not to.
        var target = Loop3.Replace("c0101", "c1101");
        string[] Keys(AnimationConversionPlan result) => [.. result.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order()];
        var copied = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request with { Mode = ConversionOutputMode.NewMod });
        Assert.Unblocked(copied);
        Assert.Equal(new[] { Loop3, target }, Keys(copied));
        var alone = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path,
            request with { Mode = ConversionOutputMode.NewMod, IncludeSourceRace = false });
        Assert.Equal(new[] { target }, Keys(alone));

        // Added to this mod, the source race keeps its own whatever the request says.
        var added = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path,
            request with { Mode = ConversionOutputMode.AddToMod, IncludeSourceRace = false });
        Assert.Equal(new[] { Loop3, target }, Keys(added));

        // Converting in place moves the animation from the source race to the target races.
        ModPlanWriter.ApplyInPlace(plan, mod.Path);
        var files = PenumbraMod.Load(mod.Path).Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { target }, files.Keys.ToArray());
        Assert.Equal(@"c1101\loop.pap", files[target]);
        Assert.Equal((ushort)1101, new PapFile(File.ReadAllBytes(Path.Combine(mod.Path, files[target]))).ModelId);
        Assert.True(!File.Exists(Path.Combine(mod.Path, "c0101", "loop.pap")), "the source race's file goes with it");
    }

    private static void RetargetRemovesReplacedFile()
    {
        using var mod = new TempDir();
        var target = Loop3.Replace("c0101", "c1101");
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap","{{{target}}}":"c1101\\mine.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        mod.File("c1101/mine.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        game.Files[target] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        ushort? Parent(ushort race) => race switch { 1101 => 101, _ => null };
        var request = new AnimationConversionRequest([PapPath.TryParse(Loop3, out var p) ? p.Location : ""],
            AnimationOperation.Retarget, ConversionOutputMode.InPlace, "test")
        {
            SourceRace = 101,
            TargetRaces = [1101],
        };

        // The rebuilt file takes the Lalafell key over, so the mod's own file for it is dead weight,
        // whether the Midlander original stays (adding) or goes (in place).
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request with { Mode = mode });
            Assert.Unblocked(plan);
            Assert.True(plan.Diagnostics.Any(d => d.Code == "destination_replaced"), $"{mode}: the replacement is reported");
            Assert.True(plan.Files.Any(f => f.Operation == LocalFileOperation.Delete && f.Destination == @"c1101\mine.pap"),
                $"{mode}: the replaced file is removed");
            Assert.True(plan.Files.Any(f => f.Operation == LocalFileOperation.Delete && f.Destination == @"c0101\loop.pap") == (mode == ConversionOutputMode.InPlace),
                $"{mode}: the source race's file goes only when converting in place");
        }
    }

    private static void RetargetWritingNothingIsRefused()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(301)] = [3];
        // Highlander males have no file of their own for this idle, so none is written for them.
        var request = new AnimationConversionRequest([PapPath.TryParse(Loop3, out var p) ? p.Location : ""],
            AnimationOperation.Retarget, ConversionOutputMode.InPlace, "test")
        {
            SourceRace = 101,
            TargetRaces = [301],
        };
        ushort? Parent(ushort race) => race == 101 ? null : 101;

        // Converting in place would remove the Midlander animation and write none: refused.
        var plan = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Highlander")), "the race is left out");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "nothing_written" && d.IsBlocker), "the empty retarget is a blocker");

        // Added to the mod, the source race keeps its own, so the plan stands (with its warning).
        var added = new AnimationConversionPlanner(game, Parent, new FakeRetargeter())
            .Plan(mod.Path, request with { Mode = ConversionOutputMode.AddToMod });
        Assert.True(!added.Diagnostics.Any(d => d.Code == "nothing_written"), "nothing is removed, so nothing is refused");
    }

    /// <summary>
    /// Finding skeletons is the retargeter's job: the planner needs none of the game's, hands over
    /// every base skeleton the mod replaces, in any option (one whose file is missing left out),
    /// and names the skeleton a file was made for once, however many races it is rebuilt for.
    /// </summary>
    private static void RetargetHandsOverSkeletons()
    {
        using var mod = new TempDir();
        var midlander = PapPath.BaseSkeletonPath(101);
        var lalafell = PapPath.BaseSkeletonPath(1101);
        var highlander = PapPath.BaseSkeletonPath(301);
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap","{{{midlander}}}":"skl\\c0101.sklb"}}""",
            $$$"""[{"Name":"Skeleton","Type":"Single","Options":[{"Name":"Small","Files":{"{{{lalafell}}}":"skl\\c1101.sklb","{{{highlander}}}":"skl\\gone.sklb"}}]}]""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        mod.File("skl/c0101.sklb", [1]);
        mod.File("skl/c1101.sklb", [11]);
        var game = Game();
        game.Files[Loop3.Replace("c0101", "c1101")] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Loop3.Replace("c0101", "c1201")] = BuildPap([("cbem_pose03_1lp", 0)], model: 1201);
        var retargeter = new FakeRetargeter { Source = "the Midlander Male skeleton from IVCS (168 bones)" };
        var request = new AnimationConversionRequest([PapPath.TryParse(Loop3, out var p) ? p.Location : ""],
            AnimationOperation.Retarget, ConversionOutputMode.NewMod, "test")
        {
            SourceRace = 101,
            TargetRaces = [1101, 1201],
        };
        ushort? Parent(ushort race) => race switch { 1201 => 1101, 1101 => 101, _ => null };
        var plan = new AnimationConversionPlanner(game, Parent, retargeter).Plan(mod.Path, request);
        Assert.Unblocked(plan);

        Assert.Equal(new ushort[] { 1101, 1201 }, retargeter.Requests.Select(r => r.TargetRace).Order().ToArray());
        foreach (var sent in retargeter.Requests)
        {
            Assert.Equal((ushort)101, sent.SourceRace);
            Assert.Equal(new[] { ("Default", (ushort)101, (byte)1), ("Skeleton / Small", (ushort)1101, (byte)11) },
                sent.ModSkeletons.Select(s => (s.Label, s.Race, s.Bytes[0])).ToArray());
            Assert.Equal((ushort?)1101, sent.ParentRace(1201));
        }
        Assert.Equal(1, plan.Diagnostics.Count(d => d.Code == "retarget_source" && d.Message.Contains("from IVCS")));
    }

    /// <summary>
    /// A game like the real one for /box: Midlander males hold the file and Au Ra males hold one the
    /// table sends nobody to; Miqo'te females, Highlander males, Roegadyn females and Au Ra males
    /// borrow the Midlander's, Lalafell females the Lalafell male's.
    /// </summary>
    private static FakeGame BorrowingGame()
    {
        var game = new FakeGame();
        game.Files["chara/action/emote/loop_emot14_loop.tmb"] = ActionTimeline("cbem_box");
        foreach (var race in new ushort[] { 101, 1101, 1301 })
            game.Files[Pap(race, Box).GamePath] = BuildPap([("cbem_box", 0)], model: race);
        game.Files[PapLoadTable.FilePath] = LoadTable(["emote/first", "emote/second", "emote/third", "emote/fourth", Box],
            (301, Box, 101), (801, Box, 101), (1001, Box, 101), (1301, Box, 101), (1201, Box, 1101));
        return game;
    }

    private static AnimationConversionRequest BoxRetarget(ConversionOutputMode mode, ushort source, params ushort[] targets)
        => new([Pap(source, Box).Location], AnimationOperation.Retarget, mode, "test") { SourceRace = source, TargetRaces = [.. targets] };

    private static void LoadTableResolves()
    {
        string[] names = ["emote/a", "emote/b", "emote/c", "emote/d", "emote/e", "emote/f", "emote/g", "emote/h", "emote/i"];
        var table = new PapLoadTable(LoadTable(names, ["bt_common", "bt_other"],
        [
            (801, "emote/b", 101, 1, "bt_common"),
            (801, "emote/i", 301, 7, "bt_other"),
            (201, "emote/f", 801, 1, "bt_common"),
        ]));

        // A borrowed entry, wherever it is in its group and however many groups come before it.
        Assert.Equal(Pap(101, "emote/b"), table.Resolve(Pap(801, "emote/b")));
        Assert.Equal(new PapPath(301, "a0007", "bt_other", "emote/i"), table.Resolve(Pap(801, "emote/i")));
        Assert.Equal(Pap(801, "emote/f"), table.Resolve(Pap(201, "emote/f")));
        // Not remapped: the race's own, in a group of its own, in a remapped group, in another race's record.
        Assert.Equal(Pap(801, "emote/e"), table.Resolve(Pap(801, "emote/e")));
        Assert.Equal(Pap(801, "emote/a"), table.Resolve(Pap(801, "emote/a")));
        Assert.Equal(Pap(201, "emote/b"), table.Resolve(Pap(201, "emote/b")));
        // Not in the table: a race without a record, another set, a name it does not list, a face.
        Assert.Equal(Pap(1401, "emote/b"), table.Resolve(Pap(1401, "emote/b")));
        var otherSet = new PapPath(801, "a0002", "bt_common", "emote/b");
        Assert.Equal(otherSet, table.Resolve(otherSet));
        Assert.Equal(Pap(801, "emote/unknown"), table.Resolve(Pap(801, "emote/unknown")));
        var face = new PapPath(801, "f0002", "nonresident", "emote/b");
        Assert.Equal(face, table.Resolve(face));
    }

    private static void LoadTableUnreadable()
    {
        var whole = LoadTable(["emote/a"], (801, "emote/a", 101));
        Assert.Throws<InvalidDataException>(() => _ = new PapLoadTable(whole[..15]));
        Assert.Throws<InvalidDataException>(() => _ = new PapLoadTable(whole[..(whole.Length - 4)]));
        var pastRemaps = (byte[])whole.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(pastRemaps.AsSpan(16 + 12 + 6), 500);
        Assert.Throws<InvalidDataException>(() => _ = new PapLoadTable(pastRemaps));
        Assert.True(PapLoadTable.TryRead(new FakeGame(), out var none) == null && none == null, "a game without a table is no problem");

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Pap(101, Box).GamePath}}}":"box.pap"}}""");
        mod.File("box.pap", BuildPap([("cbem_box", 0)], model: 101));
        var game = BorrowingGame();
        game.Files[PapLoadTable.FilePath] = whole[..15];
        var plan = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 101, 1301));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "load_table_unreadable" && !d.IsBlocker), "the plan says so");
        Assert.Equal(new[] { Pap(101, Box).GamePath, Pap(1301, Box).GamePath }.Order().ToArray(), Keys(plan));
    }

    /// <summary>
    /// The game never asks for a borrower's own path (measured in game 2026-11-05: a mod file at
    /// c0801's own /box or event_base_sorry path never played; one at c0101's did), so the copy
    /// goes to the lender's path, whether or not the game has a file at the race's own.
    /// </summary>
    private static void RetargetGoesWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        var source = Pap(1101, Box).GamePath;
        Definition(mod, $$$"""{"Files":{"{{{source}}}":"c1101\\box.pap"}}""");
        mod.File("c1101/box.pap", BuildPap([("cbem_box", 0)], model: 1101));
        var retargeter = new FakeRetargeter();
        // Au Ra male has a file of its own in the game, which it never loads.
        var plan = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 1301));
        Assert.Unblocked(plan);

        var lender = Pap(101, Box).GamePath;
        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(plan));
        Assert.Equal((ushort)101, WrittenAt(plan, lender).ModelId);
        Assert.Equal((ushort)101, retargeter.Requests.Single().TargetRace);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("Midlander")), "said where it went and why");
        Assert.Equal(@"c0101\box.pap", GamePath.NormalizeLocal(plan.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == lender).Local));

        // A race with no record keeps its own path, like Lalafell male's own at the source.
        var own = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 101));
        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(own));
        Assert.True(!own.Diagnostics.Any(d => d.Code == "borrowed_file"), "nothing is borrowed");

        // Nothing at the path it loads: nothing is written, and the race is named.
        var missing = BorrowingGame();
        missing.Files.Remove(lender);
        var none = new AnimationConversionPlanner(missing, _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 801));
        Assert.Equal(new[] { source }, Keys(none));
        Assert.True(none.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Miqo'te")), "the race is named");

        // Loading a file of another folder or set: that file plays for other requests too, so it
        // is left alone. The game's file there is what the race plays, and the plan says so.
        foreach (var (set, folder) in new[] { ((ushort)1, "bt_other"), ((ushort)7, "bt_common") })
        {
            var moved = BorrowingGame();
            var elsewhere = new PapPath(101, $"a{set:D4}", folder, Box).GamePath;
            moved.Files[elsewhere] = BuildPap([("cbem_box", 0)], model: 101);
            moved.Files[PapLoadTable.FilePath] = LoadTable(["emote/first", Box], ["bt_common", "bt_other"], [(801, Box, 101, set, folder)]);
            var skipped = new AnimationConversionPlanner(moved, _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 801));
            Assert.Unblocked(skipped);
            Assert.Equal(new[] { source }, Keys(skipped));
            Assert.True(skipped.Diagnostics.Any(d => d.Code == "moved_request" && d.Message.Contains(elsewhere)), "the file is named");
            Assert.True(!skipped.Diagnostics.Any(d => d.Code == "inherited_by"), "nothing was written for anyone to share");
        }
    }

    private static void RetargetSharedFile()
    {
        using var mod = new TempDir();
        var source = Pap(1101, Box).GamePath;
        Definition(mod, $$$"""{"Files":{"{{{source}}}":"c1101\\box.pap"}}""");
        mod.File("c1101/box.pap", BuildPap([("cbem_box", 0)], model: 1101));
        var lender = Pap(101, Box).GamePath;
        var retargeter = new FakeRetargeter();
        // Any order: the lender ticked too, before or after the races that borrow from it.
        var plan = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 301, 101, 801));
        Assert.Unblocked(plan);
        Assert.Equal(1, retargeter.Calls);
        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(plan));
        Assert.Equal(1, plan.Files.Count(f => f.Operation == LocalFileOperation.Write));
        Assert.Equal(1, plan.Outputs.Count(o => o.GamePath == lender));
        Assert.True(!plan.Diagnostics.Any(d => d.Code == "destination_replaced"), "its own copy replaces nothing");

        // The table, not the skeleton parents, says who else plays it: Roegadyn female plays the
        // Midlander file and Lalafell female the source's, whatever their parents are.
        var note = plan.Diagnostics.Single(d => d.Code == "inherited_by" && d.Message.Contains("Midlander"));
        Assert.True(note.Message.Contains("Roegadyn Female") && note.Message.Contains("Au Ra Male") && !note.Message.Contains("Lalafell"), note.Message);

        var fresh = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 1101, 301, 101, 801));
        Assert.Equal(0, AnimationConversionVerifierIssues(mod, fresh));
    }

    private static void RetargetBorrowsTheSource()
    {
        var source = Pap(101, Box).GamePath;
        TempDir Mod()
        {
            var mod = new TempDir();
            Definition(mod, $$$"""{"Files":{"{{{source}}}":"c0101\\box.pap"}}""");
            mod.File("c0101/box.pap", BuildPap([("cbem_box", 0)], model: 101));
            return mod;
        }

        // Added to this mod, Miqo'te just plays the source's file: nothing to rebuild.
        using (var mod = Mod())
        {
            var retargeter = new FakeRetargeter();
            var added = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 101, 801));
            Assert.Unblocked(added);
            Assert.Equal(0, retargeter.Calls);
            Assert.Equal(new[] { source }, Keys(added));
            Assert.Equal(0, added.Files.Count(f => f.Operation == LocalFileOperation.Write));
            Assert.True(added.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("no copy")), "told");

            // Converting in place "moves" the animation away from the source race, but the race
            // it goes to loads that very file, so it stays, and nothing is deleted.
            var moved = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.InPlace, 101, 801));
            Assert.Equal(new[] { source }, Keys(moved));
            Assert.True(!moved.Files.Any(f => f.Operation == LocalFileOperation.Delete), "the file stays");

            // Moved to a race with its own file as well: the file stays for the borrower.
            var both = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.InPlace, 101, 801, 1101));
            Assert.Equal(new[] { source, Pap(1101, Box).GamePath }.Order().ToArray(), Keys(both));

            // A new mod with the source race: the source's file is there once, as it is.
            var copied = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 101, 801));
            Assert.Equal(new[] { source }, Keys(copied));
            Assert.Equal(0, AnimationConversionVerifierIssues(mod, copied));

            // A new mod without it must still hold the file the race loads.
            var alone = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 101, 801) with { IncludeSourceRace = false });
            Assert.Equal(new[] { source }, Keys(alone));
            Assert.Equal((ushort)101, WrittenAt(alone, source).ModelId);
            Assert.Equal(0, AnimationConversionVerifierIssues(mod, alone));
        }

        // Header and path disagree: the copy for the path's race is rebuilt, with no double conversion.
        using (var mod = new TempDir())
        {
            Definition(mod, $$$"""{"Files":{"{{{source}}}":"c0101\\box.pap"}}""");
            mod.File("c0101/box.pap", BuildPap([("cbem_box", 0)], model: 801));
            var retargeter = new FakeRetargeter();
            var alone = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 101, 1301) with { IncludeSourceRace = false });
            Assert.Equal((ushort)101, retargeter.Requests.Single().TargetRace);
            Assert.Equal((ushort)101, WrittenAt(alone, source).ModelId);
        }

        // Converting in place with a face: the file has to change, so it is written and takes the key over.
        using (var mod = Mod())
        {
            var game = BorrowingGame();
            game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
            var faced = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.InPlace, 101, 801) with { Expression = new ExpressionDonor("/Smile", Pose: "smile") });
            Assert.Unblocked(faced);
            Assert.Equal(new[] { source }, Keys(faced));
            Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(WrittenAt(faced, source).Timeline(0)).Faces);
            Assert.True(!faced.Diagnostics.Any(d => d.Code == "destination_replaced"), "the source's own key gives way without a word");
        }
    }

    private static void RetargetKeepsTheModsLenderFile()
    {
        using var mod = new TempDir();
        var source = Pap(1101, Box).GamePath;
        var lender = Pap(101, Box).GamePath;
        Definition(mod, $$$"""{"Files":{"{{{source}}}":"c1101\\box.pap","{{{lender}}}":"c0101\\mine.pap"}}""");
        mod.File("c1101/box.pap", BuildPap([("cbem_box", 0)], model: 1101));
        mod.File("c0101/mine.pap", BuildPap([("cbem_box", 0)], model: 101));

        var retargeter = new FakeRetargeter();
        var kept = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 801));
        Assert.Equal(0, retargeter.Calls);
        Assert.Equal(@"c0101\mine.pap", GamePath.NormalizeLocal(kept.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == lender).Local));
        Assert.True(kept.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("stays")), "told");

        // Ticked, the lender's own is replaced as any target race's is, however the races are ordered.
        var replaced = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 801, 101));
        Assert.Equal(1, replaced.Diagnostics.Count(d => d.Code == "destination_replaced"));
        Assert.Equal((ushort)101, WrittenAt(replaced, lender).ModelId);
        Assert.Equal(@"c0101\box.pap", GamePath.NormalizeLocal(replaced.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == lender).Local));

        // A new mod holds neither of the mod's other files, so the copy goes there.
        var fresh = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 1101, 801));
        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(fresh));
        Assert.Equal((ushort)101, WrittenAt(fresh, lender).ModelId);
    }

    private static void SwapRetargetGoesWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        var pose5 = Pap(1101, "emote/pose05_loop");
        game.Files[pose5.GamePath] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        game.Files[Loop3.Replace("c0101", "c0301")] = BuildPap([("cbem_pose03_1lp", 0)], model: 301);
        // Highlander male has its own pose 3 but borrows Lalafell male's pose 5; Roegadyn female
        // borrows Midlander's pose 5, which the source race writes itself, and has its own pose 3.
        game.Files[PapLoadTable.FilePath] = LoadTable(["emote/pose03_loop", "emote/pose03_start", "emote/pose05_loop"],
            (301, "emote/pose05_loop", 1101), (1001, "emote/pose05_loop", 101));
        var retargeter = new FakeRetargeter();
        var request = SlotRequest(ConversionOutputMode.AddToMod, ("Standing idle 5", Loop5, Start5)) with
        {
            KeepOriginal = true,
            SourceRace = 101,
            TargetRaces = [301, 1001],
        };
        var plan = new AnimationConversionPlanner(game, _ => null, retargeter).Plan(mod.Path, request);
        Assert.Unblocked(plan);

        Assert.Equal(new[] { Loop3, Loop5, pose5.GamePath }.Order().ToArray(), Keys(plan));
        var copy = WrittenAt(plan, pose5.GamePath);
        Assert.Equal((ushort)1101, copy.ModelId);
        Assert.Equal("cbem_pose05_1lp", copy.Entries.Single().Name);
        Assert.Equal((ushort)1101, retargeter.Requests.Single().TargetRace);
        Assert.Equal((ushort)101, WrittenAt(plan, Loop5).ModelId);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("Roegadyn Female") && d.Message.Contains("stays")),
            "Roegadyn female plays the source race's new pose 5");
    }

    private static void SlotGroupsFollowTheLender()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        var lala3 = Pap(1101, "emote/pose03_loop").GamePath;
        var lala5 = Pap(1101, "emote/pose05_loop").GamePath;
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[lala5] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        // Lalafell female borrows both from the male; Highlander male borrows pose 5 from Midlander, pose 3 from Lalafell male.
        game.Files[PapLoadTable.FilePath] = LoadTable(["emote/pose03_loop", "emote/pose03_start", "emote/pose05_loop"],
            (1201, "emote/pose03_loop", 1101), (1201, "emote/pose05_loop", 1101),
            (301, "emote/pose03_loop", 1101), (301, "emote/pose05_loop", 101));

        // No group for the lender: the first race that loads it holds the file, the others follow.
        var alone = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path,
            SlotGroupRequest(ConversionOutputMode.NewMod) with { SourceRace = 101, TargetRaces = [1201, 301], IncludeSourceRace = false });
        Assert.Unblocked(alone);
        var groups = alone.Result.Groups.ToDictionary(g => g.Name);
        var highlander = SlotOptions(groups["Standing idle (Highlander Male)"]);
        Assert.Equal(new[] { lala3 }, highlander["Standing idle 3"].Keys.ToArray());
        Assert.Equal(new[] { Loop5 }, highlander["Standing idle 5"].Keys.ToArray());
        var lalafell = SlotOptions(groups["Standing idle (Lalafell Female)"]);
        Assert.True(!lalafell.ContainsKey("Standing idle 3"), "Highlander male's group holds that file");
        Assert.Equal(new[] { lala5 }, lalafell["Standing idle 5"].Keys.ToArray());

        // The lender is written for itself: only its group holds the file.
        var withLender = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path,
            SlotGroupRequest(ConversionOutputMode.NewMod) with { SourceRace = 101, TargetRaces = [1201, 1101], IncludeSourceRace = false });
        Assert.Unblocked(withLender);
        Assert.Equal(new[] { "Standing idle (Lalafell Male)" }, withLender.Result.Groups.Select(g => g.Name).ToArray());
        Assert.True(withLender.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("follows the Lalafell Male group")), "told");
    }

    /// <summary>A swap of pose 3 to pose 5, in a game where Miqo'te females borrow pose 5 from Midlander males.</summary>
    private static FakeGame PoseBorrowingGame()
    {
        var game = Game();
        game.Files[PapLoadTable.FilePath] = LoadTable(["emote/pose03_loop", "emote/pose03_start", "emote/pose05_loop"],
            (801, "emote/pose05_loop", 101), (1001, "emote/pose05_loop", 101));
        return game;
    }

    private static void SwapGoesWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        var miqo3 = Pap(801, "emote/pose03_loop").GamePath;
        var miqo5 = Pap(801, "emote/pose05_loop").GamePath;
        Definition(mod, $$$"""{"Files":{"{{{miqo3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var request = new AnimationConversionRequest([Location(miqo3)], AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
        {
            Variants = [new AnimationSwapVariant("Standing idle 5",
                ImmutableDictionary<string, string>.Empty.Add(Location(miqo3), Location(miqo5)))],
        };

        // No retargeter is needed: the file goes there as it is, naming its own race, and the game converts it.
        var plan = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null).Plan(mod.Path, request);
        Assert.Unblocked(plan);
        Assert.Equal(new[] { Loop5 }, Keys(plan));
        var written = WrittenAt(plan, Loop5);
        Assert.Equal((ushort)801, written.ModelId);
        Assert.Equal("cbem_pose05_1lp", written.Entries.Single().Name);
        var note = plan.Diagnostics.Single(d => d.Code == "borrowed_file");
        Assert.True(note.Message.Contains("Roegadyn Female") && note.Message.Contains("Midlander Male"), note.Message);

        // The mod's own file for the lender, not part of what moves, stays, and nothing is left to do.
        using var kept = new TempDir();
        Definition(kept, $$$"""{"Files":{"{{{miqo3}}}":"loop.pap","{{{Loop5}}}":"mine.pap"}}""");
        kept.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
        kept.File("mine.pap", BuildPap([("cbem_pose05_1lp", 0)], model: 101));
        var blocked = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null).Plan(kept.Path, request);
        Assert.True(blocked.Diagnostics.Any(d => d.IsBlocker && d.Code == "nothing_written"), "the animation is not removed for nothing");
        var added = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null)
            .Plan(kept.Path, request with { Mode = ConversionOutputMode.AddToMod, KeepOriginal = true });
        Assert.Unblocked(added);
        Assert.Equal(@"mine.pap", GamePath.NormalizeLocal(added.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == Loop5).Local));

        // The game has nothing at the file it loads: the race is named, by what the table says.
        var missing = PoseBorrowingGame();
        missing.Files.Remove(Loop5);
        var none = new AnimationConversionPlanner(missing, _ => null, null).Plan(mod.Path, request);
        Assert.True(none.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.StartsWith("The game has no") && d.Message.Contains("Miqo'te")),
            "the race is named");
    }

    private static void SwapLenderWins()
    {
        var miqo3 = Pap(801, "emote/pose03_loop").GamePath;
        var roe3 = Pap(1001, "emote/pose03_loop").GamePath;
        foreach (var files in new[]
                 {
                     // The borrowers before the lender, then after: the mod's order must not matter.
                     $$$"""{"Files":{"{{{miqo3}}}":"m.pap","{{{roe3}}}":"r.pap","{{{Loop3}}}":"o.pap"}}""",
                     $$$"""{"Files":{"{{{Loop3}}}":"o.pap","{{{miqo3}}}":"m.pap","{{{roe3}}}":"r.pap"}}""",
                 })
        {
            using var mod = new TempDir();
            Definition(mod, files);
            mod.File("m.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
            mod.File("r.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1001));
            mod.File("o.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
            var plan = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null)
                .Plan(mod.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
            Assert.Unblocked(plan);
            Assert.Equal(new[] { Loop5 }, Keys(plan));
            Assert.Equal((ushort)101, WrittenAt(plan, Loop5).ModelId);
            Assert.Equal(2, plan.Diagnostics.Count(d => d.Code == "borrowed_file" && d.Message.Contains("stays")));
            Assert.True(!plan.Diagnostics.Any(d => d.Code == "destination_replaced"), "nothing was replaced");
            Assert.Equal(0, AnimationConversionVerifierIssues(mod, plan));
        }

        // With no lender among them, the first borrower takes the file and the other is told.
        using var borrowers = new TempDir();
        Definition(borrowers, $$$"""{"Files":{"{{{miqo3}}}":"m.pap","{{{roe3}}}":"r.pap"}}""");
        borrowers.File("m.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
        borrowers.File("r.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1001));
        var first = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null)
            .Plan(borrowers.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
        Assert.Unblocked(first);
        Assert.Equal((ushort)801, WrittenAt(first, Loop5).ModelId);
        Assert.True(first.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("Roegadyn Female") && d.Message.Contains("stays")), "told");
        Assert.Equal(0, AnimationConversionVerifierIssues(borrowers, first));
    }

    private static void SwapSlotGroupsGoWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        var miqo3 = Pap(801, "emote/pose03_loop").GamePath;
        Definition(mod, $$$"""{"Files":{"{{{miqo3}}}":"m.pap"}}""");
        mod.File("m.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
        var game = PoseBorrowingGame();
        game.Files[miqo3] = BuildPap([("cbem_pose03_1lp", 0)], model: 801);
        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.NewMod));
        Assert.Unblocked(plan);
        var options = SlotOptions(plan.Result.Groups.Single());
        Assert.Equal(new[] { miqo3 }, options["Standing idle 3"].Keys.ToArray());
        Assert.Equal(new[] { Loop5 }, options["Standing idle 5"].Keys.ToArray());
    }

    /// <summary>
    /// Lalafell females play pose 5 from the male's files. The mod has the female's idle whole but only
    /// the start for the male, so his group holds that start and hers the loop, which would otherwise be
    /// nowhere. A race that followed the Midlander's loop gets it from the Midlander's group just the same.
    /// </summary>
    private static void SlotGroupsHoldWhatTheLenderLacks()
    {
        string[] names = ["emote/pose03_loop", "emote/pose03_start", "emote/pose05_loop", "emote/pose05_start"];
        string At(ushort race, int name) => Pap(race, names[name]).GamePath;
        FakeGame LalafellGame()
        {
            var game = Game();
            foreach (var race in new ushort[] { 1101, 1201 })
            {
                game.Files[At(race, 0)] = BuildPap([("cbem_pose03_1lp", 0)], model: race);
                game.Files[At(race, 1)] = BuildPap([("cbem_pose03_1st", 0)], model: race);
            }
            game.Files[At(1101, 2)] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
            game.Files[At(1101, 3)] = BuildPap([("cbem_pose05_1st", 0)], model: 1101);
            return game;
        }
        Dictionary<string, string> PoseFive(AnimationConversionPlan plan, string race)
            => SlotOptions(plan.Result.Groups.Single(g => g.Name == $"Standing idle ({race})"))["Standing idle 5"];

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{At(1101, 1)}}}":"m_start.pap","{{{At(1201, 0)}}}":"f_loop.pap","{{{At(1201, 1)}}}":"f_start.pap"}}""");
        mod.File("m_start.pap", BuildPap([("cbem_pose03_1st", 0)], model: 1101));
        mod.File("f_loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1201));
        mod.File("f_start.pap", BuildPap([("cbem_pose03_1st", 0)], model: 1201));
        var game = LalafellGame();
        game.Files[PapLoadTable.FilePath] = LoadTable(names, (1201, names[2], 1101), (1201, names[3], 1101));
        var plan = Planner(game).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace));
        Assert.Unblocked(plan);
        Assert.Equal(new[] { At(1101, 3) }, PoseFive(plan, "Lalafell Male").Keys.ToArray());
        Assert.Equal(new[] { At(1101, 2) }, PoseFive(plan, "Lalafell Female").Keys.ToArray());

        using var followed = new TempDir();
        Definition(followed, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap","{{{At(1101, 1)}}}":"m_start.pap"}}""");
        followed.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        followed.File("m_start.pap", BuildPap([("cbem_pose03_1st", 0)], model: 1101));
        game = LalafellGame();
        game.Files[PapLoadTable.FilePath] = LoadTable(names, (1101, names[0], 101));
        var along = Planner(game).Plan(followed.Path, SlotGroupRequest(ConversionOutputMode.InPlace));
        Assert.Unblocked(along);
        Assert.Equal(new[] { At(1101, 3) }, PoseFive(along, "Lalafell Male").Keys.ToArray());
        Assert.Equal(new[] { Loop5, At(1101, 2) }.Order().ToArray(), PoseFive(along, "Midlander Male").Keys.Order().ToArray());
    }

    /// <summary>Havok saves through a temporary file: where that is refused, the plan names the file and race and goes on.</summary>
    private static void RetargetSaveFailureStaysWithItsFile()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        foreach (var race in new ushort[] { 801, 1101, 1201 })
            game.Files[Pap(race, "emote/pose03_loop").GamePath] = BuildPap([("cbem_pose03_1lp", 0)], model: race);
        var retargeter = new FakeRetargeter
        {
            Fails = race => race switch
            {
                801  => new IOException("Could not open the Havok output file."),
                1101 => new UnauthorizedAccessException("Access is denied."),
                _    => null,
            },
        };
        var plan = new AnimationConversionPlanner(game, _ => null, retargeter).Plan(mod.Path,
            new AnimationConversionRequest([BodyLocation(Loop3)], AnimationOperation.Retarget, ConversionOutputMode.AddToMod, "test")
            {
                SourceRace = 101,
                TargetRaces = [801, 1101, 1201],
            });
        Assert.Equal(2, plan.Diagnostics.Count(d => d is { Code: "retarget_failed", IsBlocker: true }));
        Assert.Equal(new[] { Loop3, Pap(1201, "emote/pose03_loop").GamePath }.Order().ToArray(), Keys(plan));
    }
}
