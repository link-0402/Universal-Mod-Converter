using System;
using System.Collections.Generic;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Session;

/// <summary>The mesh groups and parts left out of the models the plan makes.</summary>
public sealed partial class ConverterSession
{
    /// <summary>
    /// The models the last preview made for a plan entry. They stay while the plan is previewed
    /// again, and are empty for an entry it left out or that ships none.
    /// </summary>
    public IReadOnlyList<GearOutputModel> OutputModelsOf(QueuedConversion entry)
    {
        if (!Task.IsPlanned) return [];
        if (!Task.IsQueue) return _plannedEntry == entry.Id ? Task.OutputModels : [];
        if (Task.Entries.FirstOrDefault(e => e.Id == entry.Id) is not { Enabled: true, Rejected: false } planned) return [];
        return planned.Plan is GearConversionPlan gear
            ? Task.OutputModels.Where(m => m.Conversion == gear.Request).ToList()
            : planned.Task.OutputModels;
    }

    /// <summary>What a plan entry moves to which item, or null when it is not a planned gear conversion.</summary>
    public GearConversionRequest? GearRequestOf(QueuedConversion entry)
        => !Task.IsQueue
            ? _plannedEntry == entry.Id ? Task.GearPlan?.Request : null
            : (Task.Entries.FirstOrDefault(e => e.Id == entry.Id)?.Plan as GearConversionPlan)?.Request;

    /// <summary>Why mesh groups cannot be edited right now, or null.</summary>
    public string? MeshEditBlockReason
        => Runner.IsBusy ? BackgroundRunner.BusyReason
            : Task.IsApplied ? "This plan was already applied. Add a conversion to the plan to make another."
            : null;

    /// <summary>
    /// Switches off every group that cannot be kept, and, the first time a model is planned,
    /// every group that starts off; never so many that the model would be left empty. Each model
    /// follows its own conversion, so a run treats every one of its conversions as a single
    /// conversion would.
    /// </summary>
    private static void ApplyForcedMeshRemovals(ConversionTask task)
    {
        foreach (var model in task.OutputModels.Where(m => m.Editable))
        {
            var firstTime = task.MeshDefaultsApplied.Add(model.Local);
            var forced = Enumerable.Range(0, model.Groups.Count)
                .Where(g => model.IsForcedOff(g) || firstTime && model.StartsOff(g))
                .ToList();
            if (forced.Count == 0) continue;
            var (groups, parts) = CurrentRemoval(task, model);
            groups.UnionWith(forced);
            parts.RemoveWhere(p => forced.Contains(p.Group));
            StoreRemoval(task, model, groups, parts);
        }
    }

    public bool IsMeshGroupRemoved(GearOutputModel model, int group)
        => Task.MeshRemovals.TryGetValue(model.Local, out var removal) && removal.Groups.Contains(group);

    public int RemovedMeshGroupCount(GearOutputModel model)
        => Task.MeshRemovals.TryGetValue(model.Local, out var removal) ? removal.Groups.Length : 0;

    public bool IsMeshPartRemoved(GearOutputModel model, int group, int part)
        => Task.MeshRemovals.TryGetValue(model.Local, out var removal) &&
           (removal.Groups.Contains(group) || removal.PartsOrEmpty.Contains(new MeshPartRef(group, part)));

    /// <summary>How many parts of <paramref name="group"/> are left out, counting a removed group as all of them.</summary>
    public int RemovedMeshPartCount(GearOutputModel model, int group)
    {
        if (!Task.MeshRemovals.TryGetValue(model.Local, out var removal) || group < 0 || group >= model.Groups.Count) return 0;
        return removal.Groups.Contains(group) ? model.Groups[group].Parts : removal.PartsOrEmpty.Count(p => p.Group == group);
    }

    /// <summary>Parts left out of groups that stay, over the whole model.</summary>
    public int RemovedMeshPartCount(GearOutputModel model)
        => Task.MeshRemovals.TryGetValue(model.Local, out var removal) ? removal.PartsOrEmpty.Length : 0;

