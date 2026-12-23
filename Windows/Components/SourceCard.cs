using System.Numerics;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>The "From" card: what the mod has that can be converted, and which of it is chosen.</summary>
internal sealed class SourceCard(ConverterSession session)
{
    private string _sourceFilter = string.Empty;

    /// <summary>The mod <see cref="_sourceFilter"/> was typed for; another mod starts unfiltered.</summary>
    private string _sourceFilterMod = string.Empty;

    public void DrawSource()
    {
        Widgets.SectionTitle("From", FontAwesomeIcon.Tshirt);

        if (!session.HasMod)
        {
            Widgets.MutedWrapped("Select a mod first.");
            return;
        }
        if (session.ModError is { } error)
        {
            Widgets.ColoredWrapped(Theme.Danger, error);
            return;
        }
        if (session.DetectedItems.Count == 0)
        {
            if (session.Runner.CurrentLabel?.StartsWith("Scanning") == true)
                Widgets.Loading("Scanning the mod");
            else
                Widgets.MutedWrapped("No gear, facewear, hair, face, tail, Viera ear, skin or animation was found in this mod.");
            return;
        }

        if (session.DetectedItems.Count == 1)
        {
            DrawItemSummary(session.DetectedItems[0]);
            DrawSourceDetails(session.DetectedItems[0]);
            return;
        }

        DrawSourceList();
        if (session.Source is { } selected)
        {
            ImGui.Spacing();
            DrawSourceDetails(selected);
        }
        else
            Widgets.MutedWrapped("Pick the item this mod replaces that you want to move.");
    }

    /// <summary>
    /// Every convertible root in the mod, shown the way the selected one is: icon, name and
    /// model ID. A dropdown hid what the mod actually contains behind a click.
    /// </summary>
    private void DrawSourceList()
    {
        var items = session.DetectedItems;
        Widgets.Muted($"{items.Count} convertible items in this mod:");

        if (_sourceFilterMod != session.ModDirectory)
        {
            _sourceFilterMod = session.ModDirectory;
            _sourceFilter = string.Empty;
        }

        // The filter only applies while its box is there to see and clear.
        var filterable = items.Count > 6;
        if (filterable)
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##SourceFilter", "Filter by name, type or ID", ref _sourceFilter, 128);
        }

