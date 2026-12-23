using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;

namespace UniversalModConverter.Core;

public sealed partial class MdlFile
{
    /// <summary>Applies path edits; any change makes the next write rebuild the metadata (see <see cref="SetString"/>).</summary>
    public void ReplacePaths(IReadOnlyDictionary<string, string> replacements)
    {
        foreach (var (source, target) in replacements)
        {
            var found = false;
            for (var i = 0; i < Strings.Length; i++)
                if (string.Equals(Strings[i], source, StringComparison.Ordinal))
                {
                    SetString(i, target);
                    found = true;
                }
            if (!found) throw new InvalidDataException($"Planned MDL path was not found in the string table: {source}");
        }
    }

    /// <summary>Replaces one string-table entry; the next write rebuilds the metadata in its canonical layout.</summary>
    public void SetString(int index, string value)
    {
        if ((uint)index >= (uint)Strings.Length) throw new ArgumentOutOfRangeException(nameof(index));
        ArgumentNullException.ThrowIfNull(value);
        if (value.IndexOf('\0') >= 0) throw new ArgumentException("MDL strings cannot contain NUL bytes.", nameof(value));
        var oldValue = Strings[index];
        if (oldValue == value) return;
        var strings = Strings.ToArray();
        strings[index] = value;
        Strings = strings.ToImmutableArray();
        Attributes = Attributes.Select(v => v == oldValue ? value : v).ToImmutableArray();
        Materials = Materials.Select(v => v == oldValue ? value : v).ToImmutableArray();
        Bones = Bones.Select(v => v == oldValue ? value : v).ToImmutableArray();
        Shapes = Shapes.Select(s => s.Name == oldValue ? s with { Name = value } : s).ToImmutableArray();
        RequiresRebuild = true;
    }

