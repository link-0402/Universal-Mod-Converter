namespace UniversalModConverter.Windows.Ui;

/// <summary>
/// Human titles for the plan's diagnostic codes. The codes are how the converter talks to
/// itself; a plan full of <c>inherited_by</c> and <c>no_race_file</c> asks the
/// reader to know the source. The raw code stays reachable — right-clicking a note copies it, and
/// the Details tab lists it — because it is what to search for in a bug report.
/// </summary>
internal static class DiagnosticText
{
    private static readonly Dictionary<string, string> Titles = new()
    {
        // Animations: swapping
        ["unpaired"]               = "Nothing to convert to",
        ["destination_replaced"]   = "Replaces the mod's own file",
        ["multiple_animations"]    = "Several animations in one file",
        ["swap_failed"]            = "Swap not possible",
        ["invalid_destination"]    = "Invalid destination",
        ["no_destination"]         = "No destination chosen",
        ["target_conflict"]        = "Two files want the same path",
        ["invalid_pap"]            = "Animation file unreadable",
        ["missing_local_file"]     = "File missing from the mod",
        ["file_swap"]              = "File swap not converted",
        ["versions_left_out"]      = "Other versions left out",
        ["version_skipped"]        = "A version is left out",
        ["version_copies"]         = "Many copies",
        ["shared_destination"]     = "Two emotes share a file",
        ["follower_skipped"]       = "Some races keep the game's animation",
        ["facial_swap_only"]       = "Faces can only be swapped",
        ["no_game_face"]           = "No game face there",
        ["no_face_timeline"]       = "Face plays at the game's pace",
        ["timeline_swap_failed"]   = "Timeline could not be swapped",
        ["nothing_written"]        = "Nothing would be written",
        ["no_race_file"]           = "No file of its own for a race",

        // Animations: option groups
        ["several_sources"]        = "Choose which version",
        ["swap_choice_group"]      = "One emote choice",
        ["no_versions"]            = "No versions to choose from",
        ["version_groups"]         = "Groups for the versions",
        ["options_kept"]           = "Option already there",
        ["companion_switched"]     = "Another option's file wins",

        // Animations: retargeting
        ["authored_race"]          = "Built for another race",
        ["retarget_source"]        = "Made for another skeleton",
        ["inherited_by"]           = "Shared with other races",
        ["borrowed_file"]          = "Plays another race's file",
        ["followed_file"]          = "Keeps playing the mod's file",
        ["shared_follower"]        = "Races get one version only",
        ["moved_request"]          = "Plays a file from another folder",
        ["load_table_unreadable"]  = "Load table unreadable",
        ["retarget_note"]          = "Retargeting note",
        ["retarget_detail"]        = "Retargeting details",
        ["retarget_failed"]        = "Retargeting failed",
        ["retarget_unavailable"]   = "Retargeting unavailable",
        ["no_target_race"]         = "No target race chosen",
        ["skeleton_warning"]       = "Skeleton warning",

        // Gear and customization
        ["empty_plan"]             = "Nothing to convert",
        ["identical_roots"]        = "Source and target are the same",
        ["cross_slot_geometry"]    = "Different slot shape",
        ["planning_failed"]        = "Planning failed",
        ["rewrite_failed"]         = "File could not be rewritten",
        ["missing_material"]       = "Material missing",
        ["missing_material_dependency"] = "Material dependency missing",
        ["material_from_other_clan"] = "Material taken from the other clan",
        ["neck_not_fitted"]        = "Neck not fitted to the body",
        ["material_animation"]     = "Material animation",
        ["unreadable_resource"]    = "File unreadable",
        ["malformed_mdl"]          = "Model file malformed",
        ["unsupported_mdl_version"] = "Unsupported model version",
        ["source_imc_missing"]     = "Source IMC missing",
        ["target_imc_missing"]     = "Target IMC missing",
        ["metadata_replaced"]      = "Metadata replaced",
        ["metadata_not_transferable"] = "Metadata cannot transfer",
        ["eqp_not_transferable"]   = "Equipment parameters cannot transfer",
        ["est_not_transferable"]   = "Extra skeleton cannot transfer",
        ["est_invalid"]            = "Extra skeleton entry invalid",
        ["est_unavailable"]        = "Extra skeleton data unavailable",
        ["extra_skeleton_missing"] = "Extra skeleton missing",
        ["race_skeleton_copied"]   = "Extra skeleton copied from the source race",
        ["race_skeleton_rebuilt"]  = "Extra skeleton rebuilt for the target race",
        ["hair_physics_copied"]    = "Hair physics copied from the source race",
        ["face_skeleton_replaced"] = "Face skeleton swapped for the target's",
        ["tail_bones_on_ear"]      = "Tail bones on an ear",
        ["hair_skeleton_mismatch"] = "Hair physics bones not on the target",
        ["material_not_loaded"]    = "Hair material will not load",
        ["pbd_missing"]            = "Race data missing",
        ["pbd_invalid"]            = "Race data invalid",
        ["accessory_skin_material"] = "Body materials on an accessory",
        ["accessory_skin_left_out"] = "Body parts left out",
        ["race_bones_unresolved"]  = "Some parts keep their shape",
        ["race_mesh_unskinned"]    = "Some parts keep their shape",
        ["race_conversion"]        = "Cannot convert between these races",
        ["race_model_missing"]     = "No model for the source race",
        ["converted_option_refused"] = "No option of its own",
        ["converted_option_kept"]  = "Some files stay beside the original",
        ["unused_material_kept"]   = "Unused material kept",
        ["accessory_part_tags"]    = "Part toggles on an accessory",
        ["part_tags_not_merged"]   = "Part tags not renamed",
        ["left_ring_shared_material"] = "Left ring shares the right ring's material",

        // Models the race conversion cannot reshape
        ["empty_mdl"]                   = "Model without vertices",
        ["malformed_bone_table"]        = "Model file malformed",
        ["malformed_bone_index"]        = "Model file malformed",
        ["malformed_shape_data"]        = "Model file malformed",
        ["missing_vertex_channel"]      = "Model lacks vertex data",
        ["ambiguous_vertex_channel"]    = "Model has doubled vertex data",
        ["ambiguous_face_data"]         = "Face data unclear",
        ["unweighted_vertex"]           = "Vertices without weights",
        ["unsupported_blend_encoding"]  = "Unsupported weight format",
        ["unsupported_vertex_encoding"] = "Unsupported vertex format",
        ["unsupported_edge_geometry"]   = "Unsupported edge geometry",

        // Skin and face retextures
        ["not_fan_out"]            = "No longer a retexture",
        ["invalid_target"]         = "Invalid target",
        ["no_targets"]             = "Nothing ticked",
        ["path_exists"]            = "Already in the mod",
        ["uncopyable_group"]       = "Group cannot be copied",
        ["too_many_options"]       = "Too many options",
        ["material_missing"]       = "Material file missing",
        ["material_texture_missing"] = "Texture not found for a target",
        ["material_unreadable"]    = "Material unreadable",
        ["shared_paths"]           = "Shares files with another target",

        // Adding to a mod
        ["additive_shared_path"]         = "Shared with the original",
        ["additive_default_dependency"]  = "Game files added to default",
        ["additive_imc_group_duplicated"] = "IMC group copied",
        ["imc_group_order"]        = "IMC group order changed",

        // Converting several things at once
        ["queue_conflict"]               = "Overlaps another conversion",
        ["queue_unsupported_kind"]       = "Cannot be converted together",
        ["customization_run_mode"]       = "Only together when added to this mod",
        ["source_unreadable"]            = "A source file cannot be read",
        ["malformed_mtrl"]               = "Material cannot be read",

        // Expressions
        ["no_expression"]                = "No expression chosen",
        ["expression_missing"]           = "Expression not found",
        ["expression_failed"]            = "Expression could not be attached",
        ["expression_note"]              = "Expression",
        ["expression_from_mod"]          = "Face from another mod",
        ["expression_race_missing"]      = "No face for a race",

        // Output safety
        ["destination_collision"]  = "Two files want the same path",
        ["unsafe_path"]            = "Unsafe game path",
        ["unsafe_local_path"]      = "Unsafe file path",
        ["linked_mod_folder"]      = "Mod folder is a link",
    };

    /// <summary>The title to show for a code, falling back to its own words.</summary>
    public static string Title(string code)
        => Titles.TryGetValue(code, out var title) ? title
            : code.Length == 0 ? code
            : char.ToUpperInvariant(code[0]) + code[1..].Replace('_', ' ');
}
