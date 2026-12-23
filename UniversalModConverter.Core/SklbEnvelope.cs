using System.Buffers.Binary;

namespace UniversalModConverter.Core;

/// <summary>Validates an FFXIV SKLB container and extracts its embedded Havok payload.</summary>
public static class SklbEnvelope
{
    private const uint Magic = 0x736B6C62;
    private const ushort Version12 = 0x3132;
    private const ushort Version13 = 0x3133;

    public static int GetHavokOffset(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != Magic)
            throw new InvalidDataException("Invalid SKLB magic or truncated header.");

        var version = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]);
        var offset = version switch
        {
            Version12 when bytes.Length >= 12 => BinaryPrimitives.ReadUInt16LittleEndian(bytes[10..]),
            Version13 when bytes.Length >= 16 => BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]),
            Version12 or Version13 => throw new InvalidDataException("SKLB header is truncated."),
            _ => throw new InvalidDataException($"Unsupported SKLB container version 0x{version:X4}."),
        };
        if (offset <= 0 || offset >= bytes.Length)
            throw new InvalidDataException("SKLB Havok offset is outside the file.");
        return offset;
    }

    public static byte[] ExtractHavok(ReadOnlySpan<byte> bytes)
        => bytes[GetHavokOffset(bytes)..].ToArray();
}
