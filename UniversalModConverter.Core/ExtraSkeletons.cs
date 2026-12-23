namespace UniversalModConverter.Core;

/// <summary>
/// A kind of extra skeleton a race loads beside its base one, by number: for a hair, a face, head gear or body
/// gear. An EST table in the game (<see cref="ExtraSkeletonTable"/>), or an Est manipulation, says which number goes with which model.
/// </summary>
/// <param name="Folder">The folder the skeletons of the kind lie in.</param>
/// <param name="Letter">What stands before the number, in the folder and in the file name.</param>
/// <param name="Table">The game's EST table for the kind.</param>
public sealed record ExtraSkeletons(string Folder, char Letter, string Table)
{
    public static ExtraSkeletons Hair { get; } = new("hair", 'h', "chara/xls/charadb/hairskeletontemplate.est");
    public static ExtraSkeletons Face { get; } = new("face", 'f', "chara/xls/charadb/faceskeletontemplate.est");
    public static ExtraSkeletons Head { get; } = new("met", 'm', "chara/xls/charadb/extra_met.est");
    public static ExtraSkeletons Body { get; } = new("top", 't', "chara/xls/charadb/extra_top.est");

    /// <summary>The kind a customization loads, or null for one without an extra skeleton. Viera ears hang off the race's face skeleton.</summary>
    public static ExtraSkeletons? Of(AssetKind kind) => kind switch
    {
        AssetKind.Hair => Hair,
        AssetKind.Face or AssetKind.VieraEar => Face,
        _ => null,
    };

    /// <summary>The kind an item in <paramref name="slot"/> loads, or null for a slot without one.</summary>
    public static ExtraSkeletons? Of(GearSlot slot) => slot switch
    {
        GearSlot.Head => Head,
        GearSlot.Body => Body,
        _ => null,
    };

    /// <summary>The folder of one skeleton and its physics, with the slash at its end.</summary>
    public string Directory(ushort race, int id) => $"chara/human/c{race:D4}/skeleton/{Folder}/{Letter}{id:D4}/";

    public string Skeleton(ushort race, int id) => $"{Directory(race, id)}skl_c{race:D4}{Letter}{id:D4}.sklb";

    public string Physics(ushort race, int id) => $"{Directory(race, id)}phy_c{race:D4}{Letter}{id:D4}.phyb";
}
