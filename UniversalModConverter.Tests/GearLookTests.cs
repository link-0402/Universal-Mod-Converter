using System.Text.Json.Nodes;
using UniversalModConverter.Core;

/// <summary>Which variants of a mod's gear item convert to the same thing, and so are one root.</summary>
internal static class GearLookTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("A variant the mod points at another's look is one root with it", ModMakesSame),
        ("Variants that look different stay apart", DifferentStayApart),
        ("An option that changes one variant keeps it apart", OptionKeepsApart),
        ("An IMC group that only sets attributes keeps variants of different game looks apart", AttributeGroupKeepsApart),
    ];

    private static readonly GearItem Legs = new(GearSlot.Legs, 245, 1);

    // Variant 1 shows material 1, variant 2 material 2, and variant 2 has a sound of its own.
    private static readonly Dictionary<ushort, ImcEntry> Vanilla = new()
    {
        [1] = new ImcEntry(1, 0, 0x3FF, 0, 0, 0),
        [2] = new ImcEntry(2, 0, 0x3FF, 5, 0, 0),
    };

    private static string Imc(int variant, int material)
        => $$$"""{"Type":"Imc","Manipulation":{"Entry":{"MaterialId":{{{material}}},"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1023,"SoundId":0},"PrimaryId":245,"SecondaryId":0,"Variant":{{{variant}}},"ObjectType":"Equipment","EquipSlot":"Legs","BodySlot":"Unknown"}}""";

    private static PenumbraMod Mod(string defaultManipulations, string groups = "[]")
        => PenumbraMod.FromJson(JsonNode.Parse(
            $$$"""{"FileVersion":4,"Name":"Shorts","DefaultData":{"Files":{},"FileSwaps":{},"Manipulations":[{{{defaultManipulations}}}]},"Groups":{{{groups}}}}""")!.AsObject());

    private static bool Same(PenumbraMod mod)
        => GearLook.Of(mod, Vanilla, Legs).SameAs(GearLook.Of(mod, Vanilla, Legs with { Variant = 2 }));

    private static void ModMakesSame()
        // The sound stays the target's in a conversion, so it does not tell variants apart.
        => Assert.True(Same(Mod(Imc(2, 1))), "variant 2 shows material 1 like variant 1");

    private static void DifferentStayApart()
    {
        Assert.True(!Same(Mod(string.Empty)), "the game's own looks differ");
        Assert.True(!Same(Mod(Imc(2, 3))), "the mod gives variant 2 a third look");
    }

    private static void OptionKeepsApart()
    {
        var groups = $$$"""[{"Name":"Colour","Type":"Single","DefaultSettings":0,"Options":[{"Name":"Red","Files":{},"Manipulations":[{{{Imc(2, 4)}}}]}]}]""";
        Assert.True(!Same(Mod(Imc(2, 1), groups)), "an option gives variant 2 material 4");
    }

    private static void AttributeGroupKeepsApart()
    {
        static string Group(bool onlyAttributes)
            => $$$"""[{"Type":"Imc","Name":"Parts","AllVariants":true,"OnlyAttributes":{{{(onlyAttributes ? "true" : "false")}}},"Identifier":{"PrimaryId":245,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Legs","BodySlot":"Unknown"},"DefaultEntry":{"MaterialId":1,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":1,"SoundId":0},"Options":[]}]""";
        // Default gives both variants one look. The group wins over it and shows each the game's own material, 1 and 2.
        var both = $"{Imc(1, 1)},{Imc(2, 1)}";
        Assert.True(!Same(Mod(both, Group(onlyAttributes: true))), "the group gives each variant the game's material");
        Assert.True(Same(Mod(both, Group(onlyAttributes: false))), "the group gives both variants its own entry");
    }
}
