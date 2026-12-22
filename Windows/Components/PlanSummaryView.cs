using System;
using System.Collections.Generic;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Windows.Components;

/// <summary>
/// What a plan does to the shape of the mod, in words: the option groups it adds, and those a new
/// mod leaves out. Part of the output description's tooltip.
/// </summary>
internal static class PlanSummaryView
{
    /// <summary>The group changes of a planned task as a paragraph, or null when there are none.</summary>
    public static string? GroupChanges(ConversionTask task)
    {
        if (!task.IsPlanned) return null;
        var groups = Changes(task).Where(c => c.Category == "Group").ToList();
        var created = groups.Where(c => c.From.StartsWith("new ", StringComparison.Ordinal)).Select(c => c.Scope).Distinct().ToList();
        var dropped = groups.Where(c => c.To.StartsWith("not included", StringComparison.Ordinal)).Select(c => c.Scope).Distinct().ToList();

        var parts = new List<string>();
        if (created.Count > 0) parts.Add($"Adds {(created.Count == 1 ? "the option group" : $"{created.Count} option groups:")} {Names(created)}.");
        if (dropped.Count > 0) parts.Add($"Leaves out {Names(dropped)}, which {(dropped.Count == 1 ? "holds" : "hold")} nothing it converts.");
        return parts.Count == 0 ? null : string.Join("\n", parts);
    }

    private static string Names(List<string> names)
        => string.Join(", ", names.Take(10).Select(name => $"'{name}'")) + (names.Count > 10 ? $" and {names.Count - 10} more" : string.Empty);

    /// <summary>The preview lines of every plan the task holds: the one conversion's, or each accepted one of a run.</summary>
    private static IEnumerable<GearPlanChange> Changes(ConversionTask task)
        => task.IsQueue
            ? task.Entries.Where(e => !e.Rejected).Select(e => e.Plan).OfType<ModFilePlan>().SelectMany(p => p.Changes)
            : task.FilePlan is ModFilePlan plan ? plan.Changes : [];
}
