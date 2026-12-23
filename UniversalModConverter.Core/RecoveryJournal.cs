using System.Text;
using System.Text.Json;

namespace UniversalModConverter.Core;

/// <summary>
/// The recovery journal of a folder swap, and the names of the folders a conversion keeps beside the mods while it runs.
/// Whoever writes them and whoever looks for them after a crash both go by this, and files of older versions are still
/// read: neither the names nor the journal's properties may change.
/// </summary>
public static class RecoveryJournal
{
    /// <summary>What finds the leftovers of each kind, whatever mod they belong to.</summary>
    public const string StagePattern = ".*.umc-stage-*", FailedPattern = ".*.umc-failed-*", Pattern = ".*.umc-recovery-*.json";

    /// <summary>The copy of a mod, or the new mod, that a conversion writes to before it takes its place.</summary>
    public static string StageFolder(string parent, string name, string id) => Path.Combine(parent, $".{name}.umc-stage-{id}");

    /// <summary>What a finished staging folder is renamed to, which shows that nothing in it is still open.</summary>
    public static string ReadyFolder(string stage) => stage + "-ready";

    /// <summary>A converted mod that Penumbra could not load, out of the way of the original.</summary>
    public static string FailedFolder(string parent, string name, string id) => Path.Combine(parent, $".{name}.umc-failed-{id}");

    /// <summary>The recovery journal of a folder swap, beside the mod.</summary>
    public static string PathFor(string parent, string name, string id) => Path.Combine(parent, $".{name}.umc-recovery-{id}.json");

    /// <summary>
    /// Written before the first folder of a swap moves: whatever ends the swap halfway, the original in
    /// <paramref name="backup"/> then goes back to <paramref name="source"/> at the next start.
    /// </summary>
    public static void Write(string path, string source, string backup)
        => File.WriteAllText(path, JsonSerializer.Serialize(
            new { Version = 1, Source = source, Backup = backup, CreatedUtc = DateTime.UtcNow },
            new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);

    /// <summary>
    /// What a journal says: the mod's folder and where its original went, both null in one that cannot be made sense of.
    /// One is written before the first folder moves, so one cut off while it was written has nothing to recover.
    /// </summary>
    /// <returns>False when the file could not be read at all, which says nothing about what is in it.</returns>
    public static bool TryRead(string path, out string? source, out string? backup)
    {
        source = backup = null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            source = document.RootElement.TryGetProperty("Source", out var s) ? s.GetString() : null;
            backup = document.RootElement.TryGetProperty("Backup", out var b) ? b.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { /* cut off, or not a journal */ }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        return true;
    }

    /// <summary>
    /// The recovery journal only matters while a swap is in flight. One that cannot be deleted is no
    /// reason to call a finished or rolled-back conversion failed: the leftover sweep removes it later.
    /// </summary>
    public static void Delete(string? journal, Action<string>? onLog)
    {
        if (!File.Exists(journal)) return;
        try { File.Delete(journal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onLog?.Invoke($"The recovery journal could not be deleted ({ex.Message}); it is cleaned up later.");
        }
    }
}
