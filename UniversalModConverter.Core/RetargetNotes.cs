using System.Collections.Immutable;

namespace UniversalModConverter.Core;

/// <summary>What a preview says about a retargeted animation: the skeletons it is rebuilt from and for, and what is lost.</summary>
public static class RetargetNotes
{
    /// <summary>Why no skeleton fits, and what to do about it.</summary>
    public static string NoSource(IReadOnlyList<AnimationChannels> channels, int searched, bool searchedMods)
    {
        var twice = channels.SelectMany(c => c.Bones.GroupBy(b => b).Where(g => g.Count() > 1)).Count();
        if (twice > 0)
            return $"No skeleton fits it: it binds {twice} bone(s) to more than one track each, so it was exported wrongly and cannot be rebuilt.";
        var bones = channels.Max(c => c.ReferenceBones ?? (c.Bones.IsDefaultOrEmpty ? 0 : c.Bones.Max() + 1));
        var where = searchedMods
            ? "the game's, this mod's and those your installed mods add"
            : "the game's and this mod's (Penumbra is not available, so other mods were not searched)";
        var made = channels.Any(c => c.Quantized)
            ? $"It was compressed for a skeleton with exactly {bones} bones"
            : $"It was made for a skeleton with {bones} bones or more";
        return $"No skeleton fits it. {made}, and none of the {searched} skeletons found among {where} has that many. " +
               "Install the skeleton mod (and version) it was made for, then preview again.";
    }

    /// <summary>The source skeleton in words, when it is not the game's own skeleton of the race the animation was made for.</summary>
    public static string? SourceText(SkeletonCandidate source, ushort race)
    {
        if (source.Origin == SkeletonOrigin.Game && source.Races.Contains(race) && source.LeadingBones == 0) return null;
        return Describe(source, race) +
               (source.LeadingBones > 0 ? $" (its first {source.LeadingBones} bones)" : $" ({source.Skeleton.Bones.Length} bones)");
    }

    /// <summary>Other skeletons that fit the animation just as well but would move it differently.</summary>
    public static IEnumerable<string> RivalNotes(SourceChoice choice, ushort race)
    {
        if (choice.Rivals.IsEmpty) yield break;
        // Rivals from the same mods are other options of theirs, which are named then.
        var options = choice.Rivals.Any(r => r.Label == choice.Candidate.Label);
        string Name(SkeletonCandidate c) => Describe(c, race) + (options && c.Variant is { } variant ? $" ({variant})" : string.Empty);
        yield return $"{Capitalized(List(choice.Rivals.Select(Name), 3))} would fit it just as well but rest differently; " +
                     $"it is rebuilt from {Name(choice.Candidate)}.";
    }

    /// <summary>A skeleton in words, as one of <paramref name="race"/>'s when it is mapped to that race.</summary>
    private static string Describe(SkeletonCandidate skeleton, ushort race)
    {
        var name = RaceNames.Name(skeleton.Races.Contains(race) || skeleton.Races.IsDefaultOrEmpty ? race : skeleton.Races[0]);
        return skeleton.Origin switch
        {
            SkeletonOrigin.Game    => $"the game's {name} skeleton",
            SkeletonOrigin.ThisMod => $"this mod's own {name} skeleton ({skeleton.Label})",
            _                      => $"the {name} skeleton from {skeleton.Label}",
        };
    }

    /// <summary>What the target race's skeleton means for the result, when it is not simply the game's own.</summary>
    public static IEnumerable<string> TargetNotes(TargetChoice target, ImmutableArray<SkeletonStandard> standards, ushort race)
    {
        var name = RaceNames.Name(race);
        var skeleton = target.Standard switch
        {
            null                     => Describe(target.Candidate, race),
            SkeletonStandard.Vanilla => $"the game's {name} skeleton",
            _                        => $"the {StandardName(target.Standard.Value)} {name} skeleton from {target.Candidate.Label}",
        };
        if (target.Missing.IsEmpty)
        {
            if (target.Standard == null) yield return $"It is rebuilt for {skeleton}.";
            else if (target.Standard != SkeletonStandard.Vanilla)
                yield return $"It moves bones the game's skeleton does not have, so it is rebuilt for {skeleton}.";
            yield break;
        }

        var missing = List(target.Missing, 6);
        const string leftOut = "that motion is left out, carried by the bones below them where possible.";
        if (target.Standard == null)
        {
            yield return $"It is rebuilt for {skeleton}, which has no {missing}; {leftOut}";
            yield break;
        }
        var hint = Installable(target.Missing, standards, name);
        if (standards.Length <= 1)
        {
            yield return $"{Capitalized(skeleton)} has no {missing}, which it moves; {leftOut}{hint}";
            yield break;
        }
        yield return $"None of the standard {name} skeletons you have ({List(standards.Select(StandardName), 3)}) has {missing}, " +
                     $"which it moves; {leftOut} It is rebuilt for {skeleton}.{hint}";
    }

    /// <summary>Which standard skeleton to install to keep missing IVCS or YAS bones, when it is not installed.</summary>
    private static string Installable(ImmutableArray<string> missing, ImmutableArray<SkeletonStandard> standards, string race)
    {
        var iv = missing.Any(b => b.StartsWith("iv_", StringComparison.Ordinal));
        var ya = missing.Any(b => b.StartsWith("ya_", StringComparison.Ordinal));
        if (ya && !standards.Contains(SkeletonStandard.IvcsYas))
            return $" Install YAS for {race} to keep the {(iv ? "iv_ and ya_" : "ya_")} bones.";
        return iv && !standards.Contains(SkeletonStandard.Ivcs) && !standards.Contains(SkeletonStandard.IvcsYas)
            ? $" Install IVCS for {race} to keep the iv_ bones."
            : string.Empty;
    }

    /// <summary>Which of the bones it moves stay at rest, and why.</summary>
    public static string HeldAtRest(IReadOnlyCollection<string> bones)
        => $"{Capitalized(List(bones, 3))} {(bones.Count == 1 ? "stays" : "stay")} at rest: " +
           "skeleton mods such as IVCS and YAS keep another bone at " +
           $"{(bones.Count == 1 ? "its" : "their")} index (a fingertip or the tail), which " +
           $"{(bones.Count == 1 ? "its" : "their")} motion would move instead.";

    private static string StandardName(SkeletonStandard standard) => standard switch
    {
        SkeletonStandard.Ivcs    => "IVCS",
        SkeletonStandard.IvcsYas => "IVCS + YAS",
        _                        => "the game's",
    };

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>"a, b and c", or "a, b, c and 4 more" beyond <paramref name="shown"/> items.</summary>
    private static string List(IEnumerable<string> items, int shown)
    {
        var list = items.ToList();
        if (list.Count <= 1) return string.Join(string.Empty, list);
        if (list.Count <= shown) return $"{string.Join(", ", list.Take(list.Count - 1))} and {list[^1]}";
        return $"{string.Join(", ", list.Take(shown))} and {list.Count - shown} more";
    }
}
