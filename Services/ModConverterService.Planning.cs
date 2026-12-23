using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

public sealed partial class ModConverterService
{
    /// <summary>Plans all changes without touching disk and sets <c>task.IsPlanned</c>.</summary>
    public void PlanConversion(ConversionTask task)
    {
        task.PlannedRenames.Clear();
        task.PlannedJsonChanges.Clear();
        task.PlannedBinaryPatches.Clear();
        task.PlannedMdlChanges.Clear();
        task.PlannedGeneratedFiles.Clear();
        task.CustomizationOutputKeys.Clear();
        task.ConvertedPlacements.Clear();
        task.AllAssetFiles.Clear();
        task.OutputModels.Clear();
        task.MeshRemovals.Clear();
        task.MeshDefaultsApplied.Clear();
        task.Diagnostics.Clear();
        task.GearPlan = null;
        task.AnimationPlan = null;
        task.TexturePlan = null;
        task.MergedPlan = null;
        task.IsPlanned = false;
        task.IsApplied = false;
        task.ResultStatus = ConversionResultStatus.NotStarted;
        task.PublishedPath = null;
        task.RecoveryPath = null;
        task.ErrorMessage = null;

        try
        {
            if (task.OutputMode.EditsSourceMod() && PathSafety.LinkedFolder(task.ModDirectory) is { } linked)
            {
                task.ErrorMessage = linked;
                task.Diagnostics.Add(new PlanDiagnostic("linked_mod_folder", linked, true));
                return;
            }

            if (task.IsQueue)
            {
                PlanQueue(task);
                return;
            }

            if (task.Kind == AssetKind.Animation)
            {
                PlanAnimation(task);
                return;
            }

            if (task.TextureRequest != null)
            {
                PlanTextureFanOut(task);
                return;
            }

            if (CustomizationKinds.IsCustomization(task.Kind))
            {
                _customizationPlanner.Plan(task);
                ConversionPlanValidator.Finalize(task);
                return;
            }

            var request = BuildGearRequest(task);
            var plan = new GearConversionPlanner(_gameFiles).Plan(task.ModDirectory, request);
            task.GearPlan = plan;
            task.Diagnostics.AddRange(plan.Diagnostics);
            if (CrossSlotDiagnostic(request) is { } note) task.Diagnostics.Add(note);
            task.OutputModels.AddRange(GearOutputModels.Collect(plan, task.ModDirectory));
            if (plan.ConvertedPlacement is { } placement) task.ConvertedPlacements.Add(placement);
            Finish(task, plan);
            _log.Information("[UMC] Planned {0} -> {1} ({2}): {3} path(s), {4} file operation(s), {5} diagnostic(s).",
                request.Source, request.Target, request.Mode, plan.GamePathMap.Count, plan.Files.Count, plan.Diagnostics.Count);
        }
        catch (Exception ex)
        {
            task.ErrorMessage = ex.Message;
            task.Diagnostics.Add(new PlanDiagnostic("planning_failed", ex.Message, true));
            _log.Error(ex, "[UMC] PlanConversion failed");
        }
    }