    /// <summary>
    /// Removes meshes (by absolute mesh-table index) from the model. Only metadata changes:
    /// the vertex and index data of removed meshes stays in the buffers, unreferenced, so no
    /// buffer offset moves. Submeshes, vertex declarations, LOD mesh ranges and shape meshes
    /// of the removed meshes are dropped and every remaining index is renumbered.
    /// </summary>
    public void RemoveMeshes(IReadOnlyCollection<int> meshIndices)
    {
        var remove = meshIndices.ToHashSet();
        if (remove.Count == 0) return;
        if (remove.Any(i => (uint)i >= (uint)Meshes.Length))
            throw new ArgumentOutOfRangeException(nameof(meshIndices), "A mesh index is outside the mesh table.");
        if (Header.EdgeGeometryEnabled || Lods.Any(l => l.EdgeGeometrySize != 0))
            throw new InvalidDataException("Meshes cannot be removed from MDL files with edge geometry.");
        if (ExtraLods.Any(e => e.Values.Any(v => v != 0)))
            throw new InvalidDataException("Meshes cannot be removed from MDL files with extra LOD mesh ranges.");
        var lod0 = Lods[0];
        if (Enumerable.Range(lod0.MeshIndex, lod0.MeshCount).All(remove.Contains))
            throw new InvalidDataException("At least one mesh of the model must remain.");
        var faceData = FaceData.IsEmpty ? FaceData : FaceDataWithout(remove);

        int KeptBefore(int index) => index - remove.Count(r => r < index);
        (ushort Start, ushort Count) Remap(ushort start, ushort count)
            => (checked((ushort)KeptBefore(start)),
                checked((ushort)Enumerable.Range(start, count).Count(i => !remove.Contains(i))));

        // Shape meshes are tied to a mesh by its first index within the same LOD.
        var removedStarts = new HashSet<uint>[Lods.Length];
        for (var l = 0; l < Lods.Length; l++)
        {
            var lod = Lods[l];
            // An empty mesh has the start index of the next real one; the real one owns the shapes there,
            // so removing only the empty one must not take the real mesh's shapes with it.
            removedStarts[l] = Enumerable.Range(lod.MeshIndex, lod.MeshCount)
                .Where(i => i < Meshes.Length)
                .GroupBy(i => Meshes[i].StartIndex)
                .Where(group => remove.Contains(group.OrderByDescending(i => Meshes[i].IndexCount > 0).First()))
                .Select(group => group.Key)
                .ToHashSet();
        }
        var droppedShapeMeshes = new HashSet<int>();
        foreach (var shape in Shapes)
            for (var l = 0; l < Math.Min(3, Lods.Length); l++)
                for (var s = shape.MeshStarts[l]; s < shape.MeshStarts[l] + shape.MeshCounts[l]; s++)
                {
                    if (s >= ShapeMeshes.Length) throw new InvalidDataException("MDL shape references a missing shape mesh.");
                    if (removedStarts[l].Contains(ShapeMeshes[s].MeshIndexOffset)) droppedShapeMeshes.Add(s);
                }

        var meshes = ImmutableArray.CreateBuilder<MdlMesh>();
        var declarations = ImmutableArray.CreateBuilder<MdlVertexDeclaration>();
        var submeshes = ImmutableArray.CreateBuilder<MdlSubmesh>();
        for (var i = 0; i < Meshes.Length; i++)
        {
            if (remove.Contains(i)) continue;
            var mesh = Meshes[i];
            if (mesh.SubmeshIndex + mesh.SubmeshCount > Submeshes.Length)
                throw new InvalidDataException($"MDL mesh {i} references submeshes outside the submesh table.");
            meshes.Add(mesh with { SubmeshIndex = checked((ushort)submeshes.Count) });
            declarations.Add(VertexDeclarations[i]);
            for (var s = 0; s < mesh.SubmeshCount; s++) submeshes.Add(Submeshes[mesh.SubmeshIndex + s]);
        }

        Lods = Lods.Select(lod =>
        {
            var main = Remap(lod.MeshIndex, lod.MeshCount);
            var water = Remap(lod.WaterMeshIndex, lod.WaterMeshCount);
            var shadow = Remap(lod.ShadowMeshIndex, lod.ShadowMeshCount);
            var fog = Remap(lod.VerticalFogMeshIndex, lod.VerticalFogMeshCount);
            return lod with
            {
                MeshIndex = main.Start, MeshCount = main.Count,
                WaterMeshIndex = water.Start, WaterMeshCount = water.Count,
                ShadowMeshIndex = shadow.Start, ShadowMeshCount = shadow.Count,
                VerticalFogMeshIndex = fog.Start, VerticalFogMeshCount = fog.Count,
            };
        }).ToImmutableArray();

        int ShapeKeptBefore(int index) => index - droppedShapeMeshes.Count(d => d < index);
        Shapes = Shapes.Select(shape =>
        {
            var starts = new ushort[3];
            var counts = new ushort[3];
            for (var l = 0; l < 3; l++)
            {
                starts[l] = checked((ushort)ShapeKeptBefore(shape.MeshStarts[l]));
                counts[l] = checked((ushort)Enumerable.Range(shape.MeshStarts[l], shape.MeshCounts[l])
                    .Count(s => !droppedShapeMeshes.Contains(s)));
            }
            return shape with { MeshStarts = starts.ToImmutableArray(), MeshCounts = counts.ToImmutableArray() };
        }).ToImmutableArray();
        // Values of dropped shape meshes stay in the value table, unreferenced.
        ShapeMeshes = ShapeMeshes.Where((_, i) => !droppedShapeMeshes.Contains(i)).ToImmutableArray();

        Meshes = meshes.ToImmutable();
        VertexDeclarations = declarations.ToImmutable();
        Submeshes = submeshes.ToImmutable();
        FaceData = faceData;
        RequiresRebuild = true;
    }

