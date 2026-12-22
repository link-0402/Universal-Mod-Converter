using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using Dalamud.Plugin.Services;

namespace UniversalModConverter.Services;

/// <summary>
/// Plans, applies and verifies conversions of a Penumbra mod.
/// Gear (equipment, accessories, facewear) goes through the game-path based
/// <see cref="GearConversionPlanner"/>; hair, face, tail and ear roots go through the
/// <see cref="CustomizationPlanner"/>, except texture fan-outs, which go through the
/// <see cref="TextureFanOutPlanner"/>. All publish through a staged copy so a failure never
/// leaves a half-converted mod behind.
/// </summary>
public sealed class ModConverterService
{
    private const string BackupFolderName = ".umc-backups";

    /// <summary>The default up to 1.8.0.1 where temp was on the mods' drive, all Penumbra roots together. Only cleaned up now.</summary>
    internal static string FormerBackupRoot => Path.Combine(Path.GetTempPath(), "UniversalModConverter-backups");

    private readonly IPluginLog           _log;
    private readonly IGameFileProvider    _gameFiles;
    private readonly GameDataService?     _gameData;
    private readonly Configuration?       _configuration;
    private readonly CustomizationPlanner _customizationPlanner;
    private readonly IAnimationRetargeter? _retargeter;

    /// <summary>The game's race tree, read once whichever thread asks first: planning and the window both do.</summary>
    private readonly Lazy<HumanPbd?> _pbd;

    /// <summary>The game's PAP load table, read once whichever thread asks first.</summary>
    private readonly Lazy<PapLoadTable?> _loadTable;

