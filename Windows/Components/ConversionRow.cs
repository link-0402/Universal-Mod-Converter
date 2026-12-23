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
        var sourceRoom = Math.Max(room / 2, room - TextWidth(target));
        var targetRoom = Math.Max(room / 2, room - TextWidth(source));
        var top        = ImGui.GetCursorPosY();
        using (ImRaii.Group())
        {
            using (ImRaii.PushId("source")) DrawSide(source, iconSize, sourceRoom, Theme.Muted, top);
            ImGui.SameLine();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.SetCursorPosY(top + (iconSize - ImGui.GetTextLineHeight()) / 2);
                ImGui.TextColored(Theme.Accent, FontAwesomeIcon.LongArrowAltRight.ToIconString());
            }
            ImGui.SameLine();
            using (ImRaii.PushId("target")) DrawSide(target, iconSize, targetRoom, Theme.Success, top);
        }
    }

    /// <summary>How wide a side's text is: the wider of its name and the line below it.</summary>
    private static float TextWidth(ConversionSide side)
        => Math.Max(ImGui.CalcTextSize(side.Name).X, ImGui.CalcTextSize(side.Detail).X);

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

    /// <summary>The icon and the text beside it, both from <paramref name="top"/> down: SameLine alone keeps the height of the item before.</summary>
    private static void DrawSide(ConversionSide side, float iconSize, float textWidth, Vector4 detailColor, float top)
    {
        ImGui.SetCursorPosY(top);
        if (side.Icon != 0) Widgets.GameIcon(side.Icon, iconSize);
        else Widgets.GlyphBox(Glyph(side.Kind), iconSize);

        ImGui.SameLine();
        ImGui.SetCursorPosY(top);
        using (ImRaii.Group())
        {
            var name = Widgets.Truncate(side.Name, textWidth);
            ImGui.TextUnformatted(name);
            if (name != side.Name) Widgets.Tooltip(side.Name);
            if (side.Detail.Length == 0) return;
            var detail = Widgets.Truncate(side.Detail, textWidth);
            ImGui.TextColored(detailColor, detail);
            if (detail != side.Detail) Widgets.Tooltip(side.Detail);
        }
    }
}
