using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>
/// The mesh groups of the models one planned conversion ships, with a Keep checkbox per group.
/// Models with the same layout (normally the race versions of one model) form a family and are
/// edited together. A hair, face, tail or ear conversion lists its models one family per file.
/// </summary>
internal sealed partial class MeshGroupsView(ConverterSession session, Plugin plugin)
{
    private PartPreviewService preview => plugin.PartPreview;

    private sealed record Family(string Title, List<GearOutputModel> Models);

    /// <summary>
    /// A conversion's editable models as families, and those it cannot edit.
    /// <paramref name="Conversion"/> is null for a hair, face, tail or ear conversion.
    /// </summary>
    private sealed record Section(GearConversionRequest? Conversion, List<Family> Families, List<GearOutputModel> ReadOnly);

    [GeneratedRegex(@"c\d{4}", RegexOptions.CultureInvariant)]
    private static partial Regex RaceCodeRegex();

    /// <summary>The plan <see cref="_sections"/> was built for.</summary>
    private ConversionTask? _builtFor;

    /// <summary>By plan entry; every plan row asks each frame.</summary>
    private readonly Dictionary<Guid, Section> _sections = [];

    /// <summary>Mesh groups whose parts are listed, by plan entry, family and group index.</summary>
    private readonly HashSet<(Guid Entry, int Family, int Group)> _expanded = [];

    /// <summary>Whether the last preview made models for the conversion.</summary>
    public bool HasModels(QueuedConversion entry)
        => SectionOf(entry) is var section && section.Families.Count + section.ReadOnly.Count > 0;

    /// <summary>How many mesh groups and single parts are left out, counting models edited together once.</summary>
    public int LeftOut(QueuedConversion entry)
        => SectionOf(entry).Families.Sum(f => session.RemovedMeshGroupCount(f.Models[0]) + session.RemovedMeshPartCount(f.Models[0]));

    public void Draw(QueuedConversion entry)
    {
        var section = SectionOf(entry);
        if (section.Families.Count + section.ReadOnly.Count == 0)
        {
            Widgets.MutedWrapped("This conversion has no model.");
            return;
        }

        if (section.Conversion is { } conversion && CrossSlotNote(conversion) is { } note)
            DrawCrossSlotNotice(conversion.Source.Slot, conversion.Target.Slot, note);

        Widgets.MutedWrapped("Untick what you don't want in the converted model. The arrow lists the single parts of a group.");
        DrawPreviewControls(entry, section);
        if (session.MeshEditBlockReason is { } reason)
            Widgets.ColoredWrapped(Theme.Warning, reason);
        ImGui.Spacing();

        for (var f = 0; f < section.Families.Count; f++) DrawFamily(entry.Id, f, section.Families[f]);
        DrawReadOnly(section.ReadOnly);
    }

    private static string? CrossSlotNote(GearConversionRequest conversion)
        => GearSlots.CrossSlotNote(conversion.Source.Slot, conversion.Target.Slot);

    private static void DrawReadOnly(List<GearOutputModel> models)
    {
        foreach (var model in models)
        {
            Widgets.Icon(FontAwesomeIcon.Lock, Theme.Muted);
            ImGui.SameLine();
            Widgets.PathText(model.Local, Theme.Muted, ImGui.GetContentRegionAvail().X * 0.5f);
            ImGui.SameLine();
            Widgets.ColoredWrapped(Theme.Warning, model.EditError ?? "No mesh groups.");
        }
    }

