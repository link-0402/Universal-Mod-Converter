using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Session;

/// <summary>What the tooltip of the output options says, for every combination of what a plan can hold.</summary>
internal static class OutputDescriptionTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("A new mod with only what's converted is described for everything a plan can hold", NewMod),
        ("A new mod with the whole mod is described for everything a plan can hold", WholeMod),
        ("Adding to the mod is described for everything a plan can hold", AddToMod),
        ("Converting in place is described for everything a plan can hold", InPlace),
    ];

    /// <summary>A sentence, and what the plan has to hold any of for it to be said; None is always said.</summary>
    private readonly record struct Sentence(PlanContents When, string Says);

    private const PlanContents EmoteGroups =
        PlanContents.AnimationEmoteChoice | PlanContents.AnimationVersionsPerEmote | PlanContents.AnimationEmotesPerVersion;

    private const string SlotGroups =
        "An idle ticked in several slots goes into a single-select option group per race instead, with an option for each " +
        "slot; its own files move out of the options they were in, into the option for its own slot, and a retarget's " +
        "source race keeps a group too. A looped emote ticked in several slots gets the same groups. Every group starts " +
        "on \"-\", so choose the slots in Penumbra.";

    private const string SlotGroupsInMod = SlotGroups + " Until then an idle plays nowhere, not even where it was.";

    private static readonly Sentence[] NewGroups =
    [
        new(PlanContents.AnimationEmoteChoice, "An emote added for several emotes gets one single-select option group with an " +
            "option for each of them, so one of them plays it at a time."),
        new(PlanContents.AnimationVersionsPerEmote, "Each emote added gets a single-select option group with an option for every " +
            "version of the animation."),
        new(PlanContents.AnimationEmotesPerVersion, "Every version of the animation gets a single-select option group with an " +
            "option for the emote it is for now and one for each emote added."),
        new(EmoteGroups, "Every new group starts on \"-\", so choose in Penumbra."),
    ];

    /// <summary>What a mod that is converted itself says of its animations, up to the retarget.</summary>
    private static readonly Sentence[] Moved =
    [
        new(PlanContents.AnimationSwap, "The animation moves to its destination and stops playing where it was; an idle stays in " +
            "its current slot too while that slot is ticked."),
        .. NewGroups,
        new(PlanContents.AnimationEmoteChoice, "The animation leaves the emote it was for, so until you choose it plays nowhere."),
        new(PlanContents.AnimationVersionsPerEmote, "The versions also stay in their options, so the emote they are for still plays them."),
        new(PlanContents.AnimationEmotesPerVersion, "The versions leave their options for these groups, so until you choose they " +
            "play nowhere. A version already alone in a group of its own stays there, and that group gets the emotes as options."),
        new(PlanContents.AnimationSlotGroups, SlotGroupsInMod),
    ];

    private static readonly Sentence ExpressionAttached = new(PlanContents.AnimationExpression,
        "The expression is attached to the animation itself, which then always plays with it.");

    private static void NewMod() => Check((contents, _) => OutputDescriptions.NewMod(contents),
    [
        new(PlanContents.None, "Creates a new mod holding only what the plan converts, in the options it is in; everything else in " +
            "this mod is left out. This mod is not modified."),
        .. NewGroups,
        new(PlanContents.AnimationSwap | EmoteGroups, "While this mod stays enabled, the animation also keeps playing where it was."),
        new(PlanContents.AnimationSlotGroups, SlotGroups),
        new(PlanContents.AnimationRetarget, "A retarget brings the source race's animation along, unless that race is unticked."),
        new(PlanContents.AnimationExpression, "Both mods then replace the same animation, so disable this one (or give the new one " +
            "the higher priority) to see the expression."),
    ]);

    private static void WholeMod() => Check(OutputDescriptions.WholeMod,
    [
        new(PlanContents.None, "Creates a copy of this whole mod, everything else included, with the conversion made in it as " +
            "converting in place would."),
        new(PlanContents.Gear, "The item moves to the target: the new mod no longer changes the original item, apart from files " +
            "other items still use."),
        new(PlanContents.Customization, "The hair moves to the target: the new mod no longer changes the original hair."),
        .. Moved,
        new(PlanContents.AnimationRetarget, "Retargeting moves the animation from the source race to the ticked races."),
        ExpressionAttached,
        new(PlanContents.None, "This mod is not modified. Both mods then change the same things, so disable this one (or give the " +
            "new one the higher priority)."),
    ]);

    private static void InPlace() => Check(OutputDescriptions.InPlace,
    [
        new(PlanContents.Gear, "The item moves to the target: this mod stops changing the original item, apart from files other " +
            "items still use."),
        new(PlanContents.Customization, "The hair is converted inside this mod, which then no longer changes the original hair."),
        .. Moved,
        new(PlanContents.AnimationRetarget, "Retargeting moves the animation from the source race to the ticked races; add to this " +
            "mod to keep the source race's too."),
        ExpressionAttached,
        new(PlanContents.None, "The original is kept as a backup, so the conversion can be reverted from the result or from History."),
    ]);

    private static void AddToMod()
    {
        foreach (var ownOption in new[] { false, true })
        foreach (var expressionGroup in new[] { false, true })
            Check((contents, customization) => OutputDescriptions.AddToMod(contents, customization, ownOption, expressionGroup),
            [
                new(PlanContents.Gear, ownOption
                    ? "The original item keeps working: the converted one's new files and metadata go into an option of its own " +
                      "beside the original's, switched on, and its paths to files the mod already has are added beside the " +
                      "original's paths."
                    : "The original item keeps working: the converted one is added beside it, in the same options, so the toggles " +
                      "this mod already has control both."),
                new(PlanContents.Customization, ownOption
                    ? "The original hair keeps working: the converted one loads the same textures, and only the files the " +
                      "conversion changes are copied. Those copies (its model, say) and its metadata go into an option of its own " +
                      "beside the original's, switched on; its other paths are added beside the original's paths."
                    : "The original hair keeps working: the converted one is added beside it, in the same options, and loads the " +
                      "same textures; only the files the conversion changes are copied."),
                new(PlanContents.AnimationSwap, "The animation keeps playing where it is and also plays at every destination, " +
                    "switched by the same options."),
                .. NewGroups,
                new(EmoteGroups, "The emote it is for now keeps playing it as before."),
                new(PlanContents.AnimationSlotGroups, SlotGroupsInMod),
                new(PlanContents.AnimationRetarget, "The source race keeps its animation, and the other races' versions are added in " +
                    "the same options."),
                .. expressionGroup
                    ? [new Sentence(PlanContents.None, $"Adds an option group, '{AnimationConversionPlanner.ExpressionGroupName}', that " +
                        "plays the animation with the expression; its first option, \"-\", plays it without. The animation itself " +
                        "stays as it is.")]
                    : Array.Empty<Sentence>(),
                new(PlanContents.None, "The mod as it is now is kept as a backup."),
            ]);
    }

    private static void Check(Func<PlanContents, string?, string> describe, Sentence[] sentences)
    {
        var everything = Enum.GetValues<PlanContents>().Aggregate((all, one) => all | one);
        foreach (var customization in new[] { "hair", null })
            for (var contents = PlanContents.None; contents <= everything; contents++)
                // A customization the plan gives no name for goes unmentioned.
                Assert.Equal(string.Join(" ", sentences
                    .Where(s => s.When == PlanContents.None || (contents & s.When) != 0)
                    .Where(s => s.When != PlanContents.Customization || customization != null)
                    .Select(s => s.Says)), describe(contents, customization));
    }
}
