using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using UniversalModConverter.Core;
using UniversalModConverter.Services;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>The emotes an animation can move to, with their filters, and the buttons that add several of them at once.</summary>
internal sealed class EmoteList(ConverterSession session)
{
    private string _emoteFilter = string.Empty;
    private EmoteFilter _emoteKind = EmoteFilter.All;

    /// <summary>The emotes the animation can move to; only looped ones for an idle (<paramref name="loopedOnly"/>).</summary>
    public void DrawEmoteSwap(AnimationSource source, bool loopedOnly)
    {
        var emotes = session.AnimationEmotes;
        if (emotes == null)
        {
            Widgets.Loading("Reading the emote list");
            return;
        }

        // The kind filter is as wide as its longest label; the text filter takes the rest of the line.
        var kindWidth = EmoteKinds.Max(k => ImGui.CalcTextSize(EmoteGroups.Label(k)).X) +
                        ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth(-(kindWidth + ImGui.GetStyle().ItemSpacing.X));
        ImGui.InputTextWithHint("##EmoteFilter", "Filter emotes", ref _emoteFilter, 64);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(kindWidth);
        using (var combo = ImRaii.Combo("##EmoteKind", EmoteGroups.Label(_emoteKind)))
        {
            if (combo.Success)
                foreach (var kind in EmoteKinds)
                    if (ImGui.Selectable(EmoteGroups.Label(kind), kind == _emoteKind))
                        _emoteKind = kind;
        }
        Widgets.Tooltip("List only the dances and cheers, the other emotes, those that play on until stopped (marked at " +
                        "the right) or those that play once.");
        if (emotes.FirstOrDefault(e => e.Id == session.AnimationTargetEmote) is { } chosen)
        {
            ImGui.TextColored(Theme.Success, chosen.Name);
            ImGui.SameLine();
            Widgets.Muted(string.Join(", ", chosen.Timelines.Select(t => t.Label)));
            Widgets.ModdedBadge(session.ModdedEmote(source, chosen));
        }
        else Widgets.Muted("No emote selected.");

        // An emote can go to several emotes at once, each its own entry of the plan.
        var ticks = !loopedOnly && source.Kind == AnimationSourceKind.Emote;
        var filter = _emoteFilter.Trim();
        var missing = 0;
        var matching = new List<EmoteInfo>();
        foreach (var emote in emotes.Where(e => e.Id != source.EmoteId && (!loopedOnly || e.IsLooped)))
        {
            if (emote.Id != session.AnimationTargetEmote && !session.CanSwapToEmote(source, emote)) missing++;
            else if (EmoteGroups.Matches(_emoteKind, emote.IsDance, emote.Loops) &&
                     (filter.Length == 0 || emote.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                      emote.Timelines.Any(t => t.Key.Contains(filter, StringComparison.OrdinalIgnoreCase))))
                matching.Add(emote);
        }
        var shown = matching.Where(e => session.ShowsTarget(session.HideModdedTargets ? session.ModdedEmote(source, e) : null,
                e.Id == session.AnimationTargetEmote || ticks && session.AnimationTickedEmotes.Contains(e.Id)))
            .ToList();
        if (ticks) DrawEmoteTicks(source, shown);
        if (missing > 0) LeftOutNotes.NotListed(source, missing, missing == 1 ? "emote is" : "emotes are");
        using var list = ImRaii.Child("##Emotes", new Vector2(-1, -1), true);
        if (!list.Success) return;
        if (shown.Count == 0 && matching.Count > 0)
        {
            Widgets.Muted("Every matching emote is already modded.");
            return;
        }
        var rowHeight = ImGui.GetTextLineHeight() * 1.5f;
        Widgets.Clipped(shown.Count, rowHeight + ImGui.GetStyle().ItemSpacing.Y, i =>
        {
            var emote = shown[i];
            using var id = ImRaii.PushId((int)emote.Id);
            if (ticks)
            {
                var start = ImGui.GetCursorPosY();
                ImGui.SetCursorPosY(start + (rowHeight - ImGui.GetFrameHeight()) / 2);
                var ticked = session.AnimationTickedEmotes.Contains(emote.Id);
                if (ImGui.Checkbox("##tick", ref ticked)) session.SetAnimationEmoteTicked(emote.Id, ticked);
                Widgets.Tooltip("Tick to add a swap to this emote with the others ticked.");
                ImGui.SameLine();
                ImGui.SetCursorPosY(start);
            }
            if (EmoteRow(emote.Icon, emote.Name, emote.Id == session.AnimationTargetEmote, true,
                    string.Join("\n", emote.Timelines.Select(t => $"{t.Label}: {t.Key}")), session.ModdedEmote(source, emote), rowHeight,
                    emote.Loops))
                session.SetAnimationTargetEmote(emote.Id);
        });
    }

    /// <summary>The emote list's kind filter, in its combo's order.</summary>
    private static readonly EmoteFilter[] EmoteKinds = Enum.GetValues<EmoteFilter>();

