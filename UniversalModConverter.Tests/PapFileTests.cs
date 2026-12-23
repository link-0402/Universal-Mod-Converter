using System.Buffers.Binary;
using System.Text;
using UniversalModConverter.Core;
using static AnimationAssets;

/// <summary>Animation packs and timelines as files, and what their paths say.</summary>
internal static class PapFileTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("PAP header, entries and Havok replacement", PapRoundTrip),
        ("PAP entry and timeline motion renames", PapRenames),
        ("Animation game paths and idle slots", PathsAndSlots),
        ("Dances are known by their main timeline's key, and the emote list's filter keeps its kind", EmoteKinds),
        ("A face played by a C009 counts, and a face pack may sit in a folder", TimelineFaceNames),
        ("Timelines are rebuilt in the game's layout, with faces added", TimelineEditing),
    ];

    private static void PapRoundTrip()
    {
        var bytes = BuildPap([("cbem_pose03_1lp", 0)], model: 101, havokSize: 21);
        var pap = new PapFile(bytes);
        Assert.Equal((ushort)101, pap.ModelId);
        Assert.Equal(1, pap.Entries.Length);
        Assert.Equal("cbem_pose03_1lp", pap.Entries[0].Name);
        Assert.True(pap.Entries[0].IsBody);

        var replaced = new PapFile(pap.ReplaceHavok(new byte[50]));
        Assert.True(replaced.Havok.Length - 50 is >= 0 and < 4, "The Havok section keeps only alignment padding.");
        Assert.Equal(pap.TimelineOffset % 4, replaced.TimelineOffset % 4);
        Assert.Equal(["cbem_pose03_1lp"], PapTimeline.ReadStrings(replaced.ToArray()).Select(s => s.Value));

        var retargeted = new PapFile(pap.WithModel(1101, 0));
        Assert.Equal((ushort)1101, retargeted.ModelId);
        Assert.Throws<InvalidDataException>(() => _ = new PapFile(bytes[..30]));
    }

    private static void PapRenames()
    {
        var bytes = BuildPap([("cbem_pose03_1lp", 0), ("cfxf_smile", 1)]);
        var pap = new PapFile(bytes);
        Assert.Equal(1, pap.BodyEntries.Count());
        // The flag the game sets on facial entries is set on some body animations too.
        var dogeza = BuildPap([("cbem_dogeza", 0)]);
        // The face flag, set on a body animation as the game sometimes does.
        BinaryPrimitives.WriteInt32LittleEndian(dogeza.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(dogeza.AsSpan(14)) + 36), 1);
        Assert.True(new PapFile(dogeza).Entries[0].IsBody, "the face flag alone does not make a facial animation");

        // Shorter: the timeline shrinks, keeping nothing of the old name.
        var shorter = PapTimeline.RenameMotions(new PapFile(bytes).WithEntryNames(new Dictionary<int, string> { [0] = "jmn" }),
            new Dictionary<string, string> { ["cbem_pose03_1lp"] = "jmn" });
        Assert.Equal("jmn", new PapFile(shorter).Entries[0].Name);
        Assert.Equal(["jmn", "cfxf_smile"], PapTimeline.ReadStrings(shorter).Select(s => s.Value));
        Assert.True(!Encoding.ASCII.GetString(new PapFile(shorter).Timeline(0)).Contains("pose03"), "no trace of the old name");
        Assert.Equal(new PapFile(bytes).Timeline(1), new PapFile(shorter).Timeline(1));

        // Longer: its timeline grows, the following timeline stays readable.
        var name = "cbem_pose03_much_longer_name";
        var longer = PapTimeline.RenameMotions(new PapFile(bytes).WithEntryNames(new Dictionary<int, string> { [0] = name }),
            new Dictionary<string, string> { ["cbem_pose03_1lp"] = name });
        Assert.Equal([name, "cfxf_smile"], PapTimeline.ReadStrings(longer).Select(s => s.Value));
        Assert.True(longer.Length > bytes.Length, "The longer name must grow the timeline.");
        foreach (var i in new[] { 0, 1 })
        {
            var timeline = new PapFile(longer).Timeline(i);
            Assert.Equal(timeline, TmbTimeline.Parse(timeline).ToArray());
        }

        // A timeline with an entry of unknown layout is patched in place instead.
        var unknown = Timeline("cbem_pose03_1lp");
        "C999"u8.CopyTo(unknown.AsSpan(12)); // over the TMDH header, which holds no pointer
        Assert.Throws<InvalidDataException>(() => TmbTimeline.Parse(unknown));
        var patched = PapTimeline.RenameMotions(pap.WithTimelines([unknown, pap.Timeline(1)]),
            new Dictionary<string, string> { ["cbem_pose03_1lp"] = "jmn" });
        Assert.Equal(["jmn", "cfxf_smile"], PapTimeline.ReadStrings(patched).Select(s => s.Value));

        Assert.Throws<InvalidDataException>(() => PapTimeline.RenameMotions(bytes, new Dictionary<string, string> { ["missing"] = "x" }));
        Assert.Throws<InvalidDataException>(() => new PapFile(bytes).WithEntryNames(new Dictionary<int, string> { [0] = "bad/name" }));
    }

    private static void PathsAndSlots()
    {
        Assert.True(PapPath.TryParse(Loop3, out var path));
        Assert.Equal((ushort)101, path.Race);
        Assert.Equal("a0001/bt_common/emote/pose03_loop", path.Location);
        Assert.Equal("chara/human/c1101/animation/a0001/bt_common/emote/pose03_loop.pap", path.WithRace(1101).GamePath);
        Assert.True(PapPath.TryParse("chara/human/c0101/animation/f0001/nonresident/smile.pap", out var smile) && smile.IsFacial,
            "A facial expression's pack parses, as facial.");
        Assert.True(!path.IsFacial, "Body animations are not facial.");
        Assert.Equal("resident/idle", AnimationKeys.PapKey("normal/idle"));

        Assert.True(IdleSlots.TryDescribe("emote/j_pose02_start", out var family, out var index, out var start));
        Assert.Equal("ground", family);
        Assert.Equal(2, index);
        Assert.True(start);
        Assert.True(IdleSlots.TryDescribe("resident/idle", out family, out index, out _));
        Assert.Equal(("standing", 0), (family, index));
        Assert.True(!IdleSlots.TryDescribe("emote/b_pose01_loop", out _, out _, out _), "Unknown families are not idles.");

        var existing = new HashSet<string> { "resident/idle", "emote/pose01_loop", "emote/pose01_start", "emote/pose02_loop" };
        var slots = IdleSlots.Discover(IdleSlots.GetFamily("standing")!, existing.Contains);
        Assert.Equal([0, 1, 2], slots.Select(s => s.Index));
        Assert.Equal("emote/pose01_start", slots[1].StartKey);
        Assert.Equal(null, slots[2].StartKey);

        // Lying in bed (game files of c0101, 2026-11-29): /Sleep's loop and start are the base slot.
        Assert.True(IdleSlots.TryDescribe("emote/l_pose01_loop", out family, out index, out start));
        Assert.Equal(("lying", 1, false), (family, index, start));
        Assert.True(IdleSlots.TryDescribe("emote/bed_liedown_start", out family, out index, out start));
        Assert.Equal(("lying", 0, true), (family, index, start));
        Assert.Equal(false, LoopRoles.IsStart("a0001/bt_common/emote/bed_liedown_loop"));
        var lying = new HashSet<string> { "emote/bed_liedown_loop", "emote/bed_liedown_start", "emote/l_pose01_loop",
            "emote/l_pose01_start", "emote/l_pose02_loop", "emote/l_pose02_start" };
        slots = IdleSlots.Discover(IdleSlots.GetFamily("lying")!, lying.Contains);
        Assert.Equal([0, 1, 2], slots.Select(s => s.Index));
        Assert.Equal("emote/bed_liedown_start", slots[0].StartKey);
        Assert.Equal("emote/l_pose02_start", slots[2].StartKey);
        Assert.Equal(null, IdleSlots.Discover(IdleSlots.GetFamily("chair")!, new HashSet<string> { "emote/sit" }.Contains)[0].StartKey);
    }

    private static void EmoteKinds()
    {
        Assert.True(EmoteGroups.IsDance("emote/dance01"), "A key under emote/dance is a dance.");
        Assert.True(EmoteGroups.IsDance("emote_sp/sp44"), "Little Ladies' Dance is listed by key.");
        Assert.True(EmoteGroups.IsDance("emote_sp/sp10_loop"), "A cheer is listed by key.");
        Assert.True(EmoteGroups.IsDance("emote/loop_emot19_loop"), "Hum moves to a rhythm and is listed by key.");
        Assert.True(EmoteGroups.IsDance("emote/act_emot42"), "Twirl plays once and is listed by key.");
        Assert.True(!EmoteGroups.IsDance("emote/cheer"), "Plain Cheer is no dance.");
        Assert.True(!EmoteGroups.IsDance("emote/loop_emot14_loop"), "Box is no dance.");
        Assert.True(!EmoteGroups.IsDance("emote/sit"), "Sitting is no dance.");
        Assert.True(!EmoteGroups.IsDance("emote/pose01_loop"), "A Change Pose idle is no dance.");
        Assert.True(!EmoteGroups.IsDance(string.Empty), "No main timeline is no dance.");

        // A looping dance, a one-shot dance, a looping emote and a one-shot emote, in that order.
        (bool Dance, bool Loops)[] emotes = [(true, true), (true, false), (false, true), (false, false)];
        bool[] Kept(EmoteFilter filter) => [.. emotes.Select(e => EmoteGroups.Matches(filter, e.Dance, e.Loops))];
        Assert.Equal([true, true, true, true], Kept(EmoteFilter.All));
        Assert.Equal([true, true, false, false], Kept(EmoteFilter.Dances));
        Assert.Equal([false, false, true, true], Kept(EmoteFilter.Others));
        Assert.Equal([true, false, true, false], Kept(EmoteFilter.Looping));
        Assert.Equal([false, true, false, true], Kept(EmoteFilter.OneShot));
    }

    /// <summary>
    /// Timelines taken apart and written back come out byte for byte, whether built here or
    /// taken from real animations: j_pose02 (a face and its pack) and a dance with a sound.
    /// Adding a face gives the body's track a C010 lasting as long as the body, and a pack
    /// header placed where the game keeps it.
    /// </summary>
    private static void TimelineFaceNames()
    {
        // The game plays a face from a C010; some timelines play it from a C009, and it is a face all the same.
        Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(Timeline("cfxf_smile")).Faces);
        Assert.True(!TmbTimeline.Parse(Timeline("cbem_joy")).Faces.Any(), "a body animation plays no face");

        // The game's packs sit in folders too (f0002/nonresident/emot/upset.pap).
        var timeline = TmbTimeline.Parse(Timeline("cbem_joy"));
        timeline.FacePack = "emot/upset";
        Assert.Equal("emot/upset", TmbTimeline.Parse(timeline.ToArray()).FacePack);
        foreach (var bad in new[] { "", "/upset", "emot/", "emot//upset", "../upset", "emot/../upset", "a b" })
            Assert.Throws<InvalidDataException>(() => timeline.FacePack = bad);
    }

    private static void TimelineEditing()
    {
        const string jpose02 =
            "544d4c42d700000007000000544d4448100000000100000046000300544d50500c00000090000000544d414c100000007c00000001000000" +
            "544d41431c0000000200000000000000000000006e00000001000000544d54521800000003000000540000000200000000000000" +
            "433030391800000004000000a0000000000000004600000043303130280000000500" +
            "00000a000000000000000000000000000000000000004000000000000000" +
            "0200030004000500736d696c65006362656d5f6a5f706f736530325f326c7000636678665f736d696c6500";
        const string dance =
            "544d4c422901000009000000544d44481000000001000000b4000300544d414c10000000cc00000001000000" +
            "544d41431c000000020000000000000000000000be00000003000000544d54521800000003000000a80000000100000000000000" +
            "544d54521800000004000000920000000100000000000000544d545218000000050000007c0000000100000000000000" +
            "433030391800000006000000e80100000000000066000000" +
            "433031302800000007000000e80100000000000001000000000000000000803f5f00000000000000" +
            "433036332000000008000000ffffffff0000000042000000000000000300000002000300040005000600070008006362656d5f" +
            "64616e636531395f326c7000636678665f736d696c6500736f756e642f6c6f6c6f2e73636400";
        foreach (var hex in new[] { jpose02, dance })
        {
            var real = Convert.FromHexString(hex);
            Assert.Equal(real, TmbTimeline.Parse(real).ToArray());
            Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(real).Faces);
        }
        Assert.Equal("smile", TmbTimeline.Parse(Convert.FromHexString(jpose02)).FacePack);

        var built = Timeline("cbem_joy", duration: 57);
        var timeline = TmbTimeline.Parse(built);
        Assert.Equal(built, timeline.ToArray());
        Assert.True(timeline.FacePack == null && !timeline.Faces.Any(), "a plain body animation");

        timeline.AddFace("cbem_joy", "cfxf_smile");
        timeline.FacePack = "smile";
        var edited = timeline.ToArray();
        var again = TmbTimeline.Parse(edited);
        Assert.Equal(edited, again.ToArray());
        Assert.Equal(["cbem_joy", "cfxf_smile"], again.Motions);
        Assert.Equal("smile", again.FacePack);
        // The pack header follows TMDH and its name comes first among the strings, as the game writes them.
        var text = Encoding.ASCII.GetString(edited);
        Assert.Equal("TMPP", text.Substring(28, 4));
        Assert.True(text.EndsWith("smile\0cbem_joy\0cfxf_smile\0", StringComparison.Ordinal), "strings in item order");

        // The C010: next id, on the body's track, as long as the body, time control from frame 0 to 1.
        var c010 = text.IndexOf("C010", StringComparison.Ordinal);
        Assert.Equal((short)5, BinaryPrimitives.ReadInt16LittleEndian(edited.AsSpan(c010 + 8)));
        Assert.Equal(57, BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(c010 + 12)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(c010 + 20)));
        Assert.Equal(1f, BinaryPrimitives.ReadSingleLittleEndian(edited.AsSpan(c010 + 28)));
        var track = text.IndexOf("TMTR", StringComparison.Ordinal);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(track + 16)));

        Assert.Throws<InvalidDataException>(() => TmbTimeline.Parse(built).AddFace("cbem_other", "cfxf_smile"));

        // Entries that all point at one long id list would take many times the file's size.
        const int entries = 4, ids = 4096;
        var crafted = new byte[12 + entries * 16 + ids * 2];
        "TMLB"u8.CopyTo(crafted);
        BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(4), crafted.Length);
        BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(8), entries);
        for (var i = 0; i < entries; i++)
        {
            var at = 12 + i * 16;
            "TMAL"u8.CopyTo(crafted.AsSpan(at));
            BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(at + 4), 16);
            BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(at + 8), 12 + entries * 16 - (at + 8));
            BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(at + 12), ids);
        }
        Assert.Throws<InvalidDataException>(() => TmbTimeline.Parse(crafted));
    }
}