    public ModConverterService(IPluginLog log, GameDataService? gameData = null, IFramework? framework = null,
        IAnimationRetargeter? retargeter = null, Configuration? configuration = null)
    {
        _log           = log;
        _gameData      = gameData;
        _retargeter    = retargeter;
        _configuration = configuration;
        _gameFiles     = (IGameFileProvider?)gameData ?? NoGameFiles.Instance;
        _pbd           = new Lazy<HumanPbd?>(ReadRaceTree);
        _loadTable     = new Lazy<PapLoadTable?>(ReadLoadTable);
        var skeletons = gameData == null || framework == null
            ? null
            : new SkeletonHierarchyService(gameData, new HavokSkeletonHierarchyReader(framework), log);
        _customizationPlanner = new CustomizationPlanner(gameData, log, skeletons,
            framework == null ? null : new HavokHairSkeletons(framework));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Planning
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>Validates that <paramref name="modDir"/> holds a readable Penumbra mod (any format).</summary>
    public (bool ok, string error) ValidateModDirectory(string modDir)
    {
        if (!PenumbraMod.IsModDirectory(modDir, out var error)) return (false, error);
        try
        {
            _ = PenumbraMod.Load(modDir);
        }
        catch (OutdatedModFormatException ex)
        {
            return (false, ex.Message);
        }
        catch (Exception ex)
        {
            return (false, $"The mod definition cannot be read: {ex.Message}");
        }

        return (true, string.Empty);
    }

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
                    entry.Diagnostics.Add(new PlanDiagnostic("swap_choice_group", request is { EveryVersion: true, GroupPerVersion: true }
                        ? $"Together with {string.Join(", ", members.Skip(1).Select(m => $"'{m.Description}'"))}: each version of the " +
                          $"animation gets a single-select group whose options are {entry.Source.Name} itself and " +
                          $"{string.Join(", ", request.Variants.Select(v => v.Label))}, or takes them as new options of a group " +
                          "of its own. Each new group starts on \"-\"; choose in Penumbra."
                        : request.EveryVersion
                        ? $"Together with {string.Join(", ", members.Skip(1).Select(m => $"'{m.Description}'"))}: " +
                          $"{string.Join(", ", request.Variants.Select(v => v.Label))} each get a single-select group " +
                          "whose options are the animation's versions. Each group starts on \"-\"; choose one in Penumbra."
                        : $"Together with {string.Join(", ", members.Skip(1).Select(m => $"'{m.Description}'"))}: the animation goes " +
                          $"to {string.Join(", ", request.Variants.Select(v => v.Label))} as the options of a single-select group, " +
                          "so one of them plays it at a time. The group starts on \"-\"; choose one in Penumbra.", false));
                else
                    foreach (var other in members.Skip(1))
                        other.Diagnostics.Add(new PlanDiagnostic("swap_choice_group",
                            $"Planned together with '{entry.Description}', which cannot be converted.", false));
            }
            else if (entry.Kind == AssetKind.Animation)
                merged = merger.Add(entry.Description, AnimationRoots(entry),
                    ctx => new AnimationConversionPlanner(_gameFiles, ParentRace, _retargeter)
                        .Plan(ctx, ForMode(entry.Task.AnimationRequest
                                  ?? throw new InvalidOperationException("Choose what to do with the animation."),
                              task.PlanMode)));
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
            foreach (var entry in entries) PlanRunEntry(task, entry);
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
    private void PlanRunEntry(ConversionTask run, QueuedConversion entry)
    {
        var task = entry.Task;
        task.OutputMode = run.OutputMode;
        task.KeepsWholeMod = run.KeepsWholeMod;
        task.UsesConvertedOption = run.UsesConvertedOption;
        task.ModDirectory = run.ModDirectory;
        try
        {
            _customizationPlanner.Plan(task);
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
                var after = ApplyJsonChanges(before, json.Changes, out var applied, (change, outcome) => outcomes.Add((change, outcome)));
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
    /// The request for the output mode chosen at preview time; a plan entry is made before the
    /// mode may change (see <see cref="AnimationConversionRequest.ForMode"/>).
    /// </summary>
    private static AnimationConversionRequest ForMode(AnimationConversionRequest request, ConversionOutputMode mode)
        => request.ForMode(mode);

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
        var request = ForMode(task.AnimationRequest ?? throw new InvalidOperationException("Choose what to do with the animation."),
            task.PlanMode);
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
        var plan = new TextureFanOutPlanner(_gameFiles, _gameData == null
                ? null
                : target => _gameData.DescribeCustomization(target.Kind, target.GenderRace, target.ModelId))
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
            if (_gameData?.GetHumanPbdBytes() is { } bytes) return new HumanPbd(bytes);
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

    /// <param name="newMod">
    /// Which of the two write paths is about to run. The plan must agree both on the exact mode
    /// and on which path it was built for, so a plan made for one cannot be written by the other.
    /// A new mod that keeps the whole mod is planned like converting in place (see
    /// <see cref="ConversionTask.PlanMode"/>), and only the new-mod path writes it.
    /// </param>
    private static void EnsurePlanIsCurrent(ConversionTask task, bool newMod)
    {
        if (!task.IsPlanned) throw new InvalidOperationException("Wait for the preview of the plan before applying it.");
        if (task.HasBlockers) throw new InvalidOperationException(task.ErrorMessage ?? "The conversion plan has blockers.");
        var planned = task.FilePlan?.Mode ?? task.PlanMode;
        if (planned != task.PlanMode || task.OutputMode.IsNewMod() != newMod)
            throw new InvalidOperationException("The output mode changed after the preview. Wait for the preview to update, then try again.");
        if (!string.Equals(SourceFingerprint(task), task.SourceFingerprint, StringComparison.Ordinal))
            throw new InvalidOperationException("The mod changed on disk after the preview. The preview is updated now; try again once it is ready.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Applying in place
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Applies the plan to a shadow copy of the mod, then swaps the copy in. The original
    /// is kept in the backup folder until Penumbra confirms the reload.
    /// </summary>
    public void ApplyConversion(ConversionTask task, Action<string>? onLog = null)
    {
        task.IsApplied = false;
        task.ResultStatus = ConversionResultStatus.NotStarted;
        task.ErrorMessage = null;

        void Log(string msg) { onLog?.Invoke(msg); _log.Information("[UMC] {0}", msg); }

        string? stageDir = null;
        string? backupDir = null;
        bool sourceMoved = false;
        try
        {
            EnsurePlanIsCurrent(task, newMod: false);

            var sourceDir = Path.GetFullPath(task.ModDirectory).TrimEnd('\\', '/');
            var parent = Path.GetDirectoryName(sourceDir) ?? throw new InvalidOperationException("The mod has no parent directory.");
            var name = Path.GetFileName(sourceDir);
            var id = Guid.NewGuid().ToString("N");
            stageDir = Path.Combine(parent, $".{name}.umc-stage-{id}");
            var backupRoot = BackupRoot(parent, _configuration?.BackupDirectory);
            // The swap moves whole folders, which cannot cross drives: say so now, not after copying the mod.
            if (!SameVolume(backupRoot, parent)) throw new InvalidOperationException(BackupOnOtherDrive(backupRoot));
            backupDir = Path.Combine(backupRoot, BackupRetention.FolderName(name, DateTime.UtcNow, id));
            task.JournalPath = Path.Combine(parent, $".{name}.umc-recovery-{id}.json");

            Log($"Staging complete mod shadow: {stageDir}");
            CopyDirectory(sourceDir, stageDir);
            if (task.FilePlan is { } plan)
                GearConversionExecutor.ApplyInPlace(plan, stageDir, Log);
            else if (task.IsQueue)
                // A customization run: each conversion added in turn, as its plan was checked.
                foreach (var entry in task.Entries.Where(e => e.Enabled && !e.Rejected))
                {
                    Log($"Adding {entry.Description}");
                    ApplyConversionCore(RemapTask(entry.Task, stageDir), Log);
                }
            else
            {
                var stagedTask = RemapTask(task, stageDir);
                ApplyConversionCore(stagedTask, Log);
            }
            // Gear and customization models can lose parts; anything else has no removals.
            GearOutputModels.ApplyRemovals(stageDir, task.MeshRemovals, Log);
            ValidateModDefinition(stageDir);

            // Files just written may still be open (a virus scanner): wait until the stage can move
            // before the original is touched, so the mod is never gone for long.
            var ready = stageDir + "-ready";
            FolderMove.Move(stageDir, ready, Log);
            stageDir = ready;

            File.WriteAllText(task.JournalPath, JsonSerializer.Serialize(new
            {
                Version = 1,
                Source = sourceDir,
                Backup = backupDir,
                Stage = stageDir,
                task.SourceFingerprint,
                task.PlanFingerprint,
                CreatedUtc = DateTime.UtcNow,
            }, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);

            FolderMove.Move(sourceDir, backupDir, Log);
            sourceMoved = true;
            FolderMove.Move(stageDir, sourceDir, Log);
            stageDir = null;
            task.RecoveryPath = backupDir;
            task.PublishedPath = sourceDir;
            task.ResultStatus = ConversionResultStatus.PublishedButNotActivated;
            task.IsApplied = true;
            Log($"Conversion published atomically. Recovery backup: {backupDir}");
        }
        catch (Exception ex)
        {
            task.ErrorMessage = ex.Message;
            _log.Error(ex, "[UMC] ApplyConversion failed");
            if (sourceMoved && backupDir != null && Directory.Exists(backupDir) && !Directory.Exists(task.ModDirectory))
            {
                try
                {
                    FolderMove.Move(backupDir, task.ModDirectory, onLog);
                    task.ResultStatus = ConversionResultStatus.RolledBack;
                }
                catch (Exception rollback)
                {
                    // The mod folder is empty and the original is whole in the backup: say where it is.
                    task.ResultStatus = ConversionResultStatus.Failed;
                    task.ErrorMessage = $"{ex.Message} Putting the original back failed too ({rollback.Message}). " +
                                        $"The original mod is safe in {backupDir}.";
                    _log.Error(rollback, "[UMC] Rolling back ApplyConversion failed");
                }
            }
            else
                task.ResultStatus = ConversionResultStatus.Failed;
            if (stageDir != null && Directory.Exists(stageDir))
                try { WritableFiles.DeleteFolder(stageDir); } catch { }
            // With the mod in its place the journal has nothing left to say; without it, it is what
            // brings the original back at the next start.
            if (Directory.Exists(task.ModDirectory)) DeleteJournal(task, onLog);
            onLog?.Invoke($"Error: {task.ErrorMessage}");
        }
    }

    /// <summary>Why a backup folder on another drive than the mods cannot be used.</summary>
    internal static string BackupOnOtherDrive(string backupFolder)
        => $"The backup folder '{backupFolder}' is on a different drive than the mods, so nothing can be moved into it. " +
           "Choose a folder on the same drive in Settings, or clear it to use the default.";

    /// <summary>
    /// Where backups are written: a hidden folder beside the mods, where Penumbra never discovers it
    /// as a duplicate mod. It is on the mods' drive, as it has to be: publishing a conversion swaps
    /// whole directories with <see cref="Directory.Move"/>, which cannot cross volumes. Not the
    /// system temp folder: cleaners delete old files there one by one, and a revert would put what
    /// is left of the mod back. A configured <paramref name="customBackupDirectory"/> wins, and is
    /// the user's problem to keep on the right volume.
    /// </summary>
    /// <param name="create">False to resolve the path without creating anything on disk.</param>
    internal static string BackupRoot(string penumbraRoot, string? customBackupDirectory = null, bool create = true)
    {
        if (!string.IsNullOrWhiteSpace(customBackupDirectory))
        {
            if (create) Directory.CreateDirectory(customBackupDirectory);
            return customBackupDirectory;
        }

        var root = Path.Combine(penumbraRoot, BackupFolderName);
        if (!create) return root;
        var info = Directory.CreateDirectory(root);
        if ((info.Attributes & FileAttributes.Hidden) == 0)
            info.Attributes |= FileAttributes.Hidden;
        return root;
    }

    /// <summary>
    /// True when both paths sit on the same volume, so a directory move is atomic. Both the paths
    /// as written (a move between drive letters is refused outright) and the paths behind any
    /// junction or symbolic link on the way (a Penumbra folder linked to another drive) must agree.
    /// </summary>
    internal static bool SameVolume(string a, string b)
    {
        try
        {
            static bool SameRoot(string x, string y)
                => string.Equals(Path.GetPathRoot(x), Path.GetPathRoot(y), StringComparison.OrdinalIgnoreCase);
            return SameRoot(Path.GetFullPath(a), Path.GetFullPath(b)) && SameRoot(PathSafety.Resolved(a), PathSafety.Resolved(b));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Applies a customization plan (hair, face, tail, ear) to a staged directory.</summary>
    private void ApplyConversionCore(ConversionTask task, Action<string> log)
    {
        // A copy is what the patches change, so it is made first; a file that moves is changed
        // where it is, then moved.
        foreach (var copy in task.PlannedRenames.Where(r => r.KeepsOriginal)) ApplyRename(copy, log);
        foreach (var mdl in task.PlannedMdlChanges) ApplyMdlChange(mdl, log);
        foreach (var bp in task.PlannedBinaryPatches) ApplyBinaryPatch(bp, log);
        foreach (var jc in task.PlannedJsonChanges) ApplyJsonChange(jc, log);
        foreach (var rename in task.PlannedRenames.Where(r => !r.KeepsOriginal).OrderByDescending(r => r.OldPath.Length))
            ApplyRename(rename, log);

        foreach (var generated in task.PlannedGeneratedFiles)
        {
            // A plan that was written lets go of its bytes (ReleaseContents): never write it a second time.
            if (generated.Data.Length == 0)
                throw new InvalidOperationException("This plan was already written. Wait for the preview to update, then try again.");
            PathSafety.EnsureContained(task.ModDirectory, generated.FilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(generated.FilePath)!);
            using var stream = new FileStream(generated.FilePath, FileMode.CreateNew, FileAccess.Write);
            stream.Write(generated.Data.AsSpan());
            log($"Included material dependency: {generated.GamePath}");
        }
        PruneEmptyCustomizationDirs(task, log);
    }

    /// <summary>A published mod must load: readable definition files and a non-empty name.</summary>
    private static void ValidateModDefinition(string directory)
    {
        var mod = PenumbraMod.Load(directory);
        if (string.IsNullOrWhiteSpace(mod.Name))
            throw new InvalidDataException("The mod definition has no name; Penumbra would reject it.");
        foreach (var container in mod.Containers)
        foreach (var (key, local) in container.FileEntries())
            _ = PathSafety.ResolveRelative(directory, GamePath.ToLocal(local));
    }

    /// <param name="reloaded">Whether Penumbra reloaded the mod; a folder it does not manage has nothing to confirm.</param>
    public void ConfirmInPlace(ConversionTask task, Action<string>? onLog = null, bool reloaded = true)
    {
        if (task.ResultStatus != ConversionResultStatus.PublishedButNotActivated) return;
        DeleteJournal(task, onLog);
        task.ResultStatus = ConversionResultStatus.Succeeded;
        onLog?.Invoke(reloaded
            ? "Penumbra activation confirmed; recovery journal cleared."
            : "Conversion finished; recovery journal cleared.");
    }

    /// <summary>
    /// The recovery journal only matters while a swap is in flight. One that cannot be deleted is no
    /// reason to call a finished or rolled-back conversion failed: the leftover sweep removes it later.
    /// </summary>
    private static void DeleteJournal(ConversionTask task, Action<string>? onLog)
    {
        if (task.JournalPath is not { } journal || !File.Exists(journal)) return;
        try { File.Delete(journal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onLog?.Invoke($"The recovery journal could not be deleted ({ex.Message}); it is cleaned up later.");
        }
    }

    /// <summary>
    /// Puts the original back in place of a converted mod Penumbra could not load. A folder that is
    /// still in use is waited for, so this belongs off the framework thread. When the original cannot
    /// be moved, the converted copy goes back where it was: the mod is never left missing for it.
    /// </summary>
    public bool RollbackInPlace(ConversionTask task, Action<string>? onLog = null)
    {
        var current = Path.GetFullPath(task.ModDirectory).TrimEnd('\\', '/');
        // Named like the staging folders: hidden beside the mods, where Penumbra never takes it
        // for one, and where the leftover sweep finds it if it cannot be deleted right away.
        var failed = Path.Combine(Path.GetDirectoryName(current) ?? current,
            $".{Path.GetFileName(current)}.umc-failed-{Guid.NewGuid():N}");
        try
        {
            if (task.RecoveryPath is not { } backup || !Directory.Exists(backup))
                throw new DirectoryNotFoundException("The backup of the original is missing.");
            if (Directory.Exists(current)) FolderMove.Move(current, failed, onLog);
            FolderMove.Move(backup, current, onLog);
            if (Directory.Exists(failed))
                try { WritableFiles.DeleteFolder(failed); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    onLog?.Invoke($"The converted copy could not be deleted yet ({ex.Message}); it is cleaned up later.");
                }
            DeleteJournal(task, onLog);
            task.ResultStatus = ConversionResultStatus.RolledBack;
            task.IsApplied = false;
            onLog?.Invoke("Penumbra activation failed; the original mod was restored.");
            return true;
        }
        catch (Exception ex)
        {
            task.ErrorMessage = $"Automatic rollback failed: {ex.Message}";
            onLog?.Invoke(task.ErrorMessage);
            if (!Directory.Exists(current) && Directory.Exists(failed))
                try { FolderMove.Move(failed, current, onLog); }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException)
                {
                    // The journal stays: it brings the original back at the next start.
                    onLog?.Invoke($"The converted copy could not be put back either ({back.Message}); it is in {failed}.");
                }
            if (Directory.Exists(current)) DeleteJournal(task, onLog);
            return false;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // New mods
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a new mod next to the source mod. It contains only the converted item (with the
    /// source's option structure) unless the task keeps the whole mod; texture fan-outs always
    /// copy the mod. The source mod is never modified.
    /// </summary>
    public string? CreateNewModFromAssetChain(
        ConversionTask task, string newModDir, string modDisplayName, Action<string>? onLog = null)
    {
        task.IsApplied = false;
        task.ResultStatus = ConversionResultStatus.NotStarted;
        task.ErrorMessage = null;
        string? stageDir = null;
        void Log(string msg) { onLog?.Invoke(msg); _log.Information("[UMC] {0}", msg); }
        try
        {
            EnsurePlanIsCurrent(task, newMod: true);

            var finalDir = Path.GetFullPath(newModDir).TrimEnd('\\', '/');
            if (Directory.Exists(finalDir) || File.Exists(finalDir))
                throw new IOException($"The output path already exists: {finalDir}");
            var parent = Path.GetDirectoryName(finalDir) ?? throw new InvalidOperationException("The output path has no parent.");
            stageDir = Path.Combine(parent, $".{Path.GetFileName(finalDir)}.umc-stage-{Guid.NewGuid():N}");
            if (task.FilePlan is { } copied && (task.TexturePlan != null || task.KeepsWholeMod))
            {
                // A fan-out keeps its source, so the new mod is all of this one plus the added
                // paths; a new mod keeping the whole mod is this one converted as in place.
                CopyDirectory(task.ModDirectory, stageDir);
                GearConversionExecutor.ApplyInPlace(copied, stageDir, Log);
                UpdateMetaJsonName(stageDir, modDisplayName, Log);
            }
            else if (task.FilePlan is { } plan)
                GearConversionExecutor.WriteNewMod(plan, task.ModDirectory, stageDir, modDisplayName, Log);
            else if (task.IsQueue)
                throw new InvalidOperationException("Several hair, face, tail, ear and skin conversions can only be added to this mod.");
            else
            {
                // A customization patches the files of its mod, so it is converted in a copy of
                // it, and then the rest of the mod is taken out unless the new mod keeps it.
                CopyDirectory(task.ModDirectory, stageDir);
                var stagedTask = RemapTask(task, stageDir);
                ApplyConversionCore(stagedTask, Log);
                if (!task.KeepsWholeMod)
                    CustomizationOutput.KeepOnly(stageDir, task.CustomizationOutputKeys, CustomizationTarget(task), Log, _gameFiles.ReadFile);
                UpdateMetaJsonName(stageDir, modDisplayName, Log);
            }
            // The copy of a customization's mod keeps its layout, so its models are where the plan says.
            GearOutputModels.ApplyRemovals(stageDir, task.MeshRemovals, Log);

            ValidateModDefinition(stageDir);
            FolderMove.Move(stageDir, finalDir, Log);
            stageDir = null;
            task.PublishedPath = finalDir;
            task.ResultStatus = ConversionResultStatus.PublishedButNotActivated;
            task.IsApplied = true;
            Log($"New mod published atomically: {finalDir}");
            return finalDir;
        }
        catch (Exception ex)
        {
            if (stageDir != null && Directory.Exists(stageDir))
                try { WritableFiles.DeleteFolder(stageDir); } catch { }
            task.ResultStatus = ConversionResultStatus.Failed;
            task.ErrorMessage = ex.Message;
            onLog?.Invoke($"Error: {ex.Message}");
            _log.Error(ex, "[UMC] Atomic new-mod publication failed");
            return null;
        }
    }

    /// <summary>
    /// Writes a merged modpack to <paramref name="newModDir"/>. Like any new mod it is staged
    /// beside its final place and moved there whole, so a failure never leaves half a mod.
    /// </summary>
    public string PublishMerge(ModMergePlan plan, string newModDir, Action<string>? onLog = null)
    {
        void Log(string msg) { onLog?.Invoke(msg); _log.Information("[UMC] {0}", msg); }

        var finalDir = Path.GetFullPath(newModDir).TrimEnd('\\', '/');
        if (Directory.Exists(finalDir) || File.Exists(finalDir))
            throw new IOException($"The output path already exists: {finalDir}");
        var parent = Path.GetDirectoryName(finalDir) ?? throw new InvalidOperationException("The output path has no parent.");
        var stageDir = Path.Combine(parent, $".{Path.GetFileName(finalDir)}.umc-stage-{Guid.NewGuid():N}");
        try
        {
            ModMerger.Write(plan, stageDir, Log);
            ValidateModDefinition(stageDir);
            FolderMove.Move(stageDir, finalDir, Log);
            Log($"Merged mod published: {finalDir}");
            return finalDir;
        }
        catch
        {
            if (Directory.Exists(stageDir))
                try { WritableFiles.DeleteFolder(stageDir); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Sets the display name of a copied mod. A copy also needs its own stable identifier;
    /// two mods must not claim the same one.
    /// </summary>
    private void UpdateMetaJsonName(string modDir, string displayName, Action<string> log)
    {
        var mod = PenumbraMod.Load(modDir);
        mod.Meta["Name"] = displayName;
        mod.Meta["Identifier"] = Guid.NewGuid().ToString();
        mod.Save(modDir);
        log($"Set mod display name to: {displayName}");
    }

    private static ConversionTask RemapTask(ConversionTask original, string newBaseDir)
    {
        // The planners work with full paths, so both sides are compared in that form: a folder
        // typed as "E:/Mods/Hair" would otherwise match nothing, and every edit would land in the
        // source mod instead of the copy. A path outside the mod has no place in the copy at all.
        var oldBase = Path.GetFullPath(original.ModDirectory).TrimEnd('\\', '/');
        var newBase = Path.GetFullPath(newBaseDir).TrimEnd('\\', '/');

        string Remap(string p)
        {
            var full = Path.GetFullPath(p);
            if (string.Equals(full, oldBase, StringComparison.OrdinalIgnoreCase)) return newBase;
            if (full.StartsWith(oldBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return newBase + full[oldBase.Length..];
            throw new InvalidDataException($"{p} is outside the mod folder {oldBase}.");
        }

        var remapped = new ConversionTask
        {
            Kind          = original.Kind,
            OutputMode    = original.OutputMode,
            TargetCustomizationKind = original.TargetCustomizationKind,
            ModDirectory  = newBaseDir,
            Slot          = original.Slot,
            OldIdPadded   = original.OldIdPadded,
            NewIdPadded   = original.NewIdPadded,
            TargetSlot    = original.TargetSlot,
            SourceVariant = original.SourceVariant,
            TargetVariant = original.TargetVariant,
            SourceGenderRace = original.SourceGenderRace,
            TargetGenderRace = original.TargetGenderRace,
            SourceFingerprint = original.SourceFingerprint,
            PlanFingerprint = original.PlanFingerprint,
            IsPlanned     = true,
        };

        foreach (var asset in original.AllAssetFiles) remapped.AllAssetFiles.Add(Remap(asset));
        foreach (var generated in original.PlannedGeneratedFiles)
            remapped.PlannedGeneratedFiles.Add(generated with { FilePath = Remap(generated.FilePath) });
        foreach (var diagnostic in original.Diagnostics) remapped.Diagnostics.Add(diagnostic);

        foreach (var r in original.PlannedRenames)
            remapped.PlannedRenames.Add(new PlannedRename
            {
                OldPath  = Remap(r.OldPath),
                NewPath  = Remap(r.NewPath),
                KeepsOriginal = r.KeepsOriginal,
            });

        foreach (var jc in original.PlannedJsonChanges)
        {
            var rc = new PlannedJsonChange { FilePath = Remap(jc.FilePath) };
            foreach (var c in jc.Changes)
                rc.Changes.Add(new JsonFieldChange
                {
                    JsonPath   = c.JsonPath,
                    OldValue   = c.OldValue,
                    NewValue   = c.NewValue,
                    ChangeType = c.ChangeType,
                    Data       = c.Data,
                });
            remapped.PlannedJsonChanges.Add(rc);
        }

        foreach (var bp in original.PlannedBinaryPatches)
        {
            var rb = new PlannedBinaryPatch { FilePath = Remap(bp.FilePath) };
            foreach (var p in bp.Patches)
                rb.Patches.Add(new BinaryStringPatch
                {
                    OldString = p.OldString,
                    NewString = p.NewString,
                });
            remapped.PlannedBinaryPatches.Add(rb);
        }

        foreach (var mdl in original.PlannedMdlChanges)
        {
            var remappedMdl = new PlannedMdlChange
            {
                FilePath = Remap(mdl.FilePath),
                SourceGenderRace = mdl.SourceGenderRace,
                TargetGenderRace = mdl.TargetGenderRace,
                InputHash = mdl.InputHash,
                OutputHash = mdl.OutputHash,
                Version = mdl.Version,
                LodCount = mdl.LodCount,
                MeshCount = mdl.MeshCount,
                VertexCount = mdl.VertexCount,
                ShapeVertexCount = mdl.ShapeVertexCount,
                DeformationPlan = mdl.DeformationPlan,
                Neck = mdl.Neck,
            };
            remappedMdl.BoneResolutions.AddRange(mdl.BoneResolutions);
            foreach (var patch in mdl.PathReplacements)
                remappedMdl.PathReplacements.Add(new BinaryStringPatch
                {
                    OldString = patch.OldString,
                    NewString = patch.NewString,
                });
            remapped.PlannedMdlChanges.Add(remappedMdl);
        }

        return remapped;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Verification
    // ─────────────────────────────────────────────────────────────────────────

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
                foreach (var hit in VerifyAddedCustomization(entry.Task, modDirectory, []))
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
                if (task.OutputMode.KeepsSource()) return VerifyAddedCustomization(task, modDirectory, hits);
                var remapped = directory == null ? task : RemapTask(task, directory);
                return VerifyCustomizationConversion(remapped, hits);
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

    /// <summary>
    /// Whether a customization conversion moves the paths a value names away (see
    /// <see cref="CustomizationPaths.Moves"/>), or null when the task does not name its source
    /// and target.
    /// </summary>
    private static Func<string, bool>? MovedCustomizationPaths(ConversionTask task)
    {
        if (task.SourceGenderRace is not { } race || !ushort.TryParse(task.OldIdPadded, out var modelId) ||
            task.TargetGenderRace is not { } targetRace || !ushort.TryParse(task.NewIdPadded, out var targetId))
            return null;
        var source = new CustomizationPathEndpoint(task.Kind, race, modelId);
        var target = new CustomizationPathEndpoint(task.TargetCustomizationKind ?? task.Kind, targetRace, targetId);
        return value => CustomizationPaths.Moves(value, source, target);
    }

    /// <summary>The converted customization's own target, as its task names it.</summary>
    private static CustomizationPathEndpoint CustomizationTarget(ConversionTask task)
        => task.TargetGenderRace is { } race && ushort.TryParse(task.NewIdPadded, out var id)
            ? new CustomizationPathEndpoint(task.TargetCustomizationKind ?? task.Kind, race, id)
            : throw new InvalidDataException("The conversion does not name its target.");

    private static List<LeftoverHit> VerifyAddedCustomization(ConversionTask task, string modDirectory, List<LeftoverHit> hits)
    {
        foreach (var container in PenumbraMod.Load(modDirectory).Containers)
        foreach (var (key, local) in container.FileEntries())
        {
            if (!task.CustomizationOutputKeys.Contains(GamePath.Normalize(key))) continue;
            var file = PathSafety.ResolveRelative(modDirectory, GamePath.ToLocal(local));
            if (File.Exists(file)) continue;
            hits.Add(new LeftoverHit
            {
                FilePath = file,
                HitType = "missing",
                Detail = $"{container.Label}: {key} loads {local}, which does not exist.",
            });
        }
        return hits;
    }

    private static List<LeftoverHit> VerifyCustomizationConversion(
        ConversionTask task, List<LeftoverHit> hits)
    {
        if (MovedCustomizationPaths(task) is not { } moved) return hits;
        var flagged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A file another item loads stays as it is, whatever it is called; the converted one has a copy.
        var target = CustomizationTarget(task);
        var materials = CustomizationPaths.GetMaterialEndpoint(target);
        bool OfOthers(string key) => !Moved(key) && !CustomizationPaths.Owns(key, target) && !CustomizationPaths.Owns(key, materials);
        var mod = PenumbraMod.Load(task.ModDirectory);
        var uses = new ModFileUses(mod, task.ModDirectory);
        var kept = Directory.EnumerateFiles(task.ModDirectory, "*", SearchOption.AllDirectories)
            .Where(file => uses.Loading(file, OfOthers).Count > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsKept(string entry) => kept.Contains(entry) ||
                                     kept.Any(f => f.StartsWith(entry + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

        foreach (var entry in Directory.EnumerateFileSystemEntries(task.ModDirectory, "*", SearchOption.AllDirectories))
        {
            if (!Moved(entry) || IsKept(entry)) continue;
            flagged.Add(entry);
            hits.Add(new LeftoverHit
            {
                FilePath = entry,
                HitType = "filename",
                Detail = $"Path still contains the old customization root: {RelativePath(task.ModDirectory, entry)}",
            });
        }

        // Left out of what is read: the names of such files, and what swaps name, which is the game's own.
        foreach (var container in mod.Containers)
        {
            foreach (var (key, local) in container.FileEntries().ToList())
                if (uses.Loading(Path.Combine(task.ModDirectory, GamePath.ToLocal(local)), OfOthers).Count > 0)
                    container.Files![key] = string.Empty;
            foreach (var (key, _) in container.SwapEntries().ToList()) container.FileSwaps![key] = string.Empty;
        }
        foreach (var jsonFile in PenumbraMod.DefinitionFiles(task.ModDirectory).Where(File.Exists))
        {
            if (!Moved(mod.ToJson().ToJsonString()) || !flagged.Add(jsonFile)) continue;
            hits.Add(new LeftoverHit
            {
                FilePath = jsonFile,
                HitType = "json",
                Detail = $"JSON still contains the old customization root: {RelativePath(task.ModDirectory, jsonFile)}",
            });
        }

        var structuredExtensions = new HashSet<string>(
            [".mdl", ".mtrl", ".avfx", ".atex", ".sklb", ".pap", ".tmb"],
            StringComparer.OrdinalIgnoreCase);
        foreach (var binaryFile in Directory.EnumerateFiles(task.ModDirectory, "*", SearchOption.AllDirectories)
                     .Where(file => structuredExtensions.Contains(Path.GetExtension(file))))
        {
            if (kept.Contains(binaryFile) || !StructuredPathRewriter.Read(binaryFile, File.ReadAllBytes(binaryFile))
                    .Any(Moved) || !flagged.Add(binaryFile)) continue;
            hits.Add(new LeftoverHit
            {
                FilePath = binaryFile,
                HitType = "binary",
                Detail = $"Binary resource still contains the old customization root: {RelativePath(task.ModDirectory, binaryFile)}",
            });
        }

        return hits;

        bool Moved(string value) => moved(value);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Customization apply helpers
    // ─────────────────────────────────────────────────────────────────────────

    private void PruneEmptyCustomizationDirs(ConversionTask task, Action<string> log)
    {
        var moved = MovedCustomizationPaths(task) ?? (_ => false);
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rename in task.PlannedRenames.Where(r => !r.KeepsOriginal))
        {
            var directory = Path.GetDirectoryName(rename.OldPath);
            while (directory != null && moved(directory))
            {
                candidates.Add(directory);
                directory = Path.GetDirectoryName(directory);
            }
        }

        foreach (var directory in candidates.OrderByDescending(path => path.Length))
        {
            if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any()) continue;
            try
            {
                Directory.Delete(directory);
                log($"Removed empty dir: {RelativePath(task.ModDirectory, directory)}");
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[UMC] Could not remove empty customization dir {0}", directory);
            }
        }
    }

    private void ApplyRename(PlannedRename rename, Action<string> log)
    {
        if (!File.Exists(rename.OldPath))
            throw new FileNotFoundException("Planned rename source is missing.", rename.OldPath);
        if (File.Exists(rename.NewPath))
            throw new IOException($"Planned rename destination exists: {rename.NewPath}");
        var destDir = Path.GetDirectoryName(rename.NewPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);
        var sameDir = string.Equals(
            Path.GetDirectoryName(rename.OldPath),
            Path.GetDirectoryName(rename.NewPath),
            StringComparison.OrdinalIgnoreCase);
        if (rename.KeepsOriginal)
        {
            WritableFiles.Copy(rename.OldPath, rename.NewPath);
            log($"Copied:  {rename.OldPath} → {rename.NewPath}");
            return;
        }
        File.Move(rename.OldPath, rename.NewPath);
        log(sameDir
            ? $"Renamed: {Path.GetFileName(rename.OldPath)} → {Path.GetFileName(rename.NewPath)}"
            : $"Moved:   {rename.OldPath} → {rename.NewPath}");
    }

    private void ApplyJsonChange(PlannedJsonChange jc, Action<string> log)
    {
        if (jc.Changes.Count == 0) return;

        var node = ApplyJsonChanges(File.ReadAllText(jc.FilePath), jc.Changes, out var applied)
                   ?? throw new InvalidDataException($"JSON document is empty: {jc.FilePath}");
        if (applied != jc.Changes.Count)
            throw new InvalidDataException($"Only {applied} of {jc.Changes.Count} planned JSON changes applied in {jc.FilePath}.");
        var opts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(jc.FilePath, node.ToJsonString(opts), Encoding.UTF8);
        log($"Updated JSON: {Path.GetFileName(jc.FilePath)} ({applied} changes)");
    }

    /// <summary>
    /// The JSON document <paramref name="raw"/> with <paramref name="changes"/> made to it, or null
    /// when it is empty; <paramref name="applied"/> counts the changes that could be made. The
    /// preview of a customization plan makes them in memory to see what they add up to.
    /// </summary>
    /// <param name="onConvertedOption">Told where each converted item's own option went.</param>
    internal static JsonNode? ApplyJsonChanges(string raw, IReadOnlyList<JsonFieldChange> changes, out int applied,
        Action<JsonFieldChange, ConvertedOptionOutcome>? onConvertedOption = null)
    {
        applied = 0;
        var node = ParseJson(raw);
        if (node == null) return null;
        // Key renames and copies go last so value edits can still find their original key, and the
        // converted item's own option after everything, since it moves what the others added.
        foreach (var change in changes.OrderBy(c => c.ChangeType switch
                 {
                     "path_key" or "path_key_copy" or "path_key_remove" => 1,
                     ConvertedOptionChange => 2,
                     _ => 0,
                 }))
        {
            if (change.ChangeType != ConvertedOptionChange)
            {
                if (ApplyJsonChangeAtPath(node!, change)) applied++;
                continue;
            }
            if (ApplyConvertedOption(raw, ref node, change) is not { } outcome) continue;
            applied++;
            onConvertedOption?.Invoke(change, outcome);
        }
        return node;
    }

    private static JsonNode? ParseJson(string raw)
        => JsonNode.Parse(raw, new JsonNodeOptions { PropertyNameCaseInsensitive = false },
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

    /// <summary>The change that gives the converted item's new files an option of their own.</summary>
    internal const string ConvertedOptionChange = "converted_option";

    /// <summary>What <see cref="ConvertedOptionChange"/> needs: the option, and the files the conversion makes, mod-relative.</summary>
    internal sealed record ConvertedOptionData(string Name, string Description, string[] Files);

    /// <summary>
    /// Moves what the other changes added and made new into the converted item's own option. It
    /// is worked out again from the definition before (<paramref name="raw"/>) and after them, which
    /// the source's fingerprint holds to what the preview saw. Null when nothing moved.
    /// </summary>
    private static ConvertedOptionOutcome? ApplyConvertedOption(string raw, ref JsonNode? node, JsonFieldChange change)
    {
        if (node is not JsonObject json || change.Data == null ||
            JsonSerializer.Deserialize<ConvertedOptionData>(change.Data) is not { } data ||
            ParseJson(raw) is not JsonObject original) return null;
        var after = PenumbraMod.FromJson((JsonObject)json.DeepClone());
        var outcome = ConvertedOption.Move(PenumbraMod.FromJson(original), after,
            data.Files.ToHashSet(StringComparer.Ordinal), data.Name, data.Description);
        if (!outcome.Moved) return null;
        node = after.ToJson();
        return outcome;
    }

    private static bool ApplyJsonChangeAtPath(JsonNode root, JsonFieldChange change)
    {
        try
        {
            if (change.ChangeType == "manipulation_insert")
            {
                if (Container(root, change.JsonPath) is not { } target) return false;
                if (target["Manipulations"] is not JsonArray manipulations)
                    target["Manipulations"] = manipulations = new JsonArray();
                var manipulation = (JsonObject)JsonNode.Parse(change.NewValue)!;
                var identity = GearManipulations.Identity(manipulation);
                if (!manipulations.OfType<JsonObject>().Any(m => GearManipulations.Identity(m) == identity))
                    manipulations.Add(manipulation);
                return true;
            }

            if (change.ChangeType is "dependency_files" or "dependency_swaps")
            {
                // This insertion is scoped to the exact option containing the model, or to Default.
                if (Container(root, change.JsonPath) is not { } obj) return false;
                var dictionary = change.ChangeType == "dependency_swaps" ? "FileSwaps" : "Files";
                var files = obj[dictionary] as JsonObject;
                if (files == null) obj[dictionary] = files = new JsonObject();
                foreach (var (key, value) in JsonNode.Parse(change.NewValue)!.AsObject())
                {
                    if (files.ContainsKey(key)) return false;
                    files[key] = value?.DeepClone();
                }
                return true;
            }

            var path = change.JsonPath;
            if (!path.StartsWith("<root>")) return false;
            path = path[6..]; // strip "<root>"

            bool isKeyChange = path.EndsWith("[key]");
            if (isKeyChange) path = path[..^5];

            var segments = ParseJsonPath(path);
            if (segments.Count == 0) return false;

            // Navigate to the parent
            JsonNode? current = root;
            for (int i = 0; i < segments.Count - 1; i++)
            {
                var seg = segments[i];
                current = seg.Kind switch
                {
                    PathSegKind.Property => (current as JsonObject)?[seg.Name],
                    PathSegKind.Index    => (current as JsonArray)?[seg.Index],
                    PathSegKind.Key      => (current as JsonObject)?[seg.Name],
                    _ => null,
                };
                if (current == null) return false;
            }

            var last = segments[^1];

            if (isKeyChange)
            {
                // Navigate into the last property to find the dict
                var dictNode = (current as JsonObject)?[last.Name] as JsonObject;
                if (dictNode == null) return false;
                // Find the key that equals old value
                foreach (var kv in dictNode.ToList())
                {
                    if (string.Equals(kv.Key, change.OldValue, StringComparison.OrdinalIgnoreCase))
                    {
                        // Keys nothing loads once the conversion is done go.
                        if (change.ChangeType == "path_key_remove")
                        {
                            dictNode.Remove(kv.Key);
                            return true;
                        }
                        var val = dictNode[kv.Key];
                        // Keys under shared material roots are copied: other customizations still load them.
                        if (change.ChangeType == "path_key_copy")
                        {
                            dictNode[change.NewValue] = val?.DeepClone();
                            return true;
                        }
                        dictNode.Remove(kv.Key);
                        dictNode[change.NewValue] = val;
                        return true;
                    }
                }
                return false;
            }

            switch (last.Kind)
            {
                case PathSegKind.Property:
                {
                    var obj = current as JsonObject;
                    if (obj == null) return false;
                    var val = obj[last.Name];
                    if (val == null) return false;
                    if (change.ChangeType == "numeric_id")
                    {
                        var intVal = val.GetValue<int>();
                        if (intVal == int.Parse(change.OldValue))
                        {
                            obj[last.Name] = int.Parse(change.NewValue);
                            return true;
                        }
                    }
                    else if (change.ChangeType == "numeric_id_string")
                    {
                        // SetId/PrimaryId serialised as a quoted string — preserve that format.
                        var strVal = val.GetValue<string>();
                        if (int.TryParse(strVal, out var intVal) && intVal == int.Parse(change.OldValue))
                        {
                            obj[last.Name] = change.NewValue;
                            return true;
                        }
                    }
                    else
                    {
                        var strVal = val.GetValue<string>();
                        var replaced = ReplaceInString(strVal, change.OldValue, change.NewValue);
                        if (replaced != strVal) { obj[last.Name] = replaced; return true; }
                    }
                    return false;
                }
                case PathSegKind.Key:
                {
                    var obj = current as JsonObject;
                    if (obj == null) return false;
                    var val = obj[last.Name];
                    if (val == null) return false;
                    var strVal = val.GetValue<string>();
                    var replaced = ReplaceInString(strVal, change.OldValue, change.NewValue);
                    if (replaced != strVal) { obj[last.Name] = replaced; return true; }
                    return false;
                }
                default:
                    return false;
            }
        }
        catch { return false; }

        // The container a change adds to, created if needed (Penumbra 1.7 omits DefaultData when the
        // default option is empty).
        static JsonObject? Container(JsonNode root, string path)
        {
            JsonNode? container = root;
            foreach (var segment in ParseJsonPath(path[6..]))
            {
                if (segment.Kind == PathSegKind.Property && container is JsonObject parent)
                {
                    // Only a missing container is created; Groups is an array on the way to an option.
                    var child = parent[segment.Name];
                    if (child == null) parent[segment.Name] = child = new JsonObject();
                    container = child;
                }
                else container = segment.Kind == PathSegKind.Index ? (container as JsonArray)?[segment.Index] : null;
            }
            return container as JsonObject;
        }
    }

    /// <summary>Rewrites the resource paths inside a model or material, rebuilding its string table.</summary>
    private void ApplyBinaryPatch(PlannedBinaryPatch bp, Action<string> log)
    {
        if (bp.Patches.Count == 0) return;

        var bytes = File.ReadAllBytes(bp.FilePath);
        var replacements = bp.Patches.ToDictionary(p => p.OldString, p => p.NewString, StringComparer.Ordinal);
        var rewritten = StructuredPathRewriter.Rewrite(bp.FilePath, bytes, replacements);
        if (rewritten.AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException($"No planned structured paths were found in {bp.FilePath}.");
        File.WriteAllBytes(bp.FilePath, rewritten);
        log($"Rewrote structured binary paths: {Path.GetFileName(bp.FilePath)} ({bp.Patches.Count})");
    }

    private void ApplyMdlChange(PlannedMdlChange change, Action<string> log)
    {
        var input = File.ReadAllBytes(change.FilePath);
        var inputHash = MdlRaceConverter.Hash(input);
        if (!string.Equals(inputHash, change.InputHash, StringComparison.Ordinal))
            throw new InvalidOperationException($"MDL changed after preview: {change.FilePath}");
        var model = MdlFile.Read(input);
        var replacements = change.PathReplacements
            .ToDictionary(p => p.OldString, p => p.NewString, StringComparer.Ordinal);
        if (replacements.Count > 0) model.ReplacePaths(replacements);
        var deformationPlan = change.DeformationPlan
            ?? throw new InvalidOperationException("The previewed MDL deformation plan is missing.");
        var report = MdlRaceConverter.Convert(model, deformationPlan, change.Neck);
        var output = model.Write();
        var outputHash = MdlRaceConverter.Hash(output);
        if (!string.Equals(outputHash, change.OutputHash, StringComparison.Ordinal))
            throw new InvalidDataException($"MDL conversion output changed since preview: {change.FilePath}");
        _ = MdlFile.Read(output);
        File.WriteAllBytes(change.FilePath, output);
        log($"Deformed MDL geometry: {Path.GetFileName(change.FilePath)} " +
            $"({report.VertexCount} vertices, {report.ShapeVertexCount} shape vertices)");
    }

    /// <summary>Recursively copies <paramref name="sourceDir"/> to <paramref name="destDir"/>.</summary>
    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel      = Path.GetRelativePath(sourceDir, file);
            var destFile = Path.Combine(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            WritableFiles.Copy(file, destFile);
        }
    }

    private static string ReplaceInString(string input, string oldVal, string newVal)
        => Regex.Replace(input, Regex.Escape(oldVal), newVal, RegexOptions.IgnoreCase);

    private enum PathSegKind { Property, Index, Key }

    private record PathSeg(PathSegKind Kind, string Name, int Index);

    private static List<PathSeg> ParseJsonPath(string path)
    {
        var segs = new List<PathSeg>();
        int i    = 0;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                i++;
                int start = i;
                while (i < path.Length && path[i] != '.' && path[i] != '[') i++;
                if (i > start)
                    segs.Add(new PathSeg(PathSegKind.Property, path[start..i], 0));
            }
            else if (path[i] == '[')
            {
                i++;
                int start = i;
                while (i < path.Length && path[i] != ']') i++;
                var inner = path[start..i];
                i++; // skip ']'
                if (int.TryParse(inner, out int idx))
                    segs.Add(new PathSeg(PathSegKind.Index, string.Empty, idx));
                else
                    segs.Add(new PathSeg(PathSegKind.Key, inner, 0));
            }
            else i++;
        }
        return segs;
    }

    public static string RelativePath(string basePath, string fullPath)
    {
        try { return Path.GetRelativePath(basePath, fullPath).Replace('\\', '/'); }
        catch { return fullPath; }
    }

    // Asked for on every frame the new mod's name is shown; the framework copies the array each call.
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>
    /// Returns a version of <paramref name="name"/> safe for use as a directory name
    /// by replacing any characters forbidden in Windows file names with underscores.
    /// </summary>
    public static string SanitizeFolderName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(Array.IndexOf(InvalidNameChars, c) >= 0 ? '_' : c);
        return sb.ToString().Trim(' ', '.').TrimEnd();
    }
}
