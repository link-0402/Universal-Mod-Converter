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

/// <summary>The "To" card for gear and facewear: another item, or another race for the same item.</summary>
internal sealed class GearTargetPanel(ConverterSession session)
{
    private string _targetFilter = string.Empty;

    public void DrawGearTarget()
    {
        if (session.CanConvertGearRace)
        {
            if (ImGui.RadioButton("Another item", !session.GearRaceMode)) session.SetGearRaceMode(false);
            Widgets.Tooltip("Move the mod's models of this item to another item.");
            ImGui.SameLine();
            if (ImGui.RadioButton("Another race", session.GearRaceMode)) session.SetGearRaceMode(true);
            Widgets.Tooltip("Keep the item, and reshape the model the mod has for one race for another race.");
            if (session.GearRaceMode)
            {
                DrawGearRaceTarget();
                return;
            }
        }

        var slotWidth = 120f * Theme.Scale;
        ImGui.SetNextItemWidth(slotWidth);
        using (var combo = ImRaii.Combo("##TargetSlot", SlotInfo.DisplayLabelMap[session.TargetSlot]))
        {
            if (combo.Success)
                foreach (var slot in ConverterSession.OutputSlots)
                    if (ImGui.Selectable(SlotInfo.DisplayLabelMap[slot], slot == session.TargetSlot))
                        session.SetTargetSlot(slot);
        }
        Widgets.Tooltip("Destination slot. Any wearable slot is allowed.");

        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (_targetFilter != session.TargetFilter) _targetFilter = session.TargetFilter;
        if (ImGui.InputTextWithHint("##TargetFilter", "Filter by name or model ID", ref _targetFilter, 128))
            session.SetTargetFilter(_targetFilter);

        if (session.Source is { } source &&
            GearSlots.CrossSlotNote(SlotInfo.ToGearSlot(source.Slot), SlotInfo.ToGearSlot(session.TargetSlot)) is { } note)
        {
            Widgets.Icon(FontAwesomeIcon.InfoCircle, Theme.Info);
            ImGui.SameLine();
            Widgets.ColoredWrapped(Theme.Info, note);
        }

        // The chosen item stays visible even when the filter hides it.
        var rowHeight = ImGui.GetTextLineHeight() * 1.5f;
        if (session.TargetItem is { } chosen)
        {
            Widgets.GameIcon(chosen.Icon, rowHeight);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.Success, chosen.Name);
            ImGui.SameLine();
            Widgets.Muted(chosen.ModelIdDisplay);
            Widgets.ModdedBadge(session.Modded.Item(chosen));
        }
        else
        {
            Widgets.Muted("No target selected.");
        }

        if (!session.GameData.ItemsReady)
        {
            Widgets.Loading("Loading the item list");
            return;
        }

        var items = session.ShownTargetCandidates;
        using var list = ImRaii.Child("##TargetList", new Vector2(-1, -1), true);
        if (!list.Success) return;
        if (items.Count == 0)
        {
            Widgets.MutedWrapped(session.TargetCandidates.Count == 0 ? "No items match."
                : session.FiltersFreeSets ? $"No matching set has only {FreeSetSlotNames()} free."
                : "Every matching item is already modded.");
            return;
        }

        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        Widgets.Clipped(items.Count, rowHeight + spacing, i =>
        {
            var item     = items[i];
            var selected = ReferenceEquals(item, session.TargetItem);
            var modded   = session.Modded.Item(item);
            using var id = ImRaii.PushId(i);
            var start    = ImGui.GetCursorPos();
            if (ImGui.Selectable("##row", selected, ImGuiSelectableFlags.None, new Vector2(0, rowHeight)))
                session.SelectTarget(item);
            Widgets.Tooltip(modded);
            ImGui.SetCursorPos(start);
            Widgets.GameIcon(item.Icon, rowHeight);
            ImGui.SameLine();
            ImGui.SetCursorPosY(start.Y + (rowHeight - ImGui.GetTextLineHeight()) / 2);
            if (modded != null) ImGui.TextColored(Theme.Danger, item.Name);
            else ImGui.TextUnformatted(item.Name);
            var idText = item.ModelIdDisplay;
            ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.CalcTextSize(idText).X);
            Widgets.Muted(idText);
        });
    }

    /// <summary>The slots "Free set" wants free, e.g. "body, legs".</summary>
    public string FreeSetSlotNames()
        => string.Join(", ", session.FreeSetSlots.Order().Select(s => s == GearSlot.RFinger ? "ring" : s.Label()));

    /// <summary>
    /// A gear race conversion: the race whose model the mod has (when it has several) and the
    /// race to give it to. The item stays the same, so there is nothing else to pick.
    /// </summary>
    private void DrawGearRaceTarget()
    {
        var labelWidth = 70f * Theme.Scale;
        var sources = session.GearSourceRaces;

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("From");
        ImGui.SameLine(labelWidth);
        if (sources.Count == 1)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(RaceNames.Describe(session.GearSourceRace));
        }
        else
        {
            ImGui.SetNextItemWidth(-1);
            using var combo = ImRaii.Combo("##GearSourceRace", RaceNames.Describe(session.GearSourceRace));
            if (combo.Success)
                foreach (var race in sources)
                    if (ImGui.Selectable(RaceNames.Describe(race), race == session.GearSourceRace))
                        session.SetGearSourceRace(race);
        }
        Widgets.Tooltip("The races the mod has a model of its own for.");

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("To");
        ImGui.SameLine(labelWidth);
        ImGui.SetNextItemWidth(-1);
        using (var combo = ImRaii.Combo("##GearTargetRace", RaceNames.Describe(session.GearTargetRace)))
        {
            if (combo.Success)
                foreach (var race in session.GearTargetRaces)
                {
                    var own = sources.Contains(race);
                    var label = own ? $"{RaceNames.Describe(race)} (the mod has one)" : RaceNames.Describe(race);
                    if (ImGui.Selectable($"{label}##{race}", race == session.GearTargetRace)) session.SetGearTargetRace(race);
                }
        }
        Widgets.Tooltip("Lalafell convert only among Lalafell.");

        ImGui.Spacing();
        Widgets.MutedWrapped(
            $"The {RaceNames.Name(session.GearSourceRace)} model is reshaped for {RaceNames.Name(session.GearTargetRace)} " +
            "and keeps its materials and textures. The race gets the item's EQDP entry, so the game loads its new model" +
            (session.Source is { } source && SlotInfo.ToGearSlot(source.Slot) == GearSlot.Head
                ? ", and the EST entry naming the extra skeleton its physics bones need."
                : "."));
    }
}