    private static void DrawCrossSlotNotice(GearSlot from, GearSlot to, string note)
    {
        using var table = ImRaii.Table("##CrossSlotNotice", 1, ImGuiTableFlags.BordersOuter | ImGuiTableFlags.PadOuterX);
        if (!table.Success) return;
        ImGui.TableNextRow();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(Theme.Info.WithAlpha(0.12f)));
        ImGui.TableNextColumn();
        Widgets.Icon(FontAwesomeIcon.InfoCircle, Theme.Info);
        ImGui.SameLine();
        ImGui.TextColored(Theme.Info, $"{SlotName(from)} → {SlotName(to)}");
        ImGui.TextWrapped($"{note} Untick anything else that should not show.");
        ImGui.Spacing();
    }

    private void DrawFamily(Guid entry, int index, Family family)
    {
        var first   = family.Models[0];
        var removed = session.RemovedMeshGroupCount(first);
        var parts   = session.RemovedMeshPartCount(first);
        var summary = removed > 0
            ? $"{first.Groups.Count - removed} of {first.Groups.Count} mesh groups kept"
            : $"{first.Groups.Count} mesh groups";
        if (parts > 0) summary += $", {parts} part(s) removed";
        ImGui.SetNextItemOpen(true, ImGuiCond.Appearing);
        if (!ImGui.CollapsingHeader($"{family.Title}  ·  {summary}###Family{index}")) return;
        DrawFamilyDetails(family);

        var blocked = session.MeshEditBlockReason;
        using var id = ImRaii.PushId(index);
        using (var table = ImRaii.Table("##Groups", 6,
                   ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
        {
            if (table.Success)
            {
                ImGui.TableSetupColumn("Keep", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight() + 4f * Theme.Scale);
                ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight() + 34f * Theme.Scale);
                ImGui.TableSetupColumn("Material", ImGuiTableColumnFlags.WidthStretch, 1.4f);
                ImGui.TableSetupColumn("Triangles", ImGuiTableColumnFlags.WidthFixed, 80f * Theme.Scale);
                ImGui.TableSetupColumn("Parts", ImGuiTableColumnFlags.WidthFixed, 40f * Theme.Scale);
                ImGui.TableSetupColumn("Attributes", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableHeadersRow();

                for (var g = 0; g < first.Groups.Count; g++)
                {
                    DrawGroupRow(entry, index, family, g, removed, blocked);
                    if (!_expanded.Contains((entry, index, g))) continue;
                    for (var p = 0; p < first.Groups[g].Parts; p++)
                        DrawPartRow(family, g, p, removed, blocked);
                }
            }
        }

        if ((removed > 0 || parts > 0) && Widgets.IconTextButton(FontAwesomeIcon.Undo, "Keep all", blocked))
            session.KeepAllMeshGroups(family.Models);
        ImGui.Spacing();
    }

    private void DrawGroupRow(Guid entry, int familyIndex, Family family, int g, int removedInFamily, string? blocked)
    {
        var model     = family.Models[0];
        var group     = model.Groups[g];
        var isRemoved = session.IsMeshGroupRemoved(model, g);
        var partsOut  = session.RemovedMeshPartCount(model, g);
        var mixed     = !isRemoved && partsOut > 0;
        var lastKept  = !isRemoved && removedInFamily == model.Groups.Count - 1;
        var forced    = session.IsMeshGroupForced(model, g);
        var byDefault = !forced && session.IsMeshGroupOffByDefault(model, g);
        var text      = isRemoved ? Theme.Muted : Theme.Text;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var keep = !isRemoved;
        using (ImRaii.Disabled(blocked != null || forced || lastKept && !mixed))
        {
            if (mixed) ImGuiP.PushItemFlag(ImGuiItemFlags.MixedValue, true);
            var clicked = ImGui.Checkbox($"##Keep{g}", ref keep);
            if (mixed) ImGuiP.PopItemFlag();
            // A partly kept group comes back whole on the first click.
            if (clicked) session.SetMeshGroupRemoved(family.Models, g, !(keep || mixed));
        }
        Widgets.Tooltip(forced ? ForcedReason : blocked ?? (lastKept && !mixed ? "A model must keep at least one mesh group."
            : mixed ? $"{partsOut} of {group.Parts} parts are removed. Click to keep the whole mesh group."
            : keep ? "Untick to remove this mesh group."
            : byDefault ? $"{DefaultOffReason} Tick to keep it anyway."
            : "Tick to keep this mesh group."));

        ImGui.TableNextColumn();
        if (group.Parts > 1)
        {
            var open = _expanded.Contains((entry, familyIndex, g));
            if (ImGui.ArrowButton($"##Expand{g}", open ? ImGuiDir.Down : ImGuiDir.Right))
            {
                if (open) _expanded.Remove((entry, familyIndex, g));
                else _expanded.Add((entry, familyIndex, g));
            }
            Widgets.Tooltip(open ? "Hide the parts of this mesh group." : "Show the parts of this mesh group, to keep or remove them one by one.");
            ImGui.SameLine();
        }
        else
            ImGui.Dummy(new Vector2(ImGui.GetFrameHeight(), 0));
        if (group.Parts <= 1) ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(text, g.ToString());

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        if (group.IsSkin)
        {
            Widgets.Badge("Body", forced ? Theme.Warning : Theme.Info);
            Widgets.Tooltip(forced ? ForcedReason
                : byDefault ? DefaultOffReason
                : "Uses one of the character's body materials: skin (exposed arms, legs or torso), bibo, pubes or piercings.");
            ImGui.SameLine();
        }
        ImGui.TextColored(text, Widgets.Ellipsize(group.Material, ImGui.GetContentRegionAvail().X));
        Widgets.CopyOnRightClick(group.Material);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        DrawTriangles(family.Models.Where(m => g < m.Groups.Count).Select(m => m.Groups[g].Triangles).ToList(), text);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(text, mixed ? $"{group.Parts - partsOut}/{group.Parts}" : group.Parts.ToString());

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        DrawAttributes(group.Attributes);
    }

    private const string DefaultOffReason =
        "Uses a body material (skin, bibo, pubes or piercings): a body part of the old slot, which would show wherever " +
        "the new item is worn, so it was switched off automatically.";

    private const string ForcedReason =
        "Uses a body material (skin, bibo, pubes or piercings). An accessory looks for its materials in its own folder " +
        "and cannot load those, so this mesh group is always left out.";

    private void DrawPartRow(Family family, int g, int p, int removedInFamily, string? blocked)
    {
        var model     = family.Models[0];
        var group     = model.Groups[g];
        var part      = group.PartList[p];
        var isRemoved = session.IsMeshPartRemoved(model, g, p);
        var keptParts = group.Parts - session.RemovedMeshPartCount(model, g);
        var lastKept  = !isRemoved && keptParts == 1 &&
                        !session.IsMeshGroupRemoved(model, g) && removedInFamily == model.Groups.Count - 1;
        var forced    = session.IsMeshGroupForced(model, g);
        var text      = isRemoved ? Theme.Muted : Theme.Text;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var indent = 10f * Theme.Scale;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + indent);
        var keep = !isRemoved;
        using (ImRaii.Disabled(blocked != null || forced || lastKept))
        using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, ImGui.GetStyle().FramePadding * 0.6f))
        {
            if (ImGui.Checkbox($"##Keep{g}.{p}", ref keep))
                session.SetMeshPartRemoved(family.Models, g, p, !keep);
        }
        Widgets.Tooltip(forced ? ForcedReason : blocked ?? (lastKept ? "A model must keep at least one part."
            : keep ? "Untick to remove this part." : "Tick to keep this part."));

        ImGui.TableNextColumn();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X);
        ImGui.TextColored(Theme.Muted, $"{g}.{p}");

        ImGui.TableNextColumn();
        ImGui.TextColored(text, $"Part {p + 1} of {group.Parts}");

        ImGui.TableNextColumn();
        DrawTriangles(family.Models
            .Where(m => g < m.Groups.Count && p < m.Groups[g].PartList.Length)
            .Select(m => m.Groups[g].PartList[p].Triangles).ToList(), text);

        ImGui.TableNextColumn();
        ImGui.TableNextColumn();
        DrawAttributes(part.Attributes);
    }

    private static void DrawTriangles(List<int> triangles, Vector4 color)
    {
        if (triangles.Count == 0)
        {
            ImGui.TextColored(Theme.Muted, "–");
            return;
        }
        var min = triangles.Min();
        var max = triangles.Max();
        ImGui.TextColored(color, min == max ? $"{min:N0}" : $"{min:N0}–{max:N0}");
        if (min != max) Widgets.Tooltip("The race versions of this model differ in detail.");
    }

    private static void DrawAttributes(ImmutableArray<string> attributes)
    {
        var text = attributes.IsDefaultOrEmpty ? "–" : string.Join(", ", attributes);
        ImGui.TextColored(Theme.Muted, Widgets.Ellipsize(text, ImGui.GetContentRegionAvail().X));
        if (!attributes.IsDefaultOrEmpty) Widgets.Tooltip(string.Join("\n", attributes));
    }

    /// <summary>
    /// The switch for the on-character preview and, for gear, a button that puts the original item
    /// on the character. The preview shows the model of the item that is worn: on anything else the
    /// redrawn model would not be the one the rows describe.
    /// </summary>
    private void DrawPreviewControls(QueuedConversion entry, Section section)
    {
        var config      = plugin.Configuration;
        var enabled     = config.MeshPreviewOnCharacter;
        var models      = section.Families.SelectMany(f => f.Models).ToList();
        var unavailable = preview.UnavailableReason(models);

        using (ImRaii.Disabled(unavailable != null))
        {
            if (ImGui.Checkbox("Show my choices on my character", ref enabled))
            {
                config.MeshPreviewOnCharacter = enabled;
                config.Save();
            }
        }
        Widgets.Tooltip(unavailable ?? "While this is on, your character shows the model without the mesh groups and parts " +
                        "you untick, and is redrawn each time you change one. Keep the source mod enabled.");

        // A hair, face, tail or ear is not worn, so it has no button.
        var source = section.Conversion?.Source;
        var worn   = source is { } item ? plugin.WornGear.Wears(item) : null;
        if (source is { } original)
        {
            ImGui.SameLine();
            DrawEquipButton(original, worn);
        }

        if (unavailable != null || !enabled) return;

        if (source is { } missing && worn == false)
        {
            var name = plugin.GameData.FindItem(missing)?.Name ?? "the original item";
            Widgets.ColoredWrapped(Theme.Warning, $"Wear {name} to see your choices. " +
                (plugin.WornGear.WornSet(missing.Slot) is { } set and not 0
                    ? $"Your character currently shows model {(missing.IsAccessory ? 'a' : 'e')}{set:D4} there, not " +
                      $"{(missing.IsAccessory ? 'a' : 'e')}{missing.SetId:D4}."
                    : "Your character currently shows nothing there."));
            return;
        }
        if (source == null && CustomizationSource(entry) is { } look)
            Widgets.MutedWrapped($"Your character shows your choices while it has the original {look}.");

        preview.Request(models, session.Task.MeshRemovals);
        if (preview.Note is { } note) Widgets.MutedWrapped(note);
        if (preview.Problem is { } problem) Widgets.ColoredWrapped(Theme.Warning, problem);
    }

    /// <summary>The hair, face, tail or ear being converted, as "Hyur Midlander Male Hair 12"; null when unknown.</summary>
    private static string? CustomizationSource(QueuedConversion entry)
        => entry.Task.SourceGenderRace is { } race && ushort.TryParse(entry.Task.OldIdPadded, out var id)
            ? $"{ConverterSession.RaceLabel(race)} {GameDataService.OptionLabel(entry.Task.Kind, id)}"
            : null;

    private void DrawEquipButton(GearItem source, bool? worn)
    {
        var item = plugin.GameData.FindItem(source);
        var name = item?.Name ?? "the original item";
        var equipBlock = !plugin.Glamourer.IsAvailable ? "Equipping the item needs Glamourer."
            : item == null ? "No game item uses this model."
            : worn == true ? "You are already wearing it."
            : null;
        if (Widgets.IconTextButton(FontAwesomeIcon.Tshirt, $"Equip {name}", equipBlock,
                "Put the original item on your character with Glamourer. It stays until you change gear."))
            plugin.Glamourer.EquipOnPlayer(source.Slot, item!.RowId, plugin.WornGear.Stains(source.Slot));
    }

    private static void DrawFamilyDetails(Family family)
    {
        var options = family.Models.SelectMany(m => m.Options).Distinct().ToList();
        if (options.Count > 1 || options.FirstOrDefault() is { } only && only != "Default")
        {
            Widgets.Muted($"Options: {string.Join(", ", options)}");
        }
        Widgets.Muted($"{family.Models.Count} model file(s)");
        Widgets.Tooltip(string.Join("\n", family.Models.SelectMany(m => m.GamePaths.Select(p => $"{p}  ←  {m.Local}"))));
    }

    private Section SectionOf(QueuedConversion entry)
    {
        if (!ReferenceEquals(session.Task, _builtFor))
        {
            _builtFor = session.Task;
            _sections.Clear();
        }
        if (_sections.TryGetValue(entry.Id, out var known)) return known;

        var models     = session.OutputModelsOf(entry);
        var conversion = session.GearRequestOf(entry);
        var editable   = models.Where(m => m.Editable);
        // Every model of a hair, face, tail or ear is for the one target race, so each file is its own family.
        var families = conversion == null
            ? editable.Select(m => new Family(FamilyTitle([m]), [m])).ToList()
            : editable
                .GroupBy(m => string.Join("|", m.Groups.Select(g => $"{RaceCodeRegex().Replace(g.Material, "c####")}:{g.Parts}")))
                .Select(g => new Family(FamilyTitle(g.ToList()), g.OrderBy(m => m.GenderRace ?? 0).ToList()))
                .ToList();
        return _sections[entry.Id] = new Section(conversion, families, models.Where(m => !m.Editable).ToList());
    }

    private static string FamilyTitle(List<GearOutputModel> models)
    {
        var races = models.Select(m => m.GenderRace).Where(r => r.HasValue).Select(r => ConverterSession.RaceLabel(r!.Value))
            .Distinct().ToList();
        if (races.Count == 0) return System.IO.Path.GetFileName(models[0].Local);
        return races.Count <= 3 ? string.Join(", ", races) : $"{string.Join(", ", races.Take(2))} and {races.Count - 2} more";
    }

    private static string SlotName(GearSlot slot) => slot switch
    {
        GearSlot.Ears    => "Earring",
        GearSlot.RFinger => "Ring Right",
        GearSlot.LFinger => "Ring Left",
        GearSlot.Glasses => "Facewear",
        _                => slot.ToString(),
    };
}
