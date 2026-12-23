using System;
using System.Linq;
using System.Numerics;
using UniversalModConverter.Services;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>The facial expression an animation gets, from the game or another mod, and the one a face is swapped to.</summary>
internal sealed class ExpressionPicker(ConverterSession session)
{
    private string _expressionFilter = string.Empty;
    private string _expressionModFilter = string.Empty;
    private readonly ModFilter _expressionMods = new();
    private string _expressionSwapFilter = string.Empty;

    // ── Expressions ─────────────────────────────────────────────────────────

    /// <summary>
    /// Where the face comes from. Compact on purpose: it sits above the slot, emote and race
    /// lists, which need the height.
    /// </summary>
    public void DrawExpressionPicker()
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
            Widgets.Loading("Reading the expression list");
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
                var matching = _expressionMods.Apply(mods, _expressionModFilter);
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
            Widgets.Loading("Looking for facial animations in that mod");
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

    // ── Facial expressions ──────────────────────────────────────────────────

    /// <summary>The expressions of the emote list the face can move to.</summary>
    public void DrawExpressionSwap(AnimationSource source)
    {
        var expressions = session.AnimationExpressions;
        if (expressions == null)
        {
            Widgets.Loading("Reading the expression list");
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
            if (EmoteList.EmoteRow(expression.Icon, expression.Name, expression.Id == session.AnimationTargetEmote, expression.OwnPack,
                    expression.OwnPack
                        ? $"facial/pose/{expression.Pose}"
                        : "The game keeps this face in the shared face pack with every other face, so it cannot be replaced on its own.",
                    session.ModdedExpression(source, expression), rowHeight))
                session.SetAnimationTargetEmote(expression.Id);
        });
    }
}