    /// <summary>
    /// Keeps or removes mesh group <paramref name="group"/> in every given model. A model
    /// always keeps at least one group; requests that would empty it are ignored for it.
    /// </summary>
    public void SetMeshGroupRemoved(IEnumerable<GearOutputModel> models, int group, bool removed)
    {
        if (MeshEditBlockReason != null) return;
        foreach (var model in models)
        {
            if (!model.Editable || group < 0 || group >= model.Groups.Count || model.IsForcedOff(group)) continue;
            var (groups, parts) = CurrentRemoval(Task, model);
            parts.RemoveWhere(p => p.Group == group);
            if (removed) groups.Add(group);
            else groups.Remove(group);
            StoreRemoval(Task, model, groups, parts);
        }
    }

    /// <summary>
    /// Keeps or removes one part of a mesh group in every given model. Removing a group's last
    /// part removes the group; keeping a part of a removed group brings the group back with
    /// only that part.
    /// </summary>
    public void SetMeshPartRemoved(IEnumerable<GearOutputModel> models, int group, int part, bool removed)
    {
        if (MeshEditBlockReason != null) return;
        foreach (var model in models)
        {
            if (!model.Editable || group < 0 || group >= model.Groups.Count || part < 0 || part >= model.Groups[group].Parts ||
                model.IsForcedOff(group))
                continue;
            var (groups, parts) = CurrentRemoval(Task, model);
            if (groups.Remove(group))
                for (var p = 0; p < model.Groups[group].Parts; p++) parts.Add(new MeshPartRef(group, p));

            var target = new MeshPartRef(group, part);
            if (removed) parts.Add(target);
            else parts.Remove(target);

            if (parts.Count(p => p.Group == group) >= model.Groups[group].Parts)
            {
                parts.RemoveWhere(p => p.Group == group);
                groups.Add(group);
            }
            StoreRemoval(Task, model, groups, parts);
        }
    }

    private static (HashSet<int> Groups, HashSet<MeshPartRef> Parts) CurrentRemoval(ConversionTask task, GearOutputModel model)
        => task.MeshRemovals.TryGetValue(model.Local, out var current)
            ? (current.Groups.ToHashSet(), current.PartsOrEmpty.ToHashSet())
            : ([], []);

    private static void StoreRemoval(ConversionTask task, GearOutputModel model, HashSet<int> groups, HashSet<MeshPartRef> parts)
    {
        if (groups.Count >= model.Groups.Count) return; // A model keeps at least one group.
        if (groups.Count == 0 && parts.Count == 0) task.MeshRemovals.Remove(model.Local);
        else task.MeshRemovals[model.Local] = new MeshRemoval([.. groups.Order()], model.Groups.Count,
            [.. parts.OrderBy(p => p.Group).ThenBy(p => p.Part)]);
    }

    public void KeepAllMeshGroups(IEnumerable<GearOutputModel> models)
    {
        if (MeshEditBlockReason != null) return;
        foreach (var model in models) Task.MeshRemovals.Remove(model.Local);
        ApplyForcedMeshRemovals(Task);
    }

    /// <summary>Re-previewing keeps removals for output models whose layout did not change.</summary>
    private static void CarryOverMeshRemovals(ConversionTask previous, ConversionTask planned)
    {
        foreach (var (local, removal) in previous.MeshRemovals)
            if (SameLayout(local) is { Editable: true } model && model.Groups.Count == removal.ExpectedGroupCount)
                planned.MeshRemovals[model.Local] = removal;
        // A model whose layout survived keeps what the user made of its defaults.
        foreach (var local in previous.MeshDefaultsApplied)
            if (SameLayout(local) is { } model) planned.MeshDefaultsApplied.Add(model.Local);

        // The planned model at the path, when the one there before had the same mesh groups.
        GearOutputModel? SameLayout(string local)
            => Find(previous, local) is { } before && Find(planned, local) is { } after &&
               before.Groups.Select(g => (g.Material, g.Parts)).SequenceEqual(after.Groups.Select(g => (g.Material, g.Parts)))
                ? after
                : null;

        static GearOutputModel? Find(ConversionTask task, string local)
            => task.OutputModels.FirstOrDefault(m => string.Equals(m.Local, local, StringComparison.OrdinalIgnoreCase));
    }
}
