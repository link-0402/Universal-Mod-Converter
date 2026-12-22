using System;
using System.Numerics;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Components;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;

namespace UniversalModConverter.Windows;

/// <summary>
/// Primary plugin window. A resizable mod browser on the left; on the right the conversion
/// workspace: source → target, the plan, output and the convert button, the result. The setting
/// "Show technical details" adds Details and Log tabs at the bottom.
/// All state lives in <see cref="ConverterSession"/>; this class only lays things out.
/// </summary>
public sealed class MainWindow : LinkUi.ToolWindow, IDisposable
{
    private const float MinBrowserWidth = 160f;
    private const float MaxBrowserWidth = 520f;
    private const float MinCardsHeight  = 180f;
    private const float MinPlanHeight   = 60f;
    private const string KofiUrl = "https://ko-fi.com/luci_xiv";
    private const string DiscordUrl = "https://discord.gg/w5vzsPXsE7";

    private readonly Plugin           _plugin;
    private readonly ConverterSession _session;
    private readonly ConfirmDialog    _confirm = new();
    private readonly ModBrowserPanel  _browser;
    private readonly ConversionCards  _cards;
    private readonly QueuePanel       _queue;
    private readonly ActionPanels     _actions;
    private readonly ResultView       _result;
    private readonly PlanView         _plan;
    private readonly LogView          _log;

    /// <summary>How tall everything below the source and target cards was last frame.</summary>
    private float _belowCards;

    public MainWindow(Plugin plugin) : base(
        "Universal Mod Converter###UMCMain",
        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        _plugin  = plugin;
        _session = plugin.Session;
        _browser = new ModBrowserPanel(_session);
        _cards   = new ConversionCards(_session);
        _queue   = new QueuePanel(_session, plugin.PartsWindow);
        _actions = new ActionPanels(_session, plugin.Configuration, _confirm);
        _result  = new ResultView(_session, _confirm);
        _plan    = new PlanView(_session);
        _log     = new LogView(_session.Log);

        Size          = new Vector2(1000, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(640, 440),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        HeaderActions.Add(new LinkUi.HeaderAction(FontAwesomeIcon.Heart, "♥ Support me on Ko-fi", () => OpenPage(KofiUrl, "Ko-fi")));
        HeaderActions.Add(new LinkUi.HeaderAction(FontAwesomeIcon.Comments, "Join the Discord", () => OpenPage(DiscordUrl, "Discord")));
        HeaderActions.Add(new LinkUi.HeaderAction(FontAwesomeIcon.Cog, "Settings", plugin.ToggleConfigUi));
    }

    public void Dispose() { }

    private static void OpenPage(string url, string name)
    {
        try
        {
            Util.OpenLink(url);
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, $"Could not open the Universal Mod Converter {name} page.");
        }
    }

    public override void OnOpen()
    {
        _session.EnsureInitialized();
        _plugin.GameData.WarmUp();
    }

    protected override void DrawContent()
    {
        _session.EnsureInitialized();

        DrawHeader();

        var bodyHeight   = ImGui.GetContentRegionAvail().Y;
        var config       = _plugin.Configuration;
        var maxWidth     = Math.Min(MaxBrowserWidth * Theme.Scale, ImGui.GetContentRegionAvail().X * 0.5f);
        // Docked, the window can be narrower than its minimum; half of it is then all the list gets.
        var browserWidth = Math.Clamp(config.ModBrowserWidth * Theme.Scale, Math.Min(MinBrowserWidth * Theme.Scale, maxWidth), maxWidth);

        using (var left = ImRaii.Child("##Browser", new Vector2(browserWidth, bodyHeight)))
        {
            if (left.Success) _browser.Draw();
        }

        ImGui.SameLine(0, 0);
        DrawSplitter(bodyHeight, browserWidth);
        ImGui.SameLine(0, 0);

        using (var right = ImRaii.Child("##Workspace", new Vector2(-1, bodyHeight)))
        {
            if (right.Success) DrawWorkspace();
        }

        _confirm.Draw();
    }

    private void DrawHeader()
    {
        if (_session.PenumbraAvailable)
            Widgets.Badge("● Penumbra connected", Theme.Success);
        else
        {
            Widgets.Badge("● Penumbra not available", Theme.Danger);
            Widgets.Tooltip("Mods are opened by folder path, and new mods must be added to Penumbra manually.");
        }

        const string history = "History";
        const string merge   = "Merge modpacks";
        Lu.AlignRight(Widgets.IconTextButtonWidth(FontAwesomeIcon.History, history) + ImGui.GetStyle().ItemSpacing.X +
                      Widgets.IconTextButtonWidth(FontAwesomeIcon.ObjectGroup, merge));
        if (Widgets.IconTextButton(FontAwesomeIcon.History, history, null, "Past conversions, and reverting them."))
            _plugin.ToggleHistoryUi();
        ImGui.SameLine();
        if (Widgets.IconTextButton(FontAwesomeIcon.ObjectGroup, merge, null,
                "Combine two modpacks into one new mod, e.g. a base mod and a separate pack of upscaled models."))
            _plugin.ToggleMergeUi();
        ImGui.Spacing();
    }

    /// <summary>A draggable divider between the mod browser and the workspace.</summary>
    private void DrawSplitter(float height, float browserWidth)
    {
        var width = 8f * Theme.Scale;
        ImGui.InvisibleButton("##Splitter", new Vector2(width, height));
        var active  = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();
        if (hovered || active) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);