    /// <summary>
    /// The face data without the entries of the removed meshes. There is one entry for every vertex of every
    /// LOD, and the first ones belong to the vertices of LOD 0 in order. Which of the rest belongs to which
    /// vertex is not known, so a lower LOD's mesh cannot be taken out of a model with face data.
    /// </summary>
    private ImmutableArray<MdlFaceData> FaceDataWithout(HashSet<int> remove)
    {
        var lods = Lods.Take(Header.LodCount).Select(l => Enumerable.Range(l.MeshIndex, l.MeshCount).ToList()).ToList();
        if (lods.Sum(l => l.Sum(m => (long)Meshes[m].VertexCount)) != FaceData.Length)
            throw new InvalidDataException("The model's face data does not match its vertices, so its mesh groups cannot be removed.");
        if (lods.Skip(1).Any(l => l.Any(m => remove.Contains(m) && Meshes[m].VertexCount > 0)))
            throw new InvalidDataException("The model has face data for its lower levels of detail, which cannot be matched to " +
                                           "their meshes, so its mesh groups cannot be removed. Single parts can.");

        var kept = ImmutableArray.CreateBuilder<MdlFaceData>(FaceData.Length);
        var start = 0;
        foreach (var mesh in lods[0])
        {
            if (!remove.Contains(mesh)) kept.AddRange(FaceData.AsSpan(start, Meshes[mesh].VertexCount));
            start += Meshes[mesh].VertexCount;
        }
        kept.AddRange(FaceData.AsSpan(start, FaceData.Length - start));
        return kept.ToImmutable();
    }

    /// <summary>
    /// Drops materials no mesh uses and renumbers the rest. The game loads every material a
    /// model lists before it draws the model, used or not, so one that cannot be found — a
    /// skin material left behind by a removed skin part, say — keeps the whole model from
    /// showing. Returns the names that were dropped.
    /// </summary>
    public IReadOnlyList<string> RemoveUnusedMaterials()
    {
        var used = Meshes.Select(m => (int)m.MaterialIndex).Where(i => i < Materials.Length).ToHashSet();
        // Crest and background materials are named by the header rather than by a mesh.
        foreach (var index in new int[] { ModelHeader.BackgroundMaterialIndex, ModelHeader.CrestMaterialIndex })
            if (index != 0 && index < Materials.Length) used.Add(index);
        if (used.Count == Materials.Length) return [];

        var map = new int[Materials.Length];
        var kept = ImmutableArray.CreateBuilder<string>();
        var removed = new List<string>();
        for (var i = 0; i < Materials.Length; i++)
        {
            if (used.Contains(i))
            {
                map[i] = kept.Count;
                kept.Add(Materials[i]);
            }
            else removed.Add(Materials[i]);
        }

        ushort Remap(ushort index) => index < map.Length && used.Contains(index) ? checked((ushort)map[index]) : (ushort)0;
        Meshes = Meshes.Select(m => m with { MaterialIndex = Remap(m.MaterialIndex) }).ToImmutableArray();
        ModelHeader = ModelHeader with
        {
            BackgroundMaterialIndex = (byte)Remap(ModelHeader.BackgroundMaterialIndex),
            CrestMaterialIndex = (byte)Remap(ModelHeader.CrestMaterialIndex),
        };
        Materials = kept.ToImmutable();
        RequiresRebuild = true;
        RemoveUnreferencedStrings();
        return removed;
    }

    /// <summary>
    /// Drops string-table entries that no attribute, bone, material or shape names, such as a
    /// material <see cref="RemoveUnusedMaterials"/> took out, and repeats of a name. The game
    /// ignores them, but strict readers reject a table holding names the model does not list.
    /// The offset tables are written afresh from the names, so each still finds its string.
    /// </summary>
    public void RemoveUnreferencedStrings()
    {
        var referenced = Attributes.Concat(Bones).Concat(Materials).Concat(Shapes.Select(s => s.Name))
            .ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var kept = Strings.Where(s => referenced.Contains(s) && seen.Add(s)).ToImmutableArray();
        if (kept.Length == Strings.Length) return;
        Strings = kept;
        RequiresRebuild = true;
    }

