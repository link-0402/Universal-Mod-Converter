using System.Numerics;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace UniversalModConverter.Windows;

/// <summary>
/// What changed in each release (<see cref="Changelog"/>), newest first. It opens by itself the first time a new
/// version runs, and from the main window's header.
/// </summary>
public sealed class ChangelogWindow : LinkUi.ToolWindow
{
    /// <param name="freshInstall">The plugin has no saved configuration yet.</param>
    public ChangelogWindow(Configuration config, bool freshInstall) : base("Changelog###UMCChangelog", ImGuiWindowFlags.NoCollapse)
    {
        var version = Changelog.DisplayVersion(typeof(Plugin).Assembly.GetName().Version!);
        Subtitle      = version;
        Size          = new Vector2(640, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460, 320),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        IsOpen = Changelog.OpensAtLoad(freshInstall, config.LastSeenChangelogVersion, version);
        if (config.LastSeenChangelogVersion == version) return;
        config.LastSeenChangelogVersion = version;
        config.Save();
    }

    protected override void DrawContent()
    {
        foreach (var release in Changelog.Releases)
        {
            Widgets.SectionTitle($"Version {release.Version}");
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
