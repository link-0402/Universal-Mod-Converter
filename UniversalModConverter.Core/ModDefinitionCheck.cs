namespace UniversalModConverter.Core;

/// <summary>The last look at a staged mod before it is published.</summary>
public static class ModDefinitionCheck
{
    /// <summary>
    /// A published mod must load: readable definition files, a non-empty name, and redirects that stay in its folder. One that
    /// left the folder of the mod it was made from (<paramref name="source"/>, null when it is not made from one) may still do so.
    /// </summary>
    public static void Validate(string directory, string? source = null)
    {
        var mod = PenumbraMod.Load(directory);
        if (string.IsNullOrWhiteSpace(mod.Name))
            throw new InvalidDataException("The mod definition has no name; Penumbra would reject it.");
        var folder = new ModFolder(directory);
        HashSet<string>? known = null;
        foreach (var container in mod.Containers)
        foreach (var (_, local) in container.FileEntries())
            try { _ = folder.Resolve(GamePath.ToLocal(local)); }
            catch (InvalidDataException) when (source != null && (known ??= Locals(source)).Contains(GamePath.NormalizeLocal(local)))
            {
                // Nothing the conversion did: the mod's own redirect, as useless as it was.
            }
    }

    private static HashSet<string> Locals(string directory)
        => PenumbraMod.Load(directory).Containers.SelectMany(c => c.FileEntries()).Select(e => GamePath.NormalizeLocal(e.Local))
            .ToHashSet(StringComparer.Ordinal);
}
