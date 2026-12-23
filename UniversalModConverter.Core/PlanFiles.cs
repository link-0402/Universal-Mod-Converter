namespace UniversalModConverter.Core;

/// <summary>
/// The files one conversion reads, each from disk or from the game once. The mod's own are noted as what
/// <paramref name="plan"/> was derived from.
/// </summary>
/// <param name="missingBlocks">Whether a mod file that is not there keeps the plan from being written, or is only reported.</param>
internal sealed class PlanFiles(string root, IGameFileProvider game, ModFilePlan plan, bool missingBlocks)
{
    private readonly Dictionary<string, byte[]?> _local = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]?> _game = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>> _references = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The mod file at <paramref name="fullPath"/>, which was resolved inside the mod folder; null and a finding when it does not exist.</summary>
    public byte[]? Local(string fullPath)
    {
        if (_local.TryGetValue(fullPath, out var cached)) return cached;
        return _local[fullPath] = Read(fullPath);
    }

    /// <summary>
    /// What the mod file at <paramref name="fullPath"/> references, loaded at <paramref name="gamePath"/>. Only the names are
    /// kept: what a large mod's files hold together can be over a gigabyte.
    /// </summary>
    public IReadOnlyList<string> References(string fullPath, string gamePath)
    {
        var key = $"{fullPath}|{Path.GetExtension(gamePath)}";
        if (_references.TryGetValue(key, out var known)) return known;
        return _references[key] = ReferencesIn(_local.TryGetValue(fullPath, out var cached) ? cached : Read(fullPath), gamePath);
    }

    /// <summary>What a file loaded at <paramref name="gamePath"/> references; nothing we can know of when it is missing or unreadable.</summary>
    public static IReadOnlyList<string> ReferencesIn(byte[]? bytes, string gamePath)
    {
        if (bytes == null) return [];
        try { return ResourceReferences.Read(gamePath, bytes); }
        catch (Exception) { return []; }
    }

    private byte[]? Read(string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            plan.Report("missing_local_file",
                $"{Path.GetRelativePath(root, fullPath)} is referenced by the mod but does not exist.", missingBlocks);
            return null;
        }
        var bytes = File.ReadAllBytes(fullPath);
        plan.InputFiles.Add(fullPath);
        return bytes;
    }

    /// <summary>The game's file at <paramref name="path"/>, or null when it has none that can be read.</summary>
    public byte[]? Game(string path)
    {
        path = GamePath.Normalize(path);
        if (_game.TryGetValue(path, out var cached)) return cached;
        byte[]? bytes;
        try { bytes = game.ReadFile(path); }
        catch (Exception) { bytes = null; }
        return _game[path] = bytes;
    }
}