    /// <summary>
    /// Renames attributes (part tags). A new name the model already has is not listed twice: the
    /// two are merged, every part tagged with either carries the one left, and the attributes
    /// after it move down a bit. Returns the new names such a merge produced.
    /// </summary>
    public IReadOnlyList<string> RenameAttributes(IReadOnlyDictionary<string, string> renames)
    {
        if (!Attributes.Any(a => renames.TryGetValue(a, out var to) && to != a)) return [];
        if (renames.Values.Any(v => v.IndexOf('\0') >= 0))
            throw new ArgumentException("MDL strings cannot contain NUL bytes.", nameof(renames));

        // Where each old attribute bit goes. Only a rename merges: two names the model already
        // listed twice are left as they were.
        var names = new List<string>();
        var renamedSlots = new HashSet<int>();
        var merged = new List<string>();
        var bits = new int[Attributes.Length];
        for (var i = 0; i < Attributes.Length; i++)
        {
            var renamed = renames.TryGetValue(Attributes[i], out var name) && name != Attributes[i];
            if (!renamed) name = Attributes[i];
            var at = names.IndexOf(name!);
            if (at >= 0 && (renamed || renamedSlots.Contains(at)))
            {
                bits[i] = at;
                if (!merged.Contains(name!)) merged.Add(name!);
                continue;
            }
            bits[i] = names.Count;
            if (renamed) renamedSlots.Add(names.Count);
            names.Add(name!);
        }

        // Merging only ever moves a bit down, so every bit stays inside the 32-bit mask. Bits past
        // the attribute list name nothing and are kept as they are.
        uint Remap(uint mask)
        {
            var result = 0u;
            for (var bit = 0; bit < 32; bit++)
                if ((mask & (1u << bit)) != 0) result |= 1u << (bit < bits.Length ? bits[bit] : bit);
            return result;
        }
        Submeshes = Submeshes.Select(s => s with { AttributeMask = Remap(s.AttributeMask) }).ToImmutableArray();

        // The string table: a renamed attribute's string takes the new name unless a bone, material
        // or shape still uses the old one, and a merged name is kept once.
        var others = Materials.Concat(Bones).Concat(Shapes.Select(s => s.Name)).ToHashSet(StringComparer.Ordinal);
        var newNames = renames.Values.ToHashSet(StringComparer.Ordinal);
        var strings = new List<string>(Strings.Length);
        foreach (var value in Strings)
        {
            var replaced = renames.TryGetValue(value, out var to) && Attributes.Contains(value) && !others.Contains(value)
                ? to : value;
            if (newNames.Contains(replaced) && strings.Contains(replaced)) continue;
            strings.Add(replaced);
        }
        foreach (var name in names)
            if (!strings.Contains(name)) strings.Add(name);

        Strings = strings.ToImmutableArray();
        Attributes = names.ToImmutableArray();
        RequiresRebuild = true;
        return merged;
    }

    /// <summary>
    /// Hides submeshes (by absolute submesh-table index) by turning their triangles into
    /// zero-area ones: every index of the submesh's range is set to its first index. Nothing
    /// moves and no table changes, so this is safe whether the game draws a mesh as a whole or
    /// submesh by submesh. A shape replaces index-buffer entries with vertices of its own, which
    /// could open a triangle up again whose every corner it replaces, so the shape values aimed
    /// at those entries are pointed at the same vertex.
    /// </summary>
    public void RemoveSubmeshes(IReadOnlyCollection<int> submeshIndices)
    {
        foreach (var index in submeshIndices)
        {
            if ((uint)index >= (uint)Submeshes.Length)
                throw new ArgumentOutOfRangeException(nameof(submeshIndices), "A submesh index is outside the submesh table.");
            var mesh = -1;
            for (var m = 0; m < Meshes.Length && mesh < 0; m++)
                if (index >= Meshes[m].SubmeshIndex && index < Meshes[m].SubmeshIndex + Meshes[m].SubmeshCount)
                    mesh = m;
            if (mesh < 0) throw new InvalidDataException($"MDL submesh {index} belongs to no mesh.");
            Collapse(mesh, Submeshes[index].IndexOffset, Submeshes[index].IndexCount);
        }
    }