    /// <summary>
    /// Plans every enabled conversion of a run into one mod. Each reads the mod as it is on
    /// disk; the merger rejects any that would undo another, and a rejected one blocks the run
    /// rather than quietly converting the rest.
    /// </summary>
    private void PlanQueue(ConversionTask task)
    {
        // Customization conversions patch their files on disk rather than producing a file plan,
        // so they cannot share a definition with gear and animations; they run among themselves.
        if (task.Entries.Any(e => e.Enabled && CustomizationKinds.IsCustomization(e.Kind)))
        {
            PlanCustomizationRun(task);
            return;
        }

        var context = new ModPlanContext(task.ModDirectory, task.PlanMode, shared: true);
        var merger  = new ModPlanMerger(context);

        foreach (var entry in task.Entries)
        {
            entry.ResetPlan();
            if (!entry.Enabled) continue;
            entry.Task.OutputMode = task.OutputMode;
            entry.Task.KeepsWholeMod = task.KeepsWholeMod;
            entry.Task.UsesConvertedOption = task.UsesConvertedOption;
            entry.Task.ModDirectory = task.ModDirectory;
        }

        // Swaps of one animation to different emotes go into one choice instead of overlapping.
        // The first of them carries the plan; the others share its outcome.
        var enabled = task.Entries.Where(e => e.Enabled).ToList();
        foreach (var members in SwapChoiceGroups(enabled, task.PlanMode))
        {
            var entry = members[0];
            MergedPlanEntry merged;
            GearConversionRequest? gear = null;
            if (members.Count > 1)
            {
                var request = AnimationSwapChoices.Combine([.. members.Select(m => m.Task.AnimationRequest!)], task.PlanMode,
                    entry.Source.Name);
                merged = merger.Add(request.Description, members.SelectMany(AnimationRoots).Distinct(StringComparer.OrdinalIgnoreCase),
                    ctx => new AnimationConversionPlanner(_gameFiles, ParentRace, _retargeter).Plan(ctx, request));
                if (!merged.Rejected)
                    entry.Diagnostics.Add(new PlanDiagnostic("swap_choice_group", SwapChoiceMessage(members, request), false));
                else
                    foreach (var other in members.Skip(1))
                        other.Diagnostics.Add(new PlanDiagnostic("swap_choice_group",
                            $"Planned together with '{entry.Description}', which cannot be converted.", false));
            }
            else if (entry.Kind == AssetKind.Animation)
                merged = merger.Add(entry.Description, AnimationRoots(entry),
                    ctx => new AnimationConversionPlanner(_gameFiles, ParentRace, _retargeter)
                        .Plan(ctx, AnimationRequest(entry.Task, task.PlanMode)));
            else
            {
                var request = gear = BuildGearRequest(entry.Task);
                merged = merger.Add(entry.Description, GearRoots(request),
                    ctx => new GearConversionPlanner(_gameFiles).Plan(ctx, request));
            }
            entry.Plan = merged.Plan;
            entry.Rejected = merged.Rejected;
            entry.Diagnostics.AddRange(merged.Diagnostics);
            foreach (var other in members.Skip(1)) other.Rejected = merged.Rejected;
            // The Parts window treats a run's conversions like single ones, so they say the same.
            if (gear != null && !merged.Rejected && CrossSlotDiagnostic(gear) is { } note) entry.Diagnostics.Add(note);
        }

        context.RunFinalizers();
        var plan = merger.Build();
        task.MergedPlan = plan;
        task.Diagnostics.AddRange(plan.Diagnostics);
        foreach (var entry in task.Entries)
            task.Diagnostics.AddRange(entry.Diagnostics
                .Where(d => !plan.Diagnostics.Contains(d))
                .Select(d => d with { Message = $"{entry.Description}: {d.Message}" }));

        // Mesh editing needs the models the run produced, which only exist once every entry has
        // planned and the finalizers have settled the definition.
        foreach (var entry in task.Entries.Where(e => !e.Rejected))
            if (entry.Plan is GearConversionPlan gear)
            {
                task.OutputModels.AddRange(GearOutputModels.Collect(gear, task.ModDirectory));
                if (gear.ConvertedPlacement is { } placement) task.ConvertedPlacements.Add(placement);
            }

        Finish(task, plan);
        _log.Information("[UMC] Planned a run of {0} conversion(s) ({1}): {2} file operation(s), {3} diagnostic(s).",
            plan.Entries.Count(e => !e.Rejected), task.OutputMode, plan.Files.Count, task.Diagnostics.Count);
    }

