using System.Buffers.Binary;
using System.Text;

/// <summary>Animation packs, timelines and load tables made for the tests.</summary>
internal static class AnimationAssets
{
    internal const string Loop3 = "chara/human/c0101/animation/a0001/bt_common/emote/pose03_loop.pap";
    internal const string Start3 = "chara/human/c0101/animation/a0001/bt_common/emote/pose03_start.pap";
    internal const string Loop5 = "chara/human/c0101/animation/a0001/bt_common/emote/pose05_loop.pap";
    internal const string Start5 = "chara/human/c0101/animation/a0001/bt_common/emote/pose05_start.pap";
    internal const string Idle0 = "chara/human/c0101/animation/a0001/bt_common/resident/idle.pap";

    /// <summary>
    /// A load table as the game lays one out, over <paramref name="names"/> in bt_common, with the
    /// remaps given per race: (race, name) borrows (lender, set, folder).
    /// </summary>
    internal static byte[] LoadTable(string[] names, params (ushort Race, string Name, ushort Lender)[] borrows)
        => LoadTable(names, ["bt_common", "bt_other"], borrows.Select(b => (b.Race, b.Name, b.Lender, (ushort)1, "bt_common")).ToArray());

    internal static byte[] LoadTable(string[] names, string[] folders, (ushort Race, string Name, ushort Lender, ushort Set, string Folder)[] borrows)
    {
        const int groupSize = 4, recordSize = 168, bits = 8;
        var folderBlob = new MemoryStream();
        var folderAt = new Dictionary<string, int>();
        foreach (var folder in folders)
        {
            folderAt[folder] = (int)folderBlob.Position;
            folderBlob.Write(Encoding.ASCII.GetBytes(folder + "\0"));
        }
        var nameBlob = new MemoryStream();
        var nameAt = new int[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            nameAt[i] = (int)nameBlob.Position;
            nameBlob.Write(Encoding.ASCII.GetBytes(names[i] + "\0"));
        }

        // One record per borrowing race, for set a0001; the groups it remaps get all four slots.
        var races = borrows.Select(b => b.Race).Distinct().Order().ToList();
        var groupCount = (names.Length + groupSize - 1) / groupSize;
        var records = new MemoryStream();
        var remaps = new MemoryStream();
        var nextGroup = 0;
        foreach (var race in races)
        {
            var mine = borrows.Where(b => b.Race == race).ToDictionary(b => Array.IndexOf(names, b.Name));
            var record = new byte[recordSize];
            BinaryPrimitives.WriteUInt32LittleEndian(record, race);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), (ushort)nextGroup);
            for (var group = 0; group < groupCount; group++)
            {
                if (!mine.Keys.Any(entry => entry / groupSize == group)) continue;
                record[bits + group / 8] |= (byte)(1 << group % 8);
                for (var slot = 0; slot < groupSize; slot++)
                {
                    var remap = new byte[8];
                    if (mine.TryGetValue(group * groupSize + slot, out var borrow))
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(remap, borrow.Lender);
                        BinaryPrimitives.WriteUInt16LittleEndian(remap.AsSpan(4), borrow.Set);
                        BinaryPrimitives.WriteUInt16LittleEndian(remap.AsSpan(6), (ushort)folderAt[borrow.Folder]);
                    }
                    else
                    {
                        // The other slots of a remapped group load the race's own file.
                        BinaryPrimitives.WriteUInt32LittleEndian(remap, race);
                        BinaryPrimitives.WriteUInt16LittleEndian(remap.AsSpan(4), 1);
                        BinaryPrimitives.WriteUInt16LittleEndian(remap.AsSpan(6), (ushort)folderAt["bt_common"]);
                    }
                    remaps.Write(remap);
                }
                nextGroup++;
            }
            records.Write(record);
        }

        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        var entries = 16 + names.Length * 12;
        var foldersOffset = (int)(entries + records.Length + remaps.Length);
        writer.Write((ushort)names.Length);
        writer.Write((ushort)races.Count);
        writer.Write(0);
        writer.Write(foldersOffset);
        writer.Write(foldersOffset + (int)folderBlob.Length);
        for (var i = 0; i < names.Length; i++)
        {
            writer.Write(0);
            writer.Write(folderAt["bt_common"]);
            writer.Write(nameAt[i]);
        }
        writer.Write(records.ToArray());
        writer.Write(remaps.ToArray());
        writer.Write(folderBlob.ToArray());
        writer.Write(nameBlob.ToArray());
        return stream.ToArray();
    }

    /// <summary>A PAP whose Havok section is opaque bytes and whose timelines each play their own entry.</summary>
    internal static byte[] BuildPap((string Name, int Face)[] entries, ushort model = 101, int havokSize = 16,
        Func<string, byte[]>? timeline = null)
    {
        const int header = 26;
        var info = header;
        var havok = info + entries.Length * 40;
        var timelines = entries.Select(e => timeline?.Invoke(e.Name) ?? Timeline(e.Name)).ToList();
        var timelineOffset = havok + havokSize;
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        writer.Write("pap "u8);
        writer.Write(0x00020001);
        writer.Write((short)entries.Length);
        writer.Write(model);
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write(info);
        writer.Write(havok);
        writer.Write(timelineOffset);
        for (var i = 0; i < entries.Length; i++)
        {
            var name = new byte[32];
            Encoding.ASCII.GetBytes(entries[i].Name).CopyTo(name, 0);
            writer.Write(name);
            writer.Write((short)(entries[i].Face != 0 ? 17 : 0)); // facial animations are type 17
            writer.Write((short)i);
            writer.Write(entries[i].Face);
        }
        writer.Write(Enumerable.Range(0, havokSize).Select(i => (byte)i).ToArray());
        for (var i = 0; i < timelines.Count; i++)
        {
            writer.Write(timelines[i]);
            if (i + 1 < timelines.Count) writer.Write(new byte[(int)((timelineOffset - stream.Position) & 3)]);
        }
        return stream.ToArray();
    }

    /// <summary>
    /// A timeline as the game lays one out: TMDH, TMAL, one actor (TMAC) with one track (TMTR)
    /// playing <paramref name="motion"/> in a C009 (and <paramref name="sound"/> in a C063), then
    /// the id lists and the strings.
    /// </summary>
    internal static byte[] Timeline(string motion, int duration = 40, string? sound = null)
    {
        const int tmal = 28, tmac = 44, tmtr = 72, c009 = 96, c063 = 120;
        var lists = sound == null ? 120 : 152;
        var text = lists + (sound == null ? 6 : 8);
        var name = Encoding.ASCII.GetBytes(motion + "\0");
        var soundName = sound == null ? [] : Encoding.ASCII.GetBytes(sound + "\0");
        var bytes = new byte[text + name.Length + soundName.Length];
        void Item(int at, string magic, int size, short id = -1)
        {
            Encoding.ASCII.GetBytes(magic).CopyTo(bytes, at);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at + 4), size);
            if (id >= 0) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(at + 8), id);
        }
        // Pointers count from their item's start + 8; lists carry their length after the pointer.
        void Pointer(int item, int field, int target, int count = -1)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(item + field), target - (item + 8));
            if (count >= 0) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(item + field + 4), count);
        }

        "TMLB"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), sound == null ? 5 : 6);
        Item(12, "TMDH", 16, 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(12 + 12), (short)duration);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(12 + 14), 3);
        Item(tmal, "TMAL", 16);
        Pointer(tmal, 8, lists, 1);
        Item(tmac, "TMAC", 28, 2);
        Pointer(tmac, 20, lists + 2, 1);
        Item(tmtr, "TMTR", 24, 3);
        Pointer(tmtr, 12, lists + 4, sound == null ? 1 : 2);
        Item(c009, "C009", 24, 4);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(c009 + 12), duration);
        Pointer(c009, 20, text);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(lists), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(lists + 2), 3);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(lists + 4), 4);
        name.CopyTo(bytes, text);
        if (sound != null)
        {
            Item(c063, "C063", 32, 5);
            Pointer(c063, 20, text + name.Length);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(lists + 6), 5);
            soundName.CopyTo(bytes, text + name.Length);
        }
        return bytes;
    }

    /// <summary>A standalone action timeline (bare TMLB) whose C010 entry plays <paramref name="motion"/>.</summary>
    internal static byte[] ActionTimeline(string motion)
    {
        var text = Encoding.ASCII.GetBytes(motion + "\0");
        var bytes = new byte[12 + 36 + text.Length];
        "TMLB"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 1);
        "C010"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 36);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12 + 32), 48 - (12 + 8));
        text.CopyTo(bytes, 48);
        return bytes;
    }
}
