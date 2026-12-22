using System.IO;
using System.Numerics;
using UniversalModConverter.Core;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>
/// The outcome of the last conversion or revert, and asking before a revert. Shared by the main and the
/// History window; each passes the <paramref name="confirm"/> dialog it draws itself.
/// </summary>
internal sealed class ResultView(ConverterSession session, ConfirmDialog confirm)
{
    public void Draw()
    {
        if (session.Result is not { } result) return;

        var color = Theme.For(result.Kind);
        ImGui.Spacing();
        using var table = ImRaii.Table("##Result", 1, ImGuiTableFlags.BordersOuter | ImGuiTableFlags.PadOuterX);
        if (!table.Success) return;
        ImGui.TableNextRow();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(color.WithAlpha(0.12f)));
        ImGui.TableNextColumn();
        ImGui.Dummy(new Vector2(0, 2f * Theme.Scale));

        Widgets.Icon(result.Kind switch
        {
            BannerKind.Success => FontAwesomeIcon.CheckCircle,
            BannerKind.Warning => FontAwesomeIcon.ExclamationTriangle,
            BannerKind.Error   => FontAwesomeIcon.TimesCircle,
            _                  => FontAwesomeIcon.InfoCircle,
        }, color);
        ImGui.SameLine();
        ImGui.TextColored(color, result.Title);
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight());
        if (Widgets.IconButton("##DismissResult", FontAwesomeIcon.Times, "Dismiss"))
            session.Result = null;

        ImGui.TextWrapped(result.Message);

        if (result.Path is { } path && session.PathExists(path))
        {
            if (Widgets.IconTextButton(FontAwesomeIcon.FolderOpen, "Open folder"))
                ConverterSession.OpenFolder(path);
            ImGui.SameLine();
        }

        // The log is only shown with the technical details, so what went wrong can be copied from here.
        if (result.Kind is BannerKind.Error or BannerKind.Warning)
        {
            if (Widgets.IconTextButton(FontAwesomeIcon.Clipboard, "Copy log", null, "Copy what was logged, to paste into a bug report."))
                ImGui.SetClipboardText(session.Log.Format(session.Log.LastOperation()));
            ImGui.SameLine();
        }

        if (result.RetryActivationFolder != null)
        {
            var reason = session.PenumbraAvailable ? null : "Penumbra is not available.";
            if (Widgets.IconTextButton(FontAwesomeIcon.Redo, "Load in Penumbra", reason))
                session.RetryActivation();
            ImGui.SameLine();
        }

        if (result.RecordId is { } recordId && session.History.Find(recordId) is { } record)
        {
            var reason = session.DisplayedRevertBlockReason(record);
            if (reason == null || !record.IsReverted)
                if (Widgets.IconTextButton(FontAwesomeIcon.Undo, "Revert", reason, RevertTooltip(record)))
                    RequestRevert(record);
        }

        ImGui.NewLine();
    }

    public static string RevertTooltip(ConversionRecord record)
        => record.Mode == ConversionOutputMode.NewMod
            ? "Remove the new mod. It is moved to the backup folder, not deleted."
            : "Restore the mod as it was before this conversion. The converted version is moved to the backup folder.";

    public void RequestRevert(ConversionRecord record)
    {
        var what = record.Mode == ConversionOutputMode.NewMod
            ? $"The new mod '{Path.GetFileName(record.PublishedPath)}' will be removed from Penumbra. " +
              "Its folder is moved into the backup folder, not deleted."
            : $"'{record.SourceModName}' will be restored to how it was before this conversion. " +
              "Any changes made to it since then are lost; the converted version is moved into the backup folder.";
        confirm.Request($"Revert: {record.Description}?", what, "Revert", () => session.Revert(record.Id));
    }
}
