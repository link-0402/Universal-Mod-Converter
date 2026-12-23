using System.Numerics;
using System.Text;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;

/// <summary>
/// A customization plan names files of the mod it was made from and is written to a staged copy of it. An edit that kept its
/// path would land in the user's own mod, so the plans here hold every kind of edit there is.
/// </summary>
internal static class StagedTaskTests
{
    public static readonly (string Name, Action Run)[] All =
    [
        ("Staged copy: a plan is written to the copy and leaves the mod untouched", OnlyTheCopyChanges),
        ("Staged copy: what a plan holds reaches the copy unchanged but for its folder", NothingIsLost),
        ("Staged copy: a plan naming a file outside its mod is refused", OutsideIsRefused),
    ];

    private const string Hair = "chara/human/c0101/obj/hair/h0005";
    private const string Model = Hair + "/model/c0101h0005_hir.mdl";
    private const string Material = Hair + "/material/v0001/mt_c0101h0005_hir_a.mtrl";
    private const string Texture = Hair + "/texture/c0101h0005_hir_norm.tex";

    private static void OnlyTheCopyChanges()
    {
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        foreach (var slashes in new[] { false, true })
        {
            using var folder = new Folder();
            var mod = MakeMod(folder.Path);
            var stage = Path.Combine(folder.Path, ".Mod.umc-stage-1");
            Copy(mod, stage);
            var before = Contents(mod);

            // A folder typed in may be written with slashes, while the plan's paths never are.
            var task = Plan(slashes ? mod.Replace('\\', '/') + "/" : mod, mode);
            CustomizationExecutor.Apply(task.InFolder(stage), _ => { });
            Assert.Equal(before, Contents(mod));
            var staged = Contents(stage);
            Assert.True(!staged.SequenceEqual(before), $"{mode}: the copy is converted");

            // Written to the mod itself, the same plan gives the same files.
            CustomizationExecutor.Apply(task, _ => { });
            Assert.Equal(Contents(mod), staged);
        }
    }

    private static void NothingIsLost()
    {
        using var folder = new Folder();
        var mod = MakeMod(folder.Path);
        var stage = Path.Combine(folder.Path, "Stage");
        var task = Plan(mod, ConversionOutputMode.AddToMod);
        task.TargetSlot = EquipSlot.Hands;
        var staged = task.InFolder(stage);

        Assert.Equal(stage, staged.ModDirectory);
        Assert.True(staged.IsPlanned, "the copy counts as planned");
        Assert.Equal(Text(task).Replace(mod, stage), Text(staged));
        Assert.True(!Text(staged).Contains(mod, StringComparison.OrdinalIgnoreCase), "no path leads to the mod");
        // The folder itself, named by a plan, is the copy's folder.
        task.AllAssetFiles.Add(mod);
        Assert.Equal(stage, task.InFolder(stage).AllAssetFiles[^1]);
    }

    private static void OutsideIsRefused()
    {
        using var folder = new Folder();
        var mod = MakeMod(folder.Path);
        foreach (var path in new[] { mod + "-2\\a.mtrl", Path.Combine(mod, "..", "a.mtrl"), folder.Path })
        {
            var task = Plan(mod, ConversionOutputMode.InPlace);
            task.PlannedBinaryPatches.Add(new PlannedBinaryPatch { FilePath = path });
            Assert.True(Assert.Throws<InvalidDataException>(() => task.InFolder(folder.Path + "\\Stage")).Message.StartsWith(path, StringComparison.Ordinal),
                "the message names the path");
        }
    }

