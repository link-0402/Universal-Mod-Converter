using System.Text;
using System.Text.RegularExpressions;
using UniversalModConverter.Core;

/// <summary>
/// What is left beside the mods while a conversion runs. After a crash another version of the plugin may be the one to find it,
/// so what it writes, and the names it looks for, are held to what they have always been.
/// </summary>
internal static class RecoveryJournalTests
{
    public static readonly (string Name, Action Run)[] All =
    [
        ("Recovery journal: what is written is read back", RoundTrip),
        ("Recovery journal: the file is the one every version writes and reads", KnownFile),
        ("Recovery journal: one that is cut off or no journal names nothing to recover", Unreadable),
        ("Recovery journal: every name a conversion makes is found by its pattern, and nothing else is", NamesMatchTheirPatterns),
        ("Backups are kept hidden beside the mods, or where the user wants them", BackupRoot),
        ("Backups cannot be kept on another drive", OtherDrive),
    ];

    private const string Id = "0123456789abcdef0123456789abcdef";

    private static void RoundTrip()
    {
        using var root = new Folder();
        var source = Path.Combine(root.Path, "Mod [v1.2] ü & 'more'");
        var backup = Path.Combine(root.Path, ".umc-backups", BackupRetention.FolderName("Mod", DateTime.UtcNow, Id));
        var journal = RecoveryJournal.PathFor(root.Path, "Mod", Id);
        RecoveryJournal.Write(journal, source, backup);
        Assert.True(RecoveryJournal.TryRead(journal, out var readSource, out var readBackup), "the journal is read");
        Assert.Equal(source, readSource);
        Assert.Equal(backup, readBackup);

        RecoveryJournal.Delete(journal, null);
        Assert.True(!File.Exists(journal), "the journal is deleted");
        // One that is gone already, or that a conversion never got to write, is no problem.
        RecoveryJournal.Delete(journal, message => throw new Exception(message));
        RecoveryJournal.Delete(null, message => throw new Exception(message));

        RecoveryJournal.Write(journal, source, backup);
        var said = new List<string>();
        using (new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
            RecoveryJournal.Delete(journal, said.Add);
        Assert.True(File.Exists(journal) && said.Single().EndsWith("it is cleaned up later.", StringComparison.Ordinal), "a journal in use is left for later");
    }

    private static void KnownFile()
    {
        const string written = """
            {
              "Version": 1,
              "Source": "E:\\Mods\\Foo",
              "Backup": "E:\\Mods\\.umc-backups\\Foo-20261201-101112-01234567",
              "CreatedUtc": "2026-12-01T10:11:12.1234567Z"
            }
            """;
        using var root = new Folder();
        var journal = Path.Combine(root.Path, $".Foo.umc-recovery-{Id}.json");
        File.WriteAllText(journal, written, Encoding.UTF8);
        Assert.True(RecoveryJournal.TryRead(journal, out var source, out var backup), "the journal is read");
        Assert.Equal(@"E:\Mods\Foo", source);
        Assert.Equal(@"E:\Mods\.umc-backups\Foo-20261201-101112-01234567", backup);

        Assert.Equal(journal, RecoveryJournal.PathFor(root.Path, "Foo", Id));
        RecoveryJournal.Write(journal, source!, backup!);
        var bytes = File.ReadAllBytes(journal);
        Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble), "the file starts with a byte order mark");
        static string Undated(string text) => Regex.Replace(text.ReplaceLineEndings("\n"), @"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z", "TIME");
        Assert.Equal(Undated(written), Undated(File.ReadAllText(journal)));
    }

    private static void Unreadable()
    {
        using var root = new Folder();
        var journal = RecoveryJournal.PathFor(root.Path, "Foo", Id);
        (bool Read, string? Source, string? Backup) Read(string text)
        {
            File.WriteAllText(journal, text);
            return (RecoveryJournal.TryRead(journal, out var source, out var backup), source, backup);
        }
        foreach (var text in new[] { "", "{", "{\"Version\": 1, \"Source\": \"E:\\\\Mo", "[]", "null", "{}", "{\"source\":\"a\",\"backup\":\"b\"}" })
            Assert.Equal((true, null, null), Read(text));
        Assert.Equal((true, "a", null), Read("{\"Source\":\"a\",\"Backup\":3}"));

        // One another program has open says nothing about the conversion, so it is not taken for a broken one.
        using (new FileStream(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(!RecoveryJournal.TryRead(journal, out _, out _), "a file in use is not read");
        File.Delete(journal);
        Assert.True(!RecoveryJournal.TryRead(journal, out _, out _), "a file that is gone is not read");
    }

    private static void NamesMatchTheirPatterns()
    {
        using var root = new Folder();
        string[] mods = ["Foo", "Mod.With.Dots", "Mod [v1.2] (new)", ".hidden", "ü"];
        var stages = new List<string>();
        var failed = new List<string>();
        var journals = new List<string>();
        foreach (var mod in mods)
        {
            Directory.CreateDirectory(Path.Combine(root.Path, mod));
            var stage = RecoveryJournal.StageFolder(root.Path, mod, Id);
            Assert.Equal(Path.Combine(root.Path, $".{mod}.umc-stage-{Id}"), stage);
            Assert.Equal(stage + "-ready", RecoveryJournal.ReadyFolder(stage));
            stages.AddRange([stage, RecoveryJournal.ReadyFolder(stage)]);
            failed.Add(RecoveryJournal.FailedFolder(root.Path, mod, Id));
            Assert.Equal(Path.Combine(root.Path, $".{mod}.umc-failed-{Id}"), failed[^1]);
            journals.Add(RecoveryJournal.PathFor(root.Path, mod, Id));
            Assert.Equal(Path.Combine(root.Path, $".{mod}.umc-recovery-{Id}.json"), journals[^1]);
        }
        foreach (var folder in stages.Concat(failed)) Directory.CreateDirectory(folder);
        foreach (var journal in journals) File.WriteAllText(journal, "{}");
        _ = BackupFolders.Root(root.Path);

        Assert.Equal(Sorted(stages), Sorted(Directory.EnumerateDirectories(root.Path, RecoveryJournal.StagePattern)));
        Assert.Equal(Sorted(failed), Sorted(Directory.EnumerateDirectories(root.Path, RecoveryJournal.FailedPattern)));
        Assert.Equal(Sorted(journals), Sorted(Directory.EnumerateFiles(root.Path, RecoveryJournal.Pattern)));
        Assert.Equal(".*.umc-stage-*|.*.umc-failed-*|.*.umc-recovery-*.json",
            $"{RecoveryJournal.StagePattern}|{RecoveryJournal.FailedPattern}|{RecoveryJournal.Pattern}");

        static string[] Sorted(IEnumerable<string> paths) => paths.Order(StringComparer.Ordinal).ToArray();
    }

    private static void BackupRoot()
    {
        using var root = new Folder();
        var expected = Path.Combine(root.Path, ".umc-backups");
        Assert.Equal(expected, BackupFolders.Root(root.Path, create: false));
        Assert.True(!Directory.Exists(expected), "only resolved, nothing is made");
        Assert.Equal(expected, BackupFolders.Root(root.Path, " "));
        Assert.True(File.GetAttributes(expected).HasFlag(FileAttributes.Hidden), "the folder is hidden");

        var custom = Path.Combine(root.Path, "my", "backups");
        Assert.Equal(custom, BackupFolders.Root(root.Path, custom, create: false));
        Assert.True(!Directory.Exists(custom), "only resolved, nothing is made");
        Assert.Equal(custom, BackupFolders.Root(root.Path, custom));
        Assert.True(Directory.Exists(custom) && !File.GetAttributes(custom).HasFlag(FileAttributes.Hidden), "the user's own folder is made as it is");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "UniversalModConverter-backups"), BackupFolders.FormerRoot);
    }

    private static void OtherDrive()
    {
        using var root = new Folder();
        Assert.True(BackupFolders.SameVolume(root.Path, Path.Combine(root.Path.ToUpperInvariant(), "not", "there")), "one drive");
        Assert.True(!BackupFolders.SameVolume(@"C:\Mods", @"Q:\Backups"), "two drives");
        Assert.True(!BackupFolders.SameVolume(root.Path, "a\0b"), "not a path at all");
        Assert.Equal(@"The backup folder 'Q:\Backups' is on a different drive than the mods, so nothing can be moved into it. " +
                     "Choose a folder on the same drive in Settings, or clear it to use the default.", BackupFolders.OnOtherDrive(@"Q:\Backups"));
    }

    private sealed class Folder : IDisposable
    {
        public Folder() => Directory.CreateDirectory(Path);

        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umc-recovery-" + Guid.NewGuid().ToString("N"));

        public void Dispose() => Directory.Delete(Path, true);
    }
}
