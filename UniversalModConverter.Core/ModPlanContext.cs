using System.Security.Cryptography;

namespace UniversalModConverter.Core;

/// <summary>
/// The one mod snapshot, one result definition and one file-name allocator that a planning
/// run shares.
/// <para>
/// A single conversion owns all three outright, which is what the planners assumed. Queuing
/// several conversions into one run does not change what any of them reads — every entry
/// still plans against <see cref="Source"/>, the untouched original — but they must all write
/// into the same <see cref="Result"/> and draw local file names from the same allocator, or
/// the last entry silently overwrites the others.
/// </para>
/// </summary>
public sealed class ModPlanContext
{
    private readonly Dictionary<string, Action<PenumbraMod>> _finalizers = new(StringComparer.Ordinal);
    private readonly List<string> _finalizerOrder = [];
    private readonly Dictionary<string, string> _copies = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Group, string GamePath)> _keptGroups = [];
    private bool _finalized;

    /// <param name="shared">
    /// True when several conversions write into this context. The allocator then never hands a
    /// name back, so one entry cannot reserve a file another entry is about to move away.
    /// </param>
    public ModPlanContext(string modDirectory, ConversionOutputMode mode, bool shared = false)
    {
        ModDirectory = Path.GetFullPath(modDirectory);
        Folder = new ModFolder(ModDirectory);
        Mode = mode;
        Source = PenumbraMod.Load(ModDirectory);
        Result = mode.IsNewMod() ? Source.CloneStructure() : Source.Clone();
        Locals = new LocalAllocator(mode.IsNewMod() ? null : ModDirectory, reuseReleased: !shared);
        foreach (var file in PenumbraMod.DefinitionFiles(ModDirectory).Where(File.Exists))
            InputFiles.Add(Path.GetFullPath(file));
    }

    public string ModDirectory { get; }

    /// <summary>The mod's files as every entry of the run finds them.</summary>
    internal ModFolder Folder { get; }

    public ConversionOutputMode Mode { get; }

    /// <summary>The mod as it is on disk. Every entry reads from this and none may change it.</summary>
    public PenumbraMod Source { get; }

    /// <summary>The definition being built. Entries write into this one, in order.</summary>
    public PenumbraMod Result { get; }

    /// <summary>Absolute paths of every source file the run was derived from.</summary>
    public HashSet<string> InputFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal LocalAllocator Locals { get; }

    /// <summary>
    /// Where the result already holds an unchanged copy of the mod file at
    /// <paramref name="fullPath"/>, made by an earlier conversion of the run, or null. Two
    /// conversions that both need a file outside either item (a shared texture, say) share one
    /// copy; a second copy under another name would map one game path to two files. A copy
    /// whose conversion was rolled back is no longer referenced by the result and does not count.
    /// </summary>
    internal string? UnchangedCopy(string fullPath) => CopyOf(fullPath, null);

    /// <summary>Records that <paramref name="local"/> is an unchanged copy of <paramref name="fullPath"/>.</summary>
    internal void NoteUnchangedCopy(string fullPath, string local) => NoteCopy(fullPath, null, local);

    /// <summary>
    /// Like <see cref="UnchangedCopy"/>, for a copy of the mod file at <paramref name="fullPath"/>
    /// holding <paramref name="content"/> (null: the file's own bytes). Slots of one set going to
    /// one target set rewrite a material they share into the same bytes under the same game path,
    /// so they share the one copy as well.
    /// </summary>
    internal string? CopyOf(string fullPath, byte[]? content)
    {
        if (!_copies.TryGetValue(CopyKey(fullPath, content), out var local)) return null;
        var normalized = GamePath.NormalizeLocal(local);
        return Result.Containers.Any(c => c.FileEntries().Any(e => GamePath.NormalizeLocal(e.Local) == normalized))
            ? local
            : null;
    }

    /// <summary>Records that <paramref name="local"/> is a copy of <paramref name="fullPath"/> holding <paramref name="content"/>.</summary>
    internal void NoteCopy(string fullPath, byte[]? content, string local) => _copies[CopyKey(fullPath, content)] = local;

    private static string CopyKey(string fullPath, byte[]? content)
        => (content == null ? string.Empty : Convert.ToHexString(SHA256.HashData(content))) + "|" + fullPath;

    /// <summary>
    /// Records that a new mod keeps the group <paramref name="group"/> (as <see cref="PenumbraMod.Serialize"/>
    /// writes it) unchanged for as long as the result redirects <paramref name="gamePath"/>. A race
    /// conversion keeps the item, and with it the IMC groups that switch its parts, which pruning
    /// would otherwise take for groups about an item the new mod does not carry. A conversion that
    /// was rolled back took its redirect with it, so it keeps nothing.
    /// </summary>
    internal void KeepGroup(string group, string gamePath) => _keptGroups.Add((group, gamePath));

    /// <summary>The groups <see cref="KeepGroup"/> keeps in the result as it is now, serialized.</summary>
    internal IReadOnlySet<string> KeptGroups()
        => _keptGroups.Where(k => Result.Containers.Any(c => c.FileEntries().Any(e => GamePath.Normalize(e.Key) == k.GamePath)))
            .Select(k => k.Group).ToHashSet(StringComparer.Ordinal);

    /// <summary>The gear conversions of the run that move their source's paths away, rolled back ones included.</summary>
    internal List<MovedGear> MovedGear { get; } = [];

    /// <summary>The options of a new mod to rename once every conversion of the run has planned, by the swaps that name them.</summary>
    internal List<OptionRename> OptionRenames { get; } = [];

    /// <summary>
    /// Registers work that finishes the whole mod rather than one entry — pruning empty groups,
    /// stamping a new identifier, deleting orphaned files. Running these per entry would undo
    /// the next entry's work, so they run once, after every entry has planned.
    /// </summary>
    internal void AddFinalizerOnce(string key, Action<PenumbraMod> finalize)
    {
        if (_finalizers.TryAdd(key, finalize)) _finalizerOrder.Add(key);
    }

    /// <summary>Registers work one conversion of the run needs done at the end, whatever the others register.</summary>
    internal void AddFinalizer(Action<PenumbraMod> finalize) => AddFinalizerOnce($"#{_finalizerOrder.Count}", finalize);

    /// <summary>Runs the registered finalizers, once. Safe to call again.</summary>
    public void RunFinalizers()
    {
        if (_finalized) return;
        _finalized = true;
        foreach (var key in _finalizerOrder) _finalizers[key](Result);
    }
}

/// <summary>What one in-place gear conversion of a run moves: its source's root and slot suffix, and the target of each source path.</summary>
internal sealed record MovedGear(string Root, string Slot, IReadOnlyDictionary<string, string> Map, GearConversionPlan Plan);
