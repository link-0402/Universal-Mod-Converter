using System;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;

namespace UniversalModConverter.Session;

/// <summary>Previewing the plan, and describing its conversions.</summary>
public sealed partial class ConverterSession
{
    /// <summary>The conversion the current inputs describe, ready to plan.</summary>
    private ConversionTask BuildTask(DetectedItem source)
    {
        var target = TargetItem;
        if (source.Animation is { } animation)
            return new ConversionTask
            {
                Kind             = AssetKind.Animation,
                ModDirectory     = ModDirectory,
                OutputMode       = OutputMode,
                AnimationRequest = BuildAnimationRequest(animation),
            };

        // A fan-out has no single target: everything ticked in the list gets the source's paths.
        if (source is { IsCustomization: true, CanFanOut: true, GenderRace: { } sourceRace })
            return new ConversionTask
            {
                Kind                    = source.Kind,
                TargetCustomizationKind = TargetCustomizationKind,
                ModDirectory            = ModDirectory,
                OutputMode              = EffectiveOutputMode,
                SourceGenderRace        = sourceRace,
                OldIdPadded             = source.ModelIdPadded,
                TextureRequest          = new TextureFanOutRequest(
                    new CustomizationPathEndpoint(source.Kind, sourceRace, ushort.Parse(source.ModelIdPadded)),
                    [.. _textureTargets.OrderBy(t => t.Race).ThenBy(t => t.Id)
                        .Select(t => new CustomizationPathEndpoint(TargetCustomizationKind, t.Race, t.Id))],
                    EffectiveOutputMode, TextureLayout, RetargetMaterials, Describe(source)),
            };

        // A race conversion keeps the item; its races are what change.
        if (IsGearRaceConversion)
            return new ConversionTask
            {
                Kind             = source.Kind,
                ModDirectory     = ModDirectory,
                OutputMode       = OutputMode,
                Slot             = source.Slot,
                OldIdPadded      = source.ModelIdPadded,
                NewIdPadded      = source.ModelIdPadded,
                TargetVariant    = source.Variant,
                SourceVariant    = source.Variant,
                SourceGenderRace = GearSourceRace,
                TargetGenderRace = GearTargetRace,
                ConvertedOption  = ConvertedOptionFor(source),
            };

        return new ConversionTask
        {
            Kind                    = source.Kind,
            TargetCustomizationKind = source.IsCustomization ? TargetCustomizationKind : null,
            ModDirectory            = ModDirectory,
            OutputMode              = OutputMode,
            Slot                    = source.Slot,
            OldIdPadded             = source.ModelIdPadded,
            NewIdPadded             = source.IsCustomization ? TargetCustomizationId.ToString("D4") : target!.ModelIdPadded,
            TargetVariant           = source.IsCustomization ? 1 : target!.Variant,
            SourceVariant           = source.Variant,
            SourceGenderRace        = source.GenderRace,
            TargetGenderRace        = source.IsCustomization ? TargetRace : null,
            TargetSlot              = !source.IsCustomization && TargetSlot != source.Slot ? TargetSlot : null,
            ConvertedOption         = ConvertedOptionFor(source),
        };
    }

