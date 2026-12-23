using System.Collections.Immutable;

namespace UniversalModConverter.Core;

public sealed record CustomizationKindDescriptor(
    AssetKind Kind,
    string DisplayName,
    string Directory,
    char Prefix,
    bool SupportsEst,
    ImmutableArray<ushort> AllowedGenderRaces)
{
    public string Token(ushort modelId) => $"{Prefix}{modelId:D4}";
    public string Root(ushort genderRace, ushort modelId)
        => $"chara/human/c{genderRace:D4}/obj/{Directory}/{Token(modelId)}";

    public string Part => Kind switch
    {
        AssetKind.Hair     => "hir",
        AssetKind.Face     => "fac",
        AssetKind.Tail     => "til",
        AssetKind.Body     => "top",
        _                  => "zer",
    };

    /// <summary>The model the game loads for this root.</summary>
    public string ModelPath(ushort genderRace, ushort modelId)
        => $"{Root(genderRace, modelId)}/model/c{genderRace:D4}{Token(modelId)}_{Part}.mdl";

    public bool SupportsRace(ushort genderRace) => AllowedGenderRaces.Contains(genderRace);
}

public readonly record struct CustomizationPathEndpoint(AssetKind Kind, ushort GenderRace, ushort ModelId);

/// <summary>
/// Which races a customization root may be converted to. Detection still accepts every
/// race a kind supports; these rules only restrict targets.
/// </summary>
public static class CustomizationTargets
{
    public static bool IsLalafell(ushort genderRace) => genderRace is 1101 or 1201;

    /// <summary>Playable race codes alternate male (c0101) and female (c0201).</summary>
    public static bool IsFemale(ushort genderRace) => genderRace / 100 % 2 == 0;

    /// <summary>
    /// Lalafell convert only among Lalafell (never to or from other races), and faces stay
    /// within the source's gender. Skins are only offered for the races the game loads a skin
    /// for (Elezen and Miqo'te use the Midlander one, for example), plus the source's own.
    /// </summary>
    public static ImmutableArray<ushort> AllowedRaces(AssetKind sourceKind, ushort sourceRace, AssetKind targetKind)
        => CustomizationKinds.Get(targetKind).AllowedGenderRaces
            .Where(race => IsLalafell(race) == IsLalafell(sourceRace))
            .Where(race => targetKind is not (AssetKind.Face or AssetKind.Body) ||
                           IsFemale(race) == IsFemale(sourceRace))
            .Where(race => targetKind != AssetKind.Body || race == sourceRace ||
                           CustomizationPaths.GetSkinGenderRace(race) == race)
            .ToImmutableArray();

    /// <summary>Why <paramref name="targetRace"/> is not a valid target, or null.</summary>
    public static string? BlockReason(AssetKind sourceKind, ushort sourceRace, AssetKind targetKind, ushort targetRace)
    {
        if (IsLalafell(targetRace) != IsLalafell(sourceRace))
            return "Lalafell can only be converted to and from other Lalafell.";
        if (targetKind is AssetKind.Face or AssetKind.Body && IsFemale(targetRace) != IsFemale(sourceRace))
            return targetKind == AssetKind.Body
                ? "Skin textures cannot be converted between genders: the bodies are shaped differently."
                : "Faces cannot be converted between genders.";
        if (targetKind == AssetKind.Body && targetRace != sourceRace &&
            CustomizationPaths.GetSkinGenderRace(targetRace) is var skin && skin != targetRace)
            return $"{RaceNames.Name(targetRace)} wears the {RaceNames.Name(skin)} skin; choose {RaceNames.Name(skin)} instead.";
        return AllowedRaces(sourceKind, sourceRace, targetKind).Contains(targetRace)
            ? null
            : $"{CustomizationKinds.Get(targetKind).DisplayName} is not valid for {RaceNames.Describe(targetRace)}.";
    }
}

public static class CustomizationKinds
{
    private static readonly ImmutableDictionary<AssetKind, CustomizationKindDescriptor> Descriptors =
        new[]
        {
            new CustomizationKindDescriptor(AssetKind.Hair, "Hair", "hair", 'h', true, GenderRaces.Playable),
            new CustomizationKindDescriptor(AssetKind.Face, "Face", "face", 'f', true, GenderRaces.Playable),
            new CustomizationKindDescriptor(AssetKind.Tail, "Tail", "tail", 't', false,
                [701, 801, 1301, 1401, 1501, 1601]),
            new CustomizationKindDescriptor(AssetKind.VieraEar, "Viera Ear", "zear", 'z', false,
                [1701, 1801]),
            new CustomizationKindDescriptor(AssetKind.Body, "Skin", "body", 'b', false, GenderRaces.Playable),
        }.ToImmutableDictionary(descriptor => descriptor.Kind);

    public static IEnumerable<CustomizationKindDescriptor> All => Descriptors.Values;

    public static bool IsCustomization(AssetKind kind) => Descriptors.ContainsKey(kind);

    public static bool TryGet(AssetKind kind, out CustomizationKindDescriptor descriptor)
        => Descriptors.TryGetValue(kind, out descriptor!);

    public static CustomizationKindDescriptor Get(AssetKind kind)
        => TryGet(kind, out var descriptor)
            ? descriptor
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a customization asset kind.");

    public static bool CanConvert(AssetKind source, AssetKind target)
        => source == target ||
           (source is AssetKind.Tail or AssetKind.VieraEar) &&
           (target is AssetKind.Tail or AssetKind.VieraEar);
}
