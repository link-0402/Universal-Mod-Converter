using System.Collections.Immutable;
using System.Numerics;
using System.Text;

namespace UniversalModConverter.Core;

public sealed partial class MdlFile
{
    /// <summary>Serializes every known v6 metadata section and relocates the original data buffers.</summary>
    public byte[] WriteRebuilt()
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream, Encoding.UTF8, true);
        w.Write(new byte[HeaderSize]);
        foreach (var declaration in VertexDeclarations)
        {
            if (declaration.ReservedBytes.Length != VertexDeclarationSize)
                throw new InvalidDataException("MDL vertex declaration backing data is invalid.");
            w.Write(declaration.ReservedBytes.AsSpan());
        }

        var stringOffsets = WriteStrings(w, stream);

        var radiusPosition = stream.Position;
        WriteModelHeader(w, ModelHeader with
        {
            MeshCount = checked((ushort)Meshes.Length),
            AttributeCount = checked((ushort)Attributes.Length),
            SubmeshCount = checked((ushort)Submeshes.Length),
            MaterialCount = checked((ushort)Materials.Length),
            BoneCount = checked((ushort)Bones.Length),
            BoneTableCount = checked((ushort)BoneTables.Length),
            ShapeCount = checked((ushort)Shapes.Length),
            ShapeMeshCount = checked((ushort)ShapeMeshes.Length),
            ShapeValueCount = checked((ushort)ShapeValues.Length),
            ElementIdCount = checked((ushort)ElementIds.Length),
            TerrainShadowMeshCount = checked((byte)TerrainShadowMeshes.Length),
            TerrainShadowSubmeshCount = checked((ushort)TerrainShadowSubmeshes.Length),
            NeckMorphCount = NeckMorphDataMissing ? ModelHeader.NeckMorphCount : checked((byte)NeckMorphs.Length),
            FaceDataCount = checked((uint)FaceData.Length),
            BoneTableArrayCount = checked((ushort)BoneTables.Sum(t => (t.BoneIndices.Length + 1) & ~1)),
        });
        foreach (var element in ElementIds)
        {
            w.Write(element.Id); w.Write(element.ParentBone);
            Write(w, element.Translation); Write(w, element.Rotation);
        }
        var lodPosition = stream.Position;
        w.Write(new byte[3 * 60]);
        foreach (var extra in ExtraLods)
        {
            if (extra.Values.Length != 20) throw new InvalidDataException("MDL extra LOD must contain 20 values.");
            foreach (var value in extra.Values) w.Write(value);
        }
        foreach (var mesh in Meshes) Write(w, mesh);
        foreach (var attribute in Attributes) w.Write(StringOffset(attribute));
        foreach (var mesh in TerrainShadowMeshes)
        {
            w.Write(mesh.IndexCount); w.Write(mesh.StartIndex); w.Write(mesh.VertexBufferOffset);
            w.Write(mesh.VertexCount); w.Write(mesh.SubmeshIndex); w.Write(mesh.SubmeshCount);
            w.Write(mesh.VertexBufferStride); w.Write(mesh.Reserved);
        }
        foreach (var submesh in Submeshes)
        {
            w.Write(submesh.IndexOffset); w.Write(submesh.IndexCount); w.Write(submesh.AttributeMask);
            w.Write(submesh.BoneMapStart); w.Write(submesh.BoneMapCount);
        }
        foreach (var submesh in TerrainShadowSubmeshes)
        {
            w.Write(submesh.IndexOffset); w.Write(submesh.IndexCount); w.Write(submesh.Unknown1); w.Write(submesh.Unknown2);
        }
        foreach (var material in Materials) w.Write(StringOffset(material));
        foreach (var bone in Bones) w.Write(StringOffset(bone));

        WriteBoneTables(w, stream);

        foreach (var shape in Shapes)
        {
            w.Write(StringOffset(shape.Name));
            foreach (var value in shape.MeshStarts) w.Write(value);
            foreach (var value in shape.MeshCounts) w.Write(value);
        }
        foreach (var shape in ShapeMeshes)
        {
            w.Write(shape.MeshIndexOffset); w.Write(shape.ShapeValueCount); w.Write(shape.ShapeValueOffset);
        }
        foreach (var value in ShapeValues)
        {
            w.Write(value.BaseIndexOffset); w.Write(value.ReplacementVertexIndex);
        }
        w.Write(checked((uint)(SubmeshBoneMap.Length * 2)));
        foreach (var value in SubmeshBoneMap) w.Write(value);
        foreach (var morph in NeckMorphs)
        {
            Write(w, morph.Position); w.Write(morph.Unknown); Write(w, morph.Normal);
            if (morph.BoneIndices.Length != 4) throw new InvalidDataException("MDL neck morph bone array is invalid.");
            w.Write(morph.BoneIndices.AsSpan());
        }
        foreach (var face in FaceData) { Write(w, face.Position); w.Write(face.Sign); }

        var padding = (8 - (((int)stream.Position + 1) & 7)) & 7;
        w.Write((byte)padding);
        if (padding > 0)
        {
            ReadOnlySpan<byte> magic = [0xFE, 0xCA, 0x0D, 0xF0, 0xEF, 0xBE, 0xAD, 0xDE];
            w.Write(magic[..padding]);
        }
        Write(w, BoundingBox); Write(w, ModelBoundingBox); Write(w, WaterBoundingBox); Write(w, VerticalFogBoundingBox);
        foreach (var bounds in BoneBoundingBoxes) Write(w, bounds);
        w.Write(MetadataTail.AsSpan());
        var newDataOffset = checked((int)stream.Position);
        w.Write(_bytes.AsSpan(DataOffset));

        stream.Position = 0;
        var rebuiltHeader = Header with
        {
            StackSize = checked((uint)(VertexDeclarations.Length * VertexDeclarationSize)),
            RuntimeSize = checked((uint)(newDataOffset - HeaderSize - VertexDeclarations.Length * VertexDeclarationSize)),
            VertexDeclarationCount = checked((ushort)VertexDeclarations.Length),
            MaterialCount = checked((ushort)Materials.Length),
            VertexOffsets = Header.VertexOffsets.Select(Relocate).ToImmutableArray(),
            IndexOffsets = Header.IndexOffsets.Select(Relocate).ToImmutableArray(),
        };
        Write(w, rebuiltHeader);
        stream.Position = lodPosition;
        foreach (var lod in Lods)
            Write(w, lod with
            {
                VertexDataOffset = Relocate(lod.VertexDataOffset),
                IndexDataOffset = Relocate(lod.IndexDataOffset),
                EdgeGeometryOffset = lod.EdgeGeometryOffset == 0 ? 0 : Relocate(lod.EdgeGeometryOffset),
            });
        var result = stream.ToArray();
        _ = Read(result);
        return result;

        uint StringOffset(string value)
        {
            var index = Strings.IndexOf(value);
            if (index < 0) throw new InvalidDataException($"MDL reference string '{value}' is absent from the string table.");
            return stringOffsets[index];
        }

        uint Relocate(uint offset)
        {
            if (offset == 0) return 0;
            if (offset < DataOffset) throw new InvalidDataException("MDL data pointer precedes the data section.");
            return checked((uint)(newDataOffset + offset - DataOffset));
        }
    }

    /// <summary>Writes the string table and returns where in its data each string starts.</summary>
    private uint[] WriteStrings(BinaryWriter w, MemoryStream stream)
    {
        var stringOffsets = new uint[Strings.Length];
        w.Write(checked((ushort)Strings.Length));
        w.Write(StringTableUnknown);
        var stringSizePosition = stream.Position;
        w.Write(0u);
        var stringDataStart = stream.Position;
        for (var i = 0; i < Strings.Length; i++)
        {
            stringOffsets[i] = checked((uint)(stream.Position - stringDataStart));
            w.Write(Encoding.UTF8.GetBytes(Strings[i]));
            w.Write((byte)0);
        }
        while (((stream.Position - stringDataStart) & 3) != 0) w.Write((byte)0);
        var stringEnd = stream.Position;
        stream.Position = stringSizePosition;
        w.Write(checked((uint)(stringEnd - stringDataStart)));
        stream.Position = stringEnd;
        return stringOffsets;
    }

    private void WriteBoneTables(BinaryWriter w, MemoryStream stream)
    {
        var boneTableStart = stream.Position;
        var arrayPosition = boneTableStart + BoneTables.Length * 4L;
        foreach (var table in BoneTables) arrayPosition += ((table.BoneIndices.Length + 1) & ~1) * 2L;
        stream.SetLength(arrayPosition);
        var nextArray = boneTableStart + BoneTables.Length * 4L;
        for (var i = 0; i < BoneTables.Length; i++)
        {
            var headerPosition = boneTableStart + i * 4L;
            var table = BoneTables[i];
            stream.Position = headerPosition;
            w.Write(checked((ushort)((nextArray - headerPosition) / 4)));
            w.Write(checked((ushort)table.BoneIndices.Length));
            stream.Position = nextArray;
            foreach (var bone in table.BoneIndices) w.Write(bone);
            if ((table.BoneIndices.Length & 1) != 0) w.Write((ushort)0);
            nextArray = stream.Position;
        }
        stream.Position = arrayPosition;
    }

    private static void WriteModelHeader(BinaryWriter w, MdlModelHeader h)
    {
        w.Write(h.Radius); w.Write(h.MeshCount); w.Write(h.AttributeCount); w.Write(h.SubmeshCount);
        w.Write(h.MaterialCount); w.Write(h.BoneCount); w.Write(h.BoneTableCount); w.Write(h.ShapeCount);
        w.Write(h.ShapeMeshCount); w.Write(h.ShapeValueCount); w.Write(h.LodCount); w.Write(h.Flags1);
        w.Write(h.ElementIdCount); w.Write(h.TerrainShadowMeshCount); w.Write(h.Flags2);
        w.Write(h.ModelClipDistance); w.Write(h.ShadowClipDistance); w.Write(h.CullingGridCount);
        w.Write(h.TerrainShadowSubmeshCount); w.Write(h.Flags3); w.Write(h.BackgroundMaterialIndex);
        w.Write(h.CrestMaterialIndex); w.Write(h.NeckMorphCount); w.Write(h.BoneTableArrayCount);
        w.Write(h.Unknown); w.Write(h.FaceDataCount); w.Write(h.Reserved.AsSpan());
    }

    private static void Write(BinaryWriter w, MdlFileHeader h)
    {
        w.Write(h.Version); w.Write(h.StackSize); w.Write(h.RuntimeSize); w.Write(h.VertexDeclarationCount);
        w.Write(h.MaterialCount); foreach (var v in h.VertexOffsets) w.Write(v);
        foreach (var v in h.IndexOffsets) w.Write(v); foreach (var v in h.VertexBufferSizes) w.Write(v);
        foreach (var v in h.IndexBufferSizes) w.Write(v); w.Write(h.LodCount);
        w.Write((byte)(h.IndexBufferStreaming ? 1 : 0)); w.Write((byte)(h.EdgeGeometryEnabled ? 1 : 0));
        w.Write(h.Reserved);
    }

    private static void Write(BinaryWriter w, MdlLod l)
    {
        w.Write(l.MeshIndex); w.Write(l.MeshCount); w.Write(l.ModelRange); w.Write(l.TextureRange);
        w.Write(l.WaterMeshIndex); w.Write(l.WaterMeshCount); w.Write(l.ShadowMeshIndex); w.Write(l.ShadowMeshCount);
        w.Write(l.TerrainShadowMeshIndex); w.Write(l.TerrainShadowMeshCount); w.Write(l.VerticalFogMeshIndex);
        w.Write(l.VerticalFogMeshCount); w.Write(l.EdgeGeometrySize); w.Write(l.EdgeGeometryOffset);
        w.Write(l.PolygonCount); w.Write(l.NeckMorphOffset); w.Write(l.NeckMorphCount); w.Write(l.Unknown);
        w.Write(l.VertexBufferSize); w.Write(l.IndexBufferSize); w.Write(l.VertexDataOffset); w.Write(l.IndexDataOffset);
    }

    private static void Write(BinaryWriter w, MdlMesh m)
    {
        w.Write(m.VertexCount); w.Write(m.Reserved); w.Write(m.IndexCount); w.Write(m.MaterialIndex);
        w.Write(m.SubmeshIndex); w.Write(m.SubmeshCount); w.Write(m.BoneTableIndex); w.Write(m.StartIndex);
        foreach (var value in m.VertexBufferOffsets) w.Write(value);
        foreach (var value in m.VertexBufferStrides) w.Write(value);
        w.Write(m.VertexStreamCount);
    }

    private static void Write(BinaryWriter w, Vector3 value) { w.Write(value.X); w.Write(value.Y); w.Write(value.Z); }
    private static void Write(BinaryWriter w, Vector4 value) { w.Write(value.X); w.Write(value.Y); w.Write(value.Z); w.Write(value.W); }
    private static void Write(BinaryWriter w, MdlBoundingBox value) { Write(w, value.Minimum); Write(w, value.Maximum); }
}
