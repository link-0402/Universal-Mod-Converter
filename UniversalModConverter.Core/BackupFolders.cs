namespace UniversalModConverter.Core;

/// <summary>Where the originals of converted mods are kept.</summary>
public static class BackupFolders
{
    private const string FolderName = ".umc-backups";

    /// <summary>The default up to 1.8.0.1 where temp was on the mods' drive, all Penumbra roots together. Only cleaned up now.</summary>
    public static string FormerRoot => Path.Combine(Path.GetTempPath(), "UniversalModConverter-backups");

    /// <summary>
    /// Where backups are written: a hidden folder beside the mods, where Penumbra never discovers it
    /// as a duplicate mod. It is on the mods' drive, as it has to be: publishing a conversion swaps
    /// whole directories with <see cref="Directory.Move"/>, which cannot cross volumes. Not the
    /// system temp folder: cleaners delete old files there one by one, and a revert would put what
    /// is left of the mod back. A configured <paramref name="customBackupDirectory"/> wins, and is
    /// the user's problem to keep on the right volume.
    /// </summary>
    /// <param name="create">False to resolve the path without creating anything on disk.</param>
    public static string Root(string penumbraRoot, string? customBackupDirectory = null, bool create = true)
    {
        if (!string.IsNullOrWhiteSpace(customBackupDirectory))
        {
            if (create) Directory.CreateDirectory(customBackupDirectory);
            return customBackupDirectory;
        }

        var root = Path.Combine(penumbraRoot, FolderName);
        if (!create) return root;
        var info = Directory.CreateDirectory(root);
        if ((info.Attributes & FileAttributes.Hidden) == 0)
            info.Attributes |= FileAttributes.Hidden;
        return root;
    }

    /// <summary>
    /// True when both paths sit on the same volume, so a directory move is atomic. Both the paths
    /// as written (a move between drive letters is refused outright) and the paths behind any
    /// junction or symbolic link on the way (a Penumbra folder linked to another drive) must agree.
    /// </summary>
    public static bool SameVolume(string a, string b)
    {
        try
        {
            static bool SameRoot(string x, string y)
                => string.Equals(Path.GetPathRoot(x), Path.GetPathRoot(y), StringComparison.OrdinalIgnoreCase);
            return SameRoot(Path.GetFullPath(a), Path.GetFullPath(b)) && SameRoot(PathSafety.Resolved(a), PathSafety.Resolved(b));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Why a backup folder on another drive than the mods cannot be used.</summary>
    public static string OnOtherDrive(string backupFolder)
        => $"The backup folder '{backupFolder}' is on a different drive than the mods, so nothing can be moved into it. " +
           "Choose a folder on the same drive in Settings, or clear it to use the default.";
}
