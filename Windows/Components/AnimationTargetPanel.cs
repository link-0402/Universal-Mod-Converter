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

/// <summary>
/// The "To" card for animations: the slots an idle plays in, swapping an emote or expression, and
/// retargeting to other races.
/// </summary>
internal sealed class AnimationTargetPanel(ConverterSession session)
{
    private string _emoteFilter = string.Empty;
    private EmoteFilter _emoteKind = EmoteFilter.All;
    private string _expressionFilter = string.Empty;
    private string _expressionModFilter = string.Empty;
    private string _expressionSwapFilter = string.Empty;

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
            DrawExpressionSwap(source);
            return;
        }

        if (operation == AnimationOperation.Expression)
        {
            DrawExpressionPicker();
            if (session.NeedsAnimationSourceContainer) DrawSourceContainer(source);
            return;
        }

        // Above the operation's own controls, whose lists fill the rest of the card.
        var attach = session.AttachExpression;
        if (ImGui.Checkbox("Also attach a facial expression", ref attach)) session.SetAttachExpression(attach);
        Widgets.Tooltip("The converted animation plays with the face of a game emote or of another mod.");
        if (attach) DrawExpressionPicker();
        ImGui.Spacing();

        if (operation == AnimationOperation.Retarget) DrawRetarget(source);
        else if (toSlots) DrawEmoteSlots(source);
        else DrawEmoteSwap(source, loopedOnly: false);
    }

    /// <summary>A looped emote into idle slots: the family to take them from, then the slots, as for an idle.</summary>
    private void DrawEmoteSlots(AnimationSource source)
    {
        if (session.NeedsAnimationSourceContainer) DrawSourceContainer(source);
        DrawTargetFamily(source);
        ImGui.Spacing();

        var slots = session.AnimationSlots;
        if (slots.Count == 0)
        {
            Widgets.MutedWrapped("The game's slots for this idle could not be found.");
            return;
        }
        DrawIdleSlots(source, slots);
    }

    /// <summary>The family of idle slots the idle or looped emote goes to, on one line.</summary>
    private void DrawTargetFamily(AnimationSource source)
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
        if (attach) DrawExpressionPicker();
        if (session.NeedsAnimationSourceContainer) DrawSourceContainer(source);
        if (!toEmote) DrawTargetFamily(source);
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
        if (toEmote) DrawEmoteSwap(source, loopedOnly: true);
        else DrawIdleSlots(source, slots);
        if (!retarget) return;
        ImGui.TableNextColumn();
        DrawRetargetSource(source);
        DrawTargetRaces(source, 1);
    }

    private void DrawIdleSlots(AnimationSource source, IReadOnlyList<IdleSlot> slots)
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
            HiddenNote(hidden, hidden.Count == 1 ? "slot" : "slots",
                $"Another mod in your collection already changes {(hidden.Count == 1 ? "that slot" : "those slots")} " +
                "for the races in this mod.");
        if (missing > 0) NotListed(source, missing, missing == 1 ? "slot is" : "slots are");
    }

    // ── Expressions ─────────────────────────────────────────────────────────

    /// <summary>
    /// Where the face comes from. Compact on purpose: it sits above the slot, emote and race
    /// lists, which need the height.
    /// </summary>
    private void DrawExpressionPicker()
    {
        if (ImGui.RadioButton("From the game", session.ExpressionSource == ExpressionSourceKind.Vanilla))
            session.SetExpressionSource(ExpressionSourceKind.Vanilla);
        ImGui.SameLine(0, 20f * Theme.Scale);
        if (ImGui.RadioButton("From another mod", session.ExpressionSource == ExpressionSourceKind.Mod))
            session.SetExpressionSource(ExpressionSourceKind.Mod);

        if (session.ExpressionSource == ExpressionSourceKind.Vanilla) DrawVanillaExpression();
        else DrawModExpression();
    }

    private void DrawVanillaExpression()
    {
        var expressions = session.AnimationExpressions;
        if (expressions == null)
        {
            Loading("Reading the expression list");
            return;
        }

        var chosen = expressions.FirstOrDefault(e => e.Id == session.ExpressionEmote);
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##ExpressionEmote", chosen == null ? "Choose an expression" : chosen.Name,
            ImGuiComboFlags.HeightLarge);
        Widgets.Tooltip("The expressions of the game's emote list. Each race gets the face the game plays for it.");
        if (!combo.Success) return;

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##ExpressionFilter", "Filter expressions", ref _expressionFilter, 64);
        var filter = _expressionFilter.Trim();
        foreach (var expression in expressions.Where(e => filter.Length == 0 || e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
        {
            using var id = ImRaii.PushId((int)expression.Id);
            if (ImGui.Selectable(expression.Name, expression.Id == session.ExpressionEmote))
                session.SetExpressionEmote(expression.Id);
        }
    }

    private void DrawModExpression()
    {
        var mods = session.Mods;
        var current = mods.FirstOrDefault(m => string.Equals(m.Directory, session.ExpressionModDirectory,
            StringComparison.OrdinalIgnoreCase));
        ImGui.SetNextItemWidth(-1);
        using (var combo = ImRaii.Combo("##ExpressionMod", current?.Name ?? "Choose a mod", ImGuiComboFlags.HeightLarge))
        {
            if (combo.Success)
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##ExpressionModFilter", "Filter mods", ref _expressionModFilter, 64);
                var filter = _expressionModFilter.Trim();
                var matching = filter.Length == 0 ? mods : mods.Where(m => m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
                Widgets.Clipped(matching.Count, ImGui.GetTextLineHeightWithSpacing(), i =>
                {
                    // Two mods may share a name; the folder tells their rows apart.
                    var mod = matching[i];
                    using var id = ImRaii.PushId(mod.Directory);
                    if (ImGui.Selectable(mod.Name, ReferenceEquals(mod, current)))
                        session.SetExpressionMod(mod.Directory);
                });
            }
        }
        if (mods.Count == 0) Widgets.MutedWrapped("Penumbra's mod list is not available.");
        if (session.ExpressionModDirectory == null) return;

        var expressions = session.ModExpressions;
        if (expressions == null)
        {
            Loading("Looking for facial animations in that mod");
            return;
        }
        if (expressions.Count == 0)
        {
            Widgets.MutedWrapped("That mod has no facial expression: no face animations, and no animation that plays one.");
            return;
        }

        ImGui.SetNextItemWidth(-1);
        using var files = ImRaii.Combo("##ExpressionFile", session.ExpressionModFile?.Label ?? "Choose an expression");
        if (!files.Success) return;
        for (var index = 0; index < expressions.Count; index++)
        {
            using var id = ImRaii.PushId(index);
            if (ImGui.Selectable(expressions[index].Label, expressions[index] == session.ExpressionModFile))
                session.SetExpressionModFile(expressions[index]);
        }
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

    // ── Emotes ──────────────────────────────────────────────────────────────

    /// <summary>The emotes the animation can move to; only looped ones for an idle (<paramref name="loopedOnly"/>).</summary>
    private void DrawEmoteSwap(AnimationSource source, bool loopedOnly)
    {
        var emotes = session.AnimationEmotes;
        if (emotes == null)
        {
            Loading("Reading the emote list");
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
        var candidates = emotes.Where(e => e.Id != source.EmoteId && (!loopedOnly || e.IsLooped)).ToList();
        var missing = candidates.Count(e => e.Id != session.AnimationTargetEmote && !session.CanSwapToEmote(source, e));
        var matching = candidates.Where(e => (e.Id == session.AnimationTargetEmote || session.CanSwapToEmote(source, e)) &&
                                             EmoteGroups.Matches(_emoteKind, e.IsDance, e.Loops) &&
                                             (filter.Length == 0 || e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                              e.Timelines.Any(t => t.Key.Contains(filter, StringComparison.OrdinalIgnoreCase))))
            .ToList();
        var shown = matching.Where(e => session.ShowsTarget(session.HideModdedTargets ? session.ModdedEmote(source, e) : null,
                e.Id == session.AnimationTargetEmote || ticks && session.AnimationTickedEmotes.Contains(e.Id)))
            .ToList();
        if (ticks) DrawEmoteTicks(source, shown);
        if (missing > 0) NotListed(source, missing, missing == 1 ? "emote is" : "emotes are");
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

    // ── Facial expressions ──────────────────────────────────────────────────

    /// <summary>The expressions of the emote list the face can move to.</summary>
    private void DrawExpressionSwap(AnimationSource source)
    {
        var expressions = session.AnimationExpressions;
        if (expressions == null)
        {
            Loading("Reading the expression list");
            return;
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##ExpressionSwapFilter", "Filter expressions", ref _expressionSwapFilter, 64);
        if (expressions.FirstOrDefault(e => e.Id == session.AnimationTargetEmote) is { } chosen)
        {
            ImGui.TextColored(Theme.Success, chosen.Name);
            Widgets.ModdedBadge(session.ModdedExpression(source, chosen));
        }
        else Widgets.Muted("No expression selected.");

        var filter = _expressionSwapFilter.Trim();
        var matching = expressions.Where(e => e.Id != source.EmoteId &&
                                              (filter.Length == 0 || e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                               e.Pose.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var shown = matching.Where(e => session.ShowsTarget(session.HideModdedTargets ? session.ModdedExpression(source, e) : null,
                e.Id == session.AnimationTargetEmote))
            .ToList();
        using var list = ImRaii.Child("##Expressions", new Vector2(-1, -1), true);
        if (!list.Success) return;
        if (shown.Count == 0 && matching.Count > 0)
        {
            Widgets.Muted("Every matching expression is already modded.");
            return;
        }
        var rowHeight = ImGui.GetTextLineHeight() * 1.5f;
        Widgets.Clipped(shown.Count, rowHeight + ImGui.GetStyle().ItemSpacing.Y, i =>
        {
            var expression = shown[i];
            using var id = ImRaii.PushId((int)expression.Id);
            if (EmoteRow(expression.Icon, expression.Name, expression.Id == session.AnimationTargetEmote, expression.OwnPack,
                    expression.OwnPack
                        ? $"facial/pose/{expression.Pose}"
                        : "The game keeps this face in the shared face pack with every other face, so it cannot be replaced on its own.",
                    session.ModdedExpression(source, expression), rowHeight))
                session.SetAnimationTargetEmote(expression.Id);
        });
    }

    /// <summary>
    /// A row of the game's emote list: its icon and /name, selectable unless <paramref name="enabled"/>
    /// is false, and red when <paramref name="modded"/> says another mod already changes it. An emote
    /// that <paramref name="loops"/> gets a mark at the right end of the row.
    /// </summary>
    private static bool EmoteRow(uint icon, string name, bool selected, bool enabled, string tooltip, string? modded, float rowHeight,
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

    /// <summary>
    /// Says how many targets a swap would write nothing for, and so are not listed: the game has
    /// no animation there that any race the mod provides would load, its own or a borrowed one.
    /// </summary>
    private static void NotListed(AnimationSource source, int count, string what)
        => Widgets.MutedWrapped($"{count} {what} not listed: the game has no animation there for " +
                                $"{string.Join(", ", source.Races.Select(RaceNames.Name))}, so a swapped file would never load.");

    /// <summary>
    /// Says what "Hide modded" leaves out of a list, so that nothing just seems to be missing: the
    /// count, and in its tooltip the <paramref name="names"/> and the <paramref name="reason"/>.
    /// </summary>
    private static void HiddenNote(IReadOnlyList<string> names, string noun, string reason)
    {
        Widgets.Muted($"{names.Count} modded {noun} hidden.");
        Widgets.Tooltip($"{string.Join(", ", names)}\n\n{reason} Turn off \"Hide modded\" to list " +
                        $"{(names.Count == 1 ? "it" : "them")}.");
    }

    private static void Loading(string message)
    {
        Widgets.Spinner(Theme.Accent);
        ImGui.SameLine();
        Widgets.Muted(message);
    }

    // ── Races ───────────────────────────────────────────────────────────────

    private void DrawRetarget(AnimationSource source)
    {
        DrawRetargetSource(source);
        Widgets.MutedWrapped("To: only races the game has this animation for are listed. The others play another race's.");
        DrawTargetRaces(source, 2);
    }

    /// <summary>The race whose files are rebuilt, on one line.</summary>
    private void DrawRetargetSource(AnimationSource source)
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
    private void DrawTargetRaces(AnimationSource source, int columns)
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
            HiddenNote(hidden, hidden.Count == 1 ? "race" : "races",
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
            ConversionOutputMode.AddToMod =>$"{RaceNames.Describe(race)}, the race it is retargeted from. Adding to this mod always " +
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
