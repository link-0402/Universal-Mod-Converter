using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UniversalModConverter.Core;

namespace UniversalModConverter.Models;

/// <summary>Represents a single planned item conversion and all the changes it entails.</summary>
public class ConversionTask
{
    public AssetKind Kind { get; set; } = AssetKind.Gear;

    /// <summary>Whether the plan creates a new mod or edits the source mod in place.</summary>
    public ConversionOutputMode OutputMode { get; set; } = ConversionOutputMode.NewMod;

    /// <summary>
    /// A new mod only: it is a copy of the whole mod, converted the way converting in place
    /// would, instead of holding only what the plan converts. Texture fan-outs always copy the
    /// whole mod.
    /// </summary>
    public bool KeepsWholeMod { get; set; }

    /// <summary>
    /// The mode the planners plan with: <see cref="OutputMode"/>, except that a new mod keeping
    /// the whole mod is planned like converting in place, and only written elsewhere.
    /// </summary>
    public ConversionOutputMode PlanMode => KeepsWholeMod && OutputMode.IsNewMod() ? ConversionOutputMode.InPlace : OutputMode;

    /// <summary>
    /// The option the converted item's new files get when it is added to the mod with an option of
    /// its own: what it is named and says. Set with the conversion, whatever the output mode.
    /// </summary>
    public ConvertedOptionRequest? ConvertedOption { get; set; }

    /// <summary>Added to the mod, the new files go into <see cref="ConvertedOption"/> instead of beside the original's.</summary>
    public bool UsesConvertedOption { get; set; }

    /// <summary>Where the planned conversions put the converted items' own options; empty when none got one.</summary>
    public List<ConvertedOptionPlacement> ConvertedPlacements { get; } = new();

    /// <summary>The option the planners put the new files into, or null when they go beside the original's.</summary>
    public ConvertedOptionRequest? OwnOption => UsesConvertedOption && PlanMode.KeepsSource() ? ConvertedOption : null;

    /// <summary>The complete gear conversion plan; null for customization conversions.</summary>
    public GearConversionPlan? GearPlan { get; set; }

    /// <summary>Animations only: what to do, set before planning.</summary>
    public AnimationConversionRequest? AnimationRequest { get; set; }

    /// <summary>Animations only: the complete plan.</summary>
    public AnimationConversionPlan? AnimationPlan { get; set; }

    /// <summary>Texture fan-outs only: what to add, set before planning.</summary>
    public TextureFanOutRequest? TextureRequest { get; set; }

    /// <summary>Texture fan-outs only: the complete plan.</summary>
    public TextureFanOutPlan? TexturePlan { get; set; }

    /// <summary>
    /// The plan written as file operations: the run's, or the one conversion's. Null for hair,
    /// face, tail and ear conversions, which patch the mod's files instead.
    /// </summary>
    public IModFilePlan? FilePlan => (IModFilePlan?)MergedPlan ?? GearPlan ?? AnimationPlan ?? (IModFilePlan?)TexturePlan;

    /// <summary>Lets go of what the plan wrote once it is written; see <see cref="IModFilePlan.ReleaseContents"/>.</summary>
    public void ReleaseContents()
    {
        FilePlan?.ReleaseContents();
        for (var i = 0; i < PlannedGeneratedFiles.Count; i++)
            PlannedGeneratedFiles[i] = PlannedGeneratedFiles[i] with { Data = [] };
        // A customization run holds what it writes in its conversions' own tasks.
        foreach (var entry in Entries) entry.Task.ReleaseContents();
    }

    /// <summary>Target customization kind; null means the same kind as <see cref="Kind"/>.</summary>
    public AssetKind? TargetCustomizationKind { get; set; }

    public ushort? SourceGenderRace { get; set; }

    public ushort? TargetGenderRace { get; set; }

    public string SourceFingerprint { get; set; } = string.Empty;

    public string PlanFingerprint { get; set; } = string.Empty;

    public List<PlanDiagnostic> Diagnostics { get; } = new();

    public ConversionResultStatus ResultStatus { get; set; } = ConversionResultStatus.NotStarted;

