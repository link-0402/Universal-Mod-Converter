using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using UniversalModConverter.Core;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>Output options, what the plan's preview found, and the button that converts.</summary>
internal sealed class ActionPanels(ConverterSession session, Configuration config, ConfirmDialog confirm)
{
    private readonly PlanNotesView _notes = new(session);
    private string _newModName = string.Empty;

    // ─────────────────────────────────────────────────────────────────────────
    // Output
    // ─────────────────────────────────────────────────────────────────────────

    public void DrawOutput()
    {
        Widgets.SectionTitle("Output", FontAwesomeIcon.FileExport);

        if (session.UsesTextureOutput)
        {
            DrawTextureOutput();
            return;
        }

        var mode = session.EffectiveOutputMode;
        // Each option's tooltip sits on the option itself, so it also says why a disabled one is off.
        if (ImGui.RadioButton("Create a new mod", mode.IsNewMod()))
            session.SetOutputMode(ConversionOutputMode.NewMod);
        Widgets.Tooltip("Safest: the result goes into a separate new mod, and this mod is never modified.");
        if (Widgets.RadioButtonInRow("Add to this mod", mode == ConversionOutputMode.AddToMod))
            session.SetOutputMode(ConversionOutputMode.AddToMod);
        Widgets.Tooltip("The original keeps working, and the converted result is added beside it in this mod. The mod " +
                        "as it is now is kept as a backup.");
        if (Widgets.RadioButtonInRow("Convert in place", mode == ConversionOutputMode.InPlace))
            session.SetOutputMode(ConversionOutputMode.InPlace);
        Widgets.Tooltip("The converted result replaces the original inside this mod. The mod as it is now is kept as a " +
                        "backup, so this can be reverted.");

        // Only the chosen mode's own option.
        if (mode.IsNewMod()) DrawNewModOnlyConverted();
        else if (session.OwnOptionApplies) DrawOwnOption();

        DrawDescription(mode);
        if (mode.IsNewMod()) DrawNewModName();
    }

    /// <summary>
    /// What the chosen mode does, in a sentence whose tooltip has the whole story, then anything
    /// that is left for the user to do afterwards.
    /// </summary>
    private void DrawDescription(ConversionOutputMode mode)
    {
        using (ImRaii.Group())
        {
            Widgets.Icon(FontAwesomeIcon.InfoCircle, Theme.Muted);
            ImGui.SameLine();
            Widgets.MutedWrapped(mode switch
            {
                ConversionOutputMode.AddToMod => "Adds the result beside the original in this mod. A backup is kept.",
                ConversionOutputMode.InPlace  => "Replaces the original in this mod. A backup is kept, so you can revert.",
                _ when session.NewModKeepsWholeMod
                                              => "A copy of this whole mod with the conversion made in it. This mod isn't changed.",
                _                             => "A separate mod with only what you convert. This mod isn't changed.",
            });
        }
        if (ImGui.IsItemHovered())
            Widgets.Tooltip(mode switch
            {
                ConversionOutputMode.AddToMod => AddToModDescription(),
                ConversionOutputMode.InPlace  => InPlaceDescription(),
                _                             => NewModDescription(),
            }, session.PlanIsCurrent ? PlanSummaryView.GroupChanges(session.Task) : null);

        var contents = session.OutputContents;
        if ((contents & PlanContents.AnimationGroups) != 0)
            Widgets.ColoredWrapped(Theme.Info, "Afterwards, choose in Penumbra what each new option group plays: they all start on \"-\".");
        if (session.AddsExpressionGroup)
            Widgets.ColoredWrapped(Theme.Info, $"Afterwards, the option group '{AnimationConversionPlanner.ExpressionGroupName}' in " +
                                               "Penumbra switches the expression on.");
        if (mode.IsNewMod() && (session.NewModKeepsWholeMod || contents.HasFlag(PlanContents.AnimationExpression)))
            Widgets.ColoredWrapped(Theme.Info, "Afterwards, disable this mod or give the new one the higher priority: both change the same things.");
    }

    /// <summary>Whether a new mod leaves out what the plan does not convert, or copies the whole mod.</summary>
    private void DrawNewModOnlyConverted()
    {
        var only = session.NewModOnlyConverted;
        if (ImGui.Checkbox("Only what's converted", ref only)) session.SetNewModOnlyConverted(only);
        Widgets.Tooltip("Ticked, the new mod holds only what the plan converts, and everything else in this mod is " +
                        "left out. Unticked, it is a copy of this whole mod, everything else included, with the " +
                        "conversion made in it as converting in place would.");
    }

