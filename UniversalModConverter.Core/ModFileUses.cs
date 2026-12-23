namespace UniversalModConverter.Core;

/// <summary>
/// Which containers of a mod load each of its files, and which redirect each game path. A
/// conversion changes files, but a file can be loaded at paths the conversion has nothing to do
/// with, and a path can be redirected by an option that is off.
/// </summary>
public sealed class ModFileUses
{
    private readonly Dictionary<string, List<(ModContainer Container, string Key)>> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ModContainer>> _paths = new(StringComparer.Ordinal);

    public ModFileUses(PenumbraMod mod, ModFolder folder)
    {
        foreach (var container in mod.Containers)
        {
            foreach (var (key, local) in container.FileEntries())
            {
                Add(_paths, GamePath.Normalize(key), container);
                try { Add(_files, folder.Resolve(GamePath.ToLocal(local)), (container, key)); }
                catch (InvalidDataException) { /* a path outside the mod folder is no file of the mod's */ }
            }
            foreach (var (key, _) in container.SwapEntries()) Add(_paths, GamePath.Normalize(key), container);
        }

        static void Add<T>(Dictionary<string, List<T>> map, string key, T value)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(value);
        }
    }

    /// <summary>The containers loading <paramref name="file"/> (a full path) at a game path <paramref name="which"/> accepts.</summary>
    public IReadOnlyList<ModContainer> Loading(string file, Func<string, bool> which)
        => _files.TryGetValue(Path.GetFullPath(file), out var uses)
            ? uses.Where(u => which(u.Key)).Select(u => u.Container).Distinct().ToList()
            : [];

    /// <summary>The containers redirecting a game path, to a file or a swap.</summary>
    public IReadOnlyList<ModContainer> Supplying(string gamePath)
        => _paths.TryGetValue(GamePath.Normalize(gamePath), out var containers) ? containers : [];

    /// <summary>Whether a game path is redirected whenever <paramref name="container"/> applies: by Default, or by the container itself.</summary>
    public bool Covers(string gamePath, ModContainer container)
        => Supplying(gamePath).Any(c => c.Address.IsDefault || c.Address == container.Address);

    /// <summary>
    /// Whether the mod redirects a game path, but not always when one of <paramref name="needing"/>
    /// applies: with the options that do switched off, the game's own file loads.
    /// </summary>
    public bool OnlySometimes(string gamePath, IEnumerable<ModContainer> needing)
        => Supplying(gamePath).Count > 0 && needing.Any(c => !Covers(gamePath, c));

    /// <summary>Whether every option of a single-select group redirects a game path: one of them is always chosen.</summary>
    public bool InEveryChoice(string gamePath) => InEveryChoice(Supplying(gamePath));

    /// <summary>Whether every option of a single-select group is among <paramref name="holders"/>, so that one of them is always chosen.</summary>
    public static bool InEveryChoice(IEnumerable<ModContainer> holders)
        => holders.Where(c => c.Group is { IsSingle: true })
            .GroupBy(c => c.Group!)
            .Any(g => g.Select(c => c.Address.Index).Distinct().Count() == g.Key.Containers.Count);
}