    /// <summary>
    /// Plans a run of hair, face, tail, ear and skin conversions, which only run together when
    /// added to this mod (a hair converted to several races at once, say). Each is planned on its
    /// own against the mod as it is on disk, like a single conversion: added to the mod, a
    /// conversion only makes new files (copies under its target's name, materials from the game)
    /// and adds paths, so the others' plans still hold once it is written. What could still
    /// collide is checked here: two conversions writing the same file, and a metadata change that
    /// no longer applies once the conversions before it are made. Applying writes them one after
    /// another into one staged copy of the mod; a rejected one blocks the run.
    /// </summary>
    private void PlanCustomizationRun(ConversionTask task)
    {
        foreach (var entry in task.Entries) entry.ResetPlan();
        var entries = task.Entries.Where(e => e.Enabled).ToList();
        if (entries.Any(e => !CustomizationKinds.IsCustomization(e.Kind) || e.CanFanOut))
            task.Diagnostics.Add(new PlanDiagnostic("queue_unsupported_kind",
                "Hair, face, tail, Viera ear and skin conversions can only run together with each other, and retextures " +
                "only on their own. Convert them separately.", true));
        else if (task.PlanMode != ConversionOutputMode.AddToMod)
            task.Diagnostics.Add(new PlanDiagnostic("customization_run_mode",
                "Several hair, face, tail, Viera ear and skin conversions only run together when they are added to this " +
                "mod, which leaves the originals as they are. Choose \"Add to this mod\", or convert them one at a time.", true));
        else
        {
            var reads = new CustomizationPlanner.PlanReads(task.ModDirectory);
            foreach (var entry in entries) PlanRunEntry(task, entry, reads);
            CheckRunEntries(task, entries);
        }

        foreach (var entry in entries)
            task.Diagnostics.AddRange(entry.Diagnostics.Select(d => d with { Message = $"{entry.Description}: {d.Message}" }));
        var accepted = entries.Where(e => !e.Rejected && e.Task.IsPlanned).ToList();
        task.OutputModels.AddRange(accepted.SelectMany(e => e.Task.OutputModels));
        task.ConvertedPlacements.AddRange(accepted.SelectMany(e => e.Task.ConvertedPlacements));
        task.SourceFingerprint = ConversionPlanValidator.RecomputeSourceFingerprint(task);
        task.PlanFingerprint = ModFingerprint.ComputePlan(
            accepted.Select(e => new ConversionOperation("conversion", e.Description, e.Task.PlanFingerprint)),
            string.Join("\n", accepted.Select(e => e.Description)));
        task.IsPlanned = true;
        task.ErrorMessage = task.HasBlockers
            ? string.Join(" ", task.Diagnostics.Where(d => d.IsBlocker).Select(d => d.Message))
            : null;
        _log.Information("[UMC] Planned a run of {0} customization conversion(s) ({1}): {2} file(s) copied, {3} diagnostic(s).",
            accepted.Count, task.OutputMode, accepted.Sum(e => e.Task.PlannedRenames.Count), task.Diagnostics.Count);
    }

    /// <summary>Plans one conversion of a customization run the way it would be planned on its own.</summary>
    private void PlanRunEntry(ConversionTask run, QueuedConversion entry, CustomizationPlanner.PlanReads reads)
    {
        var task = entry.Task;
        task.OutputMode = run.OutputMode;
        task.KeepsWholeMod = run.KeepsWholeMod;
        task.UsesConvertedOption = run.UsesConvertedOption;
        task.ModDirectory = run.ModDirectory;
        try
        {
            _customizationPlanner.Plan(task, reads);
            ConversionPlanValidator.Finalize(task);
        }
        catch (Exception ex)
        {
            task.Diagnostics.Add(new PlanDiagnostic("planning_failed", ex.Message, true));
            _log.Error(ex, "[UMC] Planning {0} failed", entry.Description);
        }
        entry.Diagnostics.AddRange(task.Diagnostics);
        entry.Rejected = task.HasBlockers || !task.IsPlanned;
    }

    /// <summary>
    /// Goes through the run's conversions in the order they are written, rejecting one that writes
    /// a file an earlier one writes, or whose metadata changes no longer apply to the definition
    /// the earlier ones leave. Each converted item's own option is worked out again on that
    /// definition too: the second one goes into the group the first one made or turned
    /// multi-select, which is where Penumbra's settings have to tick it.
    /// </summary>
    private static void CheckRunEntries(ConversionTask run, IReadOnlyList<QueuedConversion> entries)
    {
        var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.Where(e => !e.Rejected))
        {
            var task = entry.Task;
            var writes = task.PlannedRenames.Select(r => r.NewPath)
                .Concat(task.PlannedGeneratedFiles.Select(g => g.FilePath))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (writes.FirstOrDefault(written.ContainsKey) is { } clash)
            {
                Reject(entry, "queue_conflict",
                    $"{written[clash]} writes {RelativePath(run.ModDirectory, clash)} too. Convert this one on its own.");
                continue;
            }

            var replayed = new Dictionary<string, string>(definitions, StringComparer.OrdinalIgnoreCase);
            var outcomes = new List<(JsonFieldChange Change, ConvertedOptionOutcome Outcome)>();
            string? problem = null;
            foreach (var json in task.PlannedJsonChanges.Where(j => j.Changes.Count > 0))
            {
                var file = Path.GetFullPath(json.FilePath);
                var before = replayed.TryGetValue(file, out var text) ? text : File.ReadAllText(file);
                var after = CustomizationExecutor.ApplyJsonChanges(before, json.Changes, out var applied, (change, outcome) => outcomes.Add((change, outcome)));
                if (after == null || applied != json.Changes.Count)
                {
                    problem = $"Only {applied} of its {json.Changes.Count} changes to {Path.GetFileName(file)} still apply once " +
                              "the conversions before it are made. Convert this one on its own.";
                    break;
                }
                replayed[file] = after.ToJsonString();
            }
            if (problem != null)
            {
                Reject(entry, "queue_conflict", problem);
                continue;
            }

            foreach (var path in writes) written[path] = entry.Description;
            foreach (var (file, text) in replayed) definitions[file] = text;
            if (outcomes.Count == 0) continue;
            task.ConvertedPlacements.Clear();
            foreach (var (change, outcome) in outcomes)
            {
                change.NewValue = CustomizationPlanner.ConvertedOptionSummary(outcome);
                if (outcome.Placement is { } placement) task.ConvertedPlacements.Add(placement);
            }
        }