    /// <summary>
    /// Above the emote list: whether every version of the animation becomes an option, and how, and the
    /// buttons that tick emotes and add a swap to each ticked one to the plan. <paramref name="emotes"/>
    /// are those the list shows.
    /// </summary>
    private void DrawEmoteTicks(AnimationSource source, IReadOnlyList<EmoteInfo> emotes)
    {
        if (session.OffersEveryVersion(source))
        {
            var every = session.AnimationEveryVersion;
            if (ImGui.Checkbox("Every version as an option", ref every)) session.SetAnimationEveryVersion(every);
            Widgets.Tooltip("Options of this mod each have their own version of this animation. Ticked, adding emotes to the " +
                            "plan, one or several, turns every version into a choice in Penumbra, laid out as chosen below. " +
                            "Every version is copied once per emote. Unticked, a swap to one emote converts each version in " +
                            "the option it is in, and a swap to several needs one version chosen.");
            if (every)
            {
                using var indent = ImRaii.PushIndent();
                var perVersion = session.AnimationGroupPerVersion;
                if (ImGui.RadioButton("A group per emote, its versions as options", !perVersion)) session.SetAnimationGroupPerVersion(false);
                Widgets.Tooltip("Each emote gets a single-select group, with \"-\" and an option for each version, so each " +
                                "emote plays the version you pick there. The versions stay in their options, so this emote " +
                                "still plays them.");
                if (ImGui.RadioButton("A group per version, the emotes as options", perVersion)) session.SetAnimationGroupPerVersion(true);
                Widgets.Tooltip("Each version gets a single-select group, named after its option, with \"-\", an option for this " +
                                "emote and one for each emote added, so you pick the emote each version plays as. Where two " +
                                "versions pick the same emote, Penumbra takes each file from the group lower in the list.\n\n" +
                                "Converting in place, the versions leave their options for these groups, and a group they came " +
                                "from goes once it is empty. A version that is already alone in a group of its own, in an " +
                                "option named after this emote, gets the emotes as new options there instead, its other " +
                                "options left as they are.");
            }
        }

        var count = session.AnimationTickedEmotes.Count;
        if (Widgets.Button("Tick all looped##TickLooped", null))
            session.TickEmotes(emotes.Where(e => e.IsLooped));
        Widgets.Tooltip("Tick every looped emote (dances, Box, sits, dozes...) the list shows, so the filters above narrow " +
                        "it (pick Dances to tick only those). Untick what you do not want.");
        ImGui.SameLine();
        if (Widgets.Button("Clear ticks##ClearTicks", count == 0 ? "Nothing is ticked." : null))
            session.ClearTickedEmotes();
        ImGui.SameLine();
        var blocked = session.EnqueueTickedBlockReason;
        if (Widgets.Button($"Add {count} ticked to the plan##AddTicked", blocked, primary: blocked == null,
                tooltip: "Add a swap to each ticked emote to the conversion plan, one entry each, as if each had been chosen " +
                         "and added in turn. Swaps of this animation to several emotes are planned together."))
            _tickMessage = session.EnqueueTickedEmotes() is { } skipped ? (source, skipped) : null;
        if (_tickMessage is { } message && ReferenceEquals(message.Source, source))
        {
            Widgets.ColoredWrapped(Theme.Warning, message.Text);
            if (ImGui.IsItemClicked()) _tickMessage = null;
        }
    }

    /// <summary>What the last "Add ticked" left out, and the animation it was pressed for.</summary>
    private (AnimationSource Source, string Text)? _tickMessage;

    /// <summary>
    /// A row of the game's emote list: its icon and /name, selectable unless <paramref name="enabled"/>
    /// is false, and red when <paramref name="modded"/> says another mod already changes it. An emote
    /// that <paramref name="loops"/> gets a mark at the right end of the row.
    /// </summary>
    public static bool EmoteRow(uint icon, string name, bool selected, bool enabled, string tooltip, string? modded, float rowHeight,
        bool loops = false)
    {
        var start = ImGui.GetCursorPos();
        var full = ImGui.GetContentRegionAvail().X;
        var markWidth = 0f;
        if (loops)
            using (LinkUi.Fonts.Icons())
                markWidth = ImGui.CalcTextSize(FontAwesomeIcon.SyncAlt.ToIconString()).X;
        // The mark lies on the row's selectable, so the row's tooltip gives way to its own there.
        var screen = ImGui.GetCursorScreenPos();
        var overMark = loops && ImGui.IsMouseHoveringRect(screen + new Vector2(full - markWidth, 0), screen + new Vector2(full, rowHeight));
        bool clicked;
        using (ImRaii.Disabled(!enabled))
            clicked = ImGui.Selectable("##row", selected, ImGuiSelectableFlags.None, new Vector2(0, rowHeight));
        Widgets.Tooltip(overMark ? "Loops" : tooltip, overMark ? null : modded);
        ImGui.SetCursorPos(start);
        Widgets.GameIcon(icon, rowHeight);
        ImGui.SameLine();
        var textY = start.Y + (rowHeight - ImGui.GetTextLineHeight()) / 2;
        ImGui.SetCursorPosY(textY);
        if (!enabled) Widgets.Muted(name);
        else if (modded != null) ImGui.TextColored(Theme.Danger, name);
        else ImGui.TextUnformatted(name);
        if (loops)
        {
            ImGui.SameLine(start.X + full - markWidth);
            ImGui.SetCursorPosY(textY);
            Widgets.Icon(FontAwesomeIcon.SyncAlt, Theme.Muted);
        }
        return clicked;
    }
}
