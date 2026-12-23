using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;

namespace UniversalModConverter.Core;

/// <summary>A string an embedded timeline points at, with the byte position it lives at.</summary>
public readonly record struct TimelineString(string Magic, int Position, string Value, int Field, int Anchor)
{
    /// <summary>C009 and C010 name the animation (PAP entry) the timeline plays.</summary>
    public bool IsMotion => Magic is "C009" or "C010";
}

/// <summary>
/// Reads and renames the motion names of a PAP's embedded timelines. Moving an animation
/// into another slot takes three coordinated changes: the file lands at the destination
/// game path, the PAP entry is renamed, and the embedded timeline's C009/C010 motion name
/// is renamed to match. Miss the last one and the destination timeline plays nothing.
/// </summary>
public static class PapTimeline
{
    public static bool IsSafeMotionName(string name) => name.Length is > 0 and < 256 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    /// <summary>
    /// A face pack's name: motion names, one per folder level (<c>emot/upset</c>, <c>resident/face</c>),
    /// none of them empty or a dot that would step out of the folder.
    /// </summary>
    public static bool IsSafePackName(string name) => name.Length is > 0 and < 256 &&
        name.Split('/').All(part => part is not ("." or "..") && IsSafeMotionName(part));

    /// <summary>Every string referenced by every embedded timeline, in file order.</summary>
    public static List<TimelineString> ReadStrings(byte[] pap)
    {
        var file = new PapFile(pap);
        var strings = new List<TimelineString>();
        var offset = file.TimelineOffset;
        for (var i = 0; i < file.Entries.Length; i++)
        {
            offset = checked(offset + ReadTimeline(pap, offset, strings));
            if (i + 1 < file.Entries.Length) offset += (file.TimelineOffset - offset) & 3;
        }
        if (offset != pap.Length) throw new InvalidDataException("The PAP has unrecognized bytes after its timelines.");
        return strings;
    }

    /// <summary>The strings of a standalone action timeline (<c>chara/action/*.tmb</c>), a bare TMLB.</summary>
    public static List<TimelineString> ReadActionTimeline(byte[] tmb)
    {
        var strings = new List<TimelineString>();
        if (ReadTimeline(tmb, 0, strings) != tmb.Length)
            throw new InvalidDataException("The action timeline has unrecognized bytes after its entries.");
        return strings;
    }

    /// <summary>
    /// Rewrites motion names inside the embedded timelines.
    /// <para>
    /// Each timeline is rebuilt with its new names by <see cref="TmbTimeline"/>, in the layout
    /// the game and VFXEditor use, so no old name is left behind. Swapping a numbered idle with
    /// its family's base member changes the name's length a lot: <c>jmn</c> and
    /// <c>cbem_pose03_2lp</c> are nothing like the same length.
    /// </para>
    /// <para>
    /// A timeline that cannot be taken apart (damaged, or with an entry of an unknown layout) is
    /// patched instead: a name that fits is written over the old one, a longer one is appended
    /// to the end of the timeline and its entry re-pointed there. String displacements are
    /// relative to their own entry, so this never moves another one.
    /// </para>
    /// </summary>
    public static byte[] RenameMotions(byte[] pap, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0) throw new InvalidDataException("No timeline motion rename was supplied.");
        foreach (var (from, to) in renames)
            if (from.Length == 0 || !IsSafeMotionName(to))
                throw new InvalidDataException($"'{from}' → '{to}' is not a valid timeline motion rename.");

        var file = new PapFile(pap);
        var timelines = new List<byte[]>();
        var replaced = 0;
        for (var i = 0; i < file.Entries.Length; i++)
        {
            var original = file.Timeline(i);
            TmbTimeline? parsed;
            try
            {
                parsed = TmbTimeline.Parse(original);
            }
            catch (InvalidDataException)
            {
                parsed = null;
            }

            if (parsed != null)
            {
                var count = parsed.RenameMotions(renames);
                replaced += count;
                timelines.Add(count == 0 ? original : parsed.ToArray());
            }
            else
            {
                timelines.Add(PatchMotions(original, renames, out var count));
                replaced += count;
            }
        }
        if (replaced == 0) throw new InvalidDataException("The animation's timeline does not reference the motion being renamed.");

