namespace UniversalModConverter.Core;

/// <summary>
/// Copying and deleting mods that hold read-only files (unpacked from an archive, or copied from
/// another drive). A copy keeps the attribute, and then neither changing the copy nor deleting the
/// folder it is in works: a folder delete removes everything but those files, and fails.
/// </summary>
public static class WritableFiles
{
    /// <summary>Copies a file to a path that is free. The copy can always be changed.</summary>
    public static void Copy(string source, string destination)
    {
        File.Copy(source, destination, overwrite: false);
        ClearReadOnly(new FileInfo(destination));
    }

    /// <summary>Deletes a folder and everything in it, read-only files included.</summary>
    public static void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && Directory.Exists(folder))
        {
            // What lies behind a junction or symbolic link is not the folder's own; the link itself goes.
            var inside = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", inside)) ClearReadOnly(entry);
            ClearReadOnly(new DirectoryInfo(folder));
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void ClearReadOnly(FileSystemInfo entry)
    {
        if ((entry.Attributes & FileAttributes.ReadOnly) != 0) entry.Attributes &= ~FileAttributes.ReadOnly;
    }
}
