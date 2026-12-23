using System.Text;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using static TestAssets;

/// <summary>A new mod of only what was converted: what it keeps of the mod it was made from.</summary>
internal static class KeepOnlyTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("A new mod of only a converted hair keeps its redirects, metadata and files", CustomizationKeepOnly),
        ("A new mod of a hair leaves out a texture outside the mod folder", KeepOnlyTextureOutside),
        ("A new mod of a hair leaves out a material outside the mod folder and keeps the one inside", KeepOnlyMaterialOutside),
        ("A new mod of a hair keeps its own material alone where another item's lies outside", KeepOnlyOtherMaterialOutside),
        ("A kept material outside the mod folder does not stand for the one inside", KeepOnlyOwnMaterialOutside),
        ("A published mod may lead out of its folder only where its source did", PublishedDefinition),
    ];

    /// <summary>
    /// A hair converted in a copy of its mod, with the rest of the mod still in it: the new mod
    /// keeps the converted hair's paths in the options they are in, the source's textures its
    /// unchanged material still loads, its own extra skeleton (entry and files) and shape switch, and the files
    /// those paths load. Another hair, its metadata, a group holding only that, an IMC group and
    /// the files nothing loads any more go.
    /// </summary>
    private static void CustomizationKeepOnly()
    {
        using var mod = new TempDir();
        const string model = "chara/human/c1401/obj/hair/h0135/model/c1401h0135_hir.mdl";
        const string material = "chara/human/c0201/obj/hair/h0135/material/v0001/mt_c0201h0135_c1401_hir_b.mtrl";
        const string texture = "chara/human/c0201/obj/hair/h0135/texture/c0201h0135_hir_b_norm.tex";
        const string other = "chara/human/c1801/obj/hair/h0144/model/c1801h0144_hir.mdl";
        const string otherMaterial = "chara/human/c0201/obj/hair/h0144/material/v0001/mt_c0201h0144_hir_b.mtrl";
        const string shared = "chara/human/c0201/obj/hair/h0144/texture/c0201h0144_hir_b_norm.tex";
        // The extra skeleton the hair's EST entry names, and the one the other hair's names.
        const string skeleton = "chara/human/c1401/skeleton/hair/h0005/skl_c1401h0005.sklb";
        const string otherSkeleton = "chara/human/c1801/skeleton/hair/h0007/skl_c1801h0007.sklb";
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{G1}}}","Name":"Hairs","DefaultData":{
              "Files":{"{{{model}}}":"m/hair.mdl","{{{material}}}":"m/b.mtrl","{{{other}}}":"v/hair.mdl",
                       "{{{otherMaterial}}}":"m/b.mtrl","{{{skeleton}}}":"s/hair.sklb","{{{otherSkeleton}}}":"s/viera.sklb"},
              "FileSwaps":{"chara/human/c1801/obj/hair/h0144/texture/x.tex":"{{{texture}}}"},
              "Manipulations":[
                {"Type":"Est","Manipulation":{"Entry":5,"Gender":"Female","Race":"AuRa","SetId":135,"Slot":"Hair"}},
                {"Type":"Est","Manipulation":{"Entry":7,"Gender":"Female","Race":"Viera","SetId":144,"Slot":"Hair"}},
                {"Type":"Shp","Manipulation":{"Entry":true,"Slot":"Hair","Id":135,"Shape":"shp_a","GenderRaceCondition":1401}},
                {"Type":"Shp","Manipulation":{"Entry":true,"Slot":"Hair","Id":135,"Shape":"shp_b","GenderRaceCondition":1801}},
                {"Type":"Rsp","Manipulation":{"Entry":1.0,"SubRace":"Raen","Attribute":"BustMaxX"}}]},
             "Groups":[
               {"Name":"Colour","Type":"Single","Options":[
                 {"Name":"Dark","Files":{"{{{texture}}}":"t/dark.tex"}},
                 {"Name":"Viera only","Files":{"chara/human/c1801/obj/hair/h0144/texture/n.tex":"t/viera.tex"}}]},
               {"Name":"Highlights","Type":"Single","Options":[
                 {"Name":"Ombre","Files":{"{{{shared}}}":"t/ombre.tex"}},{"Name":"Roots","Files":{"{{{shared}}}":"t/roots.tex"}}]},
               {"Name":"Viera","Type":"Multi","Options":[
                 {"Name":"Ears","Files":{"chara/human/c1801/obj/zear/z0001/model/c1801z0001_zer.mdl":"v/ear.mdl"}}]},
               {"Name":"Variant","Type":"Imc","Identifier":{"PrimaryId":1,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Head","BodySlot":"Unknown"},
                "DefaultEntry":{"MaterialId":1},"Options":[{"Name":"On","AttributeMask":1}]}]}
            """);
        foreach (var file in new[] { "m/hair.mdl", "v/hair.mdl", "v/ear.mdl", "t/dark.tex", "t/viera.tex", "t/ombre.tex", "t/roots.tex", "readme.txt", "s/hair.sklb", "s/viera.sklb" })
            mod.File(file, Encoding.ASCII.GetBytes(file));
        mod.File("m/b.mtrl", Mtrl(shared));

        CustomizationOutput.KeepOnly(mod.Path, [model, material, texture], new CustomizationPathEndpoint(AssetKind.Hair, 1401, 135));

        var result = PenumbraMod.Load(mod.Path);
        Assert.Equal($"{model}, {material}, {skeleton}", string.Join(", ", result.Default.FileEntries().Select(e => e.Key)));
        Assert.True(result.Default.FileSwaps == null, "the other hair's swap is left out");
        Assert.Equal("Est|Shp", string.Join("|", result.Default.Manipulations!.OfType<JsonObject>().Select(m => Json.GetString(m["Type"]))));
        Assert.Equal("Colour, Highlights", string.Join(", ", result.Groups.Select(g => g.Name)));
        Assert.Equal($"{texture} | ", string.Join(" | ", result.Groups[0].Containers.Select(c => string.Join(",", c.FileEntries().Select(e => e.Key)))));
        var files = Directory.EnumerateFiles(mod.Path, "*", SearchOption.AllDirectories)
            .Select(f => System.IO.Path.GetRelativePath(mod.Path, f).Replace(System.IO.Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal);
        Assert.Equal("m/b.mtrl, m/hair.mdl, meta.json, s/hair.sklb, t/dark.tex, t/ombre.tex, t/roots.tex", string.Join(", ", files));
        Assert.True(!Directory.Exists(System.IO.Path.Combine(mod.Path, "v")), "an emptied folder is removed");
    }

    private const string Hair = "chara/human/c0201/obj/hair/h0005/";
    private const string HairModel = Hair + "model/c0201h0005_hir.mdl";
    private const string HairMaterial = Hair + "material/v0001/mt_c0201h0001_hir_a.mtrl";
    private const string OtherMaterial = "chara/human/c0201/obj/hair/h0103/material/v0001/mt_c0201h0001_hir_a.mtrl";

    /// <summary>
    /// What <see cref="CustomizationOutput.KeepOnly"/> leaves of a mod with <paramref name="files"/>, in a folder with a file
    /// "outside" beside it, and what it threw.
    /// </summary>
    private static (string[] Redirects, string[] Files, Exception? Thrown) KeptOf((string Key, string Local)[] files, string[] keys)
    {
        using var directory = new TempDir();
        directory.Json("mod/meta.json", new JsonObject
        {
            ["FileVersion"] = 4, ["Name"] = "Hair", ["DefaultData"] = new JsonObject { ["Files"] = FileMap(files) },
        }.ToJsonString());
        directory.File("mod/hair.mdl", TestAssets.CreateMdl(material: "/mt_c0201h0001_hir_a.mtrl"));
        directory.File("mod/a.mtrl", TestAssets.BuildMtrl(Hair + "texture/in.tex", Hair + "texture/out.tex", Hair + "texture/absolute.tex"));
        directory.File("mod/in.tex", [1]);
        directory.File("outside", [2]);
        var mod = Path.Combine(directory.Path, "mod");
        Exception? thrown = null;
        try { CustomizationOutput.KeepOnly(mod, keys, new CustomizationPathEndpoint(AssetKind.Hair, 201, 5)); }
        catch (InvalidDataException ex) { thrown = ex; }
        Assert.True(File.Exists(Path.Combine(directory.Path, "outside")), "nothing outside the mod folder is touched");
        return (Redirects(PenumbraMod.Load(mod).Default),
            [.. Directory.EnumerateFiles(mod, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(mod, f)).Order(StringComparer.Ordinal)], thrown);
    }

    private static void KeepOnlyTextureOutside()
    {
        var kept = KeptOf([(HairModel, "hair.mdl"), (HairMaterial, "a.mtrl"), (Hair + "texture/in.tex", "in.tex"),
            (Hair + "texture/out.tex", @"..\outside"), (Hair + "texture/absolute.tex", @"C:\outside")], [HairModel]);
        Assert.Equal(null, kept.Thrown);
        Assert.Equal(new[] { $"{HairModel} > hair.mdl", $"{HairMaterial} > a.mtrl", $"{Hair}texture/in.tex > in.tex" }, kept.Redirects);
        Assert.Equal(new[] { "a.mtrl", "hair.mdl", "in.tex", "meta.json" }, kept.Files);
    }

    private static void KeepOnlyMaterialOutside()
    {
        var kept = KeptOf([(HairModel, "hair.mdl"), (HairMaterial, @"..\outside"), (OtherMaterial, "a.mtrl")], [HairModel]);
        Assert.Equal(null, kept.Thrown);
        Assert.Equal(new[] { $"{HairModel} > hair.mdl", $"{OtherMaterial} > a.mtrl" }, kept.Redirects);
    }

    private static void KeepOnlyOtherMaterialOutside()
    {
        var kept = KeptOf([(HairModel, "hair.mdl"), (HairMaterial, "a.mtrl"), (OtherMaterial, @"..\outside")], [HairModel, HairMaterial]);
        Assert.Equal(null, kept.Thrown);
        Assert.Equal(new[] { $"{HairModel} > hair.mdl", $"{HairMaterial} > a.mtrl" }, kept.Redirects);
    }

    /// <summary>
    /// The conversion names the model's own material, but no file of the mod's is there: that redirect is left out, and the
    /// other hair's of that name, which may still be the one the model loads, stays.
    /// </summary>
    private static void KeepOnlyOwnMaterialOutside()
    {
        var kept = KeptOf([(HairModel, "hair.mdl"), (HairMaterial, @"..\outside"), (OtherMaterial, "a.mtrl")], [HairModel, HairMaterial]);
        Assert.Equal(null, kept.Thrown);
        Assert.Equal(new[] { $"{HairModel} > hair.mdl", $"{OtherMaterial} > a.mtrl" }, kept.Redirects);
        Assert.Equal(new[] { "a.mtrl", "hair.mdl", "meta.json" }, kept.Files);
    }

    private static void PublishedDefinition()
    {
        using var directory = new TempDir();
        void Define(string mod, string name, params (string Key, string Local)[] files) => directory.Json($"{mod}/meta.json", new JsonObject
        {
            ["FileVersion"] = 4, ["Name"] = name, ["DefaultData"] = new JsonObject { ["Files"] = FileMap(files) },
        }.ToJsonString());
        string At(string mod) => Path.Combine(directory.Path, mod);

        Define("source", "Mod", ("a.tex", @"..\outside.tex"));
        Define("same", "Mod", ("a.tex", "../outside.tex"), ("b.tex", "b.tex"));
        ModDefinitionCheck.Validate(At("same"), At("source"));
        Define("added", "Mod", ("a.tex", @"..\outside.tex"), ("b.tex", @"..\other.tex"));
        Assert.True(Assert.Throws<InvalidDataException>(() => ModDefinitionCheck.Validate(At("added"), At("source"))).Message.EndsWith(@"..\other.tex"),
            "a path the conversion made is refused");
        Assert.Throws<InvalidDataException>(() => ModDefinitionCheck.Validate(At("same")));
        Define("nameless", " ");
        Assert.Throws<InvalidDataException>(() => ModDefinitionCheck.Validate(At("nameless"), At("source")));
    }
}
