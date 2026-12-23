using System.Buffers.Binary;

namespace UniversalModConverter.Core;

/// <summary>Reader for the game's compact extra-skeleton template tables.</summary>
public static class ExtraSkeletonTable
{
    public static bool TryGet(ReadOnlySpan<byte> bytes, ushort race, ushort setId, out ushort skeletonId)
    {
        skeletonId = 0;
        foreach (var entry in Entries(bytes))
        {
            if (entry.Race != race || entry.SetId != setId) continue;
            skeletonId = entry.Skeleton;
            return true;
        }
        return false;
    }

    /// <summary>The skeletons the table names for <paramref name="race"/>, lowest first.</summary>
    public static IReadOnlyList<ushort> Skeletons(ReadOnlySpan<byte> bytes, ushort race)
        => [.. Entries(bytes).Where(e => e.Race == race && e.Skeleton != 0).Select(e => e.Skeleton).Distinct().Order()];

    /// <summary>Every entry of the table, in its order: which skeleton the model <c>SetId</c> has on a race (0: none).</summary>
    public static IReadOnlyList<(ushort Race, ushort SetId, ushort Skeleton)> Entries(ReadOnlySpan<byte> bytes)
    {
        var count = Count(bytes);
        // The set and race of each entry come first, then the skeletons of all of them.
        var entries = new (ushort Race, ushort SetId, ushort Skeleton)[count];
        for (var i = 0; i < count; i++)
            entries[i] = (BinaryPrimitives.ReadUInt16LittleEndian(bytes[(4 + i * 4 + 2)..]),
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[(4 + i * 4)..]),
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[(4 + count * 4 + i * 2)..]));
        return entries;
    }

    /// <summary>How many entries the table has, once its header is checked against its length.</summary>
    private static int Count(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4) throw new InvalidDataException("EST header is truncated.");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (count > 1_000_000 || 4UL + count * 6UL > (ulong)bytes.Length)
            throw new InvalidDataException("EST entry table is truncated or invalid.");
        return (int)count;
    }
}