        var result = file.WithTimelines(timelines);
        Verify(pap, result, renames);
        return result;
    }

    /// <summary>Renames motions in place in a timeline <see cref="TmbTimeline"/> cannot read.</summary>
    private static byte[] PatchMotions(byte[] original, IReadOnlyDictionary<string, string> renames, out int replaced)
    {
        replaced = 0;
        var sites = new List<TimelineString>();
        ReadTimeline(original, 0, sites);
        var timeline = new MemoryStream();
        timeline.Write(original);
        foreach (var site in sites)
        {
            if (!site.IsMotion || !renames.TryGetValue(site.Value, out var name)) continue;
            replaced++;
            if (name.Length <= site.Value.Length)
            {
                var buffer = timeline.GetBuffer();
                for (var c = 0; c < name.Length; c++) buffer[site.Position + c] = (byte)name[c];
                buffer[site.Position + name.Length] = 0;
                continue;
            }
            var appended = (int)timeline.Length;
            timeline.Write(Encoding.ASCII.GetBytes(name));
            timeline.WriteByte(0);
            BinaryPrimitives.WriteInt32LittleEndian(timeline.GetBuffer().AsSpan(site.Field), appended - site.Anchor);
        }

        var bytes = timeline.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
        return bytes;
    }

    /// <summary>
    /// Re-reads the result and requires that it differs from the input only by the rename.
    /// This turns "displacements are entry-relative" from an assumption into a checked
    /// post-condition, and catches padding or length headers that no longer add up.
    /// </summary>
    private static void Verify(byte[] before, byte[] after, IReadOnlyDictionary<string, string> renames)
    {
        var expected = ReadStrings(before)
            .Select(s => (s.Magic, Value: s.IsMotion && renames.TryGetValue(s.Value, out var name) ? name : s.Value))
            .ToList();
        var actual = ReadStrings(after).Select(s => (s.Magic, s.Value)).ToList();
        if (!expected.SequenceEqual(actual))
            throw new InvalidDataException("Renaming the animation's timeline changed more than the motion name.");
    }

    private static int ReadTimeline(byte[] bytes, int start, List<TimelineString> strings)
    {
        if (start < 0 || start > bytes.Length - 12 || !bytes.AsSpan(start, 4).SequenceEqual("TMLB"u8))
            throw new InvalidDataException("Invalid animation timeline header.");
        var length = PapFile.ReadInt(bytes, start + 4);
        var entries = PapFile.ReadInt(bytes, start + 8);
        if (length < 12 || length > bytes.Length - start || entries is < 0 or > 65536)
            throw new InvalidDataException("Invalid animation timeline size.");
        var end = start + length;
        var cursor = start + 12;
        for (var i = 0; i < entries; i++)
        {
            if (cursor > end - 8) throw new InvalidDataException("Truncated animation timeline entry.");
            var magic = Encoding.ASCII.GetString(bytes, cursor, 4);
            var size = PapFile.ReadInt(bytes, cursor + 4);
            if (size < 8 || size > end - cursor) throw new InvalidDataException($"Invalid {magic} timeline entry size.");
            // The same layouts TmbTimeline edits with, so a check reads every string an edit may touch.
            var field = TmbTimeline.StringField(magic);
            if (field >= 0 && field <= size - 4)
            {
                var displacement = PapFile.ReadInt(bytes, cursor + field);
                if (displacement != 0)
                {
                    var position = (long)cursor + 8 + displacement;
                    if (position < start || position >= end) throw new InvalidDataException($"Invalid {magic} string offset.");
                    var value = TmbTimeline.ReadString(bytes, (int)position, end);
                    if (value.Length > 0) strings.Add(new TimelineString(magic, (int)position, value, cursor + field, cursor + 8));
                }
            }
            cursor += size;
        }
        return length;
    }
}