    /// <summary>Hides a whole mesh (by absolute mesh-table index) the way <see cref="RemoveSubmeshes"/> hides a submesh; it may have none.</summary>
    public void HideMesh(int meshIndex)
    {
        if ((uint)meshIndex >= (uint)Meshes.Length)
            throw new ArgumentOutOfRangeException(nameof(meshIndex), "A mesh index is outside the mesh table.");
        Collapse(meshIndex, Meshes[meshIndex].StartIndex, Meshes[meshIndex].IndexCount);
    }

    /// <summary>Sets <paramref name="count"/> indices of a mesh to the first of them. They count from the start of its LOD's index buffer.</summary>
    private void Collapse(int mesh, uint start, uint count)
    {
        var lod = -1;
        for (var l = 0; l < Math.Min(Header.LodCount, Lods.Length) && lod < 0; l++)
            if (mesh >= Lods[l].MeshIndex && mesh < Lods[l].MeshIndex + Lods[l].MeshCount)
                lod = l;
        if (lod < 0) throw new InvalidDataException($"MDL mesh {mesh} belongs to no LOD.");
        if (count == 0) return;
        if (((long)start + count) * 2 > Lods[lod].IndexBufferSize)
            throw new InvalidDataException($"The indices of MDL mesh {mesh} exceed its LOD's index buffer.");
        var span = _bytes.AsSpan(checked((int)(Lods[lod].IndexDataOffset + start * 2)), checked((int)count * 2));
        var first = BinaryPrimitives.ReadUInt16LittleEndian(span);
        for (var i = 2; i < span.Length; i += 2) BinaryPrimitives.WriteUInt16LittleEndian(span[i..], first);
        CollapseShapeValues(lod, mesh, start, count, first);
    }

    /// <summary>
    /// Points the shape values of <paramref name="mesh"/> that replace an index-buffer entry in
    /// [<paramref name="start"/>, +<paramref name="count"/>) at <paramref name="vertex"/>. A
    /// submesh counts its entries from the start of its LOD's index buffer, a shape value from
    /// the start of its mesh (as Penumbra's model import and export do).
    /// </summary>
    private void CollapseShapeValues(int lod, int mesh, uint start, uint count, ushort vertex)
    {
        if (start < Meshes[mesh].StartIndex) throw new InvalidDataException($"MDL submesh starts before its mesh {mesh}.");
        start -= Meshes[mesh].StartIndex;
        var values = ShapeValues.ToBuilder();
        var changed = false;
        foreach (var shape in Shapes)
        {
            for (var s = shape.MeshStarts[lod]; s < shape.MeshStarts[lod] + shape.MeshCounts[lod]; s++)
            {
                if (s >= ShapeMeshes.Length) throw new InvalidDataException("MDL shape references a missing shape mesh.");
                var shapeMesh = ShapeMeshes[s];
                if (shapeMesh.MeshIndexOffset != Meshes[mesh].StartIndex) continue;
                if ((ulong)shapeMesh.ShapeValueOffset + shapeMesh.ShapeValueCount > (ulong)values.Count)
                    throw new InvalidDataException("MDL shape mesh references missing shape values.");
                for (var v = (int)shapeMesh.ShapeValueOffset; v < shapeMesh.ShapeValueOffset + shapeMesh.ShapeValueCount; v++)
                {
                    if (values[v].BaseIndexOffset < start || values[v].BaseIndexOffset >= start + count ||
                        values[v].ReplacementVertexIndex == vertex)
                        continue;
                    values[v] = values[v] with { ReplacementVertexIndex = vertex };
                    BinaryPrimitives.WriteUInt16LittleEndian(_bytes.AsSpan(ShapeValuesOffset + v * 4 + 2), vertex);
                    changed = true;
                }
            }
        }
        if (changed) ShapeValues = values.ToImmutable();
    }

