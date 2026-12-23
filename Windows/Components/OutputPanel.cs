using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>Output options: where the result goes and how it is added there.</summary>
internal sealed class OutputPanel(ConverterSession session)
{
    private string _newModName = string.Empty;

    public void DrawOutput()
    {
        Widgets.SectionTitle("Output", FontAwesomeIcon.FileExport);

        if (session.UsesTextureOutput)
        {
            DrawTextureOutput();
            return;
        }

        var mode = session.EffectiveOutputMode;
        // Each option's tooltip sits on the option itself, so it also says why a disabled one is off.
        if (ImGui.RadioButton("Create a new mod", mode.IsNewMod()))
            session.SetOutputMode(ConversionOutputMode.NewMod);
        Widgets.Tooltip("Safest: the result goes into a separate new mod, and this mod is never modified.");
        if (Widgets.RadioButtonInRow("Add to this mod", mode == ConversionOutputMode.AddToMod))
            session.SetOutputMode(ConversionOutputMode.AddToMod);
        Widgets.Tooltip("The original keeps working, and the converted result is added beside it in this mod. The mod " +
                        "as it is now is kept as a backup.");
        if (Widgets.RadioButtonInRow("Convert in place", mode == ConversionOutputMode.InPlace))
            session.SetOutputMode(ConversionOutputMode.InPlace);
        Widgets.Tooltip("The converted result replaces the original inside this mod. The mod as it is now is kept as a " +
                        "backup, so this can be reverted.");

        // Only the chosen mode's own option.
        if (mode.IsNewMod()) DrawNewModOnlyConverted();
        else if (session.OwnOptionApplies) DrawOwnOption();

        DrawDescription(mode);
        if (mode.IsNewMod()) DrawNewModName();
    }

    /// <summary>
    /// What the chosen mode does, in a sentence whose tooltip has the whole story, then anything
    /// that is left for the user to do afterwards.
    /// </summary>
    private void DrawDescription(ConversionOutputMode mode)
    {
        using (ImRaii.Group())
        {
            Widgets.Icon(FontAwesomeIcon.InfoCircle, Theme.Muted);
            ImGui.SameLine();
            Widgets.MutedWrapped(mode switch
            {
                ConversionOutputMode.AddToMod => "Adds the result beside the original in this mod. A backup is kept.",
                ConversionOutputMode.InPlace  => "Replaces the original in this mod. A backup is kept, so you can revert.",
                _ when session.NewModKeepsWholeMod
                                              => "A copy of this whole mod with the conversion made in it. This mod isn't changed.",
                _                             => "A separate mod with only what you convert. This mod isn't changed.",
            });
        }
        var contents = session.OutputContents;
        if (ImGui.IsItemHovered())
            Widgets.Tooltip(mode switch
            {
                ConversionOutputMode.AddToMod => OutputDescriptions.AddToMod(contents, session.OutputCustomizationName,
                    session.AddToModOwnOption && session.OwnOptionApplies, session.AddsExpressionGroup),
                ConversionOutputMode.InPlace  => OutputDescriptions.InPlace(contents, session.OutputCustomizationName),
                _ when session.NewModKeepsWholeMod
                                              => OutputDescriptions.WholeMod(contents, session.OutputCustomizationName),
                _                             => OutputDescriptions.NewMod(contents),
            }, session.PlanIsCurrent ? PlanSummaryView.GroupChanges(session.Task) : null);

        if ((contents & PlanContents.AnimationGroups) != 0)
            Widgets.ColoredWrapped(Theme.Info, "Afterwards, choose in Penumbra what each new option group plays: they all start on \"-\".");
        if (session.AddsExpressionGroup)
            Widgets.ColoredWrapped(Theme.Info, $"Afterwards, the option group '{AnimationConversionPlanner.ExpressionGroupName}' in " +
                                               "Penumbra switches the expression on.");
        if (mode.IsNewMod() && (session.NewModKeepsWholeMod || contents.HasFlag(PlanContents.AnimationExpression)))
            Widgets.ColoredWrapped(Theme.Info, "Afterwards, disable this mod or give the new one the higher priority: both change the same things.");
    }

