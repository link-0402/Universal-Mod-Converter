using System.Collections.Immutable;

namespace UniversalModConverter.Core;

/// <summary>One part of a mesh group (an MDL submesh).</summary>
public sealed record MdlMeshPart(int Index, int Triangles, ImmutableArray<string> Attributes);

/// <summary>One mesh of a model's highest-detail LOD, as TexTools calls it: a mesh group.</summary>
public sealed record MdlMeshGroup(int Index, string Material, int Triangles, int Vertices, int Parts,
    ImmutableArray<string> Attributes, bool IsSkin, ImmutableArray<MdlMeshPart> PartList);

/// <summary>A part of a mesh group, by group and part index within LOD 0.</summary>
public readonly record struct MeshPartRef(int Group, int Part);

/// <summary>The mesh groups and single parts a user chose to drop from one output model.</summary>
/// <param name="ExpectedGroupCount">Mesh-group count seen at preview; guards against a changed file.</param>
/// <param name="Parts">Parts removed from groups that stay; a group losing every part is in <paramref name="Groups"/>.</param>
public sealed record MeshRemoval(ImmutableArray<int> Groups, int ExpectedGroupCount, ImmutableArray<MeshPartRef> Parts = default)
{
    public ImmutableArray<MeshPartRef> PartsOrEmpty => Parts.IsDefault ? [] : Parts;
}

public static class MdlMeshGroups
{
    /// <summary>Lists the LOD 0 meshes of an MDL v6 file.</summary>
    public static IReadOnlyList<MdlMeshGroup> Describe(byte[] data)
    {
        var model = MdlFile.Read(data);
        var lod = model.Lods[0];
        var groups = new List<MdlMeshGroup>(lod.MeshCount);
        for (var g = 0; g < lod.MeshCount; g++)
        {
            var mesh = model.Meshes[lod.MeshIndex + g];
            var material = mesh.MaterialIndex < model.Materials.Length ? model.Materials[mesh.MaterialIndex] : "?";
            var mask = 0u;
            var parts = ImmutableArray.CreateBuilder<MdlMeshPart>();
            for (var s = mesh.SubmeshIndex; s < mesh.SubmeshIndex + mesh.SubmeshCount && s < model.Submeshes.Length; s++)
            {
                var submesh = model.Submeshes[s];
                mask |= submesh.AttributeMask;
                parts.Add(new MdlMeshPart(s - mesh.SubmeshIndex, (int)(submesh.IndexCount / 3), Names(submesh.AttributeMask)));
            }
            groups.Add(new MdlMeshGroup(g, material, (int)(mesh.IndexCount / 3), mesh.VertexCount,
                parts.Count, Names(mask), ResourceReferences.IsSkinMaterial(material), parts.ToImmutable()));
        }
        return groups;

        ImmutableArray<string> Names(uint mask)
            => Enumerable.Range(0, Math.Min(32, model.Attributes.Length))
                .Where(bit => (mask & (1u << bit)) != 0)
                .Select(bit => model.Attributes[bit])
                .ToImmutableArray();
    }

    /// <summary>The mesh groups of the model <paramref name="read"/> returns, or none and why they cannot be edited.</summary>
    public static (IReadOnlyList<MdlMeshGroup> Groups, string? Error) TryDescribe(Func<byte[]> read)
    {
        try
        {
            return (Describe(read()), null);
        }
        catch (UnsupportedMdlVersionException ex) when (ex.Version == MdlFile.Version5)
        {
            return ([], "MDL version 5 models cannot be edited. Re-export the model with a current tool.");
        }
        catch (Exception ex)
        {
            return ([], $"The model cannot be read: {ex.Message}");
        }
    }

