using System;
using System.Collections.Generic;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

public sealed partial class ModConverterService
{
    /// <summary>
    /// Checks the converted mod in <paramref name="directory"/> (default: the task's mod).
    /// Gear is verified the way the game loads it; customization roots by leftover paths.
    /// </summary>
    public List<LeftoverHit> VerifyConversion(ConversionTask task, string? directory = null)
    {
        var hits = new List<LeftoverHit>();
        var modDirectory = directory ?? task.ModDirectory;
        try
        {
            if (task.MergedPlan != null)
            {
                foreach (var entry in task.Entries.Where(e => !e.Rejected && e.Plan != null))
                foreach (var hit in VerifyPlan(entry.Plan!, modDirectory))
                {
                    // Which of the run's conversions a problem belongs to is the first thing to know.
                    hit.Detail = $"{entry.Description}: {hit.Detail}";
                    hits.Add(hit);
                }

                return hits;
            }

            if (task.FilePlan is { } plan)
            {
                hits.AddRange(VerifyPlan(plan, modDirectory));
                return hits;
            }

            if (task.IsQueue)
            {
                // A customization run, added to this mod: each conversion's added paths must load a file.
                foreach (var entry in task.Entries.Where(e => e.Enabled && !e.Rejected))
                foreach (var hit in CustomizationExecutor.VerifyAdded(entry.Task, modDirectory, []))
                {
                    hit.Detail = $"{entry.Description}: {hit.Detail}";
                    hits.Add(hit);
                }
                return hits;
            }

            if (CustomizationKinds.IsCustomization(task.Kind))
            {
                // Added beside the source, the source's paths stay on purpose; what matters is
                // that every added one loads a file.
                if (task.OutputMode.KeepsSource()) return CustomizationExecutor.VerifyAdded(task, modDirectory, hits);
                var remapped = directory == null ? task : task.InFolder(directory);
                return CustomizationExecutor.VerifyConverted(remapped, task, hits);
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[UMC] VerifyConversion failed");
            hits.Add(new LeftoverHit { FilePath = modDirectory, HitType = "error", Detail = $"Verification failed: {ex.Message}" });
        }

        return hits;
    }

    /// <summary>
    /// Verifies one written plan, a whole conversion or one of a run, with the verifier of its
    /// kind. A kind without one is a mistake to hear about, not a plan to wave through.
    /// </summary>
    private IEnumerable<LeftoverHit> VerifyPlan(IModFilePlan plan, string modDirectory)
    {
        LeftoverHit Hit(string type, string detail) => new() { FilePath = modDirectory, HitType = type, Detail = detail };

        return plan switch
        {
            // Retained source paths are expected when editing the mod (shared resources, and the
            // whole point of adding to it) but not in a new mod. A race conversion keeps the item,
            // whose paths are the target's too; what it must have made is the target race's model.
            GearConversionPlan gear => GearConversionVerifier.Verify(modDirectory, gear.Request.Target,
                    gear.Mode.IsNewMod() && gear.Request.Race == null ? gear.Request.Source : (GearItem?)null, _gameFiles,
                    gear.Request.Race?.Target)
                .Select(issue => Hit(issue.IsError ? "missing" : "leftover", issue.Message)),
            AnimationConversionPlan animation => AnimationConversionVerifier.Verify(modDirectory, animation)
                .Select(issue => Hit(issue.IsError ? "missing" : "note", issue.Message)),
            // The source's paths stay on purpose; what matters is that every added one resolves.
            TextureFanOutPlan texture => texture.Verify(modDirectory).Select(problem => Hit("missing", problem)),
            _ => throw new InvalidOperationException($"There is no verifier for a {plan.GetType().Name}."),
        };
    }
}
