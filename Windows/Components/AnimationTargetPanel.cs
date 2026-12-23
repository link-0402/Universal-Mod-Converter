using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Services;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>
/// The "To" card for animations: the slots an idle plays in, swapping an emote or expression, and
/// retargeting to other races.
/// </summary>
internal sealed class AnimationTargetPanel(ConverterSession session)
{
    private readonly IdleSlotList _slots = new(session);
    private readonly EmoteList _emotes = new(session);
    private readonly ExpressionPicker _expressions = new(session);
    private readonly RetargetRaceList _races = new(session);

    public void Draw(AnimationSource source)
    {
        if (source.Kind == AnimationSourceKind.Idle)
        {
            DrawIdle(source);
            return;
        }

        var operation = session.AnimationOperation;
        var facial = source.Kind == AnimationSourceKind.Expression;
        var toSlots = operation == AnimationOperation.Swap && session.AnimationAcrossKinds;
        using (ImRaii.Disabled(!session.CanSwapAnimation))
        {
            if (ImGui.RadioButton(facial ? "Swap to another expression" : "Swap to another emote", operation == AnimationOperation.Swap && !toSlots))
            {
                session.SetAnimationOperation(AnimationOperation.Swap);
                session.SetAnimationAcrossKinds(false);
            }
        }
        Widgets.Tooltip(!session.CanSwapAnimation ? "Only idles, emotes and expressions can be swapped."
            : facial ? "Play this face for another expression of the emote list, with its pace and options."
            : "Play this animation for another emote, for the same race.");
        if (source.Kind == AnimationSourceKind.Emote)
        {
            ImGui.SameLine(0, 20f * Theme.Scale);
            var looped = session.CanSwapAcrossKinds(source);
            using (ImRaii.Disabled(!looped))
            {
                if (ImGui.RadioButton("Swap to idle slots", toSlots))
                {
                    session.SetAnimationOperation(AnimationOperation.Swap);
                    session.SetAnimationAcrossKinds(true);
                }
            }
            Widgets.Tooltip(looped
                ? "Play this looped emote as an idle: its loop goes to each ticked slot's loop and its start to the slot's start."
                : "Only looped emotes (a loop with a start, like dances and Box) can play as an idle.");
        }
        using (ImRaii.Disabled(facial))
        {
            ImGui.SameLine(0, 20f * Theme.Scale);
            if (ImGui.RadioButton("Retarget to other races", operation == AnimationOperation.Retarget))
                session.SetAnimationOperation(AnimationOperation.Retarget);
            Widgets.Tooltip(facial
                ? "Faces play on each race's own face skeleton, so there is nothing to retarget."
                : "Rebuild the animation for other races' skeletons, rescaled to their proportions.");
            ImGui.SameLine(0, 20f * Theme.Scale);
            if (ImGui.RadioButton("Only add an expression", operation == AnimationOperation.Expression))
                session.SetAnimationOperation(AnimationOperation.Expression);
            Widgets.Tooltip(facial
                ? "This already is a facial expression."
                : "Keep the animation where it is and give it a facial expression.");
        }
        ImGui.Spacing();

        if (facial)
        {
            _expressions.DrawExpressionSwap(source);
            return;
        }

        if (operation == AnimationOperation.Expression)
        {
            _expressions.DrawExpressionPicker();
            if (session.NeedsAnimationSourceContainer) DrawSourceContainer(source);
            return;
        }

        // Above the operation's own controls, whose lists fill the rest of the card.
        var attach = session.AttachExpression;
        if (ImGui.Checkbox("Also attach a facial expression", ref attach)) session.SetAttachExpression(attach);
        Widgets.Tooltip("The converted animation plays with the face of a game emote or of another mod.");
        if (attach) _expressions.DrawExpressionPicker();
        ImGui.Spacing();

        if (operation == AnimationOperation.Retarget) _races.DrawRetarget(source);
        else if (toSlots) DrawEmoteSlots(source);
        else _emotes.DrawEmoteSwap(source, loopedOnly: false);
    }

    /// <summary>A looped emote into idle slots: the family to take them from, then the slots, as for an idle.</summary>
    private void DrawEmoteSlots(AnimationSource source)
    {
        if (session.NeedsAnimationSourceContainer) DrawSourceContainer(source);
        _slots.DrawTargetFamily(source);
        ImGui.Spacing();

        var slots = session.AnimationSlots;
        if (slots.Count == 0)
        {
            Widgets.MutedWrapped("The game's slots for this idle could not be found.");
            return;
        }
        _slots.DrawIdleSlots(source, slots);
    }