    /// <summary>
    /// The option the converted item's new files get when it is added to this mod with one of its
    /// own: named for what changes, "Miqo'te Female" for a hair moved to another race, the target
    /// item for gear.
    /// </summary>
    private ConvertedOptionRequest ConvertedOptionFor(DetectedItem source)
    {
        if (IsGearRaceConversion)
            return new ConvertedOptionRequest(RaceLabel(GearTargetRace),
                $"{RaceLabel(GearSourceRace)} {source.ItemName} ({source.ModelIdDisplay}), converted to {RaceLabel(GearTargetRace)}.");
        if (!source.IsCustomization)
            return TargetItem is { } item
                ? new ConvertedOptionRequest(item.Name.Length > 0 ? item.Name : item.ModelIdDisplay,
                    $"{source.ItemName} ({source.ModelIdDisplay}), converted to {item.Name} ({item.ModelIdDisplay}).")
                : new ConvertedOptionRequest(source.ItemName, $"{source.ItemName} ({source.ModelIdDisplay}), converted.");

        var sourceRace = source.GenderRace ?? 0;
        var sameItem = TargetCustomizationKind == source.Kind &&
                       ushort.TryParse(source.ModelIdPadded, out var sourceId) && sourceId == TargetCustomizationId;
        var name = TargetRace == sourceRace ? TargetOptionLabel
            : sameItem ? RaceLabel(TargetRace)
            : $"{RaceLabel(TargetRace)} {TargetOptionLabel}";
        return new ConvertedOptionRequest(name,
            $"{RaceLabel(sourceRace)} {source.ItemName}, converted to {RaceLabel(TargetRace)} {TargetOptionLabel}.");
    }

    public void Preview()
    {
        if (PreviewBlockReason != null) return;

        ConversionTask task;
        string description;
        var enabled = _queue.Where(e => e.Enabled).ToList();
        if (enabled.Count == 1)
        {
            // One conversion needs no merging: it runs the way it always has, with everything
            // a single conversion supports, customization and mesh editing included.
            task = enabled[0].Task.CloneInputs();
            task.OutputMode = EffectiveOutputMode;
            task.KeepsWholeMod = NewModKeepsWholeMod;
            task.UsesConvertedOption = AddToModOwnOption;
            // Like the output mode, the layout is chosen for the plan, not per entry.
            if (task.TextureRequest is { } fanOut) task.TextureRequest = fanOut with { Layout = TextureLayout };
            description = enabled[0].Description;
        }
        else
        {
            task = new ConversionTask
            {
                ModDirectory  = ModDirectory,
                OutputMode    = EffectiveOutputMode,
                KeepsWholeMod = NewModKeepsWholeMod,
                UsesConvertedOption = AddToModOwnOption,
            };
            // Planning runs off the framework thread, so it works on copies; the queue's own
            // entries get the results once it is done.
            task.Entries.AddRange(enabled.Select(e => e.ForPlanning()));
            description = DescribeQueue();
        }

        var version = _planVersion;
        var single = enabled.Count == 1 ? enabled[0].Id : (Guid?)null;
        if (_keepResultThroughPreview) _keepResultThroughPreview = false;
        else Result = null;

        Runner.TryRun("Planning", () =>
        {
            _plugin.Converter.PlanConversion(task);
            return task;
        }, planned =>
        {
            CarryOverMeshRemovals(Task, planned);
            ApplyForcedMeshRemovals(planned);
            Task = planned;
            _plannedEntry = single;
            _plannedVersion = version;
            ShowEntryResults(planned);
            if (planned.IsPlanned)
            {
                var counts = planned.MergedPlan is { } merged
                    ? $"{merged.Entries.Count(e => !e.Rejected)} conversion(s), {merged.Files.Count} file operation(s)"
                    : planned.GearPlan is { } plan
                    ? $"{plan.Changes.Count} change(s), {plan.Files.Count} file operation(s)"
                    : planned.AnimationPlan is { } animationPlan
                    ? $"{animationPlan.Changes.Count} change(s), {animationPlan.Files.Count} file operation(s)"
                    : planned.TexturePlan is { } texturePlan
                    ? $"{texturePlan.Outputs.Count} path(s) added, {texturePlan.Files.Count} material file(s) written"
                    : planned.IsQueue
                    ? $"{planned.Entries.Count(e => e.Enabled && !e.Rejected)} conversion(s), " +
                      $"{planned.Entries.Sum(e => e.Task.PlannedRenames.Count)} file(s) copied, " +
                      $"{planned.Entries.Sum(e => e.Task.PlannedJsonChanges.Sum(j => j.Changes.Count))} metadata change(s)"
                    : $"{planned.PlannedRenames.Count(r => !r.KeepsOriginal)} rename(s), {planned.PlannedRenames.Count(r => r.KeepsOriginal)} file(s) copied, {planned.PlannedJsonChanges.Sum(j => j.Changes.Count)} metadata change(s), " +
                      $"{planned.PlannedBinaryPatches.Sum(b => b.Patches.Count)} binary patch(es), {planned.PlannedMdlChanges.Count} model rewrite(s)";
                Log.Add(LogLevel.Info, $"Preview {description}: {counts}.");
                // The output card lists them too, but the log is what a bug report quotes.
                foreach (var blocker in planned.Diagnostics.Where(d => d.IsBlocker))
                    Log.Add(LogLevel.Error, $"Problem: {blocker.Message}");
            }
            else
                Log.Add(LogLevel.Error, $"Preview failed: {planned.ErrorMessage}");
        }, ex =>
        {
            task.ErrorMessage = ex.Message;
            task.Diagnostics.Add(new PlanDiagnostic("planning_failed", ex.Message, true));
            Task = task;
            _plannedEntry = single;
            _plannedVersion = version;
            ShowEntryResults(task);
            Log.Add(LogLevel.Error, $"Preview failed: {ex.Message}");
        });
    }

