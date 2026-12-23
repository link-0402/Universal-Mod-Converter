using System.Xml.Linq;
using UniversalModConverter.Windows;

/// <summary>The changelog's notes, and when its window opens by itself.</summary>
internal static class ChangelogTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("The changelog lists every release once, newest first, with notes", Releases),
        ("The changelog's newest release is the version in the csproj", NewestIsProjectVersion),
        ("The changelog shows a version's fourth part only for a hotfix", DisplayVersion),
        ("The changelog opens once per new version, but not on a fresh install", OpensAtLoad),
    ];

    private static void Releases()
    {
        var versions = Changelog.Releases.Select(r => Version.Parse(r.Version)).ToArray();
        Assert.Equal(versions.Distinct().OrderDescending().ToArray(), versions);
        foreach (var release in Changelog.Releases)
            Assert.True(release.Entries.Count > 0 && release.Entries.All(e => !string.IsNullOrWhiteSpace(e.Text)),
                $"{release.Version} has no notes, or an empty one.");
    }

    private static void NewestIsProjectVersion()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "UniversalModConverter.sln"))) folder = folder.Parent;
        Assert.True(folder != null, "The repository was not found above the tests.");
        var project = XDocument.Load(Path.Combine(folder!.FullName, "UniversalModConverter.csproj"));
        var version = Changelog.DisplayVersion(Version.Parse(project.Descendants("Version").Single().Value));
        Assert.True(Changelog.Releases[0].Version == version,
            $"The csproj says {version}, the newest notes are for {Changelog.Releases[0].Version}: add the release to Windows/Changelog.cs.");
    }

    private static void DisplayVersion()
    {
        Assert.Equal("1.8.0", Changelog.DisplayVersion(new Version(1, 8, 0, 0)));
        Assert.Equal("1.8.0.1", Changelog.DisplayVersion(new Version(1, 8, 0, 1)));
    }

    private static void OpensAtLoad()
    {
        Assert.True(Changelog.OpensAtLoad(false, "1.8.0", "1.8.0.1"), "An update opens it.");
        Assert.True(Changelog.OpensAtLoad(false, "", "1.8.0.1"), "An update from a version without a changelog opens it.");
        Assert.True(!Changelog.OpensAtLoad(false, "1.8.0.1", "1.8.0.1"), "A version already seen does not.");
        Assert.True(!Changelog.OpensAtLoad(true, "", "1.8.0.1"), "A fresh install does not.");
    }
}
