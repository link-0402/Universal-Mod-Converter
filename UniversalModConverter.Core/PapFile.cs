using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;

namespace UniversalModConverter.Core;

/// <summary>
/// An FFXIV animation pack (.pap): a packed header, one info entry per animation, the
/// Havok animation container and one embedded timeline (TMLB) per animation. Layout
/// follows VFXEditor's PapFile/PapAnimation. Everything not explicitly edited, including
/// the Havok and timeline bytes, is preserved byte for byte.
/// </summary>
public sealed class PapFile
{
    /// <summary>
    /// One animation of the pack. The entry's face flag is not read: the game sets it on facial
    /// animations and on some body animations alike, so it does not tell them apart.
    /// </summary>
    public sealed record Entry(string Name, short Type, short Binding)
    {
        /// <summary>
        /// Facial animations (<c>cfxf_</c> expressions, <c>cfxb_</c> blinks, <c>cfxl_</c> lips)
        /// play on the face skeleton and only live in the face packs a body timeline names.
        /// </summary>
        public bool IsFacial => Type is 17 or 18 or 19 || Name.StartsWith("cfx", StringComparison.Ordinal);

        public bool IsBody => !IsFacial;
    }

    public const int MaxFileSize = 256 * 1024 * 1024;

    // Packed header: magic (4), version (4), count (2), model ID (2), model type and
    // variant (1 each), then the info, Havok and timeline offsets. There is no padding.
    private const int HeaderSize = 26;
    private const int InfoOffsetField = 14;
    private const int HavokOffsetField = 18;
    private const int TimelineOffsetField = 22;
    private const int EntrySize = 40;
    private const int NameSize = 32;

    private readonly byte[] _bytes;

    /// <summary>
    /// Reads <paramref name="data"/> in place rather than copying it: packs run to megabytes and
    /// are read several times per conversion. Nothing here writes to the array, since every edit
    /// returns a new one, and the caller must not change it afterwards either.
    /// </summary>
    public PapFile(byte[] data)
    {
        if (data.Length < HeaderSize || data.Length > MaxFileSize || !data.AsSpan(0, 4).SequenceEqual("pap "u8))
            throw new InvalidDataException("Not a PAP file, or its size is invalid.");
        if (ReadInt(data, 4) != 0x00020001) throw new InvalidDataException("Unsupported PAP version.");
        var count = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(8));
        var info = ReadInt(data, InfoOffsetField);
        HavokOffset = ReadInt(data, HavokOffsetField);
        TimelineOffset = ReadInt(data, TimelineOffsetField);
        if (count is < 1 or > 4096 || info < HeaderSize || (long)info + count * EntrySize > HavokOffset ||
            HavokOffset > TimelineOffset || TimelineOffset > data.Length)
            throw new InvalidDataException(
                $"PAP offsets or animation count are invalid (count={count}, info={info}, " +
                $"Havok={HavokOffset}, timeline={TimelineOffset}, size={data.Length}).");

