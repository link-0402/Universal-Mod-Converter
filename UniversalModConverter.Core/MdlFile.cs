using System.Collections.Immutable;

namespace UniversalModConverter.Core;

/// <summary>
/// Checked reader and writer for an uncompressed Dawntrail MDL payload. A file nothing was
/// changed in writes back byte for byte. Changing a string or the mesh table writes the metadata
/// afresh in its canonical layout, which can move section offsets and recomputes padding and
/// bone-table arrays; the vertex and index data are kept. Mutations used by race conversion
/// are fixed-size, so writing never discards newer format data.
/// </summary>
public sealed partial class MdlFile
{
    public const uint Version5 = 0x01000005;
    public const uint Version6 = 0x01000006;
    private const int HeaderSize = 0x44;
    private const int VertexDeclarationSize = 17 * 8;

    private readonly byte[] _bytes;

    public MdlFileHeader Header { get; private init; } = null!;
    public MdlModelHeader ModelHeader { get; private set; } = null!;
    public ImmutableArray<MdlVertexDeclaration> VertexDeclarations { get; private set; }
    public ImmutableArray<string> Strings { get; private set; }
    public ImmutableArray<string> Attributes { get; private set; }
    public ImmutableArray<string> Materials { get; private set; }
    public ImmutableArray<string> Bones { get; private set; }
    public ImmutableArray<MdlElementId> ElementIds { get; private init; }
    public ImmutableArray<MdlLod> Lods { get; private set; }
    public ImmutableArray<MdlExtraLod> ExtraLods { get; private init; }
    public ImmutableArray<MdlMesh> Meshes { get; private set; }
    public ImmutableArray<MdlTerrainShadowMesh> TerrainShadowMeshes { get; private init; }
    public ImmutableArray<MdlSubmesh> Submeshes { get; private set; }
    public ImmutableArray<MdlTerrainShadowSubmesh> TerrainShadowSubmeshes { get; private init; }
    public ImmutableArray<MdlBoneTable> BoneTables { get; private init; }
    public ImmutableArray<MdlShape> Shapes { get; private set; }
    public ImmutableArray<MdlShapeMesh> ShapeMeshes { get; private set; }
    public ImmutableArray<MdlShapeValue> ShapeValues { get; private set; }
    public ImmutableArray<ushort> SubmeshBoneMap { get; private init; }
    public ImmutableArray<MdlNeckMorph> NeckMorphs { get; private set; }
    public ImmutableArray<MdlFaceData> FaceData { get; private set; }
    public MdlBoundingBox BoundingBox { get; private set; } = null!;
    public MdlBoundingBox ModelBoundingBox { get; private set; } = null!;
    public MdlBoundingBox WaterBoundingBox { get; private init; } = null!;
    public MdlBoundingBox VerticalFogBoundingBox { get; private init; } = null!;
    public ImmutableArray<MdlBoundingBox> BoneBoundingBoxes { get; private set; }
    public int DataOffset { get; private init; }
    public int BoundsOffset { get; private init; }
    private ushort StringTableUnknown { get; init; }
    private ImmutableArray<byte> MetadataTail { get; init; }
    private bool RequiresRebuild { get; set; }

    /// <summary>Where the shape-value table starts in the file, for edits made in place.</summary>
    private int ShapeValuesOffset { get; init; }

    /// <summary>True when the header announces neck morphs whose data the file does not contain.</summary>
    private bool NeckMorphDataMissing { get; init; }

    private int RadiusOffset { get; init; }
    private int FaceDataOffset { get; init; }

    /// <summary>Only <see cref="Read"/> makes one, and sets everything else.</summary>
    private MdlFile(byte[] bytes) => _bytes = bytes;

    /// <summary>The file as it stands now, read back once to make sure it is still a valid model.</summary>
    public byte[] Write()
    {
        if (RequiresRebuild) return WriteRebuilt(); // Reads its result back itself.
        var result = _bytes.ToArray();
        _ = Read(result);
        return result;
    }

    internal Span<byte> MutableBytes => _bytes;

    internal int VertexOffset(int lodIndex, int meshIndex, int stream, int vertexIndex)
    {
        var lod = Lods[lodIndex];
        var mesh = Meshes[meshIndex];
        return checked((int)lod.VertexDataOffset + (int)mesh.VertexBufferOffsets[stream]
            + vertexIndex * mesh.VertexBufferStrides[stream]);
    }
}

public sealed class UnsupportedMdlVersionException(uint version, string message) : Exception(message)
{
    public uint Version { get; } = version;
}
