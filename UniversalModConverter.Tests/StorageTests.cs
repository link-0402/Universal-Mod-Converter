using UniversalModConverter.Core;

/// <summary>Mod folders on disk: safe paths, fingerprints, moving and copying, backups.</summary>
internal static class StorageTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Path containment", TestContainment),
        ("Only a folder directly in Penumbra's mod folder is a mod of its", TestDirectChild),
        ("Case-folded collision rejection", TestCaseCollision),
        ("Source fingerprint detects changes", TestSourceFingerprint),
        ("A folder move waits for files still open in it", TestFolderMoveWaitsForOpenFiles),
        ("A file still open elsewhere is waited for", TestWaitUntilReadable),
        ("Read-only files are copied writable and deleted with their folder", TestReadOnlyFiles),
        ("Backup retention protects a backup by its folder name", TestBackupProtectedByName),
        ("Plan fingerprint is deterministic", TestFingerprint),
        ("Backup retention expires by age and count, never a revertable one", BackupRetentionRules),
    ];

    private static void TestContainment()
    {
        var root = Path.Combine(Path.GetTempPath(), "umc-core-path-test");
        Directory.CreateDirectory(root);
        Assert.Equal(Path.GetFullPath(Path.Combine(root, "a", "b")), PathSafety.ResolveRelative(root, "a/b"));
        Assert.Throws<InvalidDataException>(() => PathSafety.ResolveRelative(root, "../escape"));
        Assert.Throws<InvalidDataException>(() => PathSafety.ResolveRelative(root, Path.GetFullPath(Path.Combine(root, "absolute"))));
    }

    // Penumbra finds a mod by its folder's name alone: told about D:\Mods\Foo it acts on, or deletes, its own Foo.
    private static void TestDirectChild()
    {
        var root = Path.Combine(Path.GetTempPath(), "umc-penumbra");
        Assert.True(PathSafety.IsDirectChild(root, Path.Combine(root, "Foo")));
        Assert.True(PathSafety.IsDirectChild(root + Path.DirectorySeparatorChar, Path.Combine(root.ToUpperInvariant(), "Foo") + Path.DirectorySeparatorChar));
        Assert.True(!PathSafety.IsDirectChild(root, Path.Combine(Path.GetTempPath(), "other", "Foo")));
        Assert.True(!PathSafety.IsDirectChild(root, Path.Combine(root, "nested", "Foo")));
        Assert.True(!PathSafety.IsDirectChild(root, root));
        Assert.True(!PathSafety.IsDirectChild(root + "-2", Path.Combine(root, "Foo")));
        Assert.True(!PathSafety.IsDirectChild(null, Path.Combine(root, "Foo")));
        Assert.True(!PathSafety.IsDirectChild(root, ""));
    }

    private static void TestCaseCollision()
    {
        var root = Path.Combine(Path.GetTempPath(), "umc-case-test");
        Assert.Throws<IOException>(() => PathSafety.ValidateNoCaseCollisions(
            [Path.Combine(root, "A.mdl"), Path.Combine(root, "a.mdl")]));
    }

    private static void TestSourceFingerprint()
    {
        using var temp = new TempDir();
        var root = temp.Path;
        var path = Path.Combine(root, "asset.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        var first = ModFingerprint.Compute(root);
        File.WriteAllBytes(path, [1, 2, 4]);
        var second = ModFingerprint.Compute(root);
        Assert.True(!string.Equals(first, second, StringComparison.Ordinal));
    }

    // A folder with a file still open cannot move; the move waits until it is let go, and gives up on
    // a destination that is taken.
    private static void TestFolderMoveWaitsForOpenFiles()
    {
        using var temp = new TempDir();
        var root = temp.Path;
        var from = Path.Combine(root, "stage");
        var to = Path.Combine(root, "mod");
        Directory.CreateDirectory(from);
        var file = Path.Combine(from, "loop.pap");
        File.WriteAllBytes(file, [1, 2, 3]);
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var refused = false;
        try { Directory.Move(from, Path.Combine(root, "probe")); } catch (IOException) { refused = true; }
        Assert.True(refused, "an open file keeps the folder from moving");
        // Let go once the first refusal is logged, late enough for a second one.
        Task? release = null;
        var said = new List<string>();
        FolderMove.Move(from, to, message =>
        {
            said.Add(message);
            release = Task.Run(() => { Thread.Sleep(150); held.Dispose(); });
        }, TimeSpan.FromSeconds(10));
        release!.Wait();
        Assert.True(Directory.Exists(to) && !Directory.Exists(from), "moved once the file was let go");
        Assert.Equal(1, said.Count);

        Directory.CreateDirectory(from);
        var taken = false;
        try { FolderMove.Move(from, to, null, TimeSpan.FromSeconds(10)); } catch (IOException) { taken = true; }
        Assert.True(taken, "a taken destination fails at once");
    }

    private static void TestWaitUntilReadable()
    {
        using var temp = new TempDir();
        var file = Path.Combine(temp.Path, "meta.json");
        Assert.True(FileAccessWait.UntilReadable(file, TimeSpan.FromSeconds(10)), "nothing to wait for");
        File.WriteAllBytes(file, [1]);
        var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.True(!FileAccessWait.UntilReadable(file, TimeSpan.FromMilliseconds(50)), "still open for writing");
        var release = Task.Run(() => { Thread.Sleep(150); held.Dispose(); });
        Assert.True(FileAccessWait.UntilReadable(file, TimeSpan.FromSeconds(10)), "readable once let go");
        release.Wait();
    }

    // Mods unpacked from an archive can hold read-only files, which neither a folder delete nor a write
    // to a plain copy gets past.
    private static void TestReadOnlyFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "umc-readonly-" + Guid.NewGuid().ToString("N"));
        var outside = root + "-outside";
        var folder = Path.Combine(root, "stage");
        var source = Path.Combine(folder, "deep", "meta.json");
        var behind = Path.Combine(outside, "kept.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllText(source, "{}");
            File.SetAttributes(source, FileAttributes.ReadOnly);
            var copy = Path.Combine(folder, "copy.json");
            WritableFiles.Copy(source, copy);
            File.WriteAllText(copy, "changed");
            Assert.True(File.GetAttributes(source).HasFlag(FileAttributes.ReadOnly), "the source keeps its attribute");
            Assert.Throws<IOException>(() => WritableFiles.Copy(source, copy));

            File.WriteAllText(behind, "mine");
            File.SetAttributes(behind, FileAttributes.ReadOnly);
            var link = Path.Combine(folder, "deep", "link");
            using (var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                       $"/c mklink /J \"{link}\" \"{outside}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
                made.WaitForExit();
            Assert.True(Directory.Exists(link), "the junction was made");

            WritableFiles.DeleteFolder(folder);
            Assert.True(!Directory.Exists(folder), "the folder is gone with its read-only file");
            Assert.True(File.Exists(behind) && File.GetAttributes(behind).HasFlag(FileAttributes.ReadOnly),
                "what a junction leads to is left alone");
        }
        finally
        {
            foreach (var file in new[] { source, behind }.Where(File.Exists)) File.SetAttributes(file, FileAttributes.Normal);
            foreach (var made in new[] { root, outside }.Where(Directory.Exists)) Directory.Delete(made, true);
        }
    }

    private static void TestBackupProtectedByName()
    {
        var now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var taken = now.AddDays(-60);
        var name = BackupRetention.FolderName("MyMod", taken, "0123456789abcdef");
        // The folder a revert depends on, reached through another spelling of its parent than the one
        // the conversion recorded (an 8.3 short name, a junction): it is still that backup.
        var folders = new[] { new BackupFolder(@"C:\Users\FIRSTN~1\AppData\Local\Temp\UniversalModConverter-backups\" + name, taken) };
        var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name.ToUpperInvariant() };
        Assert.Equal(0, BackupRetention.Expired(folders, protectedNames, 14, 10, now).Count);
        Assert.Equal(1, BackupRetention.Expired(folders, new HashSet<string>(), 14, 10, now).Count);
    }

    private static void TestFingerprint()
    {
        var operations = new[]
        {
            new ConversionOperation("asset", "b", "d"),
            new ConversionOperation("asset", "a", "c"),
        };
        Assert.Equal("982bf3974b5e8a2a75598a3b9569ef7263d4cd5850846e1da9202717d5dfda3e", ModFingerprint.ComputePlan(operations));
        Assert.Equal(ModFingerprint.ComputePlan(operations), ModFingerprint.ComputePlan(operations.Reverse()));
    }

    /// <summary>
    /// Deleting the wrong backup loses the only untouched copy of somebody's mod, so both caps
    /// and the protection rule are pinned here.
    /// </summary>
    private static void BackupRetentionRules()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        BackupFolder At(string name, int daysAgo) => new(name, now.AddDays(-daysAgo));

        // Newest three are inside both caps; the fourth is only pushed out by the count cap.
        var folders = new[] { At("a", 0), At("b", 1), At("c", 2), At("d", 3) };
        Assert.Equal(new[] { "d" },
            BackupRetention.Expired(folders, new HashSet<string>(), keepDays: 14, keepCount: 3, now).ToArray());

        // Age alone expires a backup even when the count has room to spare.
        Assert.Equal(new[] { "old" },
            BackupRetention.Expired([At("new", 1), At("old", 20)], new HashSet<string>(), 14, 10, now).ToArray());

        // A backup a revert still depends on survives both caps however old it is, and the
        // newest two still survive the count cap: a pinned old backup must not cost the user
        // their most recent ones.
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "old" };
        Assert.Equal(new[] { "c" },
            BackupRetention.Expired([At("a", 0), At("b", 1), At("c", 2), At("old", 99)], kept, 14, 2, now).ToArray());

        // Inside the newest N, a protected backup does take one of the slots, so the folder
        // holds at most N backups plus whatever protection forces it to keep.
        var pinnedNewest = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" };
        Assert.Equal(new[] { "c" },
            BackupRetention.Expired([At("a", 0), At("b", 1), At("c", 2)], pinnedNewest, 14, 2, now).ToArray());

        // Nonsense limits are clamped rather than deleting everything.
        Assert.Equal(new[] { "b" },
            BackupRetention.Expired([At("a", 0), At("b", 0)], new HashSet<string>(), keepDays: 0, keepCount: 0, now).ToArray());

        // A backup is dated by its name: it is the mod folder moved aside, which keeps the
        // folder's own timestamp however old the mod is.
        var taken = new DateTime(2026, 9, 25, 13, 55, 57, DateTimeKind.Utc);
        var name = BackupRetention.FolderName("My Mod", taken, "db2702d3aa55");
        Assert.Equal("My Mod-20260925-135557-db2702d3", name);
        Assert.Equal(taken, BackupRetention.TakenUtc(name));
        Assert.Equal(DateTimeKind.Utc, BackupRetention.TakenUtc(name)!.Value.Kind);
        Assert.Equal(taken, BackupRetention.TakenUtc(BackupRetention.FolderName("My Mod-reverted", taken, "0123456789")));

        // Anything else in a shared backup directory is not ours to delete.
        foreach (var other in new[] { "My Mod", "Backups 2026", "-20260925-135557-db2702d3", "Mod-20261399-135557-db2702d3",
                                      "Mod-20260925-135557-DB2702D3", "Mod-20260925-135557-db2702d3-copy" })
            Assert.True(BackupRetention.TakenUtc(other) == null, $"'{other}' is not a backup name");
    }
}