        var entries = ImmutableArray.CreateBuilder<Entry>(count);
        for (var i = 0; i < count; i++)
        {
            var start = info + i * EntrySize;
            var name = data.AsSpan(start, NameSize);
            var end = name.IndexOf((byte)0);
            if (end < 1) throw new InvalidDataException("A PAP animation name is empty or unterminated.");
            var binding = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(start + 34));
            if (binding < 0) throw new InvalidDataException("A PAP binding index is negative.");
            entries.Add(new Entry(Encoding.UTF8.GetString(name[..end]),
                BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(start + 32)), binding));
        }

        Entries = entries.MoveToImmutable();
        _bytes = data;
    }

    public int HavokOffset { get; }

    public int TimelineOffset { get; }

    /// <summary>The skeleton the pack was authored for, e.g. 101 for c0101.</summary>
    public ushort ModelId => BinaryPrimitives.ReadUInt16LittleEndian(_bytes.AsSpan(10));

    /// <summary>0 human, 1 monster, 2 demihuman, 3 weapon.</summary>
    public byte ModelType => _bytes[12];

    public ImmutableArray<Entry> Entries { get; }

    public byte[] Havok => _bytes[HavokOffset..TimelineOffset];

    public byte[] ToArray() => _bytes.ToArray();

    /// <summary>The body animations of the pack with their entry indices.</summary>
    public IEnumerable<(Entry Entry, int Index)> BodyEntries
        => Entries.Select((entry, index) => (entry, index)).Where(e => e.entry.IsBody);

    /// <summary>The facial animations of the pack with their entry indices.</summary>
    public IEnumerable<(Entry Entry, int Index)> FaceEntries
        => Entries.Select((entry, index) => (entry, index)).Where(e => !e.entry.IsBody);

    /// <summary>The embedded timeline (a whole TMLB) of entry <paramref name="index"/>.</summary>
    public byte[] Timeline(int index)
    {
        if (index < 0 || index >= Entries.Length) throw new InvalidDataException($"PAP entry {index} does not exist.");
        var offset = TimelineOffset;
        for (var i = 0; ; i++)
        {
            if (offset < 0 || offset > _bytes.Length - 12 || !_bytes.AsSpan(offset, 4).SequenceEqual("TMLB"u8))
                throw new InvalidDataException("Invalid animation timeline header.");
            var length = ReadInt(_bytes, offset + 4);
            if (length < 12 || length > _bytes.Length - offset) throw new InvalidDataException("Invalid animation timeline size.");
            if (i == index) return _bytes[offset..(offset + length)];
            offset += length;
            // Timelines are aligned relative to the first one, not to zero.
            offset += (TimelineOffset - offset) & 3;
        }
    }

    /// <summary>
    /// Replaces the embedded timelines, one per entry, keeping everything before them. They are
    /// aligned relative to the first, as <see cref="Timeline"/> reads them; the last is not padded.
    /// </summary>
    public byte[] WithTimelines(IReadOnlyList<byte[]> timelines)
    {
        if (timelines.Count != Entries.Length) throw new InvalidDataException("Every animation needs exactly one timeline.");
        var footer = new MemoryStream();
        for (var i = 0; i < timelines.Count; i++)
        {
            if (timelines[i].Length < 12 || !timelines[i].AsSpan(0, 4).SequenceEqual("TMLB"u8))
                throw new InvalidDataException("An animation has no valid timeline.");
            footer.Write(timelines[i]);
            if (i + 1 < timelines.Count) footer.Write(new byte[(int)(-footer.Length & 3)]);
        }

        var result = new byte[checked(TimelineOffset + (int)footer.Length)];
        if (result.Length > MaxFileSize) throw new InvalidDataException("The rebuilt PAP exceeds the size limit.");
        _bytes.AsSpan(0, TimelineOffset).CopyTo(result);
        footer.GetBuffer().AsSpan(0, (int)footer.Length).CopyTo(result.AsSpan(TimelineOffset));
        _ = PapTimeline.ReadStrings(result); // every timeline, and nothing after them
        return result;
    }

    /// <summary>Replaces the Havok container, keeping the header, entries and timelines.</summary>
    public byte[] ReplaceHavok(byte[] havok)
    {
        if (havok.Length < 8 || havok.Length > MaxFileSize) throw new InvalidDataException("Invalid Havok container size.");
        // Keep the timelines' original alignment, including nonstandard padding of modded PAPs.
        var padding = (TimelineOffset - (HavokOffset + havok.Length)) & 3;
        var footer = checked(HavokOffset + havok.Length + padding);
        var result = new byte[checked(footer + _bytes.Length - TimelineOffset)];
        if (result.Length > MaxFileSize) throw new InvalidDataException("The rebuilt PAP exceeds the size limit.");
        _bytes.AsSpan(0, HavokOffset).CopyTo(result);
        havok.CopyTo(result, HavokOffset);
        _bytes.AsSpan(TimelineOffset).CopyTo(result.AsSpan(footer));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(TimelineOffsetField), footer);
        _ = new PapFile(result);
        return result;
    }

    /// <summary>Rewrites the declared skeleton. Every offset is unchanged.</summary>
    public byte[] WithModel(ushort modelId, byte modelType)
    {
        if (modelType > 3) throw new InvalidDataException("Unsupported PAP skeleton type.");
        var result = _bytes.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(10), modelId);
        result[12] = modelType;
        _ = new PapFile(result);
        return result;
    }

    /// <summary>
    /// Renames entries in place, keyed by entry index. The entry count, every offset and all
    /// Havok and timeline bytes are unchanged, so this cannot move a binding.
    /// </summary>
    public byte[] WithEntryNames(IReadOnlyDictionary<int, string> names)
    {
        if (names.Count == 0) throw new InvalidDataException("No PAP entry rename was supplied.");
        var info = ReadInt(_bytes, InfoOffsetField);
        var result = _bytes.ToArray();
        foreach (var (index, name) in names)
        {
            if (index < 0 || index >= Entries.Length) throw new InvalidDataException($"PAP entry {index} does not exist.");
            if (!PapTimeline.IsSafeMotionName(name)) throw new InvalidDataException($"'{name}' is not a valid animation name.");
            var encoded = Encoding.ASCII.GetBytes(name);
            // 32 bytes including the terminator, matching the reader's NUL scan.
            if (encoded.Length > NameSize - 1) throw new InvalidDataException($"The animation name '{name}' is too long.");
            var start = info + index * EntrySize;
            result.AsSpan(start, NameSize).Clear();
            encoded.CopyTo(result.AsSpan(start));
        }
        _ = new PapFile(result);
        return result;
    }

    internal static int ReadInt(byte[] data, int offset)
    {
        if (offset < 0 || offset > data.Length - 4) throw new InvalidDataException("Resource offset is out of bounds.");
        return BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
    }
}
