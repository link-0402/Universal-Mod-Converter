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

    /// <summary>The mod file at <paramref name="fullPath"/>, which was resolved inside the mod folder; null and a finding when it does not exist.</summary>
    public byte[]? Local(string fullPath)
    {
        if (_local.TryGetValue(fullPath, out var cached)) return cached;
        byte[]? bytes = null;
        if (File.Exists(fullPath))
        {
            bytes = File.ReadAllBytes(fullPath);
            plan.InputFiles.Add(fullPath);
        }
        else
            plan.Report("missing_local_file",
                $"{Path.GetRelativePath(root, fullPath)} is referenced by the mod but does not exist.", missingBlocks);
        return _local[fullPath] = bytes;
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
