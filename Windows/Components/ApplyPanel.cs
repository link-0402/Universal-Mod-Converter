using System.Linq;
using System.Numerics;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace UniversalModConverter.Windows.Components;

/// <summary>What the plan's preview found, and the button that converts.</summary>
internal sealed class ApplyPanel(ConverterSession session, Configuration config, ConfirmDialog confirm)
{
    private readonly PlanNotesView _notes = new(session);

    public void DrawActions()
    {
        _notes.Draw();
        ImGui.Spacing();

        var width      = 150f * Theme.Scale;
        var applyBlock = session.ApplyBlockReason;
        var mode       = session.EffectiveOutputMode;
        var applyLabel = mode switch
        {
            ConversionOutputMode.NewMod   => "Create a new mod",
            ConversionOutputMode.AddToMod => "Add to this mod",
            _                             => "Convert in place",
        };
        if (Widgets.Button($"{applyLabel}##Apply", applyBlock, new Vector2(width, 0), primary: applyBlock == null))
            RequestApply(mode);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        DrawReadiness();
    }

    private void RequestApply(ConversionOutputMode mode)
    {
        if (mode.IsNewMod() || !config.ConfirmInPlace)
        {
            session.Apply();
            return;
        }

        var (title, what, verb) = mode switch
        {
            ConversionOutputMode.AddToMod when session.UsesTextureOutput && session.TextureLayout == TextureFanOutLayout.NewGroups
                => ("Add new option groups to this mod?",
                    $"'{session.ModName}' will get new option groups for every ticked race. The mod as it is now is " +
                    "kept as a backup and can be restored with Revert.",
                    "Add"),
            ConversionOutputMode.AddToMod when session.UsesTextureOutput
                => ("Add the paths to this mod?",
                    $"'{session.ModName}' will get the paths for every ticked race or face, beside the source's. The " +
                    "mod as it is now is kept as a backup and can be restored with Revert.",
                    "Add"),
            ConversionOutputMode.AddToMod when session.AddsExpressionGroup
                => ("Add the expression to this mod?",
                    $"'{session.ModName}' gets the option group '{AnimationConversionPlanner.ExpressionGroupName}', which " +
                    "plays the animation with the expression; its \"-\" option plays it without. The mod as it is now " +
                    "is kept as a backup and can be restored with Revert.",
                    "Add"),
            ConversionOutputMode.AddToMod when session.OutputContents.HasFlag(PlanContents.Customization) &&
                                               session.OutputCustomizationName is { } kind
                => ($"Add the converted {kind} to this mod?",
                    $"'{session.ModName}' will be modified, but the original {kind} keeps working.{OwnOptionSentence} " +
                    "The mod as it is now is kept as a backup and can be restored with Revert.",
                    "Add"),
            ConversionOutputMode.AddToMod => ("Add the converted item to this mod?",
                $"'{session.ModName}' will be modified, but the original item keeps working.{OwnOptionSentence} The " +
                "mod as it is now is kept as a backup and can be restored with Revert.",
                "Add"),
            _ => ("Convert this mod in place?",
                $"'{session.ModName}' will be modified directly. The original is kept as a backup and can be " +
                "restored with Revert.",
                "Convert"),
        };
        confirm.Request(title, what, verb, session.Apply);
    }

    /// <summary>Where the new files go, for the confirmation; empty when they go beside the original's.</summary>
    private string OwnOptionSentence => session.AddToModOwnOption && session.OwnOptionApplies
        ? " Its new files go into an option of its own beside the original's."
        : string.Empty;

    private void DrawReadiness()
    {
        var task = session.Task;
        if (session.IsBusy)
        {
            Widgets.Busy(session.Runner);
            return;
        }

        if (session.ApplyBlockReason == null)
        {
            Widgets.Icon(FontAwesomeIcon.CheckCircle, Theme.Success);
            ImGui.SameLine();
            ImGui.TextColored(Theme.Success, "Ready to convert.");
            return;
        }

        if (session.PreviewBlockReason == null && session.PlanIsSettled && (task.HasBlockers || !task.IsPlanned))
        {
            Widgets.Icon(FontAwesomeIcon.TimesCircle, Theme.Danger);
            ImGui.SameLine();
            ImGui.TextColored(Theme.Danger, task.Diagnostics.Count(d => d.IsBlocker) > 1
                ? "The problems above stop this conversion."
                : "The problem above stops this conversion.");
            return;
        }

        var reason = session.PreviewBlockReason ?? session.ApplyBlockReason;
        var stale  = task.IsPlanned && !session.PlanIsCurrent && !task.IsApplied;
        Widgets.Icon(stale ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.InfoCircle, stale ? Theme.Warning : Theme.Muted);
        ImGui.SameLine();
        ImGui.TextColored(stale ? Theme.Warning : Theme.Muted, reason ?? string.Empty);
    }
}
