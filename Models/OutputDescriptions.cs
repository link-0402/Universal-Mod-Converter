using System.Collections.Generic;
using UniversalModConverter.Core;
using UniversalModConverter.Session;

namespace UniversalModConverter.Models;

/// <summary>
/// The whole story of what each output mode does, which depends on what the plan converts. A run can mix gear
/// and animations, so each kind it holds says its own sentence. <c>customization</c> is the name of the hair,
/// face, tail or ear it converts, or null.
/// </summary>
public static class OutputDescriptions
{
    /// <summary>What slot groups are, for every output mode.</summary>
    private const string SlotGroupsSentence =
        "An idle ticked in several slots goes into a single-select option group per race instead, with an option for " +
        "each slot; its own files move out of the options they were in, into the option for its own slot, and a " +
        "retarget's source race keeps a group too. A looped emote ticked in several slots gets the same groups. Every " +
        "group starts on \"-\", so choose the slots in Penumbra.";

    /// <summary>What becomes of an idle in slot groups until slots are chosen, in a mod it was in.</summary>
    private const string SlotGroupsUntilChosen = SlotGroupsSentence + " Until then an idle plays nowhere, not even where it was.";

    private const PlanContents EmoteGroupContents =
        PlanContents.AnimationEmoteChoice | PlanContents.AnimationVersionsPerEmote | PlanContents.AnimationEmotesPerVersion;

    /// <summary>A new mod holding only what the plan converts.</summary>
    public static string NewMod(PlanContents contents)
    {
        var text = "Creates a new mod holding only what the plan converts, in the options it is in; everything else " +
                   "in this mod is left out. This mod is not modified.";
        if (EmoteGroupsSentence(contents) is { } groups) text += " " + groups;
        if ((contents & (PlanContents.AnimationSwap | EmoteGroupContents)) != 0)
            text += " While this mod stays enabled, the animation also keeps playing where it was.";
        if (contents.HasFlag(PlanContents.AnimationSlotGroups))
            text += " " + SlotGroupsSentence;
        if (contents.HasFlag(PlanContents.AnimationRetarget))
            text += " A retarget brings the source race's animation along, unless that race is unticked.";
        if (contents.HasFlag(PlanContents.AnimationExpression))
            text += " Both mods then replace the same animation, so disable this one (or give the new one the higher " +
                    "priority) to see the expression.";
        return text;
    }

    /// <summary>A new mod keeping the whole mod is this mod converted as in place, written elsewhere.</summary>
    public static string WholeMod(PlanContents contents, string? customization)
    {
        var parts = new List<string> { "Creates a copy of this whole mod, everything else included, with the conversion " +
                                       "made in it as converting in place would." };
        if (contents.HasFlag(PlanContents.Gear))
            parts.Add("The item moves to the target: the new mod no longer changes the original item, apart from files " +
                      "other items still use.");
        if (contents.HasFlag(PlanContents.Customization) && customization is { } kind)
            parts.Add($"The {kind} moves to the target: the new mod no longer changes the original {kind}.");
        parts.AddRange(AnimationsInPlace(contents, "Retargeting moves the animation from the source race to the ticked races."));
        parts.Add("This mod is not modified. Both mods then change the same things, so disable this one (or give the " +
                  "new one the higher priority).");
        return string.Join(" ", parts);
    }

