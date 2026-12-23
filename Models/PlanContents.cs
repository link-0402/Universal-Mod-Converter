using System;

namespace UniversalModConverter.Session;

/// <summary>What a plan converts, which decides what each output mode does with it.</summary>
[Flags]
public enum PlanContents
{
    None = 0,

    /// <summary>Gear or facewear.</summary>
    Gear = 1,

    /// <summary>Hair, a face, a tail, Viera ears or a skin, converted rather than fanned out.</summary>
    Customization = 2,

    AnimationSwap = 4,
    AnimationRetarget = 8,

    /// <summary>An expression attached where the animation is: "Only add an expression", or an idle kept in its slot.</summary>
    AnimationExpression = 16,

    /// <summary>An idle or looped emote ticked in several slots: an option per slot, in a single-select group per race.</summary>
    AnimationSlotGroups = 32,

    /// <summary>An emote swapped to several emotes: an option per emote, in one single-select group.</summary>
    AnimationEmoteChoice = 64,

    /// <summary>Every version of an emote as an option, in a single-select group per destination emote.</summary>
    AnimationVersionsPerEmote = 128,

    /// <summary>Every version of an emote in a single-select group of its own, with an option per emote.</summary>
    AnimationEmotesPerVersion = 256,

    /// <summary>Everything that ends up in new option groups, which start on "-".</summary>
    AnimationGroups = AnimationSlotGroups | AnimationEmoteChoice | AnimationVersionsPerEmote | AnimationEmotesPerVersion,
}