    /// <summary>
    /// A hair whose model has to be reshaped, with a material of its own in an option and the game's without it: the plan then has
    /// files to move or copy, a definition, a model, a material to rewrite and a game file to add.
    /// </summary>
    private static string MakeMod(string parent)
    {
        var mod = Path.Combine(parent, "Mod");
        void File(string name, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(mod, name))!);
            System.IO.File.WriteAllBytes(Path.Combine(mod, name), bytes);
        }
        File(PenumbraMod.MetaFileName, Encoding.UTF8.GetBytes($$"""
            {"FileVersion":4,"Name":"Mod","DefaultData":{"Files":{"{{Model}}":"hair\\c0101h0005_hir.mdl","{{Texture}}":"hair\\n.tex"} },
             "Groups":[{"Name":"Colour","Type":"Multi","Options":[{"Name":"Red","Files":{"{{Material}}":"red\\mt_c0101h0005_hir_a.mtrl"} }]}]}
            """));
        File(@"hair\c0101h0005_hir.mdl", TestAssets.CreateMdl(boneName: "j_kao", material: "/mt_c0101h0005_hir_a.mtrl"));
        File(@"hair\n.tex", [1]);
        File(@"red\mt_c0101h0005_hir_a.mtrl", TestAssets.BuildMtrl(Texture));
        return mod;
    }

    private static ConversionTask Plan(string mod, ConversionOutputMode mode)
    {
        var task = new ConversionTask
        {
            Kind = AssetKind.Hair, TargetCustomizationKind = AssetKind.Hair, OutputMode = mode, ModDirectory = mod,
            SourceGenderRace = 101, OldIdPadded = "0005", TargetGenderRace = 801, NewIdPadded = "0007",
        };
        new CustomizationPlanner(new Game()).Plan(task);
        ConversionPlanValidator.Finalize(task);
        Assert.True(!task.HasBlockers, task.ErrorMessage ?? "blocked");
        foreach (var (kind, count) in new[]
                 {
                     ("files", task.PlannedRenames.Count), ("definition", task.PlannedJsonChanges.Sum(j => j.Changes.Count)),
                     ("material", task.PlannedBinaryPatches.Sum(b => b.Patches.Count)), ("model", task.PlannedMdlChanges.Count),
                     ("model names", task.PlannedMdlChanges.Sum(m => m.PathReplacements.Count)),
                     ("game file", task.PlannedGeneratedFiles.Count), ("read", task.AllAssetFiles.Count),
                 })
            Assert.True(count > 0, $"{mode}: the plan has no {kind}");
        return task;
    }

    /// <summary>What a staged task takes over from its plan, written out.</summary>
    private static string Text(ConversionTask task)
    {
        var text = new StringBuilder();
        text.AppendLine($"{task.Kind} {task.TargetCustomizationKind} {task.OutputMode} {task.Slot} {task.TargetSlot} {task.OldIdPadded} {task.NewIdPadded} " +
                        $"{task.SourceVariant} {task.TargetVariant} {task.SourceGenderRace} {task.TargetGenderRace} {task.SourceFingerprint} {task.PlanFingerprint}");
        foreach (var asset in task.AllAssetFiles) text.AppendLine(asset);
        foreach (var d in task.Diagnostics) text.AppendLine(d.ToString());
        foreach (var r in task.PlannedRenames) text.AppendLine($"{r.OldPath} {r.NewPath} {r.KeepsOriginal}");
        foreach (var j in task.PlannedJsonChanges)
        foreach (var c in j.Changes)
            text.AppendLine($"{j.FilePath} {c.JsonPath} {c.OldValue} {c.NewValue} {c.ChangeType} {c.Data}");
        foreach (var b in task.PlannedBinaryPatches)
        foreach (var p in b.Patches)
            text.AppendLine($"{b.FilePath} {p.OldString} {p.NewString}");
        foreach (var m in task.PlannedMdlChanges)
        {
            text.AppendLine($"{m.FilePath} {m.SourceGenderRace} {m.TargetGenderRace} {m.InputHash} {m.OutputHash} {m.Version} {m.LodCount} {m.MeshCount} " +
                            $"{m.VertexCount} {m.ShapeVertexCount} {m.Neck} {m.DeformationPlan?.GetHashCode()}");
            foreach (var bone in m.BoneResolutions) text.AppendLine(bone.ToString());
            foreach (var p in m.PathReplacements) text.AppendLine($"{p.OldString} {p.NewString}");
        }
        foreach (var g in task.PlannedGeneratedFiles) text.AppendLine($"{g.FilePath} {g.GamePath} {MdlRaceConverter.Hash(g.Data.AsSpan())}");
        return text.ToString();
    }

    /// <summary>Every folder and file below <paramref name="folder"/>, with what the files hold.</summary>
    private static string[] Contents(string folder)
        => Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(folder, path) + (File.Exists(path) ? " " + Convert.ToHexString(File.ReadAllBytes(path)) : string.Empty))
            .ToArray();

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    private sealed class Game : IGameFileProvider
    {
        private static readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase)
        {
            ["chara/xls/boneDeformer/human.pbd"] = TestAssets.CreatePbd(801, "j_kao", Matrix4x4.CreateScale(1.2f)),
            [Material] = TestAssets.BuildMtrl("chara/common/texture/common_n.tex"),
        };

        public byte[]? ReadFile(string gamePath) => Files.GetValueOrDefault(GamePath.Normalize(gamePath));
    }

    private sealed class Folder : IDisposable
    {
        public Folder() => Directory.CreateDirectory(Path);

        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umc-staged-" + Guid.NewGuid().ToString("N"));

        public void Dispose() => Directory.Delete(Path, true);
    }
}
