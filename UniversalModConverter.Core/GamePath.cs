using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

/// <summary>Normalization shared by every game-path comparison.</summary>
public static class GamePath
{
    public static string Normalize(string path)
        => path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();

    /// <summary>Normalizes a mod-relative local path for case-insensitive comparisons.</summary>
    public static string NormalizeLocal(string path)
    {
        var normalized = path.Replace('/', '\\').Trim();
        while (normalized.StartsWith(".\\", StringComparison.Ordinal)) normalized = normalized[2..];
        return normalized.TrimStart('\\').ToLowerInvariant();
    }

    /// <summary>Local paths are written the way Penumbra writes them on Windows.</summary>
    public static string ToLocal(string path) => path.Replace('/', '\\').TrimStart('\\');

    /// <summary>
    /// The key of a Files or FileSwaps object that names <paramref name="gamePath"/>, however
    /// either is written; null when there is none.
    /// </summary>
    public static string? FindKey(JsonObject redirects, string gamePath)
    {
        var normalized = Normalize(gamePath);
        foreach (var (key, _) in redirects)
            if (Normalize(key) == normalized) return key;
        return null;
    }
}
