using System.Diagnostics;
using UniversalModConverter.Core;

/// <summary><see cref="ModFolder"/> has to answer exactly what <see cref="PathSafety.ResolveRelative"/> answers, the first time and from memory.</summary>
internal static class ModFolderTests
{
    public static readonly (string Name, Action Run)[] All =
    [
        ("Mod folder: names resolve as the path check resolves them", SameAsPathCheck),
        ("Mod folder: a link inside the mod is refused, for every file behind it", LinksAreRefused),
    ];

    private static void SameAsPathCheck()
    {
        var root = Path.Combine(Path.GetTempPath(), "umc-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "a", "b"));
        try
        {
            File.WriteAllBytes(Path.Combine(root, "a", "b", "x.tex"), [1]);
            Compare(root,
            [
                @"a\b\x.tex", "a/b/x.tex", @"A\B\X.TEX", @"a\b\missing.tex", @"none\of\this.tex", @"a\.\b\x.tex", @"a\b\..\b\x.tex",
                "a", @"a\b\", "", ".", "x.tex", @"..\outside.tex", @"a\..\..\outside.tex", @"a\b\x.tex\below.tex",
                @"C:\absolute.tex", @"\rooted.tex", "a\0b.tex", "a<b>.tex", " ",
            ]);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void LinksAreRefused()
    {
        var top = Path.Combine(Path.GetTempPath(), "umc-links-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(top, "mod");
        var elsewhere = Path.Combine(top, "elsewhere");
        var link = Path.Combine(root, "sub", "link");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        Directory.CreateDirectory(Path.Combine(elsewhere, "deep"));
        try
        {
            File.WriteAllBytes(Path.Combine(elsewhere, "x.tex"), [1]);
            File.WriteAllBytes(Path.Combine(elsewhere, "deep", "y.tex"), [1]);
            File.WriteAllBytes(Path.Combine(root, "sub", "own.tex"), [1]);
            // A junction needs no rights, unlike a symbolic link.
            using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{elsewhere}\"") { RedirectStandardOutput = true })!)
                process.WaitForExit();
            Assert.True(File.Exists(Path.Combine(link, "x.tex")), "the junction leads to the other folder");

            Compare(root, [@"sub\own.tex", @"sub\link\x.tex", @"sub\link\deep\y.tex", @"sub\link\missing.tex", @"sub\link", @"sub\own.tex"]);
            var folder = new ModFolder(root);
            Assert.Throws<InvalidDataException>(() => folder.Resolve(@"sub\link\x.tex"));
            Assert.Throws<InvalidDataException>(() => folder.Resolve(@"sub\link\deep\y.tex"));
            Assert.Equal(Path.Combine(root, "sub", "own.tex"), folder.Resolve("sub/own.tex"));
        }
        finally
        {
            // The junction first and by itself: what it leads to is not its content.
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(top, true);
        }
    }

    private static void Compare(string root, string[] names)
    {
        var folder = new ModFolder(root);
        for (var round = 0; round < 2; round++)
            foreach (var name in names)
                Assert.Equal(Outcome(() => PathSafety.ResolveRelative(root, name)), Outcome(() => folder.Resolve(name)));
    }

    private static string Outcome(Func<string> resolve)
    {
        try { return resolve(); }
        catch (Exception ex) { return $"{ex.GetType().Name}: {ex.Message}"; }
    }
}
