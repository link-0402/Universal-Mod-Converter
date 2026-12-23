using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Text;

namespace UniversalModConverter.Core;

public sealed partial class MdlFile
{
    private const int MaxStrings = 16384;

    public static MdlFile Read(ReadOnlyMemory<byte> input)
    {
        if (input.Length < HeaderSize) throw new InvalidDataException("MDL header is truncated.");
        var bytes = input.ToArray();
        var r = new CheckedReader(bytes);
        var version = r.U32();
        if (version == Version5)
            throw new UnsupportedMdlVersionException(version, "MDL version 5 is not supported for race conversion.");
        if (version != Version6)
            throw new UnsupportedMdlVersionException(version, $"Unsupported MDL version 0x{version:X8}.");

        var stackSize = r.U32();
        var runtimeSize = r.U32();
        var declarationCount = r.U16();
        var materialCount = r.U16();
        var vertexOffsets = r.U32s(3);
        var indexOffsets = r.U32s(3);
        var vertexSizes = r.U32s(3);
        var indexSizes = r.U32s(3);
        var lodCount = r.U8();
        var indexStreaming = r.U8() != 0;
        var edgeGeometry = r.U8() != 0;
        var headerReserved = r.U8();
        if (declarationCount > 4096 || lodCount is 0 or > 3)
            throw new InvalidDataException("MDL header contains impossible counts.");
        if (stackSize != declarationCount * VertexDeclarationSize)
            throw new InvalidDataException("MDL vertex declaration stack size is inconsistent.");
        var dataOffset64 = HeaderSize + (long)stackSize + runtimeSize;
        if (dataOffset64 < HeaderSize || dataOffset64 > bytes.Length)
            throw new InvalidDataException("MDL data offset is outside the file.");
        var dataOffset = (int)dataOffset64;
        var header = new MdlFileHeader(version, stackSize, runtimeSize, declarationCount, materialCount,
            vertexOffsets, indexOffsets, vertexSizes, indexSizes, lodCount, indexStreaming,
            edgeGeometry, headerReserved);

        var declarations = ReadDeclarations(r, bytes, declarationCount);
        var (stringList, stringOffsets, stringUnknown) = ReadStrings(r);

        var radiusOffset = r.Position;
        var modelHeader = new MdlModelHeader(r.F32(), r.U16(), r.U16(), r.U16(), r.U16(), r.U16(),
            r.U16(), r.U16(), r.U16(), r.U16(), r.U8(), r.U8(), r.U16(), r.U8(), r.U8(),
            r.F32(), r.F32(), r.U16(), r.U16(), r.U8(), r.U8(), r.U8(), r.U8(),
            r.U16(), r.U16(), r.U32(), r.Bytes(4).ToImmutableArray());
        ValidateCounts(modelHeader, declarationCount, materialCount, lodCount);

        var elementsIds = ImmutableArray.CreateBuilder<MdlElementId>(modelHeader.ElementIdCount);
        for (var i = 0; i < modelHeader.ElementIdCount; i++)
            elementsIds.Add(new MdlElementId(r.U32(), r.U32(), r.Vector3(), r.Vector3()));

        var lods = ImmutableArray.CreateBuilder<MdlLod>(3);
        for (var i = 0; i < 3; i++)
            lods.Add(new MdlLod(r.U16(), r.U16(), r.F32(), r.F32(), r.U16(), r.U16(), r.U16(), r.U16(),
                r.U16(), r.U16(), r.U16(), r.U16(), r.U32(), r.U32(), r.U32(), r.U8(), r.U8(), r.U16(),
                r.U32(), r.U32(), r.U32(), r.U32()));

        var extraLods = ImmutableArray.CreateBuilder<MdlExtraLod>();
        if ((modelHeader.Flags2 & 0x10) != 0)
            for (var i = 0; i < 3; i++) extraLods.Add(new MdlExtraLod(r.U16s(20)));

        var meshes = ImmutableArray.CreateBuilder<MdlMesh>(modelHeader.MeshCount);
        for (var i = 0; i < modelHeader.MeshCount; i++)
            meshes.Add(new MdlMesh(r.U16(), r.U16(), r.U32(), r.U16(), r.U16(), r.U16(), r.U16(),
                r.U32(), r.U32s(3), r.Bytes(3).ToImmutableArray(), r.U8()));

        var attributes = ReadStringReferences(r, modelHeader.AttributeCount, stringOffsets, "attribute");
        var terrainMeshes = ImmutableArray.CreateBuilder<MdlTerrainShadowMesh>(modelHeader.TerrainShadowMeshCount);
        for (var i = 0; i < modelHeader.TerrainShadowMeshCount; i++)
            terrainMeshes.Add(new MdlTerrainShadowMesh(r.U32(), r.U32(), r.U32(), r.U16(), r.U16(),
                r.U16(), r.U8(), r.U8()));
        var submeshes = ImmutableArray.CreateBuilder<MdlSubmesh>(modelHeader.SubmeshCount);
        for (var i = 0; i < modelHeader.SubmeshCount; i++)
            submeshes.Add(new MdlSubmesh(r.U32(), r.U32(), r.U32(), r.U16(), r.U16()));
        var terrainSubmeshes = ImmutableArray.CreateBuilder<MdlTerrainShadowSubmesh>(modelHeader.TerrainShadowSubmeshCount);
        for (var i = 0; i < modelHeader.TerrainShadowSubmeshCount; i++)
            terrainSubmeshes.Add(new MdlTerrainShadowSubmesh(r.U32(), r.U32(), r.U16(), r.U16()));
        var materials = ReadStringReferences(r, modelHeader.MaterialCount, stringOffsets, "material");
        var bones = ReadStringReferences(r, modelHeader.BoneCount, stringOffsets, "bone");
        var boneTables = ReadBoneTables(r, modelHeader);

        var shapes = ImmutableArray.CreateBuilder<MdlShape>(modelHeader.ShapeCount);
        for (var i = 0; i < modelHeader.ShapeCount; i++)
        {
            var nameOffset = r.U32();
            if (!stringOffsets.TryGetValue(nameOffset, out var name))
                throw new InvalidDataException("MDL shape references an unknown string.");
            shapes.Add(new MdlShape(name, nameOffset, r.U16s(3), r.U16s(3)));
        }
        var shapeMeshes = ImmutableArray.CreateBuilder<MdlShapeMesh>(modelHeader.ShapeMeshCount);
        for (var i = 0; i < modelHeader.ShapeMeshCount; i++)
            shapeMeshes.Add(new MdlShapeMesh(r.U32(), r.U32(), r.U32()));
        var shapeValues = ImmutableArray.CreateBuilder<MdlShapeValue>(modelHeader.ShapeValueCount);
        var shapeValuesStart = r.Position;
        for (var i = 0; i < modelHeader.ShapeValueCount; i++)
            shapeValues.Add(new MdlShapeValue(r.U16(), r.U16()));

        var submeshBoneMapSize = r.U32();
        if ((submeshBoneMapSize & 1) != 0 || submeshBoneMapSize > int.MaxValue || submeshBoneMapSize > bytes.Length - r.Position)
            throw new InvalidDataException("MDL submesh bone-map size is invalid.");
        var submeshBoneMap = r.U16s((int)submeshBoneMapSize / 2);
        var (tail, neckMorphDataMissing) = ReadTail(r, modelHeader, dataOffset);
        var metadataTail = r.Bytes(dataOffset - r.Position).ToArray().ToImmutableArray();

        // The header says where each LOD's buffers are in the file. Some exporters leave the LOD structs'
        // copies a few bytes off, which the game ignores; trust the header, if it points into the data.
        for (var l = 0; l < Math.Min(header.LodCount, lods.Count); l++)
            if (header.VertexOffsets[l] >= dataOffset && header.IndexOffsets[l] >= dataOffset)
                lods[l] = lods[l] with { VertexDataOffset = header.VertexOffsets[l], IndexDataOffset = header.IndexOffsets[l] };

        ValidateBufferRanges(bytes.Length, dataOffset, header, lods, meshes, declarations);
        return new MdlFile(bytes)
        {
            Header = header,
            ModelHeader = modelHeader,
            VertexDeclarations = declarations.ToImmutable(),
            Strings = stringList.ToImmutable(),
            Attributes = attributes,
            Materials = materials,
            Bones = bones,
            ElementIds = elementsIds.ToImmutable(),
            Lods = lods.ToImmutable(),
            ExtraLods = extraLods.ToImmutable(),
            Meshes = meshes.ToImmutable(),
            TerrainShadowMeshes = terrainMeshes.ToImmutable(),
            Submeshes = submeshes.ToImmutable(),
            TerrainShadowSubmeshes = terrainSubmeshes.ToImmutable(),
            BoneTables = boneTables.ToImmutable(),
            Shapes = shapes.ToImmutable(),
            ShapeMeshes = shapeMeshes.ToImmutable(),
            ShapeValues = shapeValues.ToImmutable(),
            SubmeshBoneMap = submeshBoneMap,
            NeckMorphs = tail.NeckMorphs.ToImmutable(),
            FaceData = tail.FaceData.ToImmutable(),
            BoundingBox = tail.Bounding,
            ModelBoundingBox = tail.Model,
            WaterBoundingBox = tail.Water,
            VerticalFogBoundingBox = tail.VerticalFog,
            BoneBoundingBoxes = tail.BoneBounds.ToImmutable(),
            DataOffset = dataOffset,
            BoundsOffset = tail.BoundsOffset,
            RadiusOffset = radiusOffset,
            FaceDataOffset = tail.FaceDataStart,
            StringTableUnknown = stringUnknown,
            MetadataTail = metadataTail,
            NeckMorphDataMissing = neckMorphDataMissing,
            ShapeValuesOffset = shapeValuesStart,
        };
    }

