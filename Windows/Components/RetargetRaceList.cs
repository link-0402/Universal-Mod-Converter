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

/// <summary>The races an animation is retargeted from and to.</summary>
internal sealed class RetargetRaceList(ConverterSession session)
{
    public void DrawRetarget(AnimationSource source)
    {
        DrawRetargetSource(source);
        Widgets.MutedWrapped("To: only races the game has this animation for are listed. The others play another race's.");
        DrawTargetRaces(source, 2);
    }

    /// <summary>The race whose files are rebuilt, on one line.</summary>
    public void DrawRetargetSource(AnimationSource source)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("From");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        using (var combo = ImRaii.Combo("##SourceRace", ConverterSession.RaceLabel(session.AnimationSourceRace)))
        {
            if (combo.Success)
                foreach (var race in source.Races)
                    if (ImGui.Selectable(RaceNames.Describe(race), race == session.AnimationSourceRace))
                        session.SetAnimationSourceRace(race);
        }
        Widgets.Tooltip("The race whose files are rebuilt. Only races this mod provides the animation for are listed.");
    }

    /// <summary>
    /// The races the retarget writes, in <paramref name="columns"/> columns filling the rest of the
    /// card: the source race first, then those to rebuild the animation for, then how many
    /// "Hide modded" leaves out.
    /// </summary>
    public void DrawTargetRaces(AnimationSource source, int columns)
    {
        // Only races with a file of their own can be given one.
        var sourceRace = session.AnimationSourceRace;
        var retargetable = session.RetargetRaces(source);
        var ticked = session.AnimationTargetRaces;
        var targets = GenderRaces.Playable.Where(r => r != sourceRace && retargetable.Contains(r)).ToList();
        using var grid = ImRaii.Child("##Races", new Vector2(-1, -1), true);
        if (!grid.Success) return;
        if (targets.Count == 0)
        {
            Widgets.MutedWrapped("The game has this animation for no other race: every other race plays the one of a race " +
                                 "it inherits from, so there is no race to retarget it to.");
            return;
        }
        var hidden = new List<string>();
        using (var table = ImRaii.Table("##RaceTable", columns, ImGuiTableFlags.SizingStretchSame))
        {
            if (!table.Success) return;
            DrawSourceRace(source, sourceRace);
            foreach (var race in targets)
            {
                var included = ticked.Contains(race);
                if (session.HidesRetargetRace(source, race, included))
                {
                    hidden.Add(ConverterSession.RaceLabel(race));
                    continue;
                }
                var provided = source.Races.Contains(race);
                var modded   = session.ModdedRetargetRace(source, race);
                ImGui.TableNextColumn();
                using var id = ImRaii.PushId(race);
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger, modded != null))
                {
                    if (ImGui.Checkbox(ConverterSession.RaceLabel(race), ref included)) session.SetAnimationTargetRace(race, included);
                }
                Widgets.Tooltip(provided
                    ? $"{RaceNames.Describe(race)}. The mod already has this animation for this race; it would be replaced."
                    : RaceNames.Describe(race), modded);
                if (provided)
                {
                    ImGui.SameLine();
                    Widgets.Badge("in mod", Theme.Warning);
                }
                DrawBorrowers(source, race);
            }
        }
        if (hidden.Count > 0)
            LeftOutNotes.HiddenNote(hidden, hidden.Count == 1 ? "race" : "races",
                $"Another mod in your collection already changes " +
                $"{(source.Kind == AnimationSourceKind.Idle ? source.Label : "this animation")} for " +
                $"{(hidden.Count == 1 ? "that race" : "those races")}.");
    }

    /// <summary>
    /// The source race, ticked while the output keeps its animation. Only a new mod leaves that
    /// to the user: adding to this mod always keeps it, and converting in place moves it to the
    /// ticked races, unless the idle goes into slot groups, where it keeps a group of its own.
    /// </summary>
    private void DrawSourceRace(AnimationSource source, ushort race)
    {
        ImGui.TableNextColumn();
        using var id = ImRaii.PushId("source");
        // A new mod keeping the whole mod is converted as in place, so it moves the animation too.
        var mode = session.PlanOutputMode;
        var kept = session.AnimationSourceRaceStays;
        using (ImRaii.Disabled(!mode.IsNewMod()))
        {
            if (ImGui.Checkbox($"{ConverterSession.RaceLabel(race)} (source)", ref kept)) session.SetAnimationIncludesSourceRace(kept);
        }
        Widgets.Tooltip(mode switch
        {
            ConversionOutputMode.InPlace when session.AnimationSlotGroups
                                          => $"{RaceNames.Describe(race)}, the race it is retargeted from. In slot groups it keeps " +
                                             "its animation, in a group of its own like the ticked races'.",
            ConversionOutputMode.AddToMod => $"{RaceNames.Describe(race)}, the race it is retargeted from. Adding to this mod always " +
                                             "keeps its animation.",
            ConversionOutputMode.InPlace when session.NewModKeepsWholeMod
                                          => $"{RaceNames.Describe(race)}, the race it is retargeted from. A new mod copying the " +
                                             "whole mod moves the animation from it to the ticked races, as converting in place " +
                                             "would; tick \"Only what's converted\" to choose.",
            ConversionOutputMode.InPlace  => $"{RaceNames.Describe(race)}, the race it is retargeted from. Converting in place moves " +
                                             "the animation from it to the ticked races; add to this mod to keep it too.",
            _                             => $"{RaceNames.Describe(race)}, the race it is retargeted from. Ticked, the new mod holds " +
                                             "its animation too; untick it to leave it out.",
        });
        DrawBorrowers(source, race);
    }

    /// <summary>
    /// Under a race's entry, the races that borrow its file and are not listed themselves: they
    /// play whatever that file holds.
    /// </summary>
    private void DrawBorrowers(AnimationSource source, ushort lender)
    {
        var borrowers = session.RetargetBorrowers(source, lender);
        if (borrowers.Count == 0) return;
        var indent = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X;
        ImGui.Indent(indent);
        Widgets.MutedWrapped($"Also plays for {string.Join(", ", borrowers.Select(ConverterSession.RaceLabel))}");
        ImGui.Unindent(indent);
        Widgets.Tooltip("These races have no file of their own for this animation and play this race's, so they get " +
                        "whatever it holds.");
    }
}