    /// <summary>Whether a new mod leaves out what the plan does not convert, or copies the whole mod.</summary>
    private void DrawNewModOnlyConverted()
    {
        var only = session.NewModOnlyConverted;
        if (ImGui.Checkbox("Only what's converted", ref only)) session.SetNewModOnlyConverted(only);
        Widgets.Tooltip("Ticked, the new mod holds only what the plan converts, and everything else in this mod is " +
                        "left out. Unticked, it is a copy of this whole mod, everything else included, with the " +
                        "conversion made in it as converting in place would.");
    }

    /// <summary>Whether a conversion added to this mod puts its new files into an option of their own.</summary>
    private void DrawOwnOption()
    {
        var own = session.AddToModOwnOption;
        if (ImGui.Checkbox("New files in their own option", ref own)) session.SetAddToModOwnOption(own);
        Widgets.Tooltip("Ticked, what the conversion makes new (the converted model, copies it had to change, files " +
                        "it takes from the game) and the metadata it adds go into an option of their own beside the " +
                        "original's, switched on, so the converted item is switched on and off by itself. The option " +
                        "goes into the group whose option holds the original's model; a single-select group with only " +
                        "that option becomes multi-select, and Penumbra keeps each collection's choices in it. A model " +
                        $"in Default goes into a '{ConvertedOption.GroupName}' group instead. The target's paths to files " +
                        "the mod already has are still added beside the original's. Unticked, everything is added " +
                        "beside the original's, in the same options.");
    }

    /// <summary>The new mod's name; hovering it says where its folder goes.</summary>
    private void DrawNewModName()
    {
        if (_newModName != session.NewModName) _newModName = session.NewModName;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Name");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X);
        if (ImGui.InputTextWithHint("##NewModName", "Name of the new mod", ref _newModName, 256))
            session.SetNewModName(_newModName);
        Widgets.Tooltip(session.NewModPath is { } path ? $"How the new mod appears in Penumbra. Its folder:\n{path}" : null);
        ImGui.SameLine();
        if (Widgets.IconButton("##ResetName", FontAwesomeIcon.Undo, "Use the suggested name"))
            session.ResetNewModName();
    }

    /// <summary>
    /// A fan-out keeps the source as it is and only adds paths, so the question is mostly how the
    /// added paths are switched on; whether they go into this mod or a copy of it comes on top.
    /// </summary>
    private void DrawTextureOutput()
    {
        var asNewMod = session.TextureAsNewMod;
        if (ImGui.Checkbox("Create as a new mod", ref asNewMod)) session.SetTextureAsNewMod(asNewMod);
        Widgets.Tooltip("Write the result to a copy of this mod, with the paths added, and leave this mod " +
                        "untouched.");

        var layout = session.TextureLayout;
        if (ImGui.RadioButton("Add paths on existing options", layout == TextureFanOutLayout.AddPathsToOptions))
            session.SetTextureLayout(TextureFanOutLayout.AddPathsToOptions);
        Widgets.Tooltip("Each ticked race or face gets the source's paths right beside them, in Default or " +
                        "whichever options already hold them, so the mod's existing toggles govern them too.");

        if (Widgets.RadioButtonInRow("Create new groups for new paths", layout == TextureFanOutLayout.NewGroups))
            session.SetTextureLayout(TextureFanOutLayout.NewGroups);
        Widgets.Tooltip("Each ticked race gets option groups of its own: a toggle per face or skin for what " +
                        "Default holds, and a copy of every group whose options hold the source's paths, so " +
                        "each race can be switched on, or pick its variant, separately.");

        Widgets.MutedWrapped(asNewMod
            ? "A copy of this whole mod with the paths added. This mod isn't changed."
            : "The source keeps working as it is. A backup is kept, so you can revert.");

        if (asNewMod) DrawNewModName();
    }
}