    /// <summary>
    /// The version the slot groups, or the option group of an expression added to this mod, use
    /// when several options of the mod have their own: one group can hold only one file per
    /// animation. Nothing is preselected, so the choice is always deliberate.
    /// </summary>
    private void DrawSourceContainer(AnimationSource source)
    {
        var chosen = source.Providers.FirstOrDefault(p => p.Address == session.AnimationSourceContainer);
        ImGui.AlignTextToFramePadding();
        Widgets.ColoredWrapped(Theme.Warning, "Take it from");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        using (var combo = ImRaii.Combo("##SourceContainer", chosen?.Label ?? "Choose an option", ImGuiComboFlags.HeightLarge))
        {
            if (combo.Success)
                foreach (var provider in source.Providers)
                {
                    using var id = ImRaii.PushId($"{provider.Address.Group}/{provider.Address.Index}");
                    if (ImGui.Selectable(provider.Label, provider == chosen)) session.SetAnimationSourceContainer(provider.Address);
                }
        }
        Widgets.Tooltip(!session.AnimationSlotGroups
            ? "Several options of this mod have their own version of this animation, and the new option group can hold only " +
              "one of them. Choose the one to use; the options themselves stay as they are."
            : session.EffectiveOutputMode == ConversionOutputMode.AddToMod
                ? "Several options of this mod have their own version of this animation, and the slot groups can hold only " +
                  "one of them. Choose the one to use; the options themselves stay as they are."
                : "Several options of this mod have their own version of this animation, and the slot groups can hold only " +
                  "one of them. Choose the one to use: the animation leaves those options for the groups, so the other " +
                  "versions are left out.");
    }

    // ── Idles ───────────────────────────────────────────────────────────────

    /// <summary>
    /// An idle plays in every ticked slot, its current one only while that stays ticked.
    /// Retargeting and a facial expression apply wherever it plays, so they are boxes of their own.
    /// </summary>
    private void DrawIdle(AnimationSource source)
    {
        var toEmote = session.AnimationAcrossKinds;
        if (ImGui.RadioButton("To idle slots", !toEmote)) session.SetAnimationAcrossKinds(false);
        Widgets.Tooltip($"Play the animation in other slots of the {IdleSlots.GetFamily(source.Family ?? string.Empty)?.Label.ToLowerInvariant() ?? "idle"} " +
                        "family, or in slots of another family (chair or ground sitting, lying...): its loop goes to each " +
                        "ticked slot's loop and its start to the slot's start.");
        ImGui.SameLine(0, 20f * Theme.Scale);
        if (ImGui.RadioButton("To a looped emote", toEmote)) session.SetAnimationAcrossKinds(true);
        Widgets.Tooltip("Play the animation for a looped emote instead (a dance, Box, a cheer...): its loop goes to the emote's " +
                        "loop and its start to the emote's start. Most looped emotes have no start of their own, and then the " +
                        "idle's start is left out.");

        var retarget = session.AnimationAlsoRetargets;
        if (ImGui.Checkbox("Retarget to other races", ref retarget)) session.SetAnimationAlsoRetargets(retarget);
        Widgets.Tooltip("Also rebuild the animation for other races' skeletons, rescaled to their proportions, in every slot " +
                        "it plays in. Only races the game has a file of their own for there are listed: the others play " +
                        "their parent race's (the game's race tree) and never load one of their own.");
        ImGui.SameLine(0, 20f * Theme.Scale);
        var attach = session.AttachExpression;
        if (ImGui.Checkbox("Attach a facial expression", ref attach)) session.SetAttachExpression(attach);
        Widgets.Tooltip("The animation plays with the face of a game emote or of another mod, in every slot it plays in.");
        if (attach) _expressions.DrawExpressionPicker();
        if (session.NeedsAnimationSourceContainer) DrawSourceContainer(source);
        if (!toEmote) _slots.DrawTargetFamily(source);
        ImGui.Spacing();

        var slots = session.AnimationSlots;
        if (!toEmote && slots.Count == 0)
        {
            Widgets.MutedWrapped("The game's slots for this idle could not be found.");
            return;
        }

        // Side by side, both lists get the height the card has left.
        using var table = ImRaii.Table("##IdleTargets", retarget ? 2 : 1, ImGuiTableFlags.SizingStretchSame);
        if (!table.Success) return;
        ImGui.TableNextColumn();
        if (toEmote) _emotes.DrawEmoteSwap(source, loopedOnly: true);
        else _slots.DrawIdleSlots(source, slots);
        if (!retarget) return;
        ImGui.TableNextColumn();
        _races.DrawRetargetSource(source);
        _races.DrawTargetRaces(source, 1);
    }
}