    private static ImmutableArray<MdlVertexDeclaration>.Builder ReadDeclarations(CheckedReader r, byte[] bytes, int declarationCount)
    {
        var declarations = ImmutableArray.CreateBuilder<MdlVertexDeclaration>(declarationCount);
        for (var d = 0; d < declarationCount; d++)
        {
            var start = r.Position;
            var elements = ImmutableArray.CreateBuilder<MdlVertexElement>();
            var terminated = false;
            for (var i = 0; i < 17; i++)
            {
                var stream = r.U8();
                var offset = r.U8();
                var type = r.U8();
                var usage = r.U8();
                var usageIndex = r.U8();
                var reserved = r.Bytes(3).ToImmutableArray();
                if (stream == byte.MaxValue) { terminated = true; break; }
                if (stream > 2 || type > 17 || usage > 7)
                    throw new InvalidDataException($"MDL vertex declaration {d} contains an unsupported element.");
                elements.Add(new MdlVertexElement(stream, offset, (MdlVertexType)type,
                    (MdlVertexUsage)usage, usageIndex, reserved));
            }
            if (!terminated) throw new InvalidDataException($"MDL vertex declaration {d} is unterminated.");
            r.Position = start + VertexDeclarationSize;
            declarations.Add(new MdlVertexDeclaration(elements.ToImmutable(),
                bytes.AsSpan(start, VertexDeclarationSize).ToArray().ToImmutableArray()));
        }
        return declarations;
    }

