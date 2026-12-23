using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using UniversalModConverter.Core;
using UniversalModConverter.Services;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>The slots an idle or looped emote goes to: their family, and the ones ticked in it.</summary>
internal sealed class IdleSlotList(ConverterSession session)
{
    /// <summary>The family of idle slots the idle or looped emote goes to, on one line.</summary>
    public void DrawTargetFamily(AnimationSource source)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Family");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        var current = IdleSlots.GetFamily(session.AnimationTargetFamily);
        using (var combo = ImRaii.Combo("##TargetFamily", current?.Label ?? session.AnimationTargetFamily))
        {
            if (combo.Success)
                foreach (var family in IdleSlots.Families)
                    if (ImGui.Selectable(family.Key == source.Family ? $"{family.Label} (current)" : family.Label, family == current))
                        session.SetAnimationTargetFamily(family.Key);
        }
        Widgets.Tooltip(source.Kind == AnimationSourceKind.Idle
            ? "The kind of idle the animation plays as: its own, or another (a standing idle as a sitting one, say). In " +
              "another family it has no slot of its own, so it stays where it is as the output mode says: adding to this " +
              "mod keeps it, converting in place moves it away. Changing it clears the ticked slots."
            : "The kind of idle the emote becomes. Changing it clears the ticked slots.");
    }

    public void DrawIdleSlots(AnimationSource source, IReadOnlyList<IdleSlot> slots)
    {
        // An idle has a slot of its own here only in its own family; in another it goes like a looped emote.
        var idle = source.Kind == AnimationSourceKind.Idle && session.AnimationTargetFamily == source.Family;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Output slots");
        Widgets.Tooltip((idle
                            ? "Tick every slot the animation should play in. Its current slot keeps it only while ticked: " +
                              "unticked, converting in place moves it away, while adding to this mod leaves it there as it is."
                            : "Tick every slot the animation should play in. Where it plays now, it stays as the output mode " +
                              "says: adding to this mod keeps it, converting in place moves it away.") +
                        "\n\nTicked in more than one slot, every race gets a single-select option group in Penumbra with an " +
                        "option for each ticked slot, starting on \"-\", so the slot each race plays it in is chosen there." +
                        (idle ? " The animation's own files move into those groups too, in every output mode." : string.Empty));
        if (session.AnimationSlotGroups)
        {
            ImGui.SameLine();
            Widgets.Badge("slot choice per race", Theme.Accent);
            Widgets.Tooltip($"Every race gets a single-select option group, \"{session.SlotGroupName(source)} " +
                            $"({RaceNames.Name(source.Races.FirstOrDefault())})\" and so on, with an option for each ticked slot " +
                            "in slot order. " +
                            (idle
                                ? "The animation's own files move out of the options they are in, into the option for its own " +
                                  "slot, in every output mode. Every group starts on \"-\", so the animation plays nowhere until " +
                                  "a slot is chosen in Penumbra."
                                : "Every group starts on \"-\", so the animation plays in no slot until one is chosen in Penumbra.") +
                            " Tick only one slot to place the animation there directly.");
        }

        var missing = slots.Count(s => !session.IsCurrentSlot(source, s) && !session.CanSwapToIdleSlot(source, s));
        using var list = ImRaii.Child("##Slots", new Vector2(-1, -1), true);
        if (!list.Success) return;
        var hidden = new List<string>();
        foreach (var slot in slots)
        {
            var current = session.IsCurrentSlot(source, slot);
            var ticked = session.AnimationOutputSlots.Contains(slot.Index);
            if (!current && !ticked && !session.CanSwapToIdleSlot(source, slot)) continue;
            // The current slot stays for orientation, whoever changes it.
            if (!current && session.HidesIdleSlot(source, slot, ticked))
            {
                hidden.Add(slot.Label);
                continue;
            }
            var modded = session.ModdedIdleSlot(source, slot);
            using var id = ImRaii.PushId(slot.Index);
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger, modded != null))
            {
                if (ImGui.Checkbox(current ? $"{slot.Label} (current)" : slot.Label, ref ticked))
                    session.SetAnimationOutputSlot(slot.Index, ticked);
            }
            var keys = slot.StartKey == null ? $"{slot.LoopKey} (no start animation)" : $"{slot.LoopKey} and {slot.StartKey}";
            Widgets.Tooltip(current ? $"{keys}\nWhere the animation plays now." : keys, modded);
        }
        if (hidden.Count > 0)
            LeftOutNotes.HiddenNote(hidden, hidden.Count == 1 ? "slot" : "slots",
                $"Another mod in your collection already changes {(hidden.Count == 1 ? "that slot" : "those slots")} " +
                "for the races in this mod.");
        if (missing > 0) LeftOutNotes.NotListed(source, missing, missing == 1 ? "slot is" : "slots are");
    }
}