    public string? PublishedPath { get; set; }

    public string? RecoveryPath { get; set; }

    public string? JournalPath { get; set; }

    public bool HasBlockers => Diagnostics.Exists(d => d.IsBlocker);

    /// <summary>Absolute path to the root of the Penumbra mod folder.</summary>
    public string ModDirectory { get; set; } = string.Empty;

    /// <summary>The slot being converted.</summary>
    public EquipSlot Slot { get; set; } = EquipSlot.Body;

    /// <summary>Zero-padded source item ID string (e.g. "0164").</summary>
    public string OldIdPadded { get; set; } = string.Empty;

    /// <summary>Zero-padded target item ID string (e.g. "0200").</summary>
    public string NewIdPadded { get; set; } = string.Empty;

    /// <summary>
    /// For accessory cross-slot conversion: the output slot.
    /// When null (default), the output slot is identical to <see cref="Slot"/>.
    /// </summary>
    public EquipSlot? TargetSlot { get; set; } = null;

    /// <summary>
    /// Material variant index for the target item (1-based, matching the game's v000N
    /// material folder convention).  Used when creating a new mod to normalise all
    /// material-variant path components to this value and to inject IMC manipulations
    /// that redirect every game variant of the new item to this material variant.
    /// </summary>
    public int TargetVariant { get; set; } = 1;

    /// <summary>
    /// Material variant of the source item being converted (e.g. 4 for "9069-4").
    /// Used when multiple source material variants normalise to the same destination
    /// path so that the version matching the user-selected variant is preferred.
    /// 0 means unspecified (fall back to highest variant number).
    /// </summary>
    public int SourceVariant { get; set; } = 0;

    // ── Planned changes ───────────────────────────────────────────────────────

    public List<PlannedRename>      PlannedRenames      { get; } = new();
    public List<PlannedJsonChange>  PlannedJsonChanges  { get; } = new();
    public List<PlannedBinaryPatch> PlannedBinaryPatches{ get; } = new();
    public List<PlannedMdlChange>   PlannedMdlChanges   { get; } = new();
    public List<PlannedGeneratedFile> PlannedGeneratedFiles { get; } = new();

