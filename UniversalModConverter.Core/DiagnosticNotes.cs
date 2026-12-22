namespace UniversalModConverter.Core;

/// <summary>
/// Which of a plan's notes are worth interrupting the user for. The main window lists problems
/// and the notes that change what the result looks like, plays or leaves out, or that need the user to
/// do something; the rest is bookkeeping, listed with the technical details only.
/// </summary>
public static class DiagnosticNotes
{
    /// <summary>
    /// Codes that report the converter doing its job, or something with no effect on the result.
    /// A code that is not listed is shown, so a new note is never lost by accident.
    /// </summary>
    private static readonly HashSet<string> Routine = new(StringComparer.Ordinal)
    {
        // Entries of the mod that did nothing before the conversion either.
        "missing_local_file", "unsafe_local_path",

        // Gear and customization
        "cross_slot_geometry",         // said where the target is chosen
        "accessory_skin_left_out",     // the plan row's Parts button counts them
        "accessory_part_tags",
        "eqp_not_transferable", "metadata_not_transferable", "metadata_replaced",
        "additive_shared_path", "additive_default_dependency", "converted_option_kept",
        "material_from_other_clan", "face_skeleton_replaced", "race_skeleton_rebuilt",

        // Skin and face retextures
        "shared_paths", "material_texture_missing",

        // Animations
        "unpaired", "no_race_file", "borrowed_file", "followed_file", "shared_follower", "inherited_by",
        "multiple_animations", "no_face_timeline", "expression_note",
        "authored_race", "retarget_source", "retarget_detail",
        "swap_choice_group", "options_kept", "version_groups", "companion_switched",
    };

    public static bool IsRoutine(PlanDiagnostic diagnostic) => !diagnostic.IsBlocker && Routine.Contains(diagnostic.Code);

    /// <summary>What the main window lists: problems first, then the notes that matter, one group per code.</summary>
    public static List<IGrouping<(bool IsBlocker, string Code), PlanDiagnostic>> ForUser(IEnumerable<PlanDiagnostic> diagnostics)
        => diagnostics.Where(d => !IsRoutine(d))
            .GroupBy(d => (d.IsBlocker, d.Code))
            .OrderByDescending(g => g.Key.IsBlocker)
            .ToList();
}