    /// <param name="ownOption">The converted item's new files go into an option of their own.</param>
    /// <param name="expressionGroup">The plan adds an option group that switches an expression on.</param>
    public static string AddToMod(PlanContents contents, string? customization, bool ownOption, bool expressionGroup)
    {
        var parts = new List<string>();
        if (contents.HasFlag(PlanContents.Gear))
            parts.Add(ownOption
                ? "The original item keeps working: the converted one's new files and metadata go into an option of " +
                  "its own beside the original's, switched on, and its paths to files the mod already has are added " +
                  "beside the original's paths."
                : "The original item keeps working: the converted one is added beside it, in the same options, so " +
                  "the toggles this mod already has control both.");
        if (contents.HasFlag(PlanContents.Customization) && customization is { } kind)
            parts.Add(ownOption
                ? $"The original {kind} keeps working: the converted one loads the same textures, and only the files " +
                  "the conversion changes are copied. Those copies (its model, say) and its metadata go into an " +
                  "option of its own beside the original's, switched on; its other paths are added beside the " +
                  "original's paths."
                : $"The original {kind} keeps working: the converted one is added beside it, in the same options, " +
                  "and loads the same textures; only the files the conversion changes are copied.");
        if (contents.HasFlag(PlanContents.AnimationSwap))
            parts.Add("The animation keeps playing where it is and also plays at every destination, switched by the " +
                      "same options.");
        if (EmoteGroupsSentence(contents) is { } groups)
            parts.Add(groups + " The emote it is for now keeps playing it as before.");
        if (contents.HasFlag(PlanContents.AnimationSlotGroups))
            parts.Add(SlotGroupsUntilChosen);
        if (contents.HasFlag(PlanContents.AnimationRetarget))
            parts.Add("The source race keeps its animation, and the other races' versions are added in the same options.");
        if (expressionGroup)
            parts.Add($"Adds an option group, '{AnimationConversionPlanner.ExpressionGroupName}', that plays the " +
                      "animation with the expression; its first option, \"-\", plays it without. The animation itself " +
                      "stays as it is.");
        parts.Add("The mod as it is now is kept as a backup.");
        return string.Join(" ", parts);
    }

    public static string InPlace(PlanContents contents, string? customization)
    {
        var parts = new List<string>();
        if (contents.HasFlag(PlanContents.Gear))
            parts.Add("The item moves to the target: this mod stops changing the original item, apart from files other " +
                      "items still use.");
        if (contents.HasFlag(PlanContents.Customization) && customization is { } kind)
            parts.Add($"The {kind} is converted inside this mod, which then no longer changes the original {kind}.");
        parts.AddRange(AnimationsInPlace(contents, "Retargeting moves the animation from the source race to the ticked races; add to " +
                                                   "this mod to keep the source race's too."));
        parts.Add("The original is kept as a backup, so the conversion can be reverted from the result or from History.");
        return string.Join(" ", parts);
    }

    /// <summary>The option groups an emote's swaps go into, for every output mode; null when the plan makes none.</summary>
    private static string? EmoteGroupsSentence(PlanContents contents)
    {
        if ((contents & EmoteGroupContents) == 0) return null;
        var parts = new List<string>();
        if (contents.HasFlag(PlanContents.AnimationEmoteChoice))
            parts.Add("An emote added for several emotes gets one single-select option group with an option for each of them, " +
                      "so one of them plays it at a time.");
        if (contents.HasFlag(PlanContents.AnimationVersionsPerEmote))
            parts.Add("Each emote added gets a single-select option group with an option for every version of the animation.");
        if (contents.HasFlag(PlanContents.AnimationEmotesPerVersion))
            parts.Add("Every version of the animation gets a single-select option group with an option for the emote it is for " +
                      "now and one for each emote added.");
        parts.Add("Every new group starts on \"-\", so choose in Penumbra.");
        return string.Join(" ", parts);
    }

    /// <summary>What becomes of the animations in a mod that is converted itself; only what <paramref name="retarget"/> does is said per mode.</summary>
    private static IEnumerable<string> AnimationsInPlace(PlanContents contents, string retarget)
    {
        if (contents.HasFlag(PlanContents.AnimationSwap))
            yield return "The animation moves to its destination and stops playing where it was; an idle stays in its " +
                         "current slot too while that slot is ticked.";
        if (EmoteGroupsSentence(contents) is { } groups) yield return groups;
        if (contents.HasFlag(PlanContents.AnimationEmoteChoice))
            yield return "The animation leaves the emote it was for, so until you choose it plays nowhere.";
        if (contents.HasFlag(PlanContents.AnimationVersionsPerEmote))
            yield return "The versions also stay in their options, so the emote they are for still plays them.";
        if (contents.HasFlag(PlanContents.AnimationEmotesPerVersion))
            yield return "The versions leave their options for these groups, so until you choose they play nowhere. A version " +
                         "already alone in a group of its own stays there, and that group gets the emotes as options.";
        if (contents.HasFlag(PlanContents.AnimationSlotGroups)) yield return SlotGroupsUntilChosen;
        if (contents.HasFlag(PlanContents.AnimationRetarget)) yield return retarget;
        if (contents.HasFlag(PlanContents.AnimationExpression))
            yield return "The expression is attached to the animation itself, which then always plays with it.";
    }
}
