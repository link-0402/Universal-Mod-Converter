namespace UniversalModConverter.Core;

/// <summary>Hands out unique mod-relative destinations (case-insensitive, like Windows).</summary>
internal sealed class LocalAllocator
{
    private readonly string? _root;
    private readonly bool _reuseReleased;
    private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names of files that move away, which are still there while the conversion is planned.</summary>
    private readonly HashSet<string> _released = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="existingRoot">
    /// The folder whose files keep their names, or null for a new one. It is asked about each name
    /// wanted: listing it takes seconds for a mod with tens of thousands of folders.
    /// </param>
    /// <param name="reuseReleased">
    /// False when several conversions share the allocator. A name one of them vacates must
    /// not be handed to another, or the second would write over a file the first still moves.
    /// </param>
    public LocalAllocator(string? existingRoot, bool reuseReleased = true)
    {
        _root = existingRoot;
        _reuseReleased = reuseReleased;
    }

    /// <summary>Reserves <paramref name="wanted"/> (or a numbered variant). <paramref name="self"/> may be reused.</summary>
    public string Reserve(string wanted, string? self)
    {
        wanted = GamePath.ToLocal(wanted);
        var candidate = wanted;
        for (var i = 2; !string.Equals(candidate, self, StringComparison.OrdinalIgnoreCase) && IsTaken(candidate); i++)
            candidate = AppendNumber(wanted, i);
        _taken.Add(candidate);
        return candidate;
    }

    public void Release(string path)
    {
        if (!_reuseReleased) return;
        _taken.Remove(path);
        _released.Add(path);
    }

    private bool IsTaken(string path)
        => _taken.Contains(path) || _root != null && !_released.Contains(path) && File.Exists(Path.Combine(_root, path));

    private static string AppendNumber(string path, int number)
        => Path.Combine(Path.GetDirectoryName(path) ?? string.Empty,
            $"{Path.GetFileNameWithoutExtension(path)}_{number}{Path.GetExtension(path)}");
}