    internal void SetFaceData(IReadOnlyList<Vector3> positions)
    {
        if (positions.Count != FaceData.Length)
            throw new InvalidDataException("MDL face-data count does not match transformed vertices.");
        var builder = ImmutableArray.CreateBuilder<MdlFaceData>(positions.Count);
        for (var i = 0; i < positions.Count; i++)
        {
            WriteVector3(FaceDataOffset + i * 16, positions[i]);
            builder.Add(FaceData[i] with { Position = positions[i] });
        }
        FaceData = builder.MoveToImmutable();
    }

    /// <summary>Replaces the neck morphs in place; there must be as many as the model has.</summary>
    internal void SetNeckMorphs(IReadOnlyList<MdlNeckMorph> morphs)
    {
        if (morphs.Count != NeckMorphs.Length)
            throw new InvalidDataException("MDL neck-morph count does not match.");
        // They are stored, 32 bytes each, right before the face data.
        var start = FaceDataOffset - morphs.Count * 32;
        for (var i = 0; i < morphs.Count; i++)
        {
            WriteVector3(start + i * 32, morphs[i].Position);
            BinaryPrimitives.WriteUInt32LittleEndian(_bytes.AsSpan(start + i * 32 + 12, 4), morphs[i].Unknown);
            WriteVector3(start + i * 32 + 16, morphs[i].Normal);
            morphs[i].BoneIndices.AsSpan().CopyTo(_bytes.AsSpan(start + i * 32 + 28, 4));
        }
        NeckMorphs = morphs.ToImmutableArray();
    }

    /// <summary>
    /// Sets the box around the model's vertices. As in the game's own models, the first of the two global
    /// boxes reaches to the origin as well. The boxes of the bones are relative to their bone and stay.
    /// </summary>
    internal void SetBounds(MdlBoundingBox modelBounds)
    {
        BoundingBox = new MdlBoundingBox(Vector4.Min(modelBounds.Minimum, Vector4.UnitW), Vector4.Max(modelBounds.Maximum, Vector4.UnitW));
        ModelBoundingBox = modelBounds;
        WriteBounds(BoundsOffset, BoundingBox);
        WriteBounds(BoundsOffset + 32, modelBounds);
        var radius = new Vector3(
            MathF.Max(MathF.Abs(modelBounds.Minimum.X), MathF.Abs(modelBounds.Maximum.X)),
            MathF.Max(MathF.Abs(modelBounds.Minimum.Y), MathF.Abs(modelBounds.Maximum.Y)),
            MathF.Max(MathF.Abs(modelBounds.Minimum.Z), MathF.Abs(modelBounds.Maximum.Z))).Length();
        WriteSingle(RadiusOffset, radius);
        ModelHeader = ModelHeader with { Radius = radius };
    }

    private void WriteBounds(int offset, MdlBoundingBox bounds)
    {
        WriteVector4(offset, bounds.Minimum);
        WriteVector4(offset + 16, bounds.Maximum);
    }

    private void WriteVector3(int offset, Vector3 value)
    {
        WriteSingle(offset, value.X); WriteSingle(offset + 4, value.Y); WriteSingle(offset + 8, value.Z);
    }

    private void WriteVector4(int offset, Vector4 value)
    {
        WriteSingle(offset, value.X); WriteSingle(offset + 4, value.Y);
        WriteSingle(offset + 8, value.Z); WriteSingle(offset + 12, value.W);
    }

    private void WriteSingle(int offset, float value)
        => BinaryPrimitives.WriteInt32LittleEndian(_bytes.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));
}
