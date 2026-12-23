using System.Collections.Immutable;
using System.Numerics;

namespace UniversalModConverter.Core;

public enum MdlVertexType : byte
{
    Single1 = 0, Single2 = 1, Single3 = 2, Single4 = 3,
    Unknown4 = 4, UByte4 = 5, Short2 = 6, Short4 = 7,
    NByte4 = 8, NShort2 = 9, NShort4 = 10,
    Unknown11 = 11, Unknown12 = 12, Half2 = 13, Half4 = 14,
    Unknown15 = 15, UShort2 = 16, UShort4 = 17,
}

public enum MdlVertexUsage : byte
{
    Position = 0, BlendWeights = 1, BlendIndices = 2, Normal = 3,
    Uv = 4, Flow = 5, Tangent = 6, Colour = 7,
}

public sealed record MdlVertexElement(byte Stream, byte Offset, MdlVertexType Type,
    MdlVertexUsage Usage, byte UsageIndex, ImmutableArray<byte> Reserved);

public sealed record MdlVertexDeclaration(ImmutableArray<MdlVertexElement> Elements,
    ImmutableArray<byte> ReservedBytes);

public sealed record MdlFileHeader(uint Version, uint StackSize, uint RuntimeSize,
    ushort VertexDeclarationCount, ushort MaterialCount, ImmutableArray<uint> VertexOffsets,
    ImmutableArray<uint> IndexOffsets, ImmutableArray<uint> VertexBufferSizes,
    ImmutableArray<uint> IndexBufferSizes, byte LodCount, bool IndexBufferStreaming,
    bool EdgeGeometryEnabled, byte Reserved);

public sealed record MdlModelHeader(float Radius, ushort MeshCount, ushort AttributeCount,
    ushort SubmeshCount, ushort MaterialCount, ushort BoneCount, ushort BoneTableCount,
    ushort ShapeCount, ushort ShapeMeshCount, ushort ShapeValueCount, byte LodCount,
    byte Flags1, ushort ElementIdCount, byte TerrainShadowMeshCount, byte Flags2,
    float ModelClipDistance, float ShadowClipDistance, ushort CullingGridCount,
    ushort TerrainShadowSubmeshCount, byte Flags3, byte BackgroundMaterialIndex,
    byte CrestMaterialIndex, byte NeckMorphCount, ushort BoneTableArrayCount,
    ushort Unknown, uint FaceDataCount, ImmutableArray<byte> Reserved);

public sealed record MdlElementId(uint Id, uint ParentBone, Vector3 Translation, Vector3 Rotation);

public sealed record MdlLod(ushort MeshIndex, ushort MeshCount, float ModelRange, float TextureRange,
    ushort WaterMeshIndex, ushort WaterMeshCount, ushort ShadowMeshIndex, ushort ShadowMeshCount,
    ushort TerrainShadowMeshIndex, ushort TerrainShadowMeshCount, ushort VerticalFogMeshIndex,
    ushort VerticalFogMeshCount, uint EdgeGeometrySize, uint EdgeGeometryOffset, uint PolygonCount,
    byte NeckMorphOffset, byte NeckMorphCount, ushort Unknown, uint VertexBufferSize,
    uint IndexBufferSize, uint VertexDataOffset, uint IndexDataOffset);

public sealed record MdlExtraLod(ImmutableArray<ushort> Values);

public sealed record MdlMesh(ushort VertexCount, ushort Reserved, uint IndexCount,
    ushort MaterialIndex, ushort SubmeshIndex, ushort SubmeshCount, ushort BoneTableIndex,
    uint StartIndex, ImmutableArray<uint> VertexBufferOffsets,
    ImmutableArray<byte> VertexBufferStrides, byte VertexStreamCount);

public sealed record MdlTerrainShadowMesh(uint IndexCount, uint StartIndex, uint VertexBufferOffset,
    ushort VertexCount, ushort SubmeshIndex, ushort SubmeshCount, byte VertexBufferStride, byte Reserved);

public sealed record MdlSubmesh(uint IndexOffset, uint IndexCount, uint AttributeMask,
    ushort BoneMapStart, ushort BoneMapCount);

public sealed record MdlTerrainShadowSubmesh(uint IndexOffset, uint IndexCount, ushort Unknown1, ushort Unknown2);

public sealed record MdlBoneTable(ImmutableArray<ushort> BoneIndices);
public sealed record MdlShape(string Name, uint NameOffset, ImmutableArray<ushort> MeshStarts,
    ImmutableArray<ushort> MeshCounts);
public sealed record MdlShapeMesh(uint MeshIndexOffset, uint ShapeValueCount, uint ShapeValueOffset);
public sealed record MdlShapeValue(ushort BaseIndexOffset, ushort ReplacementVertexIndex);
public sealed record MdlNeckMorph(Vector3 Position, uint Unknown, Vector3 Normal,
    ImmutableArray<byte> BoneIndices);
public sealed record MdlFaceData(Vector3 Position, uint Sign);
public sealed record MdlBoundingBox(Vector4 Minimum, Vector4 Maximum);
