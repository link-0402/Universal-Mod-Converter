using System.Buffers.Binary;
using System.Text;

namespace UniversalModConverter.Core;

/// <summary>
/// Minimal lossless MTRL string-block rewriter. The data following the string
/// block is preserved byte-for-byte; only string offsets, sizes, and requested
/// strings are rebuilt, matching the part of TexTools' MTRL save path needed by
/// dependency-root cloning.
/// </summary>
public static class MtrlFile
{
    private const int HeaderSize = 16;
    private const int Signature = 0x01030000;

    /// <summary>
    /// A texture flagged with this is asked for with "--" before its file name (the DirectX 11
    /// variant of older materials), which is the path a mod redirects.
    /// </summary>
    private const ushort Dx11Flag = 0x8000;

    /// <summary>
    /// Returns the texture paths (the first string group) of a material as the game asks for them:
    /// with the "--" its flag stands for, where it has one.
    /// </summary>
    public static IReadOnlyList<string> ReadTexturePaths(byte[] input)
    {
        if (input.Length < HeaderSize) throw new InvalidDataException("MTRL header is truncated.");
        if (BinaryPrimitives.ReadInt32LittleEndian(input) != Signature)
            throw new InvalidDataException("Unsupported MTRL signature.");
        var stringBlockSize = BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(8));
        var textureCount = input[12];
        var stringCount = textureCount + input[13] + input[14];
        var stringBlockStart = HeaderSize + stringCount * 4;
        var stringBlockEnd = stringBlockStart + stringBlockSize;
        if (stringBlockEnd > input.Length)
            throw new InvalidDataException("MTRL string block extends beyond the file.");
        var result = new List<string>(textureCount);
        for (var index = 0; index < textureCount; index++)
        {
            var offset = BinaryPrimitives.ReadInt16LittleEndian(input.AsSpan(HeaderSize + index * 4));
            if (offset < 0 || offset >= stringBlockSize)
                throw new InvalidDataException("MTRL string offset is outside the string block.");
            result.Add(Requested(ReadString(input, stringBlockStart + offset, stringBlockEnd), IsDx11(input, index)));
        }
        return result;
    }

    /// <summary>
    /// Replaces strings of a material. Textures go by the paths <see cref="ReadTexturePaths"/>
    /// gives; one asked for by its flag keeps the flag where the new name starts with "--" too.
    /// </summary>
    public static byte[] RewritePaths(byte[] input, IReadOnlyDictionary<string, string> replacements)
    {
        if (input.Length < HeaderSize) throw new InvalidDataException("MTRL header is truncated.");
        if (BinaryPrimitives.ReadInt32LittleEndian(input) != Signature)
            throw new InvalidDataException("Unsupported MTRL signature.");

        var stringBlockSize = BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(8));
        var shaderNameOffset = BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(10));
        var textureCount = input[12];
        var mapCount = input[13];
        var colorSetCount = input[14];
        var stringCount = checked(textureCount + mapCount + colorSetCount);
        var stringBlockStart = checked(HeaderSize + stringCount * 4);
        var stringBlockEnd = checked(stringBlockStart + stringBlockSize);
        if (stringBlockEnd > input.Length)
            throw new InvalidDataException("MTRL string block extends beyond the file.");
        if (shaderNameOffset >= stringBlockSize)
            throw new InvalidDataException("MTRL shader-name offset is outside the string block.");

        var strings = new string[stringCount];
        for (var index = 0; index < stringCount; index++)
        {
            var offset = BinaryPrimitives.ReadInt16LittleEndian(input.AsSpan(HeaderSize + index * 4));
            if (offset < 0 || offset >= stringBlockSize)
                throw new InvalidDataException("MTRL string offset is outside the string block.");
            strings[index] = ReadString(input, stringBlockStart + offset, stringBlockEnd);
        }
        var shaderName = ReadString(input, stringBlockStart + shaderNameOffset, stringBlockEnd);

        using var stringStream = new MemoryStream();
        using (var writer = new BinaryWriter(stringStream, Encoding.UTF8, leaveOpen: true))
        {
            var offsets = new short[stringCount];
            var unflagged = new List<int>();
            for (var index = 0; index < strings.Length; index++)
            {
                offsets[index] = checked((short)stringStream.Position);
                var dx11 = index < textureCount && IsDx11(input, index);
                if (!dx11 || !replacements.TryGetValue(Requested(strings[index], dx11), out var replacement))
                {
                    WriteString(writer, dx11 ? strings[index] : Replace(strings[index], replacements));
                    continue;
                }
                var name = replacement.LastIndexOf('/') + 1;
                if (replacement.AsSpan(name).StartsWith("--")) replacement = replacement.Remove(name, 2);
                else unflagged.Add(index);
                WriteString(writer, replacement);
            }
            var newShaderNameOffset = checked((ushort)stringStream.Position);
            WriteString(writer, Replace(shaderName, replacements));
            while ((stringStream.Length & 3) != 0) writer.Write((byte)0);

            if (stringStream.Length > ushort.MaxValue)
                throw new InvalidDataException("Rewritten MTRL string block is too large.");

            var newLength = checked(stringBlockStart + (int)stringStream.Length + input.Length - stringBlockEnd);
            if (newLength > ushort.MaxValue)
                throw new InvalidDataException("Rewritten MTRL exceeds the format's file-size limit.");

            var output = new byte[newLength];
            input.AsSpan(0, stringBlockStart).CopyTo(output);
            stringStream.GetBuffer().AsSpan(0, (int)stringStream.Length).CopyTo(output.AsSpan(stringBlockStart));
            input.AsSpan(stringBlockEnd).CopyTo(output.AsSpan(stringBlockStart + (int)stringStream.Length));

            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4), checked((ushort)newLength));
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(8), checked((ushort)stringStream.Length));
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(10), newShaderNameOffset);
            for (var index = 0; index < offsets.Length; index++)
                BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(HeaderSize + index * 4), offsets[index]);
            foreach (var index in unflagged)
                BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(HeaderSize + index * 4 + 2),
                    (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(HeaderSize + index * 4 + 2)) & ~Dx11Flag));
            return output;
        }
    }

    private static bool IsDx11(byte[] input, int texture)
        => (BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(HeaderSize + texture * 4 + 2)) & Dx11Flag) != 0;

    private static string Requested(string path, bool dx11) => dx11 ? path.Insert(path.LastIndexOf('/') + 1, "--") : path;

    private static string ReadString(byte[] input, int start, int end)
    {
        var terminator = start;
        while (terminator < end && input[terminator] != 0) terminator++;
        if (terminator == end) throw new InvalidDataException("MTRL string is unterminated.");
        return Encoding.UTF8.GetString(input, start, terminator - start);
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        writer.Write(Encoding.UTF8.GetBytes(value));
        writer.Write((byte)0);
    }

    private static string Replace(string value, IReadOnlyDictionary<string, string> replacements)
        => replacements.TryGetValue(value, out var replacement) ? replacement : value;
}
