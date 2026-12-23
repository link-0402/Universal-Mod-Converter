using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using UniversalModConverter.Session;

namespace UniversalModConverter.Windows.Ui;

/// <summary>Small reusable drawing helpers shared by the window components.</summary>
internal static class Widgets
{
    public static void Icon(FontAwesomeIcon icon, Vector4? color = null) => Lu.Icon(icon, color ?? Theme.Text);

    /// <summary>Icon IDs the game has no file for; looking them up again would throw every frame.</summary>
    private static readonly HashSet<uint> MissingIcons = [];

    /// <summary>
    /// Draws a game icon, or an empty square of the same size while it loads or when it does not
    /// exist. Never throws: an exception escaping mid-frame leaves ImGui's child and ID stacks
    /// unbalanced, which crashes the game in native code (some emotes name icons that do not exist).
    /// </summary>
    public static void GameIcon(uint iconId, float size)
    {
        if (iconId != 0 && !MissingIcons.Contains(iconId))
        {
            try
            {
                if (Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(iconId)).TryGetWrap(out var wrap, out _))
                {
                    ImGui.Image(wrap.Handle, new Vector2(size));
                    return;
                }
            }
            catch (Exception ex)
            {
                MissingIcons.Add(iconId);
                Plugin.Log.Debug(ex, "[UMC] Game icon {0} is unavailable.", iconId);
            }
        }
        ImGui.Dummy(new Vector2(size));
    }

    /// <summary>A box with a glyph in it, standing in for a game icon of that size.</summary>
    public static void GlyphBox(FontAwesomeIcon icon, float size)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Muted))
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.Button(icon.ToIconString() + "##kind", new Vector2(size));
    }

    public static void Muted(string text) => Lu.Muted(text);

    public static void MutedWrapped(string text)
    {
        using var color = ImRaii.PushColor(ImGuiCol.Text, Theme.Muted);
        ImGui.TextWrapped(text);
    }

    public static void ColoredWrapped(Vector4 color, string text)
    {
        using var c = ImRaii.PushColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
    }

    /// <summary>
    /// Tooltip for the last item that also shows while it is disabled, wrapped for paragraphs.
    /// <see cref="LinkUi.Ui.Tooltip"/> does not wrap, so this keeps its own, in LinkUi's tooltip colours.
    /// </summary>
    public static void Tooltip(string? text)
    {
        if (string.IsNullOrEmpty(text) || !ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        using var style = TooltipStyle();
        using var tooltip = ImRaii.Tooltip();
        using var wrap = ImRaii.TextWrapPos(ImGui.GetFontSize() * 30f);
        ImGui.TextUnformatted(text);
    }

    /// <summary>LinkUi's tooltip colours and padding, the same as <see cref="LinkUi.Ui.Tooltip"/> pushes.</summary>
    private static LinkUi.StyleOverride TooltipStyle()
    {
        var p = LinkUi.Theme.Current.Palette;
        return LinkUi.Style.Override()
            .Colour(ImGuiCol.PopupBg, p.Tooltip)
            .Colour(ImGuiCol.Border, p.TooltipBorder)
            .Colour(ImGuiCol.Text, p.Text)
            .Var(ImGuiStyleVar.WindowPadding, LinkUi.Theme.Current.Metrics.WindowPadding);
    }

    /// <summary>
    /// <see cref="Tooltip(string?)"/> with two texts, either of which may be missing, a blank line
    /// apart. One item can show only one tooltip.
    /// </summary>
    public static void Tooltip(string? first, string? second)
        => Tooltip(first == null ? second : second == null ? first : $"{first}\n\n{second}");

    /// <summary>
    /// On the same line, a "modded" badge when another mod already changes the chosen target,
    /// which <paramref name="note"/> (from <see cref="Session.ModdedTargets"/>) names in its tooltip.
    /// Nothing when <paramref name="note"/> is null.
    /// </summary>
    public static void ModdedBadge(string? note)
    {
        if (note == null) return;
        ImGui.SameLine();
        Badge(ModdedLabel, Theme.Danger);
        Tooltip(note);
    }

    private const string ModdedLabel = "modded";

    /// <summary>The room <see cref="ModdedBadge"/> takes on its line, the gap before it included.</summary>
    public static float ModdedBadgeWidth(string? note)
        => note == null ? 0 : BadgeWidth(ModdedLabel) + ImGui.GetStyle().ItemSpacing.X;

    /// <summary>
    /// A button that is disabled with an explanation instead of silently doing nothing. A primary
    /// button is LinkUi's accent button, as wide as <paramref name="size"/>.X at least.
    /// </summary>
    public static bool Button(string label, string? disabledReason, Vector2 size = default, bool primary = false, string? tooltip = null)
    {
        var enabled = disabledReason == null;
        bool clicked;
        if (primary)
            clicked = Lu.PrimaryButton(label, null, enabled, size.X);
        else
            using (ImRaii.Disabled(!enabled))
                clicked = ImGui.Button(label, size);
        Tooltip(enabled ? tooltip : disabledReason);
        return clicked && enabled;
    }

    public static bool IconButton(string id, FontAwesomeIcon icon, string tooltip, string? disabledReason = null)
    {
        var enabled = disabledReason == null;
        var clicked = Lu.IconButton(id, icon, null, enabled);
        Tooltip(enabled ? tooltip : disabledReason);
        return clicked;
    }

    public static bool IconTextButton(FontAwesomeIcon icon, string text, string? disabledReason = null, string? tooltip = null)
    {
        var enabled = disabledReason == null;
        var clicked = Lu.IconTextButton(icon, text, null, 0, enabled);
        Tooltip(enabled ? tooltip : disabledReason);
        return clicked;
    }

    /// <summary>How wide <see cref="IconTextButton"/> draws.</summary>
    public static float IconTextButtonWidth(FontAwesomeIcon icon, string text)
    {
        float iconWidth;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            iconWidth = ImGui.CalcTextSize(icon.ToIconString()).X;
        var style = ImGui.GetStyle();
        return iconWidth + style.ItemInnerSpacing.X + ImGui.CalcTextSize(text).X + style.FramePadding.X * 2;
    }

    /// <summary>Goes on with the last item's line, or starts a new one when an item <paramref name="width"/> wide has no room on it.</summary>
    public static void SameLineIfRoom(float width, float gap)
    {
        if (ImGui.GetItemRectMax().X + gap + width <= ImGui.GetWindowPos().X + ImGui.GetContentRegionMax().X) ImGui.SameLine(0, gap);
    }

    /// <summary><see cref="SameLineIfRoom"/> for a radio button or checkbox, whose box is as wide as a frame is high.</summary>
    private static void SameLineIfRoomForToggle(string label)
        => SameLineIfRoom(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(label).X, 20f * Theme.Scale);

    /// <summary>A radio button on the last item's line, or on a new one when the line has no room for it.</summary>
    public static bool RadioButtonInRow(string label, bool active)
    {
        SameLineIfRoomForToggle(label);
        return ImGui.RadioButton(label, active);
    }

    /// <summary>A checkbox on the last item's line, or on a new one when the line has no room for it.</summary>
    public static bool CheckboxInRow(string label, ref bool value)
    {
        SameLineIfRoomForToggle(label);
        return ImGui.Checkbox(label, ref value);
    }

    /// <summary>The space <see cref="Badge"/> leaves around its text.</summary>
    public static Vector2 BadgePadding => new Vector2(5f, 1f) * Theme.Scale;

    /// <summary>How wide <see cref="Badge"/> draws <paramref name="text"/>.</summary>
    public static float BadgeWidth(string text) => ImGui.CalcTextSize(text).X + BadgePadding.X * 2;

    /// <summary>A small rounded label, e.g. a slot or status tag.</summary>
    public static void Badge(string text, Vector4 color)
    {
        var padding = BadgePadding;
        var size    = ImGui.CalcTextSize(text) + padding * 2;
        var pos     = ImGui.GetCursorScreenPos();
        var draw    = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(color.WithAlpha(0.18f)), Theme.Rounding);
        draw.AddRect(pos, pos + size, ImGui.GetColorU32(color.WithAlpha(0.55f)), Theme.Rounding);
        draw.AddText(pos + padding, ImGui.GetColorU32(color), text);
        ImGui.Dummy(size);
    }

    /// <summary>Header text followed by a thin separator line.</summary>
    public static void SectionTitle(string text, FontAwesomeIcon? icon = null)
    {
        if (icon is { } i)
        {
            Icon(i, Theme.Muted);
            ImGui.SameLine();
        }
        ImGui.TextColored(Theme.Muted, text.ToUpperInvariant());
        var pos = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine(pos, pos + new Vector2(ImGui.GetContentRegionAvail().X, 0),
            ImGui.GetColorU32(ImGuiCol.Separator));
        ImGui.Dummy(new Vector2(0, 3f * Theme.Scale));
    }

    /// <summary>
    /// Header text with a compact button at the right end of its line, above the separator.
    /// Returns whether the button was clicked.
    /// </summary>
    public static bool SectionTitle(string text, FontAwesomeIcon? icon, FontAwesomeIcon buttonIcon, string buttonText,
        string? tooltip = null)
    {
        var start = ImGui.GetCursorPos();
        SectionTitle(text, icon);
        var after = ImGui.GetCursorPos();

        var padding = ImGui.GetStyle().FramePadding.X;
        float iconWidth;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            iconWidth = ImGui.CalcTextSize(buttonIcon.ToIconString()).X;
        var width = iconWidth + ImGui.CalcTextSize(buttonText).X + padding * 2 + 5f * Theme.Scale;

        ImGui.SetCursorPos(new Vector2(ImGui.GetContentRegionMax().X - width, start.Y));
        bool clicked;
        using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(padding, 0)))
            clicked = IconTextButton(buttonIcon, buttonText, null, tooltip);
        ImGui.SetCursorPos(after);
        return clicked;
    }

    /// <summary>
    /// Header text with a compact checkbox at the right end of its line, above the separator.
    /// Returns whether it was clicked; <paramref name="value"/> then holds the new state.
    /// </summary>
    public static bool SectionTitle(string text, FontAwesomeIcon? icon, string toggleText, ref bool value, string? tooltip = null)
    {
        var start = ImGui.GetCursorPos();
        SectionTitle(text, icon);
        var after = ImGui.GetCursorPos();
        var right = ImGui.GetContentRegionMax().X;
        var clicked = TitleCheckbox(start.Y, ref right, toggleText, ref value, tooltip);
        ImGui.SetCursorPos(after);
        return clicked;
    }

    /// <summary>
    /// Header text with two compact checkboxes at the right end of its line, the second left of
    /// the first. Returns whether either was clicked; the values then hold the new states.
    /// </summary>
    public static bool SectionTitle(string text, FontAwesomeIcon? icon, string firstText, ref bool first, string? firstTooltip,
        string secondText, ref bool second, string? secondTooltip)
    {
        var start = ImGui.GetCursorPos();
        SectionTitle(text, icon);
        var after = ImGui.GetCursorPos();
        var right = ImGui.GetContentRegionMax().X;
        var clicked = TitleCheckbox(start.Y, ref right, firstText, ref first, firstTooltip);
        clicked |= TitleCheckbox(start.Y, ref right, secondText, ref second, secondTooltip);
        ImGui.SetCursorPos(after);
        return clicked;
    }

    /// <summary>A title line's checkbox at <paramref name="y"/>, ending at <paramref name="right"/>, which then moves to before it.</summary>
    private static bool TitleCheckbox(float y, ref float right, string toggleText, ref bool value, string? tooltip)
    {
        // Without vertical frame padding the box is one text line high, like the title.
        var label = toggleText.Split("##")[0];
        right -= ImGui.GetTextLineHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(label).X;
        ImGui.SetCursorPos(new Vector2(right, y));
        bool clicked;
        using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, 0)))
            clicked = ImGui.Checkbox(toggleText, ref value);
        Tooltip(tooltip);
        right -= ImGui.GetStyle().ItemSpacing.X * 2;
        return clicked;
    }

    /// <summary>
    /// A path shortened in the middle to fit <paramref name="maxWidth"/>; hovering shows the
    /// full path and right-click copies it.
    /// </summary>
    public static void PathText(string path, Vector4 color, float maxWidth = 0)
    {
        if (maxWidth <= 0) maxWidth = ImGui.GetContentRegionAvail().X;
        var shown = Ellipsize(path, maxWidth);
        ImGui.TextColored(color, shown);
        CopyOnRightClick(path, shown != path);
    }

    /// <summary>Right-click copies <paramref name="value"/>; optionally shows it as a tooltip.</summary>
    public static void CopyOnRightClick(string value, bool showTooltip = true)
    {
        if (!ImGui.IsItemHovered()) return;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right)) ImGui.SetClipboardText(value);
        using var style = TooltipStyle();
        using var tooltip = ImRaii.Tooltip();
        if (showTooltip)
        {
            using var wrap = ImRaii.TextWrapPos(ImGui.GetFontSize() * 45f);
            ImGui.TextUnformatted(value);
        }
        ImGui.TextColored(Theme.Muted, "Right-click to copy");
    }

    /// <summary>
    /// <paramref name="text"/> cut short at the end with "..." to fit <paramref name="maxWidth"/>;
    /// the same instance when it fits, nothing but "..." when not even one letter does.
    /// </summary>
    public static string Truncate(string text, float maxWidth)
    {
        if (ImGui.CalcTextSize(text).X <= maxWidth) return text;
        int low = 0, high = text.Length;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (ImGui.CalcTextSize(string.Concat(text.AsSpan(0, mid), "...")).X <= maxWidth) low = mid;
            else high = mid - 1;
        }
        return string.Concat(text.AsSpan(0, low).TrimEnd(), "...");
    }

    public static string Ellipsize(string text, float maxWidth)
    {
        if (ImGui.CalcTextSize(text).X <= maxWidth || text.Length < 8) return text;
        int keep = text.Length;
        while (keep > 6)
        {
            keep = (int)(keep * 0.85f);
            var head = keep / 3;
            var tail = keep - head;
            var candidate = string.Concat(text.AsSpan(0, head), "...", text.AsSpan(text.Length - tail));
            if (ImGui.CalcTextSize(candidate).X <= maxWidth) return candidate;
        }
        return string.Concat("...", text.AsSpan(Math.Max(0, text.Length - 6)));
    }

    /// <summary>An indeterminate spinner the height of a text line.</summary>
    public static void Spinner(Vector4 color)
    {
        var size   = ImGui.GetTextLineHeight();
        var pos    = ImGui.GetCursorScreenPos();
        var center = pos + new Vector2(size / 2, size / 2);
        var start  = (float)(ImGui.GetTime() * 6.0 % (Math.PI * 2));
        var draw   = ImGui.GetWindowDrawList();
        draw.PathArcTo(center, size * 0.38f, start, start + MathF.PI * 1.4f, 20);
        draw.PathStroke(ImGui.GetColorU32(color), ImDrawFlags.None, 2f * Theme.Scale);
        ImGui.Dummy(new Vector2(size, size));
    }

    /// <summary>A spinner with what is being waited for.</summary>
    public static void Loading(string message)
    {
        Spinner(Theme.Accent);
        ImGui.SameLine();
        Muted(message);
    }

    /// <summary>A spinner with the running operation and the seconds it has taken so far.</summary>
    public static void Busy(BackgroundRunner runner)
    {
        Spinner(Theme.Accent);
        ImGui.SameLine();
        ImGui.TextUnformatted($"{runner.CurrentLabel} {runner.Elapsed.TotalSeconds:0}s");
    }

    /// <summary>
    /// The outcome of an operation in a box of its colour: icon, title, a button that dismisses it, and the message,
    /// then whatever <paramref name="content"/> draws below them.
    /// </summary>
    public static void ResultBanner(ResultBanner banner, Action dismiss, Action content)
    {
        var color = Theme.For(banner.Kind);
        ImGui.Spacing();
        using var table = ImRaii.Table("##Result", 1, ImGuiTableFlags.BordersOuter | ImGuiTableFlags.PadOuterX);
        if (!table.Success) return;
        ImGui.TableNextRow();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(color.WithAlpha(0.12f)));
        ImGui.TableNextColumn();
        ImGui.Dummy(new Vector2(0, 2f * Theme.Scale));

        Icon(banner.Kind switch
        {
            BannerKind.Success => FontAwesomeIcon.CheckCircle,
            BannerKind.Warning => FontAwesomeIcon.ExclamationTriangle,
            BannerKind.Error   => FontAwesomeIcon.TimesCircle,
            _                  => FontAwesomeIcon.InfoCircle,
        }, color);
        ImGui.SameLine();
        ImGui.TextColored(color, banner.Title);
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight());
        if (IconButton("##DismissResult", FontAwesomeIcon.Times, "Dismiss")) dismiss();

        ImGui.TextWrapped(banner.Message);
        content();
    }

    /// <summary>Draws only the visible rows of a uniform-height list or table.</summary>
    public static void Clipped(int count, float rowHeight, Action<int> drawRow)
    {
        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(count, rowHeight);
            while (clipper.Step())
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    drawRow(i);
            clipper.End();
        }
        finally
        {
            clipper.Destroy();
        }
    }

    /// <summary>Begins a bordered, padded panel. Always pair with <see cref="EndCard"/>.</summary>
    public static void BeginCard(string id, Vector2 size, ImGuiWindowFlags flags = ImGuiWindowFlags.None)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.CardBackground);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Theme.Rounding);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 6f) * Theme.Scale);
        ImGui.BeginChild(id, size, true, ImGuiWindowFlags.AlwaysUseWindowPadding | flags);
    }

    private static readonly Dictionary<string, float> AutoCardHeights = new();
    private static readonly Stack<string> AutoCards = new();

    /// <summary>
    /// A card as tall as its content, for content whose height changes. The height is measured
    /// each frame and used for the next, so a change settles one frame later. Always pair with
    /// <see cref="EndAutoCard"/>.
    /// </summary>
    public static void BeginAutoCard(string id)
    {
        var height = AutoCardHeights.TryGetValue(id, out var measured) ? measured : ImGui.GetFrameHeightWithSpacing() * 3;
        BeginCard(id, new Vector2(-1, height), ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        AutoCards.Push(id);
    }

    public static void EndAutoCard()
    {
        var style = ImGui.GetStyle();
        AutoCardHeights[AutoCards.Pop()] = ImGui.GetCursorPosY() - style.ItemSpacing.Y + style.WindowPadding.Y + 2f * Theme.Scale;
        EndCard();
    }

    public static void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor();
    }
}
