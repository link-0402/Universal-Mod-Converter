using System.Text;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;

/// <summary>What merging makes of the metadata entries and the files two modpacks share.</summary>
internal static class MergeContentTests
{
    public static readonly (string Name, Action Run)[] All =
    [
        ("Merging metadata: entries keep their order and overlaps are told as one by one, duplicates included", MetadataOneByOne),
        ("Merging files: large files count as shared only when every byte is the same", LargeFiles),
    ];

    /// <summary>
    /// Each entry of the top pack replaces the first of the same identity there is at that moment, unless the two are equal, and
    /// goes to the end. The merger looks entries up instead of searching the list for each; this does it the plain way.
    /// </summary>
    private static void MetadataOneByOne()
    {
        var random = new Random(20261223);
        var conflicts = 0;
        using var root = new Folder();
        for (var round = 0; round < 300; round++)
        {
            var kinds = random.Next(1, 7);
            var lower = Entries(random, kinds, random.Next(0, 14));
            var top = Entries(random, kinds, random.Next(1, 14));
            root.Meta("lower", "Lower", lower);
            root.Meta("top", "Top", top);
            var plan = ModMerger.Plan(Path.Combine(root.Path, "lower"), Path.Combine(root.Path, "top"), "Merged");

            var expected = ((JsonArray)lower.DeepClone()).ToList();
            var overlaps = new List<string>();
            foreach (var addition in top.OfType<JsonObject>())
            {
                var identity = GearManipulations.Identity(addition);
                var index = expected.FindIndex(node => node is JsonObject entry && GearManipulations.Identity(entry) == identity);
                if (index >= 0)
                {
                    if (JsonNode.DeepEquals(expected[index], addition)) continue;
                    expected.RemoveAt(index);
                    overlaps.Add(new MergeConflict(GearManipulations.Describe(addition), "Default", "Top").ToString());
                }
                expected.Add(addition.DeepClone());
            }
            Assert.Equal(expected.Select(Text).ToArray(), (plan.Result.Default.Manipulations ?? []).Select(Text).ToArray());
            Assert.Equal(overlaps, plan.Conflicts.Select(c => c.ToString()).ToList());
            conflicts += overlaps.Count;
        }
        Assert.True(conflicts > 300, $"only {conflicts} overlaps in all");

        static string Text(JsonNode? node) => node?.ToJsonString() ?? "null";
    }

    /// <summary>A list out of few entries with few values, so that many repeat; now and then something that is no entry at all.</summary>
    private static JsonArray Entries(Random random, int kinds, int count)
    {
        var entries = new JsonArray();
        for (var i = 0; i < count; i++)
        {
            var kind = random.Next(kinds);
            var manipulation = new JsonObject();
            // The same entry may be written with its properties in another order, in other letters, or its number as text.
            if (random.Next(3) == 0) manipulation["Entry"] = random.Next(3);
            manipulation["SetId"] = random.Next(5) == 0 ? (kind / 2).ToString() : kind / 2;
            manipulation["Slot"] = random.Next(5) == 0 ? "HEAD" : "Head";
            manipulation["Entry"] ??= random.Next(3);
            entries.Add(random.Next(15) switch
            {
                0 => null,
                1 => JsonValue.Create(kind),
                2 => new JsonObject { ["Type"] = "Broken" },
                _ => new JsonObject { ["Type"] = kind % 2 == 0 ? "Est" : "Eqp", ["Manipulation"] = manipulation },
            });
        }
        return entries;
    }

    private static void LargeFiles()
    {
        using var root = new Folder();
        var bytes = new byte[(1 << 21) + 12345];
        new Random(1).NextBytes(bytes);
        var late = bytes.ToArray();
        late[^1]++;
        var early = bytes.ToArray();
        early[0]++;
        // Exactly one block, and nothing at all, are files as well.
        var block = bytes[..(1 << 20)];
        (string Name, byte[] Lower, byte[] Top, bool Shared)[] files =
        [
            ("same", bytes, bytes, true), ("late", bytes, late, false), ("early", bytes, early, false), ("block", block, block, true),
            ("longer", block, bytes, false), ("empty", [], [], true), ("small", [1, 2], [1, 3], false),
        ];
        foreach (var pack in new[] { "lower", "top" })
        {
            root.File($"{pack}/meta.json", Encoding.UTF8.GetBytes($$"""
                {"FileVersion":4,"Name":"{{pack}}","DefaultData":{"Files":{ {{string.Join(",", files.Select(f => $"\"{pack}/{f.Name}.tex\":\"{f.Name}.tex\""))}} } } }
                """));
            foreach (var file in files) root.File($"{pack}/{file.Name}.tex", pack == "lower" ? file.Lower : file.Top);
        }

        var plan = ModMerger.Plan(Path.Combine(root.Path, "lower"), Path.Combine(root.Path, "top"), "Merged");
        foreach (var file in files)
            Assert.Equal(file.Shared ? $"{file.Name}.tex" : $"{file.Name}_2.tex", Json.GetString(plan.Result.Default.Files![$"top/{file.Name}.tex"]));
        Assert.Equal(files.Count(f => f.Shared), plan.SharedFiles);
        Assert.Equal(files.Count(f => !f.Shared), plan.RenamedFiles);
    }

    private sealed class Folder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umc-merge-" + Guid.NewGuid().ToString("N"));

        public void Meta(string pack, string name, JsonArray manipulations)
            => File($"{pack}/meta.json", Encoding.UTF8.GetBytes(
                $$"""{"FileVersion":4,"Name":"{{name}}","DefaultData":{"Manipulations":{{manipulations.ToJsonString()}} } }"""));

        public void File(string relative, byte[] bytes)
        {
            var full = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllBytes(full, bytes);
        }

        public void Dispose() => Directory.Delete(Path, true);
    }
}