    /// <summary>
    /// The model with the removed mesh groups and parts hidden in place rather than taken out,
    /// so nothing is renumbered: used to show the user their choices on a character wearing the
    /// source item. Lower LODs hide the matching mesh or part, as <see cref="Remove"/> does.
    /// </summary>
    public static byte[] Hide(byte[] data, MeshRemoval removal)
    {
        var (model, submeshes) = Open(data, removal);
        foreach (var group in removal.Groups)
            foreach (var mesh in MatchingMeshes(model, group))
            {
                // A mesh without parts is drawn as a whole.
                if (model.Meshes[mesh].SubmeshCount == 0) model.HideMesh(mesh);
                for (var p = 0; p < model.Meshes[mesh].SubmeshCount; p++)
                    submeshes.Add(model.Meshes[mesh].SubmeshIndex + p);
            }
        model.RemoveSubmeshes(submeshes);
        return model.Write();
    }

    /// <summary>The model, if it still has the mesh groups that were previewed, and the submeshes of the single parts to drop from it.</summary>
    private static (MdlFile Model, HashSet<int> Parts) Open(byte[] data, MeshRemoval removal)
    {
        var model = MdlFile.Read(data);
        if (model.Lods[0].MeshCount != removal.ExpectedGroupCount)
            throw new InvalidDataException(
                $"The model has {model.Lods[0].MeshCount} mesh group(s), but {removal.ExpectedGroupCount} were previewed.");
        return (model, PartSubmeshes(model, removal.PartsOrEmpty.Where(p => !removal.Groups.Contains(p.Group))));
    }

    /// <summary>The LOD 0 mesh of <paramref name="group"/> and the mesh at its place in lower LODs with the same material.</summary>
    private static List<int> MatchingMeshes(MdlFile model, int group)
    {
        var lod0 = model.Lods[0];
        if ((uint)group >= lod0.MeshCount) throw new InvalidDataException($"Mesh group {group} does not exist in the model.");
        var material = model.Meshes[lod0.MeshIndex + group].MaterialIndex;
        var result = new List<int> { lod0.MeshIndex + group };
        for (var l = 1; l < model.Header.LodCount; l++)
        {
            var lod = model.Lods[l];
            if (group < lod.MeshCount && model.Meshes[lod.MeshIndex + group].MaterialIndex == material)
                result.Add(lod.MeshIndex + group);
        }
        return result;
    }

    /// <summary>Absolute submesh indices of single parts, in LOD 0 and in matching lower-LOD meshes with as many parts.</summary>
    private static HashSet<int> PartSubmeshes(MdlFile model, IEnumerable<MeshPartRef> parts)
    {
        var lod0 = model.Lods[0];
        var submeshes = new HashSet<int>();
        foreach (var (group, part) in parts)
        {
            if ((uint)group >= lod0.MeshCount)
                throw new InvalidDataException($"Mesh group {group} does not exist in the model.");
            var mesh = model.Meshes[lod0.MeshIndex + group];
            if ((uint)part >= mesh.SubmeshCount)
                throw new InvalidDataException($"Mesh group {group} has no part {part}.");
            foreach (var index in MatchingMeshes(model, group))
                if (model.Meshes[index].SubmeshCount == mesh.SubmeshCount)
                    submeshes.Add(model.Meshes[index].SubmeshIndex + part);
        }
        return submeshes;
    }

    /// <summary>
    /// Removes LOD 0 mesh groups (and the matching mesh of lower LODs, when one exists at the
    /// same position with the same material) and returns the rebuilt file.
    /// </summary>
    public static byte[] Remove(byte[] data, MeshRemoval removal)
    {
        var (model, parts) = Open(data, removal);
        // Single parts first: they are hidden in place, before any mesh is renumbered.
        model.RemoveSubmeshes(parts);

        var absolute = removal.Groups.SelectMany(group => MatchingMeshes(model, group)).ToHashSet();
        model.RemoveMeshes(absolute);
        // A removed part's material would still be loaded, and for a skin part moved to an
        // accessory it cannot be found at all, which keeps the whole model from showing.
        model.RemoveUnusedMaterials();
        // The metadata is written afresh anyway, so names another tool left unreferenced go too.
        if (absolute.Count > 0) model.RemoveUnreferencedStrings();
        return model.Write();
    }
}