    /// <summary>
    /// Hands a preview's per-entry results (which entries were left out, and why) to the queue's
    /// own entries, on the framework thread the queue panel draws them on. An entry the preview
    /// did not plan as part of a run, such as the only one or an unticked one, shows none.
    /// </summary>
    private void ShowEntryResults(ConversionTask planned)
    {
        foreach (var entry in _queue)
        {
            if (planned.Entries.FirstOrDefault(e => e.Id == entry.Id) is { } copy) entry.TakeResults(copy);
            else entry.ResetPlan();
        }
    }

    /// <summary>Short description of the current conversion, e.g. "Body 0164-1 → Hands 0200-1".</summary>
    public string Describe(DetectedItem source)
    {
        if (source.Animation is { } animation) return DescribeAnimation(animation);
        if (source.IsCustomization)
            return source.CanFanOut
                ? $"{RaceLabel(source.GenderRace ?? 0)} {source.ItemName} → also {DescribeTextureTargets()}"
                : $"{RaceLabel(source.GenderRace ?? 0)} {source.ItemName} → {RaceLabel(TargetRace)} {TargetOptionLabel}";
        if (IsGearRaceConversion)
            return $"{RaceLabel(GearSourceRace)} {source.ItemName} ({source.ModelIdDisplay}) → {RaceLabel(GearTargetRace)}";
        var target = TargetItem == null ? "?" : $"{TargetItem.Name} ({TargetItem.ModelIdDisplay})";
        return $"{source.ItemName} ({source.ModelIdDisplay}) → {target}" +
               (TargetSlot != source.Slot ? $" [{SlotInfo.DisplayLabelMap[source.Slot]} → {SlotInfo.DisplayLabelMap[TargetSlot]}]" : string.Empty);
    }

    /// <summary>The whole ticked (race, ID) set of a fan-out root, for summaries.</summary>
    private string DescribeTextureTargets()
    {
        if (_textureTargets.Count == 0) return "?";
        if (_textureTargets.Count == 1)
        {
            var (race, id) = _textureTargets.First();
            return TargetCustomizationKind == AssetKind.Body
                ? RaceLabel(race) + (CustomizationPaths.SkinBodies(race).Count > 1 ? $" ({CustomizationPaths.SkinClan(id)})" : string.Empty)
                : $"{RaceLabel(race)} {GameDataService.OptionLabel(TargetCustomizationKind, id)}";
        }
        var races = _textureTargets.Select(t => t.Race).Distinct().Count();
        return races == _textureTargets.Count
            ? $"{races} races"
            : $"{_textureTargets.Count} {CustomizationKinds.Get(TargetCustomizationKind).DisplayName.ToLowerInvariant()}s across {races} race(s)";
    }
}
