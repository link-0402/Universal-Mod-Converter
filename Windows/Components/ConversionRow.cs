using System;
using System.Numerics;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>One conversion as source icon → target icon.</summary>
internal static class ConversionRow
{
    /// <summary>Draws the row, with the names shortened when it would be wider than <paramref name="width"/>.</summary>
    public static void Draw(ConversionSide source, ConversionSide target, float iconSize, float width)
    {
        float arrow;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            arrow = ImGui.CalcTextSize(FontAwesomeIcon.LongArrowAltRight.ToIconString()).X;
        var room       = Math.Max(0, width - iconSize * 2 - arrow - ImGui.GetStyle().ItemSpacing.X * 4);
        var sourceRoom = Math.Max(room / 2, room - ImGui.CalcTextSize(target.Name).X);
        var targetRoom = Math.Max(room / 2, room - ImGui.CalcTextSize(source.Name).X);
        using (ImRaii.Group())
        {
            using (ImRaii.PushId("source")) DrawSide(source, iconSize, sourceRoom, Theme.Muted);
            ImGui.SameLine();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (iconSize - ImGui.GetTextLineHeight()) / 2);
                ImGui.TextColored(Theme.Accent, FontAwesomeIcon.LongArrowAltRight.ToIconString());
            }
            ImGui.SameLine();
            using (ImRaii.PushId("target")) DrawSide(target, iconSize, targetRoom, Theme.Success);
        }
    }

    /// <summary>The glyph standing in for a kind of root the game has no icon for.</summary>
    public static FontAwesomeIcon Glyph(AssetKind kind) => kind switch
    {
        AssetKind.Hair                       => FontAwesomeIcon.Cut,
        AssetKind.Face                       => FontAwesomeIcon.UserCircle,
        AssetKind.Body                       => FontAwesomeIcon.HandPaper,
        AssetKind.Tail or AssetKind.VieraEar => FontAwesomeIcon.Paw,
        AssetKind.Animation                  => FontAwesomeIcon.Running,
        _                                    => FontAwesomeIcon.Tshirt,
    };

    private static void DrawSide(ConversionSide side, float iconSize, float nameWidth, Vector4 detailColor)
    {
        if (side.Icon != 0) Widgets.GameIcon(side.Icon, iconSize);
        else Widgets.GlyphBox(Glyph(side.Kind), iconSize);

        ImGui.SameLine();
        using (ImRaii.Group())
        {
            var name = Widgets.Truncate(side.Name, nameWidth);
            ImGui.TextUnformatted(name);
            if (name != side.Name) Widgets.Tooltip(side.Name);
            if (side.Detail.Length > 0) ImGui.TextColored(detailColor, side.Detail);
        }
    }
}