    /// <summary>The string table, the strings in its order and by their offset, and the unknown field beside its count.</summary>
    private static (ImmutableArray<string>.Builder Strings, Dictionary<uint, string> Offsets, ushort Unknown) ReadStrings(CheckedReader r)
    {
        var stringCount = r.U16();
        var stringUnknown = r.U16();
        var stringSize = r.U32();
        if (stringCount > MaxStrings || stringSize > int.MaxValue)
            throw new InvalidDataException("MDL string table is too large.");
        var stringData = r.Bytes((int)stringSize);
        var stringList = ImmutableArray.CreateBuilder<string>(stringCount);
        var stringOffsets = new Dictionary<uint, string>();
        var stringPosition = 0;
        // Some exporters leave strings out of the count (one hair mod names its shape that way);
        // the game reads names by offset, so those count too. Zero padding ends the table.
        for (var i = 0; i < stringCount || (stringPosition < stringData.Length && stringData[stringPosition] != 0); i++)
        {
            if (stringPosition >= stringData.Length)
                throw new InvalidDataException("MDL string table count exceeds its data.");
            if (i >= MaxStrings) throw new InvalidDataException("MDL string table is too large.");
            var end = stringPosition;
            while (end < stringData.Length && stringData[end] != 0) end++;
            if (end == stringData.Length)
            {
                if (i >= stringCount) break;
                throw new InvalidDataException("MDL string table is unterminated.");
            }
            var value = Encoding.UTF8.GetString(stringData[stringPosition..end]);
            stringList.Add(value);
            stringOffsets.Add((uint)stringPosition, value);
            stringPosition = end + 1;
        }
        return (stringList, stringOffsets, stringUnknown);
    }

    private static ImmutableArray<MdlBoneTable>.Builder ReadBoneTables(CheckedReader r, MdlModelHeader modelHeader)
    {
        var boneTableStart = r.Position;
        var boneTables = ImmutableArray.CreateBuilder<MdlBoneTable>(modelHeader.BoneTableCount);
        for (var i = 0; i < modelHeader.BoneTableCount; i++)
        {
            var entryStart = r.Position;
            var offsetWords = r.U16();
            var count = r.U16();
            var returnPosition = r.Position;
            var arrayPosition = checked(entryStart + offsetWords * 4);
            r.Position = arrayPosition;
            boneTables.Add(new MdlBoneTable(r.U16s(count)));
            r.Position = returnPosition;
        }
        r.Position = checked(boneTableStart + modelHeader.BoneTableCount * 4 + modelHeader.BoneTableArrayCount * 2);
        return boneTables;
    }

