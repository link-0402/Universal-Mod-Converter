using System;
using System.Linq;
using System.Numerics;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>
/// The conversion plan: what is previewed and converted, each entry shown as source icon →
/// target icon with its switch and remove button. Nothing converts until it is in here, so
/// even a single conversion is confirmed by adding it, and the cards above only ever choose
/// what to add next.
/// </summary>
internal sealed class QueuePanel(ConverterSession session, PartsWindow parts)
{
    /// <summary>Draws the add button and the plan card, <paramref name="height"/> tall; the card scrolls past that.</summary>
    public void Draw(float height)
    {
        DrawAddButton();
        ImGui.Spacing();

        var iconSize = ImGui.GetTextLineHeight() * 2.2f;
        Widgets.BeginCard("##PlanCard", new Vector2(-1, height));
        try { DrawPlan(iconSize); }
        finally { Widgets.EndCard(); }
    }

    private void DrawPlan(float iconSize)
    {
        if (session.Queue.Count == 0)
        {
            Widgets.SectionTitle("Conversion plan", FontAwesomeIcon.ListUl);
            Widgets.MutedWrapped("Nothing planned yet. Everything you add here is converted together.");
            return;
        }

        if (Widgets.SectionTitle($"Conversion plan ({session.Queue.Count})", FontAwesomeIcon.ListUl,
                FontAwesomeIcon.TrashAlt, "Clear the plan", "Remove every conversion from the plan."))
            session.ClearQueue();

        Guid? remove = null;
        var rowHeight = iconSize + ImGui.GetStyle().ItemSpacing.Y;
        Widgets.Clipped(session.Queue.Count, rowHeight, i =>
        {
            var entry = session.Queue[i];
            using var id = ImRaii.PushId(entry.Id.ToString());
            var rowStart = ImGui.GetCursorPosY();

            // The checkbox sits level with the icons rather than at the top of the row.
            ImGui.SetCursorPosY(rowStart + (iconSize - ImGui.GetFrameHeight()) / 2);
            var enabled = entry.Enabled;
            if (ImGui.Checkbox("##enabled", ref enabled)) session.SetQueueEntryEnabled(entry.Id, enabled);
            Widgets.Tooltip(enabled ? "Leave this one out when converting." : "Include this one when converting.");

            var partsLabel = enabled && parts.HasModels(entry) ? PartsLabel(parts.LeftOut(entry)) : null;
            ImGui.SameLine();
            ImGui.SetCursorPosY(rowStart);
            var width = ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X;
            if (partsLabel != null)
                width -= Widgets.IconTextButtonWidth(FontAwesomeIcon.PuzzlePiece, partsLabel) + ImGui.GetStyle().ItemSpacing.X;
            using (ImRaii.PushStyle(ImGuiStyleVar.Alpha, enabled ? 1f : 0.45f))
                ConversionRow.Draw(entry.Source, entry.Target, iconSize, width);

            if (entry.Rejected)
            {
                ImGui.SameLine();
                ImGui.SetCursorPosY(rowStart + (iconSize - ImGui.GetFrameHeight()) / 2);
                // Left out for overlapping another conversion, or for a problem of its own.
                Widgets.Badge(entry.Diagnostics.Any(d => d.Code == "queue_conflict") ? "Overlaps another" : "Left out", Theme.Danger);
                if ((entry.Diagnostics.FirstOrDefault(d => d.IsBlocker) ?? entry.Diagnostics.FirstOrDefault()) is { } reason)
                    Widgets.Tooltip(reason.Message);
            }
            else if (entry.Task.AnimationRequest is { EveryVersion: true } every)
            {
                ImGui.SameLine();
                ImGui.SetCursorPosY(rowStart + (iconSize - ImGui.GetFrameHeight()) / 2);
                Widgets.Badge("Every version", Theme.Accent);
                // The text names every emote of the group, so it is only put together to be shown.
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    var together = session.SwapChoiceGroup(entry);
                    var targets = string.Join(", ", together.Select(e => e.Task.AnimationRequest!.Variants[0].Label));
                    Widgets.Tooltip(every.GroupPerVersion
                        ? $"Each version of {entry.Source.Name} in the mod's options gets a single-select option group whose options " +
                          $"are {entry.Source.Name} itself and {targets}, so you pick the emote each version plays as; a version " +
                          "alone in a group of its own gets them as new options there. Each new group starts on \"-\"; choose in " +
                          "Penumbra. Where two versions pick the same emote, Penumbra takes each file from the group lower in the list."
                        : $"{targets} {(together.Count == 1 ? "gets" : "each get")} a single-select option group " +
                          $"whose options are the versions of {entry.Source.Name} in the mod's options, so each emote plays the " +
                          "version picked there. Each group starts on \"-\"; choose one in Penumbra.");
                }
            }
            else if (session.SwapChoiceGroup(entry) is { Count: > 1 } group)
            {
                ImGui.SameLine();
                ImGui.SetCursorPosY(rowStart + (iconSize - ImGui.GetFrameHeight()) / 2);
                Widgets.Badge("Emote choice", Theme.Accent);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    Widgets.Tooltip($"{entry.Source.Name} goes to {string.Join(", ", group.Select(e => e.Task.AnimationRequest!.Variants[0].Label))} as the options of " +
                                    "a single-select option group, so one of them plays it at a time. The group starts " +
                                    "on \"-\"; choose one in Penumbra.");
            }

            if (session.NeedsSourceChoice(entry))
            {
                ImGui.SameLine();
                ImGui.SetCursorPosY(rowStart + (iconSize - ImGui.GetFrameHeight()) / 2);
                DrawSourceChoice(entry);
            }

            if (partsLabel != null) DrawPartsButton(entry, partsLabel, rowStart + (iconSize - ImGui.GetFrameHeight()) / 2);

            ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.GetFrameHeight());
            ImGui.SetCursorPosY(rowStart + (iconSize - ImGui.GetFrameHeight()) / 2);
            if (Widgets.IconButton("##remove", FontAwesomeIcon.Times, "Remove from the plan"))
                remove = entry.Id;

            // Every row takes the same height, which the clipper counts on.
            ImGui.SetCursorPosY(rowStart + rowHeight);
        });

        if (remove is { } removed) session.RemoveFromQueue(removed);
    }

    /// <summary>Says how many parts are left out, which can happen automatically.</summary>
    private static string PartsLabel(int off) => off > 0 ? $"Parts ({off} off)" : "Parts";

    /// <summary>Opens the parts of the entry's models.</summary>
    private void DrawPartsButton(QueuedConversion entry, string label, float y)
    {
        ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X -
                       Widgets.IconTextButtonWidth(FontAwesomeIcon.PuzzlePiece, label));
        ImGui.SetCursorPosY(y);
        if (Widgets.IconTextButton(FontAwesomeIcon.PuzzlePiece, label, null,
                "Choose which parts of the model to keep, and see them on your character." +
                (parts.LeftOut(entry) > 0 ? " Body parts are left out automatically when a model changes slots." : string.Empty)))
            parts.Toggle(entry);
    }

    /// <summary>
    /// The version an expression added to this mod uses, when several options of the mod have
    /// their own and none was chosen before it was added to the plan. It is chosen here, on the
    /// entry itself: the cards above only decide what gets added next.
    /// </summary>
    private void DrawSourceChoice(QueuedConversion entry)
    {
        Widgets.Icon(FontAwesomeIcon.ExclamationTriangle, Theme.Warning);
        ImGui.SameLine();
        var room = ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X * 2;
        ImGui.SetNextItemWidth(Math.Max(ImGui.GetFrameHeight() * 4, Math.Min(220f * Theme.Scale, room)));
        using (var combo = ImRaii.Combo("##TakeFrom", "Take it from", ImGuiComboFlags.HeightLarge))
        {
            if (combo.Success)
                foreach (var provider in entry.SourceChoices)
                {
                    using var id = ImRaii.PushId($"{provider.Address.Group}/{provider.Address.Index}");
                    if (ImGui.Selectable(provider.Label)) session.ChooseQueueEntrySource(entry.Id, provider);
                }
        }
        Widgets.Tooltip("Several options of this mod have their own version of this animation, and the new " +
                        "option group can hold only one of them. Choose the one to use; the options themselves stay " +
                        "as they are.");
    }

    private void DrawAddButton()
    {
        var reason = session.EnqueueBlockReason;
        if (Widgets.Button("Add selection to conversion plan##Enqueue", reason, new Vector2(260f * Theme.Scale, 0),
                primary: reason == null && session.Queue.Count == 0))
            session.EnqueueCurrent();
        if (reason == null)
            Widgets.Tooltip("Add what the cards above describe to the plan below. Only what is in the plan is converted.");
    }
}

