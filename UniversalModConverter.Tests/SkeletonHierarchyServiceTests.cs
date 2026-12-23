using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using UniversalModConverter.Core;
using UniversalModConverter.Services;

/// <summary>
/// Which skeletons a conversion to another race looks its bones up in: the races' own, the
/// Midlander one below them, and the extra one a hair or face loads.
/// </summary>
internal static class SkeletonHierarchyServiceTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Skeletons: a race's own bones come first and Midlander's fill the gaps", MidlanderFillsGaps),
        ("Skeletons: a step to Midlander itself has only its own bones", MidlanderStep),
        ("Skeletons: a race without a skeleton uses Midlander's, and says so", RaceWithoutSkeleton),
        ("Skeletons: without any skeleton there are no bones, and the warnings are sorted", NoSkeletons),
        ("Skeletons: a hair's and a face's extra skeleton come from their own tables", ExtraFromTable),
        ("Skeletons: the mod's EST entry wins over the game's table", ModEntryWins),
        ("Skeletons: a race without an entry takes its parent race's", ParentRaceEntry),
        ("Skeletons: an entry of 0 is none, and the parent race's counts", ZeroEntryAsksParent),
        ("Skeletons: Viera ears hang off the skeleton of face 1", EarsAskForFaceOne),
        ("Skeletons: an entry naming a skeleton nobody has gives none, without a warning", UnknownSkeleton),
        ("Skeletons: a tail has no extra skeleton", TailHasNone),
        ("Skeletons: a swap to a file only the game has is followed", SwapToGameFile),
        ("Skeletons: a swapped EST table is the game's file at the swap", SwappedTable),
        ("Skeletons: a swap is followed once, and never to a file of the mod's", SwapNeverLoadsModFile),
        ("Skeletons: the mod's own skeleton and table are read before the game's", ModFilesFirst),
        ("Skeletons: a mod's skeleton that is missing or unreadable is a warning", BrokenModSkeleton),
        ("Skeletons: a table that cannot be read or is cut off is a warning", BrokenTable),
        ("Skeletons: the game's skeletons are read once, the mod's every time", GameSkeletonsCached),
    ];

    private const string HairTable = "chara/xls/charadb/hairskeletontemplate.est", FaceTable = "chara/xls/charadb/faceskeletontemplate.est";

    private static string Base(ushort race) => $"chara/human/c{race:D4}/skeleton/base/b0001/skl_c{race:D4}b0001.sklb";
    private static string HairSkeleton(ushort race, ushort id) => $"chara/human/c{race:D4}/skeleton/hair/h{id:D4}/skl_c{race:D4}h{id:D4}.sklb";
    private static string FaceSkeleton(ushort race, ushort id) => $"chara/human/c{race:D4}/skeleton/face/f{id:D4}/skl_c{race:D4}f{id:D4}.sklb";

    // ── Base skeletons ──────────────────────────────────────────────────────

    private static void MidlanderFillsGaps()
    {
        var game = new Game { [Base(101)] = Sklb("a:mid b:mid"), [Base(801)] = Sklb("a:cat") };
        var result = Resolve(game, new(AssetKind.Tail, 101, 2), 801);
        Assert.Equal("a:cat b:mid", Bones(result.StepSkeletons[801]));
        Assert.Equal("a:mid b:mid", Bones(result.SourceSkeleton));
        Assert.Equal(0, result.Warnings.Count);

        // The source's own skeleton is not filled up: its bones are looked up in the step's first.
        var back = Resolve(game, new(AssetKind.Tail, 801, 2), 101);
        Assert.Equal(new ushort[] { 801 }, back.StepSkeletons.Keys.ToArray());
        Assert.Equal("a:cat", Bones(back.SourceSkeleton));
    }

    private static void MidlanderStep()
    {
        // Midlander men are the root of the game's tree, so no route of it has them as a step.
        var result = Service(new Game { [Base(101)] = Sklb("a:mid") }).Resolve(Pbd(801), new RacialDeformationPlan(
            [new RacialDeformationStep(101, false, ImmutableDictionary<string, Matrix4x4>.Empty), new RacialDeformationStep(101, true, ImmutableDictionary<string, Matrix4x4>.Empty)], []), new(AssetKind.Tail, 801, 2), Mod());
        Assert.Equal("a:mid", Bones(result.StepSkeletons.Single().Value));
    }

    private static void RaceWithoutSkeleton()
    {
        var told = new List<(string Type, string Message)>();
        var game = new Game { [Base(101)] = Sklb("a:mid") };
        var result = new SkeletonHierarchyService(game, new TextSkeletons(), (ex, message) => told.Add((ex.GetType().Name, message)))
            .Resolve(Pbd(801), Route(801, 101), new(AssetKind.Tail, 801, 2), Mod());
        Assert.Equal("a:mid", Bones(result.StepSkeletons[801]));
        Assert.Equal("a:mid", Bones(result.SourceSkeleton));
        var warning = $"Skeleton '{Base(801)}' could not be read; unresolved bones will remain unchanged. Game SKLB file was not found.";
        Assert.Equal(new[] { warning }, result.Warnings.ToArray());
        // Told once for the step and once for the source, which the plan's warnings hold only once.
        Assert.Equal(new[] { ("FileNotFoundException", warning), ("FileNotFoundException", warning) }, told.ToArray());
    }

    private static void NoSkeletons()
    {
        var result = Resolve(new Game(), new(AssetKind.Tail, 801, 2), 101);
        Assert.Equal("", Bones(result.StepSkeletons[801]));
        Assert.Equal("", Bones(result.SourceSkeleton));
        Assert.Equal(new[] { 101, 801 }.Select(race =>
                $"Skeleton '{Base((ushort)race)}' could not be read; unresolved bones will remain unchanged. Game SKLB file was not found.").ToArray(),
            result.Warnings.ToArray());
    }

    // ── Extra skeletons ─────────────────────────────────────────────────────

    private static void ExtraFromTable()
    {
        var game = BaseGame();
        game[HairTable] = TestAssets.CreateEst((5, 801, 50));
        game[FaceTable] = TestAssets.CreateEst((5, 801, 60));
        game[HairSkeleton(801, 50)] = Sklb("hair:a a:hair");
        game[FaceSkeleton(801, 60)] = Sklb("face:a");
        // The extra skeleton's own bones come before the race's.
        Assert.Equal("a:hair hair:a", Bones(Resolve(game, new(AssetKind.Hair, 801, 5), 101).SourceSkeleton));
        Assert.Equal("a:cat face:a", Bones(Resolve(game, new(AssetKind.Face, 801, 5), 101).SourceSkeleton));
        // Another hair of the race has no entry.
        Assert.Equal("a:cat", Bones(Resolve(game, new(AssetKind.Hair, 801, 6), 101).SourceSkeleton));
    }

    private static void ModEntryWins()
    {
        var game = BaseGame();
        game[HairTable] = TestAssets.CreateEst((5, 801, 50));
        game[HairSkeleton(801, 50)] = Sklb("game:a");
        game[HairSkeleton(801, 51)] = Sklb("mod:a");
        var hair = new CustomizationPathEndpoint(AssetKind.Hair, 801, 5);
        Assert.Equal("a:cat mod:a", Bones(Resolve(game, hair, 101, Mod(est: [(AssetKind.Hair, 801, 5, 51)])).SourceSkeleton));
        // One of a face, another hair or another race is not this hair's.
        Assert.Equal("a:cat game:a", Bones(Resolve(game, hair, 101,
            Mod(est: [(AssetKind.Face, 801, 5, 51), (AssetKind.Hair, 801, 6, 51), (AssetKind.Hair, 101, 5, 51)])).SourceSkeleton));
    }

    private static void ParentRaceEntry()
    {
        var game = BaseGame();
        game[HairTable] = TestAssets.CreateEst((5, 101, 50));
        // The parent race's entry names the parent race's skeleton.
        game[HairSkeleton(101, 50)] = Sklb("parent:a");
        game[HairSkeleton(801, 50)] = Sklb("own:a");
        Assert.Equal("a:cat parent:a", Bones(Resolve(game, new(AssetKind.Hair, 801, 5), 101).SourceSkeleton));
        // No race further up: none.
        game[HairTable] = TestAssets.CreateEst((5, 801, 50));
        Assert.Equal("a:mid", Bones(Resolve(game, new(AssetKind.Hair, 101, 5), 801).SourceSkeleton));
    }

    private static void ZeroEntryAsksParent()
    {
        var game = BaseGame();
        game[HairTable] = TestAssets.CreateEst((5, 801, 50), (5, 101, 51));
        game[HairSkeleton(801, 50)] = Sklb("own:a");
        game[HairSkeleton(101, 51)] = Sklb("parent:a");
        Assert.Equal("a:cat parent:a", Bones(Resolve(game, new(AssetKind.Hair, 801, 5), 101, Mod(est: [(AssetKind.Hair, 801, 5, 0)])).SourceSkeleton));
    }

    private static void EarsAskForFaceOne()
    {
        var game = new Game
        {
            [Base(101)] = Sklb("a:mid"), [Base(1801)] = Sklb("a:viera"),
            [FaceTable] = TestAssets.CreateEst((1, 1801, 2), (4, 1801, 3)),
            [FaceSkeleton(1801, 2)] = Sklb("ear:a"),
            [FaceSkeleton(1801, 3)] = Sklb("other:a"),
        };
        Assert.Equal("a:viera ear:a", Bones(Resolve(game, new(AssetKind.VieraEar, 1801, 4), 101).SourceSkeleton));
        // The mod's entry for face 1 is the ears' as well.
        Assert.Equal("a:viera other:a", Bones(Resolve(game, new(AssetKind.VieraEar, 1801, 4), 101, Mod(est: [(AssetKind.Face, 1801, 1, 3)])).SourceSkeleton));
    }

    private static void UnknownSkeleton()
    {
        var game = BaseGame();
        // The parent race is not asked then, although it has one.
        game[HairTable] = TestAssets.CreateEst((5, 801, 1), (5, 101, 50));
        game[HairSkeleton(101, 50)] = Sklb("parent:a");
        var result = Resolve(game, new(AssetKind.Hair, 801, 5), 101);
        Assert.Equal("a:cat", Bones(result.SourceSkeleton));
        Assert.Equal(0, result.Warnings.Count);
    }

    private static void TailHasNone()
    {
        var game = BaseGame();
        game[HairTable] = game[FaceTable] = TestAssets.CreateEst((2, 801, 50));
        game[HairSkeleton(801, 50)] = game[FaceSkeleton(801, 50)] = Sklb("extra:a");
        Assert.Equal("a:cat", Bones(Resolve(game, new(AssetKind.Tail, 801, 2), 101).SourceSkeleton));
    }

    // ── The mod's files and swaps ───────────────────────────────────────────

    private static void SwapToGameFile()
    {
        var game = BaseGame();
        game[Base(1401)] = Sklb("a:raen");
        game[HairTable] = TestAssets.CreateEst((5, 801, 50));
        game[HairSkeleton(1401, 70)] = Sklb("swapped:a");
        // The table's skeleton is one only the swap makes there.
        var mod = Mod(swaps: [(Base(801), "/" + Base(1401).Replace('/', '\\')), (HairSkeleton(801, 50), HairSkeleton(1401, 70))]);
        var result = Resolve(game, new(AssetKind.Hair, 801, 5), 101, mod);
        Assert.Equal("a:raen swapped:a", Bones(result.SourceSkeleton));
        Assert.Equal(0, result.Warnings.Count);

        // A swap to a skeleton the game does not have is an entry naming one nobody has.
        result = Resolve(game, new(AssetKind.Hair, 801, 5), 101, Mod(swaps: [(HairSkeleton(801, 50), HairSkeleton(1401, 71))]));
        Assert.Equal("a:cat", Bones(result.SourceSkeleton));
        Assert.Equal(0, result.Warnings.Count);
    }

    private static void SwappedTable()
    {
        const string other = "chara/xls/charadb/other.est";
        var game = BaseGame();
        game[HairTable] = TestAssets.CreateEst((5, 801, 50));
        game[other] = TestAssets.CreateEst((5, 801, 51));
        game[HairSkeleton(801, 50)] = Sklb("own:a");
        game[HairSkeleton(801, 51)] = Sklb("swapped:a");
        Assert.Equal("a:cat swapped:a", Bones(Resolve(game, new(AssetKind.Hair, 801, 5), 101, Mod(swaps: [(HairTable, other)])).SourceSkeleton));
    }

    private static void SwapNeverLoadsModFile() => WithFolder(folder =>
    {
        const string other = "chara/xls/charadb/other.est";
        var game = BaseGame();
        game[Base(1401)] = Sklb("a:raen");
        game[HairTable] = TestAssets.CreateEst((5, 801, 50));
        game[other] = TestAssets.CreateEst((5, 801, 51));
        game[HairSkeleton(801, 51)] = Sklb("own:a");
        game[HairSkeleton(1401, 70)] = Sklb("swapped:a");
        // The mod has files of its own where its swaps lead, for what loads those paths itself.
        var mod = Mod(files:
        [
            (Base(1401), folder("base.sklb", Sklb("a:mod"))),
            (other, folder("other.est", TestAssets.CreateEst((5, 801, 52)))),
            (HairSkeleton(1401, 70), folder("hair.sklb", Sklb("mod:a"))),
        ], swaps: [(Base(801), Base(1401)), (HairTable, other), (HairSkeleton(801, 51), HairSkeleton(1401, 70))]);
        var result = Resolve(game, new(AssetKind.Hair, 801, 5), 101, mod);
        Assert.Equal("a:raen swapped:a", Bones(result.SourceSkeleton));
        Assert.Equal(0, result.Warnings.Count);

        // Two skeletons swapped for each other are no cycle.
        result = Resolve(game, new(AssetKind.Tail, 801, 2), 101, Mod(swaps: [(Base(801), Base(1401)), (Base(1401), Base(801))]));
        Assert.Equal("a:raen", Bones(result.SourceSkeleton));
        Assert.Equal(0, result.Warnings.Count);
    });

    private static void ModFilesFirst() => WithFolder(folder =>
    {
        var game = BaseGame();
        game[HairTable] = TestAssets.CreateEst((5, 801, 50));
        game[HairSkeleton(801, 50)] = Sklb("game:a");
        var mod = Mod(files:
        [
            (Base(801), folder("base.sklb", Sklb("a:mod"))),
            (HairTable, folder("hair.est", TestAssets.CreateEst((5, 801, 5000)))),
            (HairSkeleton(801, 5000), folder("hair.sklb", Sklb("own:a"))),
        ]);
        Assert.Equal("a:mod own:a", Bones(Resolve(game, new(AssetKind.Hair, 801, 5), 101, mod).SourceSkeleton));
    });

    private static void BrokenModSkeleton() => WithFolder(folder =>
    {
        var missing = Path.Combine(Path.GetDirectoryName(folder("unreadable.sklb", Sklb("!")))!, "missing.sklb");
        foreach (var (file, problem) in new[] { (missing, "Mapped SKLB file does not exist."), (folder("unreadable.sklb", Sklb("!")), "Not a skeleton.") })
        {
            // The game's own skeleton at the path does not stand in for it: Midlander's does.
            var result = Resolve(BaseGame(), new(AssetKind.Tail, 801, 2), 101, Mod(files: [(Base(801), file)]));
            Assert.Equal("a:mid", Bones(result.SourceSkeleton));
            Assert.Equal(new[] { $"Skeleton '{Base(801)}' could not be read; unresolved bones will remain unchanged. {problem}" }, result.Warnings.ToArray());
        }
    });

    private static void BrokenTable() => WithFolder(folder =>
    {
        var hair = new CustomizationPathEndpoint(AssetKind.Hair, 801, 5);
        var game = BaseGame();
        game[HairTable] = TestAssets.CreateEst((5, 801, 50));
        game[HairSkeleton(801, 50)] = Sklb("own:a");
        game[HairSkeleton(101, 51)] = Sklb("parent:a");
        // The mod's entries still count without a table, the parent race's too.
        (AssetKind, ushort, ushort, ushort)[] est = [(AssetKind.Hair, 101, 5, 51)];

        var missing = Path.Combine(Path.GetDirectoryName(folder("cut.est", [1, 0, 0, 0]))!, "missing.est");
        var result = Resolve(game, hair, 101, Mod(files: [(HairTable, missing)], est: est));
        Assert.Equal("a:cat parent:a", Bones(result.SourceSkeleton));
        Assert.True(result.Warnings.Single().StartsWith($"Extra-skeleton table '{HairTable}' could not be read. ", StringComparison.Ordinal), result.Warnings[0]);

        result = Resolve(game, hair, 101, Mod(files: [(HairTable, folder("cut.est", [1, 0, 0, 0]))], est: est));
        Assert.Equal("a:cat parent:a", Bones(result.SourceSkeleton));
        Assert.Equal(new[] { $"Extra-skeleton table '{HairTable}' is invalid. EST entry table is truncated or invalid." }, result.Warnings.ToArray());
    });

    private static void GameSkeletonsCached() => WithFolder(folder =>
    {
        var reader = new TextSkeletons();
        var game = BaseGame();
        var service = new SkeletonHierarchyService(game, reader);
        var tail = new CustomizationPathEndpoint(AssetKind.Tail, 801, 2);
        service.Resolve(Pbd(801), Route(801, 101), tail, Mod());
        service.Resolve(Pbd(801), Route(801, 101), tail, Mod());
        Assert.Equal(2, reader.Reads);

        // A mod's file at the path is another mod's or another version of it by the next plan.
        var file = folder("base.sklb", Sklb("a:one"));
        Assert.Equal("a:one", Bones(service.Resolve(Pbd(801), Route(801, 101), tail, Mod(files: [(Base(801), file)])).SourceSkeleton));
        File.WriteAllBytes(file, Sklb("a:two"));
        Assert.Equal("a:two", Bones(service.Resolve(Pbd(801), Route(801, 101), tail, Mod(files: [(Base(801), file)])).SourceSkeleton));
        Assert.Equal("a:cat", Bones(service.Resolve(Pbd(801), Route(801, 101), tail, Mod()).SourceSkeleton));
    });

    // ── Helpers ─────────────────────────────────────────────────────────────

    /// <summary>A game with the base skeletons of Midlander men and Miqo'te women.</summary>
    private static Game BaseGame() => new() { [Base(101)] = Sklb("a:mid"), [Base(801)] = Sklb("a:cat") };

    private static HumanPbd Pbd(ushort child) => new(TestAssets.CreatePbd(child, "a", Matrix4x4.Identity));

    private static RacialDeformationPlan Route(ushort from, ushort to) => RacialDeformationPlan.Create(Pbd(from == 101 ? to : from), from, to);

    private static SkeletonHierarchyService Service(Game game) => new(game, new TextSkeletons());

    private static SkeletonResolution Resolve(Game game, CustomizationPathEndpoint source, ushort target, ModResourceIndex? mod = null)
        => Service(game).Resolve(Pbd(source.GenderRace == 101 ? target : source.GenderRace), Route(source.GenderRace, target), source, mod ?? Mod());

    private static ModResourceIndex Mod((string Path, string Local)[]? files = null, (string Path, string Target)[]? swaps = null,
        (AssetKind Kind, ushort Race, ushort Set, ushort Skeleton)[]? est = null)
        => new((files ?? []).ToDictionary(f => f.Path, f => f.Local, StringComparer.OrdinalIgnoreCase),
            (swaps ?? []).ToDictionary(s => s.Path, s => s.Target, StringComparer.OrdinalIgnoreCase),
            (est ?? []).ToDictionary(e => new EstOverrideKey(e.Kind, e.Race, e.Set), e => e.Skeleton));

    /// <summary>Runs <paramref name="test"/> with what writes a file into a temporary folder and returns its path.</summary>
    private static void WithFolder(Action<Func<string, byte[], string>> test)
    {
        var folder = Directory.CreateTempSubdirectory("umc-skeletons-").FullName;
        try
        {
            test((name, bytes) =>
            {
                var path = Path.Combine(folder, name);
                File.WriteAllBytes(path, bytes);
                return path;
            });
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>A skeleton file <see cref="TextSkeletons"/> reads: "bone:parent" pairs.</summary>
    internal static byte[] Sklb(string bones) => Encoding.UTF8.GetBytes(bones);

    private static string Bones(BoneHierarchy hierarchy)
        => string.Join(' ', hierarchy.Parents.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => $"{b.Key}:{b.Value}"));

    /// <summary>Skeleton files holding "bone:parent" pairs as text; "!" is unreadable.</summary>
    internal sealed class TextSkeletons : ISkeletonHierarchyReader
    {
        public int Reads { get; private set; }

        public BoneHierarchy Read(ReadOnlyMemory<byte> sklbBytes)
        {
            Reads++;
            var text = Encoding.UTF8.GetString(sklbBytes.Span);
            if (text == "!") throw new InvalidDataException("Not a skeleton.");
            return new BoneHierarchy(text.Split(' ').Select(pair => pair.Split(':')).ToDictionary(p => p[0], p => (string?)p[1]));
        }
    }

    private sealed class Game : IGameFileProvider
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
        public byte[] this[string path] { set => _files[path] = value; }
        public byte[]? ReadFile(string gamePath) => _files.GetValueOrDefault(gamePath);
    }
}