    /// <summary>Whether a conversion added to this mod puts its new files into an option of their own.</summary>
    private void DrawOwnOption()
    {
        var own = session.AddToModOwnOption;
        if (ImGui.Checkbox("New files in their own option", ref own)) session.SetAddToModOwnOption(own);
        Widgets.Tooltip("Ticked, what the conversion makes new (the converted model, copies it had to change, files " +
                        "it takes from the game) and the metadata it adds go into an option of their own beside the " +
                        "original's, switched on, so the converted item is switched on and off by itself. The option " +
                        "goes into the group whose option holds the original's model; a single-select group with only " +
                        "that option becomes multi-select, and Penumbra keeps each collection's choices in it. A model " +
                        $"in Default goes into a '{ConvertedOption.GroupName}' group instead. The target's paths to files " +
                        "the mod already has are still added beside the original's. Unticked, everything is added " +
                        "beside the original's, in the same options.");
    }

    // What each output mode does depends on what the plan converts. A run can mix gear and
    // animations, so each kind it holds says its own sentence.

    private string NewModDescription()
    {
        var contents = session.OutputContents;
        if (session.NewModKeepsWholeMod) return WholeModDescription(contents, session.OutputCustomizationName);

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

    /// <summary><see cref="EmoteGroupsSentence"/>, and what becomes of the animation where it is now when the mod itself is converted.</summary>
    private static IEnumerable<string> EmoteGroupsInPlace(PlanContents contents)
    {
        if (EmoteGroupsSentence(contents) is not { } groups) yield break;
        yield return groups;
        if (contents.HasFlag(PlanContents.AnimationEmoteChoice))
            yield return "The animation leaves the emote it was for, so until you choose it plays nowhere.";
        if (contents.HasFlag(PlanContents.AnimationVersionsPerEmote))
            yield return "The versions also stay in their options, so the emote they are for still plays them.";
        if (contents.HasFlag(PlanContents.AnimationEmotesPerVersion))
            yield return "The versions leave their options for these groups, so until you choose they play nowhere. A version " +
                         "already alone in a group of its own stays there, and that group gets the emotes as options.";
    }

    /// <summary>A new mod keeping the whole mod is this mod converted as in place, written elsewhere.</summary>
    private static string WholeModDescription(PlanContents contents, string? customization)
    {
        var parts = new List<string> { "Creates a copy of this whole mod, everything else included, with the conversion " +
                                       "made in it as converting in place would." };
        if (contents.HasFlag(PlanContents.Gear))
            parts.Add("The item moves to the target: the new mod no longer changes the original item, apart from files " +
                      "other items still use.");
        if (contents.HasFlag(PlanContents.Customization) && customization is { } kind)
            parts.Add($"The {kind} moves to the target: the new mod no longer changes the original {kind}.");
        if (contents.HasFlag(PlanContents.AnimationSwap))
            parts.Add("The animation moves to its destination and stops playing where it was; an idle stays in its " +
                      "current slot too while that slot is ticked.");
        parts.AddRange(EmoteGroupsInPlace(contents));
        if (contents.HasFlag(PlanContents.AnimationSlotGroups))
            parts.Add(SlotGroupsUntilChosen);
        if (contents.HasFlag(PlanContents.AnimationRetarget))
            parts.Add("Retargeting moves the animation from the source race to the ticked races.");
        if (contents.HasFlag(PlanContents.AnimationExpression))
            parts.Add("The expression is attached to the animation itself, which then always plays with it.");
        parts.Add("This mod is not modified. Both mods then change the same things, so disable this one (or give the " +
                  "new one the higher priority).");
        return string.Join(" ", parts);
    }

    private string AddToModDescription()
    {
        var contents = session.OutputContents;
        var parts = new List<string>();
        var own = session.AddToModOwnOption && session.OwnOptionApplies;
        if (contents.HasFlag(PlanContents.Gear))
            parts.Add(own
                ? "The original item keeps working: the converted one's new files and metadata go into an option of " +
                  "its own beside the original's, switched on, and its paths to files the mod already has are added " +
                  "beside the original's paths."
                : "The original item keeps working: the converted one is added beside it, in the same options, so " +
                  "the toggles this mod already has control both.");
        if (contents.HasFlag(PlanContents.Customization) && session.OutputCustomizationName is { } kind)
            parts.Add(own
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
        if (session.AddsExpressionGroup)
            parts.Add($"Adds an option group, '{AnimationConversionPlanner.ExpressionGroupName}', that plays the " +
                      "animation with the expression; its first option, \"-\", plays it without. The animation itself " +
                      "stays as it is.");
        parts.Add("The mod as it is now is kept as a backup.");
        return string.Join(" ", parts);
    }

    private string InPlaceDescription()
    {
        var contents = session.OutputContents;
        var parts = new List<string>();
        if (contents.HasFlag(PlanContents.Gear))
            parts.Add("The item moves to the target: this mod stops changing the original item, apart from files other " +
                      "items still use.");
        if (contents.HasFlag(PlanContents.Customization) && session.OutputCustomizationName is { } kind)
            parts.Add($"The {kind} is converted inside this mod, which then no longer changes the original {kind}.");
        if (contents.HasFlag(PlanContents.AnimationSwap))
            parts.Add("The animation moves to its destination and stops playing where it was; an idle stays in its " +
                      "current slot too while that slot is ticked.");
        parts.AddRange(EmoteGroupsInPlace(contents));
        if (contents.HasFlag(PlanContents.AnimationSlotGroups))
            parts.Add(SlotGroupsUntilChosen);
        if (contents.HasFlag(PlanContents.AnimationRetarget))
            parts.Add("Retargeting moves the animation from the source race to the ticked races; add to this mod to keep " +
                      "the source race's too.");
        if (contents.HasFlag(PlanContents.AnimationExpression))
            parts.Add("The expression is attached to the animation itself, which then always plays with it.");
        parts.Add("The original is kept as a backup, so the conversion can be reverted from the result or from History.");
        return string.Join(" ", parts);
    }

    /// <summary>The new mod's name; hovering it says where its folder goes.</summary>
    private void DrawNewModName()
    {
        if (_newModName != session.NewModName) _newModName = session.NewModName;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Name");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X);
        if (ImGui.InputTextWithHint("##NewModName", "Name of the new mod", ref _newModName, 256))
            session.SetNewModName(_newModName);
        Widgets.Tooltip(session.NewModPath is { } path ? $"How the new mod appears in Penumbra. Its folder:\n{path}" : null);
        ImGui.SameLine();
        if (Widgets.IconButton("##ResetName", FontAwesomeIcon.Undo, "Use the suggested name"))
            session.ResetNewModName();
    }

    /// <summary>
    /// A fan-out keeps the source as it is and only adds paths, so the question is mostly how the
    /// added paths are switched on; whether they go into this mod or a copy of it comes on top.
    /// </summary>
    private void DrawTextureOutput()
    {
        var asNewMod = session.TextureAsNewMod;
        if (ImGui.Checkbox("Create as a new mod", ref asNewMod)) session.SetTextureAsNewMod(asNewMod);
        Widgets.Tooltip("Write the result to a copy of this mod, with the paths added, and leave this mod " +
                        "untouched.");

        var layout = session.TextureLayout;
        if (ImGui.RadioButton("Add paths on existing options", layout == TextureFanOutLayout.AddPathsToOptions))
            session.SetTextureLayout(TextureFanOutLayout.AddPathsToOptions);
        Widgets.Tooltip("Each ticked race or face gets the source's paths right beside them, in Default or " +
                        "whichever options already hold them, so the mod's existing toggles govern them too.");

        if (Widgets.RadioButtonInRow("Create new groups for new paths", layout == TextureFanOutLayout.NewGroups))
            session.SetTextureLayout(TextureFanOutLayout.NewGroups);
        Widgets.Tooltip("Each ticked race gets option groups of its own: a toggle per face or skin for what " +
                        "Default holds, and a copy of every group whose options hold the source's paths, so " +
                        "each race can be switched on, or pick its variant, separately.");

        Widgets.MutedWrapped(asNewMod
            ? "A copy of this whole mod with the paths added. This mod isn't changed."
            : "The source keeps working as it is. A backup is kept, so you can revert.");

        if (asNewMod) DrawNewModName();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Readiness and actions
    // ─────────────────────────────────────────────────────────────────────────

    public void DrawActions()
    {
        _notes.Draw();
        ImGui.Spacing();

        var width      = 150f * Theme.Scale;
        var applyBlock = session.ApplyBlockReason;
        var mode       = session.EffectiveOutputMode;
        var applyLabel = mode switch
        {
            ConversionOutputMode.NewMod   => "Create a new mod",
            ConversionOutputMode.AddToMod => "Add to this mod",
            _                             => "Convert in place",
        };
        if (Widgets.Button($"{applyLabel}##Apply", applyBlock, new Vector2(width, 0), primary: applyBlock == null))
            RequestApply(mode);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        DrawReadiness();
    }

    private void RequestApply(ConversionOutputMode mode)
    {
        if (mode.IsNewMod() || !config.ConfirmInPlace)
        {
            session.Apply();
            return;
        }

        var (title, what, verb) = mode switch
        {
            ConversionOutputMode.AddToMod when session.UsesTextureOutput && session.TextureLayout == TextureFanOutLayout.NewGroups
                => ("Add new option groups to this mod?",
                    $"'{session.ModName}' will get new option groups for every ticked race. The mod as it is now is " +
                    "kept as a backup and can be restored with Revert.",
                    "Add"),
            ConversionOutputMode.AddToMod when session.UsesTextureOutput
                => ("Add the paths to this mod?",
                    $"'{session.ModName}' will get the paths for every ticked race or face, beside the source's. The " +
                    "mod as it is now is kept as a backup and can be restored with Revert.",
                    "Add"),
            ConversionOutputMode.AddToMod when session.AddsExpressionGroup
                => ("Add the expression to this mod?",
                    $"'{session.ModName}' gets the option group '{AnimationConversionPlanner.ExpressionGroupName}', which " +
                    "plays the animation with the expression; its \"-\" option plays it without. The mod as it is now " +
                    "is kept as a backup and can be restored with Revert.",
                    "Add"),
            ConversionOutputMode.AddToMod when session.OutputContents.HasFlag(PlanContents.Customization) &&
                                               session.OutputCustomizationName is { } kind
                => ($"Add the converted {kind} to this mod?",
                    $"'{session.ModName}' will be modified, but the original {kind} keeps working.{OwnOptionSentence} " +
                    "The mod as it is now is kept as a backup and can be restored with Revert.",
                    "Add"),
            ConversionOutputMode.AddToMod => ("Add the converted item to this mod?",
                $"'{session.ModName}' will be modified, but the original item keeps working.{OwnOptionSentence} The " +
                "mod as it is now is kept as a backup and can be restored with Revert.",
                "Add"),
            _ => ("Convert this mod in place?",
                $"'{session.ModName}' will be modified directly. The original is kept as a backup and can be " +
                "restored with Revert.",
                "Convert"),
        };
        confirm.Request(title, what, verb, session.Apply);
    }

    /// <summary>Where the new files go, for the confirmation; empty when they go beside the original's.</summary>
    private string OwnOptionSentence => session.AddToModOwnOption && session.OwnOptionApplies
        ? " Its new files go into an option of its own beside the original's."
        : string.Empty;

    private void DrawReadiness()
    {
        var task = session.Task;
        if (session.IsBusy)
        {
            Widgets.Spinner(Theme.Accent);
            ImGui.SameLine();
            ImGui.TextUnformatted($"{session.Runner.CurrentLabel} {session.Runner.Elapsed.TotalSeconds:0}s");
            return;
        }

        if (session.ApplyBlockReason == null)
        {
            Widgets.Icon(FontAwesomeIcon.CheckCircle, Theme.Success);
            ImGui.SameLine();
            ImGui.TextColored(Theme.Success, "Ready to convert.");
            return;
        }

        if (session.PreviewBlockReason == null && session.PlanIsSettled && (task.HasBlockers || !task.IsPlanned))
        {
            Widgets.Icon(FontAwesomeIcon.TimesCircle, Theme.Danger);
            ImGui.SameLine();
            ImGui.TextColored(Theme.Danger, task.Diagnostics.Count(d => d.IsBlocker) > 1
                ? "The problems above stop this conversion."
                : "The problem above stops this conversion.");
            return;
        }

        var reason = session.PreviewBlockReason ?? session.ApplyBlockReason;
        var stale  = task.IsPlanned && !session.PlanIsCurrent && !task.IsApplied;
        Widgets.Icon(stale ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.InfoCircle, stale ? Theme.Warning : Theme.Muted);
        ImGui.SameLine();
        ImGui.TextColored(stale ? Theme.Warning : Theme.Muted, reason ?? string.Empty);
    }
}
