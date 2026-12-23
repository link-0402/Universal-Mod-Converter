using System.Numerics;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace UniversalModConverter.Windows;

/// <summary>
/// What changed in each release (<see cref="Changelog"/>), newest first. It opens by itself the first time a new
/// version runs, and from the main window's header. Laid out like XIV Instant Edit's.
/// </summary>
public sealed class ChangelogWindow : LinkUi.ToolWindow
{
    private readonly string _version;

    /// <param name="freshInstall">The plugin has no saved configuration yet.</param>
    public ChangelogWindow(Configuration config, bool freshInstall) : base("Universal Mod Converter Changelog###UMCChangelog")
    {
        _version      = Changelog.DisplayVersion(typeof(Plugin).Assembly.GetName().Version!);
        Size          = new Vector2(640, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460, 320),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        IsOpen = Changelog.OpensAtLoad(freshInstall, config.LastSeenChangelogVersion, _version);
        if (config.LastSeenChangelogVersion == _version) return;
        config.LastSeenChangelogVersion = _version;
        config.Save();
    }

    protected override void DrawContent()
    {
        ImGui.TextColored(Theme.Accent, "UNIVERSAL MOD CONVERTER");
        ImGui.SameLine();
        Widgets.Muted("CHANGELOG");
        Widgets.Muted($"Version {_version}");
        ImGui.Separator();

        using var content = ImRaii.Child("##Releases", Vector2.Zero, true);
        if (!content.Success) return;

        foreach (var release in Changelog.Releases)
        {
            ImGui.TextColored(Theme.Accent, $"Version {release.Version}");
            ImGui.Separator();
            foreach (var entry in release.Entries)
            {
                var color = entry.IsHighlight ? Theme.Accent : Theme.Text;
                ImGui.TextColored(color, "•");
                ImGui.SameLine(0, 6f * Theme.Scale);
                Widgets.ColoredWrapped(color, entry.Text);
            }
            ImGui.Spacing();
        }
    }
}