        static void Reject(QueuedConversion entry, string code, string message)
        {
            entry.Diagnostics.Add(new PlanDiagnostic(code, message, true));
            entry.Rejected = true;
        }
    }

    /// <summary>
    /// What a queued gear conversion claims: the item it reads and the one it writes. A root
    /// such as e0728 holds every slot of a set, so the slot is part of the claim; body and
    /// hands of the same set are different items and may be converted together. A race
    /// conversion claims the race it writes, so one model can go to several races in one run.
    /// </summary>
    private static IEnumerable<string> GearRoots(GearConversionRequest request)
        => request.Race is { } race
            ? [$"{request.Target.Root} ({request.Target.Slot}) for {RaceNames.Name(race.Target)}"]
            : [$"{request.Source.Root} ({request.Source.Slot})", $"{request.Target.Root} ({request.Target.Slot})"];

    /// <summary>What a gear conversion to another slot does and does not change, or null when it keeps its slot.</summary>
    private static PlanDiagnostic? CrossSlotDiagnostic(GearConversionRequest request)
        => GearSlots.CrossSlotNote(request.Source.Slot, request.Target.Slot) is { } note
            ? new PlanDiagnostic("cross_slot_geometry", note + " Leave out anything else with the plan row's Parts button.", false)
            : null;

    /// <summary>
    /// The task's request for the output mode chosen at preview time; a plan entry is made before the
    /// mode may change (see <see cref="AnimationConversionRequest.ForMode"/>).
    /// </summary>
    private static AnimationConversionRequest AnimationRequest(ConversionTask task, ConversionOutputMode mode)
        => (task.AnimationRequest ?? throw new InvalidOperationException("Choose what to do with the animation.")).ForMode(mode);

    /// <summary>What becomes of swaps of one animation that are planned as one choice; the first of them says it for all.</summary>
    private static string SwapChoiceMessage(IReadOnlyList<QueuedConversion> members, AnimationConversionRequest request)
    {
        var others = string.Join(", ", members.Skip(1).Select(m => $"'{m.Description}'"));
        var targets = string.Join(", ", request.Variants.Select(v => v.Label));
        if (request is { EveryVersion: true, GroupPerVersion: true })
            return $"Together with {others}: each version of the animation gets a single-select group whose options are " +
                   $"{members[0].Source.Name} itself and {targets}, or takes them as new options of a group of its own. " +
                   "Each new group starts on \"-\"; choose in Penumbra.";
        return request.EveryVersion
            ? $"Together with {others}: {targets} each get a single-select group whose options are the animation's versions. " +
              "Each group starts on \"-\"; choose one in Penumbra."
            : $"Together with {others}: the animation goes to {targets} as the options of a single-select group, " +
              "so one of them plays it at a time. The group starts on \"-\"; choose one in Penumbra.";
    }

    /// <summary>
    /// The enabled entries of a run in planning order, swaps of one animation to different emotes
    /// together (see <see cref="AnimationSwapChoices"/>), every other entry on its own.
    /// </summary>
    internal static List<List<QueuedConversion>> SwapChoiceGroups(IReadOnlyList<QueuedConversion> entries, ConversionOutputMode mode)
        => AnimationSwapChoices.Group([.. entries.Select(e => e.Kind == AssetKind.Animation ? e.Task.AnimationRequest : null)], mode)
            .Select(group => group.Select(i => entries[i]).ToList())
            .ToList();

    /// <summary>What a queued animation conversion claims: the animations it reads and writes.</summary>
    private static IEnumerable<string> AnimationRoots(QueuedConversion entry)
    {
        if (entry.Task.AnimationRequest is not { } request) return [];
        return request.SourceLocations
            .Concat(request.Variants.SelectMany(v => v.AllDestinations))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Records a finished file plan on the task: its fingerprints, and whether it can run.</summary>
    private static void Finish(ConversionTask task, IModFilePlan plan)
    {
        string? fingerprint = null;
        try { fingerprint = SourceFingerprint(task); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Not a file that is gone but one that cannot be read (in use, say): the plan cannot be applied.
            task.Diagnostics.Add(new PlanDiagnostic("source_unreadable",
                $"A file this plan was made from cannot be read: {ex.Message}", true));
        }
        task.SourceFingerprint = fingerprint ?? string.Empty;
        task.PlanFingerprint = plan.Fingerprint();
        task.IsPlanned = true;
        task.ErrorMessage = task.HasBlockers
            ? string.Join(" ", task.Diagnostics.Where(d => d.IsBlocker).Select(d => d.Message))
            : null;
    }

    /// <summary>
    /// A hash of every file the plan was made from, the mod's definition included, so that a
    /// change to any of them after the preview is caught before writing. Null once one of them
    /// no longer exists.
    /// </summary>
    private static string? SourceFingerprint(ConversionTask task)
    {
        if (task.FilePlan is not { } plan) return ConversionPlanValidator.RecomputeSourceFingerprint(task);
        try
        {
            return ModFingerprint.Compute(task.ModDirectory,
                plan.InputFiles.Concat(PenumbraMod.DefinitionFiles(task.ModDirectory).Where(File.Exists)));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null; // A planned input no longer exists.
        }
    }

    private void PlanAnimation(ConversionTask task)
    {
        var request = AnimationRequest(task, task.PlanMode);
        var plan = new AnimationConversionPlanner(_gameFiles, ParentRace, _retargeter)
            .Plan(task.ModDirectory, request);
        task.AnimationPlan = plan;
        task.Diagnostics.AddRange(plan.Diagnostics);
        Finish(task, plan);
        _log.Information("[UMC] Planned animation {0} ({1}): {2} file operation(s), {3} diagnostic(s).",
            request.Description, request.Mode, plan.Files.Count, plan.Diagnostics.Count);
    }

    private void PlanTextureFanOut(ConversionTask task)
    {
        // The request is made before the output mode may change, so the mode is applied here.
        var request = task.TextureRequest! with { Mode = task.OutputMode };
        var plan = new TextureFanOutPlanner(_gameFiles,
                target => _gameData.DescribeCustomization(target.Kind, target.GenderRace, target.ModelId))
            .Plan(task.ModDirectory, request);
        task.TexturePlan = plan;
        task.Diagnostics.AddRange(plan.Diagnostics);
        Finish(task, plan);
        _log.Information("[UMC] Planned texture fan-out {0} ({1}): {2} path(s), {3} file operation(s), {4} diagnostic(s).",
            request.Description, request.Mode, plan.Outputs.Count, plan.Files.Count, plan.Diagnostics.Count);
    }

    /// <summary>The skeleton parent of a race in the game's race tree (human.pbd).</summary>
    public ushort? ParentRace(ushort race) => _pbd.Value?.GetParentRace(race);

    /// <summary>Whose copy of an animation each race loads; null when the game's table cannot be read.</summary>
    public PapLoadTable? LoadTable => _loadTable.Value;

    private PapLoadTable? ReadLoadTable()
    {
        var table = PapLoadTable.TryRead(_gameFiles, out var problem);
        if (problem != null) _log.Warning("[UMC] Could not read the PAP load table: {0}", problem);
        return table;
    }

    private HumanPbd? ReadRaceTree()
    {
        try
        {
            if (_gameData.GetHumanPbdBytes() is { } bytes) return new HumanPbd(bytes);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[UMC] The race tree could not be read; animations will not inherit between races.");
        }
        return null;
    }

    public static GearConversionRequest BuildGearRequest(ConversionTask task)
    {
        if (!ushort.TryParse(task.OldIdPadded, out var sourceId) || !ushort.TryParse(task.NewIdPadded, out var targetId))
            throw new InvalidDataException("Source and target model IDs must be numbers between 0 and 65535.");
        var source = new GearItem(SlotInfo.ToGearSlot(task.Slot), sourceId, (ushort)Math.Max(0, task.SourceVariant));
        var target = new GearItem(SlotInfo.ToGearSlot(task.TargetSlot ?? task.Slot), targetId,
            (ushort)Math.Max(0, task.TargetVariant));
        return new GearConversionRequest(source, target, task.PlanMode)
        {
            ConvertedOption = task.OwnOption,
            // Gear names its races only when it converts to another race.
            Race = task.SourceGenderRace is { } from && task.TargetGenderRace is { } to ? new GearRaceChange(from, to) : null,
        };
    }
}
