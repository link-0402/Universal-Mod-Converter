using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UniversalModConverter.Core;

namespace UniversalModConverter.Models;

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
    public string ChangeType{ get; set; } = string.Empty; // one of JsonChangeTypes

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

/// <summary>What a <see cref="JsonFieldChange"/> does at its JSON path, by its <see cref="JsonFieldChange.ChangeType"/>.</summary>
internal static class JsonChangeTypes
{
    /// <summary>Moves a redirect to another game path.</summary>
    public const string PathKey = "path_key";

    /// <summary>Adds a redirect at another game path, and leaves it at its own.</summary>
    public const string PathKeyCopy = "path_key_copy";

    public const string PathKeyRemove = "path_key_remove";

    /// <summary>Names another file for a redirect to load.</summary>
    public const string PathValue = "path_value";

    /// <summary>Replaces the old text wherever it stands in any other value.</summary>
    public const string PathString = "path_string";

    public const string NumericId = "numeric_id";

    /// <summary>An ID the mod writes as text, which it stays.</summary>
    public const string NumericIdString = "numeric_id_string";

    /// <summary>Adds redirects to files.</summary>
    public const string DependencyFiles = "dependency_files";

    /// <summary>Adds redirects to other game paths.</summary>
    public const string DependencySwaps = "dependency_swaps";

    public const string ManipulationInsert = "manipulation_insert";

    /// <summary>Gives the converted item's new files an option of their own.</summary>
    public const string ConvertedOption = "converted_option";
}