        var min  = ImGui.GetItemRectMin();
        var x    = min.X + width / 2;
        var line = hovered || active ? ImGuiCol.SeparatorHovered : ImGuiCol.Separator;
        ImGui.GetWindowDrawList().AddLine(new Vector2(x, min.Y), new Vector2(x, min.Y + height), ImGui.GetColorU32(line));

        if (active && ImGui.GetIO().MouseDelta.X != 0)
            _plugin.Configuration.ModBrowserWidth = (browserWidth + ImGui.GetIO().MouseDelta.X) / Theme.Scale;
        if (ImGui.IsItemDeactivated())
            _plugin.Configuration.Save();
    }

    /// <summary>
    /// A draggable divider below a panel <paramref name="height"/> tall, or above it when
    /// <paramref name="above"/> is set; returns the panel's new unscaled height while it is
    /// dragged, and saves the configuration when the drag ends.
    /// </summary>
    private float? DrawHeightSplitter(string id, float height, float minHeight, bool above = false)
    {
        var size = new Vector2(ImGui.GetContentRegionAvail().X, 8f * Theme.Scale);
        ImGui.InvisibleButton(id, size);
        var active  = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();
        if (hovered || active) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);

        var min  = ImGui.GetItemRectMin();
        var y    = min.Y + size.Y / 2;
        var line = hovered || active ? ImGuiCol.SeparatorHovered : ImGuiCol.Separator;
        ImGui.GetWindowDrawList().AddLine(new Vector2(min.X, y), new Vector2(min.X + size.X, y), ImGui.GetColorU32(line));

        if (ImGui.IsItemDeactivated()) _plugin.Configuration.Save();
        var delta = above ? -ImGui.GetIO().MouseDelta.Y : ImGui.GetIO().MouseDelta.Y;
        return active && delta != 0 ? Math.Max(minHeight, (height + delta) / Theme.Scale) : null;
    }

    private void DrawWorkspace()
    {
        if (!_session.HasMod)
        {
            DrawEmptyState();
            return;
        }

        var config = _plugin.Configuration;
        DrawModHeader();
        ImGui.Spacing();
        var top        = ImGui.GetCursorPosY();
        var details    = config.ShowAdvancedDetails;
        var planHeight = Math.Max(MinPlanHeight, config.PlanHeight) * Theme.Scale;
        // With nothing below the output, the cards take the room that is left.
        var cardsHeight = details
            ? Math.Max(MinCardsHeight, config.CardsHeight) * Theme.Scale
            : Math.Max(MinCardsHeight * Theme.Scale, MathF.Floor(ImGui.GetContentRegionAvail().Y - _belowCards));
        _cards.Draw(cardsHeight);
        if (details)
        {
            if (DrawHeightSplitter("##CardsSplitter", cardsHeight, MinCardsHeight) is { } cards) config.CardsHeight = cards;
            _queue.Draw(planHeight);
            if (DrawHeightSplitter("##PlanSplitter", planHeight, MinPlanHeight) is { } plan) config.PlanHeight = plan;
        }
        else
        {
            if (DrawHeightSplitter("##CardsSplitter", planHeight, MinPlanHeight, above: true) is { } plan) config.PlanHeight = plan;
            _queue.Draw(planHeight);
            ImGui.Spacing();
        }

        Widgets.BeginAutoCard("##OutputCard");
        try
        {
            _actions.DrawOutput();
            _actions.DrawActions();
        }
        finally { Widgets.EndAutoCard(); }
        _result.Draw();
        _belowCards = ImGui.GetCursorPosY() - top - cardsHeight;

        if (!details) return;
        ImGui.Spacing();
        DrawTabs();
    }

    private void DrawEmptyState()
    {
        var text = _session.PenumbraAvailable
            ? "Select a mod on the left to start."
            : "Enter a mod folder on the left to start.";
        var size = ImGui.CalcTextSize(text);
        var avail = ImGui.GetContentRegionAvail();
        ImGui.SetCursorPos(ImGui.GetCursorPos() + new Vector2((avail.X - size.X) / 2, avail.Y / 2 - size.Y * 2));
        Widgets.Muted(text);
    }

    private void DrawModHeader()
    {
        ImGui.TextUnformatted(_session.ModName);

        var buttons = ImGui.GetFrameHeight() * 2 + ImGui.GetStyle().ItemSpacing.X;
        ImGui.SameLine(ImGui.GetContentRegionMax().X - buttons);
        if (Widgets.IconButton("##Rescan", FontAwesomeIcon.SyncAlt, "Scan the mod again",
                _session.IsBusy ? "Wait for the current operation to finish." : null))
            _session.Rescan();
        ImGui.SameLine();
        if (Widgets.IconButton("##OpenMod", FontAwesomeIcon.FolderOpen, "Open the mod folder"))
            ConverterSession.OpenFolder(_session.ModDirectory);

        Widgets.PathText(_session.ModDirectory, Theme.Muted);
    }

    private void DrawTabs()
    {
        using var bar = ImRaii.TabBar("##Tabs");
        if (!bar.Success) return;

        using (var tab = ImRaii.TabItem("Details"))
        {
            if (tab.Success) _plan.Draw();
        }
        using (var tab = ImRaii.TabItem("Log"))
        {
            if (tab.Success) _log.Draw(240f * Theme.Scale);
        }
    }
}
