namespace UniversalModConverter.Core;

/// <summary>
/// The files of one mod folder, by the mod-relative names its redirects use. It answers what
/// <see cref="PathSafety.ResolveRelative"/> answers, but looks at every folder and every file once: a
/// large mod names tens of thousands of files, and checking each folder on the way to each of them
/// again took most of the time a plan needed. What it saw is remembered, so an instance serves one
/// plan or one scan, and a path about to be written is checked with <see cref="PathSafety"/> itself.
/// </summary>
public sealed class ModFolder(string root)
{
    /// <summary>By the name as it is written: the full path keeps the spelling the mod uses, and the plan shows it.</summary>
    private readonly Dictionary<string, (string Full, string? Refusal)> _resolved = new(StringComparer.Ordinal);
    private readonly HashSet<string> _checkedFolders = new(StringComparer.OrdinalIgnoreCase);

    public string Root { get; } = root;

    /// <summary>The full path of <paramref name="relative"/>; refuses what <see cref="PathSafety.ResolveRelative"/> refuses, in the same words.</summary>
    public string Resolve(string relative)
    {
        if (_resolved.TryGetValue(relative, out var known))
            return known.Refusal == null ? known.Full : throw new InvalidDataException(known.Refusal);
        try
        {
            var (folder, full) = PathSafety.Locate(Root, PathSafety.Combine(Root, relative));
            CheckFolder(folder, Path.GetDirectoryName(full));
            PathSafety.RejectLink(full);
            _resolved[relative] = (full, null);
            return full;
        }
        catch (InvalidDataException ex)
        {
            _resolved[relative] = (string.Empty, ex.Message);
            throw;
        }
    }

    /// <summary>Checks the folders from the mod's own down to <paramref name="current"/>, as far as they are new.</summary>
    private void CheckFolder(string folder, string? current)
    {
        // The folder itself has its parent as "current", and nothing above the mod folder is the mod's.
        if (current == null || current.Length < folder.Length) current = folder;
        if (_checkedFolders.Contains(current)) return;
        if (current.Length > folder.Length)
        {
            CheckFolder(folder, Path.GetDirectoryName(current));
            PathSafety.RejectLink(current);
        }
        _checkedFolders.Add(current);
    }
}
