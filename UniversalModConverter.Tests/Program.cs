using System.Diagnostics;
using System.Reflection;
using UniversalModConverter.Core;

if (args is ["--inspect-mdl", ..])
{
    foreach (var path in args.Skip(1))
    {
        var input = File.ReadAllBytes(path);
        var model = MdlFile.Read(input);
        Console.WriteLine(path);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            model.Header, model.ModelHeader, model.Materials, model.Attributes, model.Bones,
            model.Meshes, model.Submeshes, model.BoneTables, model.Shapes, model.Lods,
            model.ModelBoundingBox,
            Lossless = input.SequenceEqual(model.Write()),
            RebuiltDataUnchanged = input.AsSpan(model.DataOffset).SequenceEqual(
                model.WriteRebuilt().AsSpan(MdlFile.Read(model.WriteRebuilt()).DataOffset)),
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
    }
    return 0;
}

(string Name, Action Run)[] tests =
[
    .. AnimationTests.All,
    .. ChangedItemKeyTests.All,
    .. ChangelogTests.All,
    .. ConvertedOptionRunTests.All,
    .. CustomizationPlannerTests.All,
    .. CustomizationRuleTests.All,
    .. DiagnosticNoteTests.All,
    .. FileFormatTests.All,
    .. FreeSetTests.All,
    .. GearConversionTests.All,
    .. GearLookTests.All,
    .. HairRaceConversionTests.All,
    .. KeepOnlyTests.All,
    .. MdlTests.All,
    .. MergeContentTests.All,
    .. MeshPartTests.All,
    .. ModFolderTests.All,
    .. ModMergerTests.All,
    .. OutputDescriptionTests.All,
    .. PapFileTests.All,
    .. RacialDeformationTests.All,
    .. RecoveryJournalTests.All,
    .. RetargetMathTests.All,
    .. RetargetNotesTests.All,
    .. SkeletonHierarchyServiceTests.All,
    .. SkeletonMatchingTests.All,
    .. StagedTaskTests.All,
    .. StorageTests.All,
    .. TextureFanOutTests.All,
];

// A test missing from its class's list, or a class missing above, would never run.
var listed = tests.Select(t => t.Run.Method).ToHashSet();
var forgotten = typeof(Assert).Assembly.GetTypes().Where(t => t.Name.EndsWith("Tests"))
    .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
    .Where(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 0 && !m.Name.Contains('<') && !listed.Contains(m))
    .Select(m => $"{m.DeclaringType!.Name}.{m.Name}").ToArray();
if (forgotten.Length > 0)
{
    Console.Error.WriteLine($"In no list of tests: {string.Join(", ", forgotten)}");
    return 1;
}

// Arguments pick the tests whose name contains them.
var filter = string.Join(' ', args);
tests = [.. tests.Where(t => t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))];
if (tests.Length == 0)
{
    Console.Error.WriteLine($"No test has \"{filter}\" in its name.");
    return 1;
}

var results = new (Exception? Failure, TimeSpan Elapsed)[tests.Length];
Parallel.For(0, tests.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) }, i =>
{
    var watch = Stopwatch.StartNew();
    Exception? failure = null;
    try { tests[i].Run(); }
    catch (Exception ex) { failure = ex; }
    results[i] = (failure, watch.Elapsed);
});

for (var i = 0; i < tests.Length; i++)
{
    if (results[i].Failure is not { } failure)
    {
        Console.WriteLine($"PASS {tests[i].Name}");
        continue;
    }
    Console.Error.WriteLine($"FAIL {tests[i].Name}: {failure.Message}");
    var frames = new StackTrace(failure, true).GetFrames()
        .Where(f => f.GetFileName() != null && f.GetMethod()?.DeclaringType != typeof(Assert));
    foreach (var frame in frames.Take(5))
        Console.Error.WriteLine($"    {Path.GetFileName(frame.GetFileName())}:{frame.GetFileLineNumber()}");
}
var slowest = results.Zip(tests).OrderByDescending(r => r.First.Elapsed).Take(5);
Console.WriteLine($"Slowest: {string.Join(", ", slowest.Select(r => $"{r.Second.Name} ({r.First.Elapsed.TotalMilliseconds:F0} ms)"))}");
var failures = results.Count(r => r.Failure != null);
Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
return failures == 0 ? 0 : 1;