    /// <summary>What follows the submesh bone map.</summary>
    private sealed record Tail(ImmutableArray<MdlNeckMorph>.Builder NeckMorphs, int FaceDataStart,
        ImmutableArray<MdlFaceData>.Builder FaceData, int BoundsOffset, MdlBoundingBox Bounding, MdlBoundingBox Model,
        MdlBoundingBox Water, MdlBoundingBox VerticalFog, ImmutableArray<MdlBoundingBox>.Builder BoneBounds);

    private static (Tail Tail, bool NeckMorphDataMissing) ReadTail(CheckedReader r, MdlModelHeader modelHeader, int dataOffset)
    {
        // Penumbra's MDL writer stores the neck-morph count but never the neck-morph data,
        // so models exported through it announce morphs that are not there. Read them when
        // the layout fits and fall back to "count without data" when it overruns.
        // Prefer the layout that ends exactly where the vertex data starts.
        var tailStart = r.Position;
        var withMorphs = ReadTail(r, modelHeader, withNeckMorphs: true, dataOffset);
        var withMorphsEnd = r.Position;
        var neckMorphDataMissing = false;
        var tail = withMorphs;
        if (modelHeader.NeckMorphCount > 0 && (withMorphs == null || withMorphsEnd != dataOffset))
        {
            r.Position = tailStart;
            var withoutMorphs = ReadTail(r, modelHeader, withNeckMorphs: false, dataOffset);
            if (withoutMorphs != null && (withMorphs == null || r.Position == dataOffset))
            {
                tail = withoutMorphs;
                neckMorphDataMissing = true;
            }
            else r.Position = withMorphsEnd;
        }
        if (tail == null)
            throw new InvalidDataException("MDL metadata overlaps its vertex buffers.");
        return (tail, neckMorphDataMissing);
    }

    private static Tail? ReadTail(CheckedReader r, MdlModelHeader modelHeader, bool withNeckMorphs, int dataOffset)
    {
        try
        {
            var neckMorphs = ImmutableArray.CreateBuilder<MdlNeckMorph>(modelHeader.NeckMorphCount);
            if (withNeckMorphs)
                for (var i = 0; i < modelHeader.NeckMorphCount; i++)
                    neckMorphs.Add(new MdlNeckMorph(r.Vector3(), r.U32(), r.Vector3(), r.Bytes(4).ToImmutableArray()));

            var faceDataStart = r.Position;
            // Checked before any room is made for them: a damaged count can claim millions.
            if (modelHeader.FaceDataCount * 16L > dataOffset - faceDataStart) return null;
            var faceData = ImmutableArray.CreateBuilder<MdlFaceData>(checked((int)modelHeader.FaceDataCount));
            for (var i = 0; i < modelHeader.FaceDataCount; i++) faceData.Add(new MdlFaceData(r.Vector3(), r.U32()));
            var padding = r.U8();
            r.Skip(padding);
            var boundsOffset = r.Position;
            var boundingBox = ReadBounds(r);
            var modelBoundingBox = ReadBounds(r);
            var waterBoundingBox = ReadBounds(r);
            var verticalFogBoundingBox = ReadBounds(r);
            var boneBounds = ImmutableArray.CreateBuilder<MdlBoundingBox>(modelHeader.BoneCount);
            for (var i = 0; i < modelHeader.BoneCount; i++) boneBounds.Add(ReadBounds(r));
            if (r.Position > dataOffset) return null;
            return new Tail(neckMorphs, faceDataStart, faceData, boundsOffset, boundingBox, modelBoundingBox, waterBoundingBox,
                verticalFogBoundingBox, boneBounds);
        }
        catch (InvalidDataException) when (withNeckMorphs)
        {
            return null;
        }
    }

