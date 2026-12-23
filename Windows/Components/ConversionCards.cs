using System;
using System.Numerics;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>The "From" and "To" cards: source root selection and target picker.</summary>
internal sealed class ConversionCards(ConverterSession session)
{
    private const float WideLayoutWidth = 640f;

    private readonly SourceCard _source = new(session);
    private readonly GearTargetPanel _gear = new(session);
    private readonly CustomizationTargetPanel _customization = new(session);
    private readonly AnimationTargetPanel _animation = new(session);

    /// <summary>Draws the cards; <paramref name="height"/> is the height of each in the wide layout, and of the pair in the narrow one.</summary>
    public void Draw(float height)
    {
        var scale  = Theme.Scale;
        var wide   = ImGui.GetContentRegionAvail().X >= WideLayoutWidth * scale;

        if (!wide)
        {
            var from = 150f * scale;
            DrawCard("##FromCard", new Vector2(-1, from), _source.DrawSource);
            DrawCard("##ToCard", new Vector2(-1, Math.Max(from, height - from - ImGui.GetStyle().ItemSpacing.Y)), DrawTarget);
            return;
        }

        using var table = ImRaii.Table("##Cards", 3, ImGuiTableFlags.None);
        if (!table.Success) return;
        var arrowWidth = ImGui.GetFrameHeight();
        ImGui.TableSetupColumn("From", ImGuiTableColumnFlags.WidthStretch, 0.42f);
        ImGui.TableSetupColumn("Arrow", ImGuiTableColumnFlags.WidthFixed, arrowWidth);
        ImGui.TableSetupColumn("To", ImGuiTableColumnFlags.WidthStretch, 0.58f);

        ImGui.TableNextColumn();
        DrawCard("##FromCard", new Vector2(-1, height), _source.DrawSource);
        ImGui.TableNextColumn();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + height / 2 - ImGui.GetTextLineHeight() / 2);
        Widgets.Icon(FontAwesomeIcon.ArrowRight, Theme.Muted);
        ImGui.TableNextColumn();
        DrawCard("##ToCard", new Vector2(-1, height), DrawTarget);
    }

    private static void DrawCard(string id, Vector2 size, Action content)
    {
        Widgets.BeginCard(id, size);
        try { content(); }
        finally { Widgets.EndCard(); }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Target
    // ─────────────────────────────────────────────────────────────────────────

    private void DrawTarget()
    {
        const string hideTooltip =
            "Leave out targets another mod already changes in your collection (the ones shown in red). " +
            "Whatever is selected or ticked always stays. An idle's slots and the races to retarget to are left " +
            "out only for what the mod itself has, so ticking in one of those lists never hides anything in the " +
            "other; other conflicts there still show in red.";
        var hide = session.HideModdedTargets;
        if (session.CanFilterFreeSets)
        {
            var free = session.OnlyFreeSetTargets;
            if (Widgets.SectionTitle("To", FontAwesomeIcon.Bullseye, "Hide modded##HideModded", ref hide, hideTooltip,
                    "Free set##FreeSet", ref free,
                    $"List only items of sets in which exactly the slots this mod has items in are free ({_gear.FreeSetSlotNames()}), " +
                    "and every other slot of the set is already changed by a mod in your collection. The selected " +
                    "item's slot counts in place of the source's. Gear and accessories count apart. The selected item always stays."))
            {
                session.SetHideModdedTargets(hide);
                session.SetOnlyFreeSetTargets(free);
            }
        }
        else if (Widgets.SectionTitle("To", FontAwesomeIcon.Bullseye, "Hide modded##HideModded", ref hide, hideTooltip))
            session.SetHideModdedTargets(hide);
        if (session.Source is not { } source)
        {
            Widgets.MutedWrapped("Select a source item first.");
            return;
        }

        if (source.Animation is { } animation) _animation.Draw(animation);
        else if (source.IsCustomization) _customization.DrawCustomizationTarget(source);
        else _gear.DrawGearTarget();
    }
}
