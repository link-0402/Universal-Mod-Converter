namespace UniversalModConverter.Core;

public static class PathSafety
{
    public static string EnsureContained(string root, string candidate, bool requireExisting = false)
    {
        var (canonicalRoot, canonical) = Locate(root, candidate);
        RejectReparsePoints(canonicalRoot, canonical);
        if (requireExisting && !File.Exists(canonical) && !Directory.Exists(canonical))
            throw new FileNotFoundException("Required path does not exist.", canonical);
        return canonical;
    }

    public static string ResolveRelative(string root, string relative) => EnsureContained(root, Combine(root, relative));

    /// <summary>The path of <paramref name="relative"/> in <paramref name="root"/>, not checked beyond being relative.</summary>
    internal static string Combine(string root, string relative)
        => Path.IsPathRooted(relative)
            ? throw new InvalidDataException($"Absolute mod-local path is not allowed: {relative}")
            : Path.Combine(root, relative);

    /// <summary>The full paths of both, refusing a candidate outside the root. Looks at the names only, not at the disk.</summary>
    internal static (string Root, string Candidate) Locate(string root, string candidate)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(candidate))
            throw new InvalidDataException("Root and candidate paths are required.");

        string canonicalRoot, canonical;
        try
        {
            canonicalRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            canonical = Path.GetFullPath(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            // A path with a NUL or an illegal character is no file of the mod's, whatever it is named.
            throw new InvalidDataException($"Not a valid path: {candidate}", ex);
        }
        var prefix = canonicalRoot + Path.DirectorySeparatorChar;
        if (!canonical.Equals(canonicalRoot, StringComparison.OrdinalIgnoreCase) &&
            !canonical.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Path escapes the authorized root: {candidate}");
        return (canonicalRoot, canonical);
    }

    /// <summary><paramref name="path"/> in full, without a separator at its end.</summary>
    public static string FullPath(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');

    /// <summary>Whether two paths name the same file or folder; false when either is missing.</summary>
    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            return string.Equals(FullPath(a), FullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Whether <paramref name="directory"/> lies directly in <paramref name="root"/>, as every mod of Penumbra's does in its
    /// mod folder. Penumbra finds a mod by its folder's name alone, so naming one that lies elsewhere means another mod.
    /// Both are followed through junctions: a folder opened through another path to it is still that folder.
    /// </summary>
    public static bool IsDirectChild(string? root, string directory)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(directory)) return false;
        try
        {
            return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))) is { } parent &&
                   string.Equals(Resolved(parent), Resolved(root), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary><paramref name="path"/> with every junction and symbolic link on the way resolved.</summary>
    public static string Resolved(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        for (var depth = 0; depth < 16; depth++)
        {
            string? resolved = null;
            for (var current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                var info = new DirectoryInfo(current);
                if (!info.Exists || info.LinkTarget == null) continue;
                if (info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                    resolved = Path.Join(target.FullName, Path.GetRelativePath(current, full));
                break;
            }
            if (resolved == null) return full;
            full = Path.GetFullPath(resolved).TrimEnd('\\', '/');
        }
        return full;
    }

    public static void ValidateNoCaseCollisions(IEnumerable<string> paths)
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Select(Path.GetFullPath))
        {
            if (seen.TryGetValue(path, out var prior) && !string.Equals(prior, path, StringComparison.Ordinal))
                throw new IOException($"Case-insensitive destination collision: '{prior}' and '{path}'.");
            seen[path] = path;
        }
    }

    private static void RejectReparsePoints(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        var current = root;
        RejectLink(current);
        foreach (var segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
                throw new InvalidDataException($"Path traversal is not allowed: {candidate}");
            current = Path.Combine(current, segment);
            RejectLink(current);
        }
    }

    /// <summary>Refuses a file or folder that is a link to somewhere else; one that does not exist is none.</summary>
    internal static void RejectLink(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Reparse points are not allowed in mod paths: {path}");
    }
}