        var filter = filterable ? _sourceFilter : string.Empty;
        var filtered = items
            .Select((item, index) => (Item: item, Index: index))
            .Where(e => filter.Length == 0 ||
                        e.Item.ItemName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        ConverterSession.IdLabel(e.Item).Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        KindLabel(e.Item).Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        e.Item.Contents.Tags().Any(t => t.Name().Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        // Leave room for the detail lines below without letting the list collapse.
        var rowHeight = ImGui.GetTextLineHeight() * 1.5f;
        var spacing   = ImGui.GetStyle().ItemSpacing.Y;
        var available = ImGui.GetContentRegionAvail().Y - ImGui.GetTextLineHeightWithSpacing() * 3;
        var height    = Math.Clamp(filtered.Count * (rowHeight + spacing) + ImGui.GetStyle().FramePadding.Y * 2,
            rowHeight * 2, Math.Max(rowHeight * 3, available));

        using var list = ImRaii.Child("##SourceList", new Vector2(-1, height), true);
        if (!list.Success) return;
        if (filtered.Count == 0)
        {
            Widgets.Muted("Nothing matches.");
            return;
        }

        Widgets.Clipped(filtered.Count, rowHeight + spacing, row =>
        {
            var (item, index) = filtered[row];
            using var id = ImRaii.PushId(index);
            var start = ImGui.GetCursorPos();

            // A narrow list cuts the name short before it runs into the tags and the ID, and
            // drops the tags once not even a few letters of the name would fit beside them.
            var gap     = ImGui.GetStyle().ItemSpacing.X;
            var idText  = $"{KindLabel(item)} · {ConverterSession.IdLabel(item)}";
            var idWidth = ImGui.CalcTextSize(idText).X;
            var idX     = ImGui.GetContentRegionMax().X - idWidth;
            var nameX   = start.X + rowHeight + gap;
            var tagsX   = idX - gap - ContentsTagsWidth(item);
            var tags    = item.Contents.Tags().Any() && tagsX - gap - nameX >= ImGui.CalcTextSize("MMMMMM").X;
            var name    = Widgets.Truncate(item.ItemName, (tags ? tagsX : idX) - gap - nameX);

            if (ImGui.Selectable("##row", index == session.SourceIndex, ImGuiSelectableFlags.None, new Vector2(0, rowHeight)))
                session.SelectSource(index);
            if (!ReferenceEquals(name, item.ItemName) || !tags && item.Contents.Tags().Any())
                Widgets.Tooltip(string.Join(" · ", item.Contents.Tags().Select(t => t.Name()).Prepend(item.ItemName)));
            ImGui.SetCursorPos(start);
            DrawKindIcon(item, rowHeight);
            ImGui.SameLine();
            ImGui.SetCursorPosY(start.Y + (rowHeight - ImGui.GetTextLineHeight()) / 2);
            ImGui.TextUnformatted(name);
            var textY   = start.Y + (rowHeight - ImGui.GetTextLineHeight()) / 2;
            if (tags)
            {
                ImGui.SameLine(tagsX);
                ImGui.SetCursorPosY(textY - Widgets.BadgePadding.Y);
                DrawContentsTags(item);
            }
            ImGui.SameLine(idX);
            ImGui.SetCursorPosY(textY);
            Widgets.Muted(idText);
        });
    }

    /// <summary>The width <see cref="DrawContentsTags"/> takes, tags and the gaps between them.</summary>
    private static float ContentsTagsWidth(DetectedItem item)
    {
        var tags = item.Contents.Tags().ToList();
        return tags.Sum(t => Widgets.BadgeWidth(t.Name())) + Math.Max(0, tags.Count - 1) * ImGui.GetStyle().ItemSpacing.X;
    }

    /// <summary>
    /// What selecting the root actually works on, one tag per kind: a model, materials, textures
    /// (counting the ones its materials load), in any combination.
    /// </summary>
    private static void DrawContentsTags(DetectedItem item)
    {
        var first = true;
        foreach (var tag in item.Contents.Tags())
        {
            if (!first) ImGui.SameLine();
            first = false;
            var (color, tooltip) = tag switch
            {
                AssetContents.Model    => (Theme.Accent, "The mod replaces a model here; its materials and textures come along."),
                AssetContents.Material => (Theme.Info, "The mod replaces materials here."),
                _                      => (Theme.Success, "The mod replaces textures here, or textures its materials load."),
            };
            Widgets.Badge(tag.Name(), color);
            Widgets.Tooltip(tooltip);
        }
    }

    private static string KindLabel(DetectedItem item) => item switch
    {
        { Animation: { } animation } => animation.Kind switch
        {
            AnimationSourceKind.Idle  => "Idle",
            AnimationSourceKind.Emote => "Emote",
            AnimationSourceKind.Expression => "Expression",
            _                         => "Animation",
        },
        { IsCustomization: true } => CustomizationKinds.Get(item.Kind).DisplayName,
        _ => SlotInfo.DisplayLabelMap[item.Slot],
    };

    /// <summary>The game icon, or a glyph standing in for a root the game has no icon for.</summary>
    private static void DrawKindIcon(DetectedItem item, float size)
    {
        if (!item.IsCustomization && (item.Animation == null || item.Icon != 0)) Widgets.GameIcon(item.Icon, size);
        else Widgets.GlyphBox(ConversionRow.Glyph(item.Kind), size);
    }

    private static void DrawItemSummary(DetectedItem source)
    {
        DrawKindIcon(source, ImGui.GetTextLineHeight() * 2.6f);

        ImGui.SameLine();
        using (ImRaii.Group())
        {
            ImGui.TextWrapped(source.ItemName);
            Widgets.Badge(KindLabel(source), Theme.Accent);
            ImGui.SameLine();
            Widgets.Badge(ConverterSession.IdLabel(source), Theme.Info);
            if (source.Contents.Tags().Any())
            {
                Widgets.SameLineIfRoom(ContentsTagsWidth(source), ImGui.GetStyle().ItemSpacing.X);
                DrawContentsTags(source);
            }
        }
    }

    private static void DrawSourceDetails(DetectedItem source)
    {
        if (source.Animation is { } animation)
        {
            Widgets.MutedWrapped(string.Join("\n", animation.Locations));
            Widgets.MutedWrapped("Races in the mod: " +
                                 string.Join(", ", animation.Races.Select(ConverterSession.RaceLabel)));
        }

        if (source.IsAmbiguous)
            Widgets.ColoredWrapped(Theme.Warning,
                "Several game items share this model; the conversion applies to all of them.");
    }
}