    /// <summary>
    /// Hair, face, tail and ear conversions: every game path the converted customization is
    /// loaded from once written, so a new mod holding only it knows what to keep.
    /// </summary>
    public HashSet<string> CustomizationOutputKeys { get; } = new(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Hair, face, tail and ear conversions: the files the mod named without having them before the
    /// conversion (normalized, relative to the mod), which are not the conversion's to report.
    /// </summary>
    public HashSet<string> MissingLocalFiles { get; } = new(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// All physical asset files discovered in the item's asset chain during planning
    /// (models, materials, textures – including files whose paths don't change).
    /// Populated by <see cref="ModConverterService.PlanConversion"/> and used when
    /// creating a new mod from just this item's assets.
    /// </summary>
    public List<string> AllAssetFiles { get; } = new();

    /// <summary>Gear and customizations: the target models the output will ship, with their mesh groups.</summary>
    public List<GearOutputModel> OutputModels { get; } = new();

    /// <summary>
    /// Mesh groups the user removed, by output-model local path. Chosen after the
    /// preview and applied to the staged output, so changing it does not invalidate the plan.
    /// </summary>
    public Dictionary<string, MeshRemoval> MeshRemovals { get; } = new(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Output models whose body-material groups were already switched off by default, so that a
    /// group the user ticked back on stays on when the plan is previewed again.
    /// </summary>
    public HashSet<string> MeshDefaultsApplied { get; } = new(System.StringComparer.OrdinalIgnoreCase);

    // ── Runs of several conversions ──────────────────────────────────────────

    /// <summary>
    /// The conversions of this run. Empty for a single conversion, which keeps using the
    /// scalar inputs above.
    /// </summary>
    public List<QueuedConversion> Entries { get; } = new();

    /// <summary>
    /// The plan the whole run produced; set only when <see cref="Entries"/> is used. A run of
    /// hair, face, tail, ear and skin conversions has none: each conversion's task holds its plan.
    /// </summary>
    public MergedModPlan? MergedPlan { get; set; }

    public bool IsQueue => Entries.Count > 0;

    /// <summary>
    /// Every gear conversion the plan holds, with the description the run gives it: the one
    /// conversion (with an empty description), or each accepted conversion of a run.
    /// </summary>
    public IEnumerable<(string Description, GearConversionPlan Plan)> GearConversions()
    {
        if (GearPlan is { } plan) yield return (string.Empty, plan);
        foreach (var entry in Entries)
            if (!entry.Rejected && entry.Plan is GearConversionPlan gear) yield return (entry.Description, gear);
    }

    /// <summary>
    /// A fresh task with the same inputs and nothing planned. A plan entry keeps its task as
    /// the record of what was chosen; each preview plans a copy, so the view never mistakes a
    /// re-planned task for the one it already drew.
    /// </summary>
    public ConversionTask CloneInputs()
    {
        var copy = new ConversionTask
        {
            Kind                    = Kind,
            OutputMode              = OutputMode,
            KeepsWholeMod           = KeepsWholeMod,
            ConvertedOption         = ConvertedOption,
            UsesConvertedOption     = UsesConvertedOption,
            AnimationRequest        = AnimationRequest,
            TextureRequest          = TextureRequest,
            TargetCustomizationKind = TargetCustomizationKind,
            SourceGenderRace        = SourceGenderRace,
            TargetGenderRace        = TargetGenderRace,
            ModDirectory            = ModDirectory,
            Slot                    = Slot,
            OldIdPadded             = OldIdPadded,
            NewIdPadded             = NewIdPadded,
            TargetSlot              = TargetSlot,
            TargetVariant           = TargetVariant,
            SourceVariant           = SourceVariant,
        };
        return copy;
    }

    /// <summary>
    /// This plan for the copy of its mod in <paramref name="directory"/>: the same edits, made to the copy's files. Holds what
    /// writing needs; what the result must load (<see cref="CustomizationOutputKeys"/>) is asked of the original.
    /// </summary>
    public ConversionTask InFolder(string directory)
    {
        // The planners work with full paths, so both sides are compared in that form: a folder
        // typed as "E:/Mods/Hair" would otherwise match nothing, and every edit would land in the
        // source mod instead of the copy. A path outside the mod has no place in the copy at all.
        var oldBase = PathSafety.FullPath(ModDirectory);
        var newBase = PathSafety.FullPath(directory);

        string Remap(string path)
        {
            var full = Path.GetFullPath(path);
            if (string.Equals(full, oldBase, StringComparison.OrdinalIgnoreCase)) return newBase;
            if (full.StartsWith(oldBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return newBase + full[oldBase.Length..];
            throw new InvalidDataException($"{path} is outside the mod folder {oldBase}.");
        }

        var copy = new ConversionTask
        {
            Kind                    = Kind,
            OutputMode              = OutputMode,
            TargetCustomizationKind = TargetCustomizationKind,
            ModDirectory            = directory,
            Slot                    = Slot,
            OldIdPadded             = OldIdPadded,
            NewIdPadded             = NewIdPadded,
            TargetSlot              = TargetSlot,
            SourceVariant           = SourceVariant,
            TargetVariant           = TargetVariant,
            SourceGenderRace        = SourceGenderRace,
            TargetGenderRace        = TargetGenderRace,
            SourceFingerprint       = SourceFingerprint,
            PlanFingerprint         = PlanFingerprint,
            IsPlanned               = true,
        };
        copy.Diagnostics.AddRange(Diagnostics);
        // The edits inside a file are the same objects in both: nothing changes them once they are planned.
        copy.AllAssetFiles.AddRange(AllAssetFiles.Select(Remap));
        copy.PlannedGeneratedFiles.AddRange(PlannedGeneratedFiles.Select(g => g with { FilePath = Remap(g.FilePath) }));
        copy.PlannedRenames.AddRange(PlannedRenames.Select(r => r with { OldPath = Remap(r.OldPath), NewPath = Remap(r.NewPath) }));
        copy.PlannedJsonChanges.AddRange(PlannedJsonChanges.Select(j => j with { FilePath = Remap(j.FilePath) }));
        copy.PlannedBinaryPatches.AddRange(PlannedBinaryPatches.Select(b => b with { FilePath = Remap(b.FilePath) }));
        copy.PlannedMdlChanges.AddRange(PlannedMdlChanges.Select(m => m with { FilePath = Remap(m.FilePath) }));
        return copy;
    }

    // ── State ────────────────────────────────────────────────────────────────

    public bool IsPlanned    { get; set; } = false;
    public bool IsApplied    { get; set; } = false;
    public string? ErrorMessage { get; set; }
}

/// <summary>A single file rename, or a copy when the original has to stay.</summary>
public sealed record PlannedRename
{
    public string OldPath   { get; set; } = string.Empty;
    public string NewPath   { get; set; } = string.Empty;

    /// <summary>
    /// Copies instead of moving: adding to the mod leaves the source's file as it is, and the
    /// copy is the one the plan's patches and model rewrites change.
    /// </summary>
    public bool KeepsOriginal { get; set; }
}

/// <summary>A collection of field-level changes inside a single JSON file.</summary>
public sealed record PlannedJsonChange
{
    public string FilePath   { get; set; } = string.Empty;
    public List<JsonFieldChange> Changes { get; } = new();
}

/// <summary>One field replacement within a JSON file.</summary>
public class JsonFieldChange
{
    public string JsonPath  { get; set; } = string.Empty;
    public string OldValue  { get; set; } = string.Empty;
    public string NewValue  { get; set; } = string.Empty;
    public string ChangeType{ get; set; } = string.Empty; // "path_key", "path_value", "numeric_id"

    /// <summary>What applying the change needs beyond the values the preview shows, as JSON; null for most.</summary>
    public string? Data { get; set; }
}

/// <summary>A binary resource with planned path replacements; MDL/MTRL string tables are rebuilt.</summary>
public sealed record PlannedBinaryPatch
{
    public string FilePath   { get; set; } = string.Empty;
    public List<BinaryStringPatch> Patches { get; } = new();
}

/// <summary>A game dependency captured during preview for deterministic publication.</summary>
public sealed record PlannedGeneratedFile(string FilePath, string GamePath,
    System.Collections.Immutable.ImmutableArray<byte> Data);

/// <summary>A required, deterministic v6 MDL geometry rewrite.</summary>
public sealed record PlannedMdlChange
{
    public string FilePath { get; set; } = string.Empty;
    public ushort SourceGenderRace { get; set; }
    public ushort TargetGenderRace { get; set; }
    public string InputHash { get; set; } = string.Empty;
    public string OutputHash { get; set; } = string.Empty;
    public int Version { get; set; } = 6;
    public int LodCount { get; set; }
    public int MeshCount { get; set; }
    public int VertexCount { get; set; }
    public int ShapeVertexCount { get; set; }
    public RacialDeformationPlan? DeformationPlan { get; set; }
    /// <summary>The neck seams a face is fitted between, or null for a model that is only deformed.</summary>
    public NeckFit? Neck { get; set; }
    public List<BoneResolution> BoneResolutions { get; } = new();
    public List<BinaryStringPatch> PathReplacements { get; } = new();
}

/// <summary>One ASCII string replacement within a binary file.</summary>
public class BinaryStringPatch
{
    public string OldString { get; set; } = string.Empty;
    public string NewString { get; set; } = string.Empty;
}

/// <summary>A remaining reference to the old item found after conversion.</summary>
public class LeftoverHit
{
    /// <summary>File or directory path where the leftover was found.</summary>
    public string FilePath  { get; set; } = string.Empty;

    /// <summary>"filename", "json", or "binary".</summary>
    public string HitType   { get; set; } = string.Empty;

    /// <summary>Human-readable description of what was found.</summary>
    public string Detail    { get; set; } = string.Empty;
}
