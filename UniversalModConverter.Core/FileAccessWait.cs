namespace UniversalModConverter.Core;

/// <summary>
/// Waiting for a file that was just written. Another program may have it open for a moment: on
/// 2026-12-26 Penumbra could not read a new mod's meta.json 70 ms after it was published ("being
/// used by another process") and dropped the mod.
/// </summary>
public static class FileAccessWait
{
    /// <summary>
    /// Waits until <paramref name="path"/> opens for reading as <see cref="File.ReadAllBytes(string)"/> opens it,
    /// and says whether it does within <paramref name="patience"/>. A missing file is not waited for.
    /// </summary>
    public static bool UntilReadable(string path, TimeSpan patience)
    {
        var deadline = DateTime.UtcNow + patience;
        while (File.Exists(path))
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow >= deadline) return false;
                Thread.Sleep(20);
            }
        }
        return true;
    }
}
