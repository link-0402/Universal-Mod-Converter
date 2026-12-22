using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>
/// What the user has to know before converting: the problems that stop the plan, then the notes that
/// change the result (see <see cref="DiagnosticNotes"/>), one row per kind. Draws nothing when all is well.
/// </summary>
internal sealed class PlanNotesView(ConverterSession session)
{
    private const int MaxRows = 5;

    private ConversionTaskNotes? _notes;

    private sealed record ConversionTaskNotes(object Task, int Count, System.Collections.Generic.List<IGrouping<(bool IsBlocker, string Code), PlanDiagnostic>> Groups);

    public void Draw()
    {
        var task = session.Task;
        // While a changed plan is previewed again, the old notes may no longer be true.
        if (!session.PlanIsSettled || task.IsApplied) return;
        if (_notes is not { } notes || !ReferenceEquals(notes.Task, task) || notes.Count != task.Diagnostics.Count)
            _notes = notes = new ConversionTaskNotes(task, task.Diagnostics.Count, DiagnosticNotes.ForUser(task.Diagnostics));
        if (notes.Groups.Count == 0) return;

        ImGui.Spacing();
        using (var table = ImRaii.Table("##PlanNotes", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
            if (!table.Success) return;
            ImGui.TableSetupColumn("What", ImGuiTableColumnFlags.WidthFixed, 210f * Theme.Scale);
            ImGui.TableSetupColumn("Message", ImGuiTableColumnFlags.WidthStretch);
            foreach (var group in notes.Groups.Take(MaxRows))
            {
                var tint = group.Key.IsBlocker ? Theme.Danger : Theme.Warning;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                Widgets.Icon(group.Key.IsBlocker ? FontAwesomeIcon.TimesCircle : FontAwesomeIcon.ExclamationTriangle, tint);
                ImGui.SameLine();
                Widgets.ColoredWrapped(tint, DiagnosticText.Title(group.Key.Code));
                Widgets.CopyOnRightClick(string.Join("\n", group.Select(d => $"[{d.Code}] {d.Message}")), false);

                ImGui.TableNextColumn();
                ImGui.TextWrapped(group.First().Message);
                var more = group.Count() - 1;
                if (more == 0) continue;
                Widgets.Muted(more == 1 ? "and 1 more like this" : $"and {more} more like this");
                if (ImGui.IsItemHovered()) Widgets.Tooltip(string.Join("\n\n", group.Skip(1).Take(12).Select(d => d.Message)));
            }
        }

        var hidden = notes.Groups.Skip(MaxRows).ToList();
        if (hidden.Count == 0) return;
        Widgets.Muted($"and {hidden.Count} more");
        if (ImGui.IsItemHovered())
            Widgets.Tooltip(string.Join("\n\n", hidden.Select(g => $"{DiagnosticText.Title(g.Key.Code)}: {g.First().Message}")));
    }
}