/// <summary>One conversion as source icon → target icon.</summary>
internal static class ConversionRow
{
    /// <summary>Draws the row, with the names shortened when it would be wider than <paramref name="width"/>.</summary>
    public static void Draw(ConversionSide source, ConversionSide target, float iconSize, float width)
    {
        float arrow;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            arrow = ImGui.CalcTextSize(FontAwesomeIcon.LongArrowAltRight.ToIconString()).X;
        var room       = Math.Max(0, width - iconSize * 2 - arrow - ImGui.GetStyle().ItemSpacing.X * 4);
        var sourceRoom = Math.Max(room / 2, room - ImGui.CalcTextSize(target.Name).X);
        var targetRoom = Math.Max(room / 2, room - ImGui.CalcTextSize(source.Name).X);
        using (ImRaii.Group())
        {
            using (ImRaii.PushId("source")) DrawSide(source, iconSize, sourceRoom, Theme.Muted);
            ImGui.SameLine();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (iconSize - ImGui.GetTextLineHeight()) / 2);
                ImGui.TextColored(Theme.Accent, FontAwesomeIcon.LongArrowAltRight.ToIconString());
            }
            ImGui.SameLine();
            using (ImRaii.PushId("target")) DrawSide(target, iconSize, targetRoom, Theme.Success);
        }
    }

    /// <summary>The glyph standing in for a kind of root the game has no icon for.</summary>
    public static FontAwesomeIcon Glyph(AssetKind kind) => kind switch
    {
        AssetKind.Hair                       => FontAwesomeIcon.Cut,
        AssetKind.Face                       => FontAwesomeIcon.UserCircle,
        AssetKind.Body                       => FontAwesomeIcon.HandPaper,
        AssetKind.Tail or AssetKind.VieraEar => FontAwesomeIcon.Paw,
        AssetKind.Animation                  => FontAwesomeIcon.Running,
        _                                    => FontAwesomeIcon.Tshirt,
    };

    private static void DrawSide(ConversionSide side, float iconSize, float nameWidth, Vector4 detailColor)
    {
        if (side.Icon != 0) Widgets.GameIcon(side.Icon, iconSize);
        else Widgets.GlyphBox(Glyph(side.Kind), iconSize);

        ImGui.SameLine();
        using (ImRaii.Group())
        {
            var name = Widgets.Truncate(side.Name, nameWidth);
            ImGui.TextUnformatted(name);
            if (name != side.Name) Widgets.Tooltip(side.Name);
            if (side.Detail.Length > 0) ImGui.TextColored(detailColor, side.Detail);
        }
    }
}
