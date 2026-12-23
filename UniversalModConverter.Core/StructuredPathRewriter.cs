namespace UniversalModConverter.Core;

/// <summary>Dispatches path edits through a parser for formats whose string tables can move.</summary>
public static class StructuredPathRewriter
{
    private static readonly HashSet<string> Extensions =
        new([".mdl", ".mtrl", ".avfx", ".atex", ".sklb", ".pap", ".tmb"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether files of this one's type can name other files, which is worth reading them for.</summary>
    public static bool HoldsPaths(string filePath) => Extensions.Contains(Path.GetExtension(filePath));

    /// <summary>
    /// The paths in a file, as <see cref="Rewrite"/> takes them. A model gives what its material
    /// list names (not every string it holds, bone and attribute names among them) and a material
    /// its textures; both may hold characters a path found by its bytes ends at. A file that
    /// cannot be parsed gives the paths its bytes hold.
    /// </summary>
    public static IReadOnlyList<string> Read(string filePath, byte[] input)
    {
        var extension = Path.GetExtension(filePath);
        try
        {
            if (extension.Equals(".mdl", StringComparison.OrdinalIgnoreCase))
                return ResourceReferences.ReadMdlMaterials(input);
            if (extension.Equals(".mtrl", StringComparison.OrdinalIgnoreCase))
                return MtrlFile.ReadTexturePaths(input).Distinct(StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { }
        return BinaryPathRewriter.ExtractPaths(input);
    }

    public static byte[] Rewrite(string filePath, byte[] input,
        IReadOnlyDictionary<string, string> replacements)
    {
        var extension = Path.GetExtension(filePath);
        // Material renames work for MDL v5 and v6 without the geometry parser.
        if (extension.Equals(".mdl", StringComparison.OrdinalIgnoreCase))
            return ResourceReferences.RewriteMdlStrings(input, replacements);
        if (extension.Equals(".mtrl", StringComparison.OrdinalIgnoreCase))
            return MtrlFile.RewritePaths(input, replacements);
        return BinaryPathRewriter.Rewrite(input, replacements);
    }
}