    private static ImmutableArray<string> ReadStringReferences(CheckedReader r, int count,
        IReadOnlyDictionary<uint, string> strings, string kind)
    {
        var result = ImmutableArray.CreateBuilder<string>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = r.U32();
            if (!strings.TryGetValue(offset, out var value))
                throw new InvalidDataException($"MDL {kind} references an unknown string offset {offset}.");
            result.Add(value);
        }
        return result.MoveToImmutable();
    }

    private static MdlBoundingBox ReadBounds(CheckedReader r) => new(r.Vector4(), r.Vector4());

    private static void ValidateCounts(MdlModelHeader model, int declarations, int materials, int lods)
    {
        if (model.MeshCount != declarations || model.MaterialCount != materials || model.LodCount != lods)
            throw new InvalidDataException("MDL header counts are inconsistent.");
        if (model.MeshCount > 4096 || model.BoneCount > 4096 || model.SubmeshCount > 16384 ||
            model.FaceDataCount > 10_000_000)
            throw new InvalidDataException("MDL metadata contains impossible counts.");
    }

    private static void ValidateBufferRanges(int fileLength, int dataOffset, MdlFileHeader header,
        ImmutableArray<MdlLod>.Builder lods, ImmutableArray<MdlMesh>.Builder meshes,
        ImmutableArray<MdlVertexDeclaration>.Builder declarations)
    {
        for (var l = 0; l < header.LodCount; l++)
        {
            var lod = lods[l];
            CheckRange(lod.VertexDataOffset, lod.VertexBufferSize, fileLength, dataOffset, "vertex buffer");
            CheckRange(lod.IndexDataOffset, lod.IndexBufferSize, fileLength, dataOffset, "index buffer");
            if (lod.MeshIndex + lod.MeshCount > meshes.Count)
                throw new InvalidDataException($"MDL LOD {l} references meshes outside the mesh table.");
            for (var m = lod.MeshIndex; m < lod.MeshIndex + lod.MeshCount; m++)
            {
                var mesh = meshes[m];
                // The stored stream count is not reliable in exported models (values above 3
                // occur); the vertex declaration defines which streams actually exist.
                var streams = declarations[m].Elements.Select(e => (int)e.Stream).Distinct().ToArray();
                foreach (var element in declarations[m].Elements)
                {
                    if (element.Offset + VertexTypeSize(element.Type) > mesh.VertexBufferStrides[element.Stream])
                        throw new InvalidDataException($"MDL mesh {m} vertex declaration exceeds its stride.");
                }
                foreach (var s in streams)
                {
                    var end = (long)mesh.VertexBufferOffsets[s] + (long)mesh.VertexCount * mesh.VertexBufferStrides[s];
                    if (end > lod.VertexBufferSize)
                        throw new InvalidDataException($"MDL mesh {m} stream {s} exceeds its LOD buffer.");
                }
            }
        }
    }

    internal static int VertexTypeSize(MdlVertexType type) => type switch
    {
        MdlVertexType.Single1 => 4, MdlVertexType.Single2 => 8, MdlVertexType.Single3 => 12,
        MdlVertexType.Single4 => 16, MdlVertexType.UByte4 or MdlVertexType.NByte4 => 4,
        MdlVertexType.Short2 or MdlVertexType.NShort2 or MdlVertexType.Half2 or MdlVertexType.UShort2 => 4,
        MdlVertexType.Short4 or MdlVertexType.NShort4 or MdlVertexType.Half4 => 8,
        MdlVertexType.UShort4 => 8,
        _ => throw new InvalidDataException($"Unsupported vertex type {type}."),
    };

    private static void CheckRange(uint offset, uint size, int length, int minimum, string label)
    {
        if (offset < minimum || (ulong)offset + size > (ulong)length)
            throw new InvalidDataException($"MDL {label} range is outside the file.");
    }

    private sealed class CheckedReader(byte[] data)
    {
        public int Position
        {
            get => _position;
            set
            {
                if (value < 0 || value > data.Length) throw new InvalidDataException("MDL offset is outside the file.");
                _position = value;
            }
        }
        private int _position;
        public byte U8() { Need(1); return data[_position++]; }
        public ushort U16() { Need(2); var v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(_position, 2)); _position += 2; return v; }
        public uint U32() { Need(4); var v = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(_position, 4)); _position += 4; return v; }
        public float F32() => BitConverter.Int32BitsToSingle(unchecked((int)U32()));
        public ImmutableArray<ushort> U16s(int count) { if (count < 0) throw new InvalidDataException("Negative MDL count."); var b = ImmutableArray.CreateBuilder<ushort>(count); for (var i = 0; i < count; i++) b.Add(U16()); return b.MoveToImmutable(); }
        public ImmutableArray<uint> U32s(int count) { var b = ImmutableArray.CreateBuilder<uint>(count); for (var i = 0; i < count; i++) b.Add(U32()); return b.MoveToImmutable(); }
        public ReadOnlySpan<byte> Bytes(int count) { Need(count); var span = data.AsSpan(_position, count); _position += count; return span; }
        public Vector3 Vector3() => new(F32(), F32(), F32());
        public Vector4 Vector4() => new(F32(), F32(), F32(), F32());
        public void Skip(int count) { Need(count); _position += count; }
        private void Need(int count)
        {
            if (count < 0 || _position > data.Length - count) throw new InvalidDataException("MDL file is truncated.");
        }
    }
}
