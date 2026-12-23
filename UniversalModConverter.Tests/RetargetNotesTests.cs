using System.Collections.Immutable;
using UniversalModConverter.Core;

/// <summary>The sentences a preview shows about a retargeted animation, word for word.</summary>
internal static class RetargetNotesTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Retarget notes: why no skeleton fits", NoSource),
        ("Retarget notes: the source skeleton in words", SourceText),
        ("Retarget notes: other skeletons that fit as well", RivalNotes),
        ("Retarget notes: a target skeleton with every bone that moves", CompleteTarget),
        ("Retarget notes: a target skeleton without some of them", IncompleteTarget),
        ("Retarget notes: which skeleton to install", InstallHint),
        ("Retarget notes: bones held at rest", HeldAtRest),
    ];

    private const ushort Miqote = 801, Midlander = 201;

    private const string LeftOut = "that motion is left out, carried by the bones below them where possible.";

    private static SkeletonCandidate Candidate(SkeletonOrigin origin, string label, params ushort[] races)
        => new(new SkeletonDescription("skeleton", [.. new[] { "n_root", "j_kosi" }.Select((bone, i) =>
            new SkeletonBone(bone, (short)(i - 1), BoneTransform.Identity))], [], [], []), origin, [.. races], label);

    private static AnimationChannels Binding(params short[] bones) => new("skeleton", [.. bones], [], []);

    private static void NoSource()
    {
        Assert.Equal("No skeleton fits it. It was made for a skeleton with 10 bones or more, and none of the 7 skeletons found among " +
                     "the game's, this mod's and those your installed mods add has that many. " +
                     "Install the skeleton mod (and version) it was made for, then preview again.",
            RetargetNotes.NoSource([Binding(0, 1), Binding(9, 3)], 7, searchedMods: true));
        Assert.Equal("No skeleton fits it. It was made for a skeleton with 10 bones or more, and none of the 2 skeletons found among " +
                     "the game's and this mod's (Penumbra is not available, so other mods were not searched) has that many. " +
                     "Install the skeleton mod (and version) it was made for, then preview again.",
            RetargetNotes.NoSource([Binding(9)], 2, searchedMods: false));

        // Compressed data says how many bones the skeleton had; quantized data only decodes on exactly those.
        Assert.True(RetargetNotes.NoSource([Binding(0) with { ReferenceBones = 120 }], 1, true)
            .StartsWith("No skeleton fits it. It was made for a skeleton with 120 bones or more, and", StringComparison.Ordinal));
        Assert.True(RetargetNotes.NoSource([Binding(0) with { ReferenceBones = 120, Quantized = true }], 1, true)
            .StartsWith("No skeleton fits it. It was compressed for a skeleton with exactly 120 bones, and", StringComparison.Ordinal));
        Assert.True(RetargetNotes.NoSource([Binding()], 1, true)
            .StartsWith("No skeleton fits it. It was made for a skeleton with 0 bones or more, and", StringComparison.Ordinal));

        // No skeleton to install helps with these.
        Assert.Equal("No skeleton fits it: it binds 2 bone(s) to more than one track each, so it was exported wrongly and cannot be rebuilt.",
            RetargetNotes.NoSource([Binding(0, 1, 1, 1), Binding(2, 2)], 7, true));
    }

    private static void SourceText()
    {
        var game = Candidate(SkeletonOrigin.Game, "game", Miqote);
        Assert.Equal(null, RetargetNotes.SourceText(game, Miqote));
        Assert.Equal("the game's Miqo'te Female skeleton (its first 90 bones)", RetargetNotes.SourceText(game with { LeadingBones = 90 }, Miqote));
        Assert.Equal("the game's Miqo'te Female skeleton (2 bones)", RetargetNotes.SourceText(game, Midlander));
        Assert.Equal("this mod's own Miqo'te Female skeleton (Dance) (2 bones)",
            RetargetNotes.SourceText(Candidate(SkeletonOrigin.ThisMod, "Dance", Miqote), Miqote));
        // One mapped to several races goes by the animation's, one mapped to none too.
        Assert.Equal("the Miqo'te Female skeleton from IVCS (2 bones)",
            RetargetNotes.SourceText(Candidate(SkeletonOrigin.Installed, "IVCS", Midlander, Miqote), Miqote));
        Assert.Equal("the Miqo'te Female skeleton from IVCS (2 bones)",
            RetargetNotes.SourceText(Candidate(SkeletonOrigin.Installed, "IVCS"), Miqote));
        Assert.Equal("the Midlander Female skeleton from IVCS (its first 1 bones)",
            RetargetNotes.SourceText(Candidate(SkeletonOrigin.Installed, "IVCS", Midlander) with { LeadingBones = 1 }, Miqote));
    }

    private static void RivalNotes()
    {
        var chosen = Candidate(SkeletonOrigin.Installed, "YAS", Miqote) with { Variant = "Posing" };
        string[] Notes(params SkeletonCandidate[] rivals) => [.. RetargetNotes.RivalNotes(new SourceChoice(chosen, [.. rivals]), Miqote)];

        Assert.Equal([], Notes());
        // Another mod's: the options say nothing then.
        Assert.Equal(["The Miqo'te Female skeleton from IVCS would fit it just as well but rest differently; " +
                      "it is rebuilt from the Miqo'te Female skeleton from YAS."],
            Notes(Candidate(SkeletonOrigin.Installed, "IVCS", Miqote) with { Variant = "Small" }));
        // The same mod's: only the options tell them apart.
        Assert.Equal(["The Miqo'te Female skeleton from YAS (Default) and the game's Midlander Female skeleton would fit it just as well " +
                      "but rest differently; it is rebuilt from the Miqo'te Female skeleton from YAS (Posing)."],
            Notes(chosen with { Variant = "Default" }, Candidate(SkeletonOrigin.Game, "game", Midlander)));
        Assert.Equal(["The Miqo'te Female skeleton from A, the Miqo'te Female skeleton from B, the Miqo'te Female skeleton from C " +
                      "and 2 more would fit it just as well but rest differently; it is rebuilt from the Miqo'te Female skeleton from YAS."],
            Notes([.. "ABCDE".Select(label => Candidate(SkeletonOrigin.Installed, $"{label}", Miqote))]));
    }

    private static string[] TargetNotes(SkeletonStandard? standard, SkeletonCandidate candidate, SkeletonStandard[] standards, params string[] missing)
        => [.. RetargetNotes.TargetNotes(new TargetChoice(candidate, standard, [.. missing]), [.. standards], Miqote)];

    private static void CompleteTarget()
    {
        Assert.Equal(["It is rebuilt for this mod's own Miqo'te Female skeleton (Dance)."],
            TargetNotes(null, Candidate(SkeletonOrigin.ThisMod, "Dance", Miqote), []));
        Assert.Equal([], TargetNotes(SkeletonStandard.Vanilla, Candidate(SkeletonOrigin.Game, "game", Miqote), [SkeletonStandard.Vanilla]));
        Assert.Equal(["It moves bones the game's skeleton does not have, so it is rebuilt for the IVCS Miqo'te Female skeleton from Body."],
            TargetNotes(SkeletonStandard.Ivcs, Candidate(SkeletonOrigin.Installed, "Body", Miqote), [SkeletonStandard.Vanilla, SkeletonStandard.Ivcs]));
        Assert.Equal(["It moves bones the game's skeleton does not have, so it is rebuilt for the IVCS + YAS Miqo'te Female skeleton from Body."],
            TargetNotes(SkeletonStandard.IvcsYas, Candidate(SkeletonOrigin.Installed, "Body", Miqote), [SkeletonStandard.Vanilla, SkeletonStandard.IvcsYas]));
    }

    private static void IncompleteTarget()
    {
        // The mod's own skeleton is what the race plays it on, so there is nothing to install.
        Assert.Equal([$"It is rebuilt for this mod's own Miqo'te Female skeleton (Dance), which has no iv_a and ya_a; {LeftOut}"],
            TargetNotes(null, Candidate(SkeletonOrigin.ThisMod, "Dance", Miqote), [], "iv_a", "ya_a"));
        Assert.Equal([$"The game's Miqo'te Female skeleton has no nf_a, which it moves; {LeftOut}"],
            TargetNotes(SkeletonStandard.Vanilla, Candidate(SkeletonOrigin.Game, "game", Miqote), [SkeletonStandard.Vanilla], "nf_a"));
        Assert.Equal(["None of the standard Miqo'te Female skeletons you have (the game's, IVCS and IVCS + YAS) has a, b, c, d, e, f and 2 more, " +
                      $"which it moves; {LeftOut} It is rebuilt for the IVCS + YAS Miqo'te Female skeleton from Body."],
            TargetNotes(SkeletonStandard.IvcsYas, Candidate(SkeletonOrigin.Installed, "Body", Miqote),
                [SkeletonStandard.Vanilla, SkeletonStandard.Ivcs, SkeletonStandard.IvcsYas], "a", "b", "c", "d", "e", "f", "g", "h"));
        Assert.Equal(["None of the standard Miqo'te Female skeletons you have (the game's and IVCS) has ya_a, " +
                      $"which it moves; {LeftOut} It is rebuilt for the IVCS Miqo'te Female skeleton from Body. " +
                      "Install YAS for Miqo'te Female to keep the ya_ bones."],
            TargetNotes(SkeletonStandard.Ivcs, Candidate(SkeletonOrigin.Installed, "Body", Miqote),
                [SkeletonStandard.Vanilla, SkeletonStandard.Ivcs], "ya_a"));
    }

    private static void InstallHint()
    {
        string Hint(SkeletonStandard[] standards, params string[] missing)
        {
            var note = TargetNotes(SkeletonStandard.Vanilla, Candidate(SkeletonOrigin.Game, "game", Miqote), standards, missing).Single();
            return note[(note.LastIndexOf("skeleton.", StringComparison.Ordinal) is var at and >= 0 ? at + "skeleton.".Length
                : note.IndexOf(LeftOut, StringComparison.Ordinal) + LeftOut.Length)..];
        }

        Assert.Equal(" Install IVCS for Miqo'te Female to keep the iv_ bones.", Hint([SkeletonStandard.Vanilla], "iv_a"));
        Assert.Equal(" Install YAS for Miqo'te Female to keep the ya_ bones.", Hint([SkeletonStandard.Vanilla], "ya_a"));
        Assert.Equal(" Install YAS for Miqo'te Female to keep the iv_ and ya_ bones.", Hint([SkeletonStandard.Vanilla], "iv_a", "ya_a"));
        // Installed already, or IVCS + YAS, which has IVCS's bones too.
        Assert.Equal(string.Empty, Hint([SkeletonStandard.Vanilla, SkeletonStandard.Ivcs], "iv_a"));
        Assert.Equal(string.Empty, Hint([SkeletonStandard.Vanilla, SkeletonStandard.IvcsYas], "iv_a"));
        Assert.Equal(string.Empty, Hint([SkeletonStandard.Vanilla, SkeletonStandard.IvcsYas], "iv_a", "ya_a"));
        Assert.Equal(string.Empty, Hint([SkeletonStandard.Vanilla], "nf_a"));
    }

    private static void HeldAtRest()
    {
        const string one = " stays at rest: skeleton mods such as IVCS and YAS keep another bone at its index " +
                           "(a fingertip or the tail), which its motion would move instead.";
        const string several = " stay at rest: skeleton mods such as IVCS and YAS keep another bone at their index " +
                               "(a fingertip or the tail), which their motion would move instead.";
        Assert.Equal("N_hara_noanim_trans" + one, RetargetNotes.HeldAtRest(["n_hara_noanim_trans"]));
        Assert.Equal("A and b" + several, RetargetNotes.HeldAtRest(["a", "b"]));
        Assert.Equal("A, b and c" + several, RetargetNotes.HeldAtRest(["a", "b", "c"]));
        Assert.Equal("A, b, c and 2 more" + several, RetargetNotes.HeldAtRest(["a", "b", "c", "d", "e"]));
    }
}
