using System.Buffers.Binary;
using System.Text;
using UniversalModConverter.Core;
using static TestAssets;

/// <summary>Materials, metadata tables, and the paths inside files.</summary>
internal static class FileFormatTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("EQDP packed entry relocation", TestEqdp),
        ("Binary path extraction and rewrite", TestBinaryPaths),
        ("Binary rewrite rejects length changes", TestBinaryLength),
        ("MTRL length-changing string rebuild", TestMtrlRebuild),
        ("MTRL textures flagged for DirectX 11 go by their '--' path", TestMtrlDx11Textures),
        ("TexTools-style equipment/accessory path retargeting", TestGearPaths),
        ("Hair material sharing and skin references", TestCharacterMaterialPaths),
        ("A binary path rewrite changes whole strings, whatever their casing", BinaryRewriteWholeStrings),
        ("Malformed paths and files are refused with an InvalidDataException", MalformedInputIsRefused),
        ("Pre-1.7 mods are rejected with a readable message", OutdatedFormatRejected),
        ("Game metadata parsers (IMC, EQDP, EQP)", MetadataParsers),
    ];

    private static void TestEqdp()
    {
        const ushort entry = 0b10_01_11_00_10;
        var moved = GameMetadata.RepositionEqdp(entry, GearSlot.Head, GearSlot.Feet);
        Assert.Equal(2, (moved >> 8) & 3);
        Assert.Equal(0, moved & 3);
        Assert.Equal((entry >> 2) & 0x3f, (moved >> 2) & 0x3f);
        Assert.Equal((ushort)0, GameMetadata.RepositionEqdp(0, GearSlot.Body, GearSlot.Legs));
    }

    private static void TestBinaryPaths()
    {
        var source = "chara/equipment/e0123/model/c0101e0123_top.mdl";
        var target = "chara/accessory/a0456/model/c0101a0456_ear.mdl";
        var bytes = Encoding.ASCII.GetBytes($"noise\0{source}\0tail");
        var paths = BinaryPathRewriter.ExtractPaths(bytes);
        Assert.Equal(source, paths.Single());
        if (source.Length != target.Length) throw new Exception("Test paths must be equal length.");
        var rewritten = BinaryPathRewriter.Rewrite(bytes, new Dictionary<string, string> { [source] = target });
        Assert.True(Encoding.ASCII.GetString(rewritten).Contains(target, StringComparison.Ordinal));
    }

    private static void TestBinaryLength()
    {
        var source = "chara/x/a0001_ear.tex";
        var bytes = Encoding.ASCII.GetBytes(source + "\0");
        Assert.Throws<InvalidDataException>(() => BinaryPathRewriter.Rewrite(bytes,
            new Dictionary<string, string> { [source] = source + "x" }));
    }

    private static void TestMtrlRebuild()
    {
        const string source = "chara/equipment/e0123/texture/c0101e0123_dwn_d.tex";
        const string target = "chara/equipment/e0456/texture/c0101e0456_dwn_top_d.tex";
        var bytes = TestAssets.BuildMtrl([source], ["uv1", "colorset"], "character.shpk", [0xaa, 0xbb, 0xcc], 7);
        var rewritten = StructuredPathRewriter.Rewrite("test.mtrl", bytes,
            new Dictionary<string, string> { [source] = target });

        Assert.Equal((ushort)rewritten.Length, BinaryPrimitives.ReadUInt16LittleEndian(rewritten.AsSpan(4)));
        Assert.Equal(target, BinaryPathRewriter.ExtractPaths(rewritten).Single());
        Assert.True(Encoding.UTF8.GetString(rewritten).Contains("uv1\0colorset\0character.shpk\0",
            StringComparison.Ordinal));
        Assert.True(rewritten.AsSpan(rewritten.Length - 3).SequenceEqual(new byte[] { 0xaa, 0xbb, 0xcc }));
    }

    // Older materials flag a texture instead of naming its DirectX 11 file: the game puts "--" before the name itself.
    private static void TestMtrlDx11Textures()
    {
        const string plain = "chara/equipment/e0100/texture/v01_c0201e0100_top_n.tex";
        const string asked = "chara/equipment/e0100/texture/--v01_c0201e0100_top_n.tex";
        var bytes = TestAssets.BuildMtrl([plain], ["uv1", "colorset"], "character.shpk", [0xaa, 0xbb], 7);
        Assert.Equal(plain, MtrlFile.ReadTexturePaths(bytes).Single());
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), 0x8007);
        Assert.Equal(asked, MtrlFile.ReadTexturePaths(bytes).Single());

        // Moved to another "--" path the flag stays, and the material holds the name without the dashes.
        var moved = MtrlFile.RewritePaths(bytes, new Dictionary<string, string> { [asked] = asked.Replace("0100", "0300") });
        Assert.Equal(asked.Replace("0100", "0300"), MtrlFile.ReadTexturePaths(moved).Single());
        Assert.Equal((ushort)0x8007, BinaryPrimitives.ReadUInt16LittleEndian(moved.AsSpan(18)));
        Assert.True(Encoding.UTF8.GetString(moved).Contains(plain.Replace("0100", "0300"), StringComparison.Ordinal));
        // Moved to a path without them the flag has to go, or the game would ask for the dashes again.
        var unflagged = MtrlFile.RewritePaths(bytes, new Dictionary<string, string> { [asked] = plain });
        Assert.Equal(plain, MtrlFile.ReadTexturePaths(unflagged).Single());
        Assert.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(unflagged.AsSpan(18)));
        // The path without the dashes is not one this material asks for.
        Assert.Equal(asked, MtrlFile.ReadTexturePaths(MtrlFile.RewritePaths(bytes, new Dictionary<string, string> { [plain] = "x.tex" })).Single());
    }

    private static void TestGearPaths()
    {
        var source = new GearPathEndpoint(false, 123, "top");
        var target = new GearPathEndpoint(true, 456, "ear");
        Assert.Equal("chara/accessory/a0456/model/c0101a0456_ear.mdl",
            GearPaths.RewriteGamePath(
                "chara/equipment/e0123/model/c0101e0123_top.mdl", source, target));
        Assert.Equal("chara/accessory/a0456/material/v0001/mt_c0101a0456_ear_a.mtrl",
            GearPaths.RewriteGamePath(
                "chara/equipment/e0123/material/v0001/mt_c0101e0123_top_a.mtrl", source, target));
        Assert.Equal("/mt_c0101a0456_dwn_ear_a.mtrl",
            GearPaths.RewriteOwnedReference("/mt_c0101e0123_dwn_a.mtrl", source, target));

        var sameRootTarget = new GearPathEndpoint(false, 123, "glv");
        Assert.Equal("chara/equipment/e0123/model/c0101e0123_glv.mdl",
            GearPaths.RewriteGamePath(
                "chara/equipment/e0123/model/c0101e0123_top.mdl", source, sameRootTarget));
        Assert.True(!GearPaths.RewriteGamePath("chara/equipment/e0123/e0123.imc", source, sameRootTarget)
            .Contains("e0123_glv.imc", StringComparison.Ordinal));
    }

    private static void TestCharacterMaterialPaths()
    {
        var source = new CustomizationPathEndpoint(AssetKind.Hair, 501, 120);
        var target = new CustomizationPathEndpoint(AssetKind.Hair, 1801, 120);
        Assert.Equal(new CustomizationPathEndpoint(AssetKind.Hair, 101, 120),
            CustomizationPaths.GetHairMaterialEndpoint(source));
        Assert.Equal(new CustomizationPathEndpoint(AssetKind.Hair, 201, 120),
            CustomizationPaths.GetHairMaterialEndpoint(target));
        Assert.Equal(
            "chara/human/c0201/obj/hair/h0120/material/v0001/mt_c0201h0120_c1801_a.mtrl",
            CustomizationPaths.Rewrite(
                "chara/human/c0101/obj/hair/h0120/material/v0001/mt_c0101h0120_c0501_a.mtrl",
                source, target));
        Assert.Equal("/mt_c0201h0120_c1801_a.mtrl",
            CustomizationPaths.RewriteOwnedReference("/mt_c0101h0120_c0501_a.mtrl", source, target));
        Assert.Equal("/mt_c0401b0001_a.mtrl",
            CustomizationPaths.FixSkinMaterialReference("/mt_c0101b0099_a.mtrl", 1001));
        Assert.Equal("/mt_c0101b0099_a.mtrl",
            CustomizationPaths.FixSkinMaterialReference("/mt_c0101b0099_a.mtrl", 701));
        Assert.Equal("/mt_c1801b0001_b.mtrl",
            CustomizationPaths.FixSkinMaterialReference("/mt_c0201b0007_b.mtrl", 1801));
        // A body the target's skin race has as well keeps its ID.
        Assert.Equal("/mt_c0901b0091_a.mtrl",
            CustomizationPaths.FixSkinMaterialReference("/mt_c0101b0091_a.mtrl", 901));
        Assert.Equal("/mt_c1701b0001_a.mtrl",
            CustomizationPaths.FixSkinMaterialReference("/mt_c0101b0091_a.mtrl", 1701));
    }

    private static void BinaryRewriteWholeStrings()
    {
        // The same path in another casing is the same path to the game; the tail of a longer string is not it.
        var input = Encoding.ASCII.GetBytes("chara/a/x.tex\0CHARA/A/X.TEX\0zchara/a/x.tex\0");
        var output = BinaryPathRewriter.Rewrite(input,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["chara/a/x.tex"] = "chara/b/x.tex" });
        Assert.Equal("chara/b/x.tex\0chara/b/x.tex\0zchara/a/x.tex\0", Encoding.ASCII.GetString(output));
    }

    private static void MalformedInputIsRefused()
    {
        using var mod = new TempDir();
        // A NUL in a mod-local path cannot name a file; callers that skip such paths catch InvalidDataException.
        Assert.Throws<InvalidDataException>(() => PathSafety.ResolveRelative(mod.Path, "a\0b.tex"));
        // Digits of another script are no race code, so the path is not an animation path.
        Assert.True(!PapPath.TryParse("chara/human/c١٢٣٤/animation/a0001/bt_common/emote/pose01_loop.pap", out _),
            "Arabic-Indic digits are no race");
        Assert.True(PapPath.TryParse("chara/human/c0101/animation/a0001/bt_common/emote/pose01_loop.pap", out var path) && path.Race == 101);
        // A property written twice in meta.json is reported as a bad mod, not as a crash.
        mod.File("meta.json", Encoding.UTF8.GetBytes("""{"FileVersion":4,"Name":"A","Name":"B"}"""));
        Assert.Throws<InvalidDataException>(() => PenumbraMod.Load(mod.Path));
    }

    /// <summary>Penumbra migrated every mod to FileVersion 4 on the 1.7 release, so the
    /// converter reads only that layout and says so in words the user can act on.</summary>
    private static void OutdatedFormatRejected()
    {
        using var dir = new TempDir();
        dir.Json("meta.json", """{"FileVersion":3,"Name":"Old","Custom":1}""");
        dir.Json("default_mod.json", """{"Name":"","Priority":0,"Files":{"a/b.tex":"b.tex"},"FileSwaps":{},"Manipulations":[]}""");
        dir.Json("group_001_colors.json", """{"Name":"Colors","Type":"Multi","Options":[{"Name":"A","Files":{"c.tex":"c.tex"}}]}""");

        var thrown = Assert.Throws<OutdatedModFormatException>(() => PenumbraMod.Load(dir.Path));
        Assert.True(thrown.Message.Contains("Open it in Penumbra"), thrown.Message);

        // A version newer than we understand is a different failure, and must not claim to be old.
        dir.Json("meta.json", """{"FileVersion":5,"Name":"New"}""");
        Assert.True(Assert.Throws<InvalidDataException>(() => PenumbraMod.Load(dir.Path)).Message.Contains("newer"));
    }

    private static void MetadataParsers()
    {
        var imc = Imc(3, 5, (v, part) => new ImcEntry((byte)v, 0, (ushort)(0x10 + part), 5, 0, 0));
        var rows = GameMetadata.ReadImc(imc, 1);
        Assert.Equal(3, rows.Count);
        Assert.Equal(new ImcEntry(2, 0, 0x11, 5, 0, 0), rows[1].Entry);

        var eqdp = Eqdp((300, 0b1100_0000), (7, 3));
        Assert.Equal((ushort)0b1100_0000, GameMetadata.ReadEqdp(eqdp, 300));
        Assert.Equal((ushort)3, GameMetadata.ReadEqdp(eqdp, 7));
        Assert.Equal((ushort)0, GameMetadata.ReadEqdp(eqdp, 8));
        Assert.True(GameMetadata.EqdpHasModel(0b1100_0000, GearSlot.Legs));
        Assert.Equal((ushort)0b11_0000, GameMetadata.RepositionEqdp(0b1100, GearSlot.Body, GearSlot.Hands));

        var eqp = Eqp((1, 0x1234), (300, 0xABCDEF));
        Assert.Equal(0x1234UL, GameMetadata.ReadExpandedEntry(eqp, 1, 0));
        Assert.Equal(0xABCDEFUL, GameMetadata.ReadExpandedEntry(eqp, 300, 0));
        Assert.Equal(0x1234UL, GameMetadata.ReadExpandedEntry(eqp, 0, 0));
        Assert.Equal(99UL, GameMetadata.ReadExpandedEntry(eqp, 9000, 99));

        var gmp = GameMetadata.GmpToJson(0b11 | (5UL << 2) | (6UL << 12) | (7UL << 22) | (0x9UL << 32) | (0x4UL << 36));
        Assert.Equal(5, gmp["RotationA"]!.GetValue<ushort>());
        Assert.Equal(7, gmp["RotationC"]!.GetValue<ushort>());
        Assert.Equal(4, gmp["UnknownB"]!.GetValue<byte>());
    }
}
