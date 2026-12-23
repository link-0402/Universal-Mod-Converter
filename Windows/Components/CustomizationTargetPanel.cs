using System.Numerics;
using UniversalModConverter.Core;
using UniversalModConverter.Services;
using UniversalModConverter.Session;
using UniversalModConverter.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace UniversalModConverter.Windows.Components;

/// <summary>The "To" card for hair, faces, tails, Viera ears and skin: the race and ID, or every race and ID to add textures for.</summary>
internal sealed class CustomizationTargetPanel(ConverterSession session)
{
    /// <summary>
    /// Every allowed race/gender, in race-code order, each an expandable list of every ID it has
    /// (or a single toggle when there is only one, e.g. skins). The source's paths are simply
    /// added for every ticked (race, ID), pointing at the same files; the source itself is always
    /// kept, so it is shown ticked and locked.
    /// </summary>
    private void DrawTextureTargetList(DetectedItem source)
    {
        ImGui.TextUnformatted("Also add for");
        Widgets.Tooltip(session.TextureLayout == TextureFanOutLayout.NewGroups
            ? "Every race ticked below gets new option groups of its own holding its paths, so it can be " +
              "switched on or off separately. The source stays as it is."
            : "Everything ticked below gets the source's paths right beside them, in Default or whichever " +
              "options already hold them. The source stays as it is.");

        if (source.Contents.HasFlag(AssetContents.Material))
        {
            var retarget = session.RetargetMaterials;
            if (ImGui.Checkbox("Update texture paths inside materials", ref retarget)) session.SetRetargetMaterials(retarget);
            Widgets.Tooltip("On: every race or face gets its own copy of each material, pointing at its own " +
                            "textures (the mod's, added for it here, or the game's own where the mod has none). " +
                            "Off: every target shares the source's material as it is, source textures included.");
        }

        var kind  = session.TargetCustomizationKind;
        var races = session.AllowedTargetRaces.OrderBy(r => r).ToList();

        if (races.Count == 0)
        {
            Widgets.MutedWrapped("No race accepts this kind.");
            return;
        }

        if (kind != AssetKind.Body && races.Any(r => session.GameData.TryGetCustomizationOptions(kind, r) == null))
        {
            Widgets.Loading("Loading the options players can choose");
            return;
        }

        using var list = ImRaii.Child("##TextureTargets", new Vector2(-1, -1), true);
        if (!list.Success) return;
        var shown = false;
        foreach (var race in races)
            shown |= DrawTextureTargetRace(kind, race);
        if (!shown) Widgets.Muted("Every target is already modded.");
    }

    /// <summary>
    /// One race/gender row. A kind with at most one ID per race (skins, and any race/kind pair
    /// with a single option) is a single toggle; a kind with several (faces, mostly) expands into
    /// a checkbox per ID the players of that race can choose. A skin row names every race that
    /// wears that skin. Returns whether anything was drawn: a modded toggle may be hidden.
    /// </summary>
    private bool DrawTextureTargetRace(AssetKind kind, ushort race)
    {
        if (kind == AssetKind.Body)
        {
            // Every race wears body 1; Au Ra also body 101, the Xaela skin, which no other race has.
            var bodies = CustomizationPaths.SkinBodies(race);
            if (bodies.Count == 1) return DrawTextureTargetCheckbox(SkinLabel(race), $"{race}", race, bodies[0]);
            var drawn = false;
            foreach (var body in bodies)
                drawn |= DrawTextureTargetCheckbox($"{SkinLabel(race)} ({CustomizationPaths.SkinClan(body)})", $"{race}_{body}", race, body);
            return drawn;
        }

        var options = session.GameData.TryGetCustomizationOptions(kind, race);
        if (options is not { Count: > 1 })
        {
            var id = options is { Count: > 0 } list ? list[0].Id : (ushort)1;
            return DrawTextureTargetCheckbox(ConverterSession.RaceLabel(race), $"{race}", race, id);
        }

        var selected = session.TextureTargetCount(race);
        var modded = options.Count(o => !session.IsTextureSource(race, o.Id) && session.Modded.Customization(kind, race, o.Id) != null);
        var header = ConverterSession.RaceLabel(race) +
                     (options.Any(o => session.IsTextureSource(race, o.Id)) ? "  ·  source" : string.Empty) +
                     (selected > 0 ? $"  ·  {selected} selected" : string.Empty) +
                     (modded > 0 ? $"  ·  {modded} modded" : string.Empty);
        if (!ImGui.CollapsingHeader($"{header}###TextureRace{race}")) return true;

        // CollapsingHeader does not leave a lasting ID scope, so the race is folded into every
        // checkbox's own ID: two expanded races can otherwise share the same face ID.
        using var indent = ImRaii.PushIndent();
        var shown = false;
        foreach (var option in options)
            shown |= DrawTextureTargetCheckbox(option.Label, $"{race}_{option.Id}", race, option.Id,
                option.Clans != null ? $"Only {option.Clans} players can choose this." : null);
        if (!shown) Widgets.Muted("Every option is already modded.");
        return true;
    }

    /// <summary>
    /// A target toggle, red when another mod already changes that race or ID, and left out when
    /// those are hidden and it is not ticked; the source's own is always on and cannot be changed.
    /// Returns whether it was drawn.
    /// </summary>
    private bool DrawTextureTargetCheckbox(string label, string id, ushort race, ushort modelId, string? tooltip = null)
    {
        if (session.IsTextureSource(race, modelId))
        {
            var always = true;
            using (ImRaii.Disabled())
                ImGui.Checkbox($"{label} (source)##{id}", ref always);
            Widgets.Tooltip("The mod already has this; it is always kept as it is.");
            return true;
        }

        var modded = session.Modded.Customization(session.TargetCustomizationKind, race, modelId);
        var on = session.IsTextureTarget(race, modelId);
        if (!session.ShowsTarget(modded, on)) return false;
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger, modded != null))
        {
            if (ImGui.Checkbox($"{label}##{id}", ref on)) session.SetTextureTarget(race, modelId, on);
        }
        Widgets.Tooltip(tooltip, modded);
        return true;
    }

    /// <summary>"Midlander Female — also Elezen, Miqo'te": every race that wears this skin.</summary>
    private static string SkinLabel(ushort race)
    {
        var others = CustomizationPaths.SkinUsers(race).Where(r => r != race)
            .Select(r => CustomizationTargets.IsFemale(r) == CustomizationTargets.IsFemale(race)
                ? RaceNames.Race(r)
                : RaceNames.Name(r))
            .ToList();
        return others.Count == 0
            ? ConverterSession.RaceLabel(race)
            : $"{ConverterSession.RaceLabel(race)} — also {string.Join(", ", others)}";
    }

    public void DrawCustomizationTarget(DetectedItem source)
    {
        var labelWidth = 70f * Theme.Scale;

        var kinds = session.AllowedTargetKinds;
        if (kinds.Count > 1)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Type");
            ImGui.SameLine(labelWidth);
            foreach (var kind in kinds)
            {
                if (ImGui.RadioButton(CustomizationKinds.Get(kind).DisplayName, session.TargetCustomizationKind == kind))
                    session.SetCustomizationKind(kind);
                ImGui.SameLine();
            }
            ImGui.NewLine();
        }

        if (session.CanFanOutTextures)
        {
            DrawTextureTargetList(source);
            return;
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Race");
        ImGui.SameLine(labelWidth);
        ImGui.SetNextItemWidth(-1);
        using (var combo = ImRaii.Combo("##TargetRace", ConverterSession.RaceLabel(session.TargetRace)))
        {
            if (combo.Success)
                foreach (var race in session.AllowedTargetRaces)
                    if (ImGui.Selectable(RaceNames.Describe(race), race == session.TargetRace))
                        session.SetTargetRace(race);
        }
        Widgets.Tooltip(source.Kind is AssetKind.Face or AssetKind.Body
            ? "Races with this kind of asset. Lalafell convert only among Lalafell, and faces and skins keep their gender."
            : "Races with this kind of asset. Lalafell convert only among Lalafell.");

        // A skin has exactly one ID per race; there is nothing for the player to pick.
        if (session.TargetCustomizationKind == AssetKind.Body) return;

        var kindName = session.TargetCustomizationKind == AssetKind.VieraEar
            ? "Ears"
            : CustomizationKinds.Get(session.TargetCustomizationKind).DisplayName;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(kindName);
        ImGui.SameLine(labelWidth);
        var options = session.GameData.TryGetCustomizationOptions(session.TargetCustomizationKind, session.TargetRace);
        if (options == null)
        {
            Widgets.Loading("Loading the options players can choose");
            return;
        }

        if (options.Count == 0)
        {
            // Game data could not be read; fall back to free input.
            var value = session.TargetCustomizationId;
            ImGui.SetNextItemWidth(120f * Theme.Scale);
            if (ImGui.InputInt("##CustomizationId", ref value)) session.SetCustomizationId(value);
            Widgets.MutedWrapped("The options could not be read from the game; enter an ID manually.");
            return;
        }

        var chosen = options.FirstOrDefault(o => o.Id == session.TargetCustomizationId);
        var shown = options.Where(o => session.ShowsTarget(
                session.Modded.Customization(session.TargetCustomizationKind, session.TargetRace, o.Id),
                o.Id == session.TargetCustomizationId))
            .ToList();
        Widgets.Badge(chosen?.Label ?? $"{session.TargetOptionLabel} (not available)", chosen != null ? Theme.Success : Theme.Danger);
        ImGui.SameLine();
        var chosenModded = chosen == null ? null : session.Modded.Customization(session.TargetCustomizationKind, session.TargetRace, chosen.Id);
        var count = shown.Count < options.Count
            ? $"{options.Count} available, {options.Count - shown.Count} modded hidden"
            : $"{options.Count} available";
        var shownCount = Widgets.Truncate(count, ImGui.GetContentRegionAvail().X - Widgets.ModdedBadgeWidth(chosenModded));
        Widgets.Muted(shownCount);
        if (shownCount != count) Widgets.Tooltip(count);
        Widgets.ModdedBadge(chosenModded);

        var clanNote = ClanNote(source);
        var note = source.Kind is AssetKind.Tail or AssetKind.VieraEar
            ? "Tails and Viera ears can convert into each other." + clanNote
            : clanNote.Length > 0 ? clanNote.TrimStart() : null;
        var noteHeight = note == null ? 0
            : ImGui.CalcTextSize(note, false, ImGui.GetContentRegionAvail().X).Y + ImGui.GetStyle().ItemSpacing.Y * 2;

        using (var grid = ImRaii.Child("##IdGrid", new Vector2(-1, -noteHeight), true))
        {
            if (grid.Success && shown.Count == 0) Widgets.Muted("Every option is already modded.");
            else if (grid.Success)
            {
                var padding = ImGui.GetStyle().FramePadding.X * 2;
                var spacing = ImGui.GetStyle().ItemSpacing.X;
                var avail   = ImGui.GetContentRegionAvail().X;
                var cell    = Math.Min(avail, options.Max(o => ImGui.CalcTextSize(o.Label).X) + padding);
                var columns = Math.Max(1, (int)((avail + spacing) / (cell + spacing)));
                for (var i = 0; i < shown.Count; i++)
                {
                    var option   = shown[i];
                    var selected = option.Id == session.TargetCustomizationId;
                    var modded   = session.Modded.Customization(session.TargetCustomizationKind, session.TargetRace, option.Id);
                    if (i % columns != 0) ImGui.SameLine();
                    using (ImRaii.PushColor(ImGuiCol.Button, Theme.Accent.WithAlpha(0.6f), selected)
                               .Push(ImGuiCol.Text, Theme.Danger, modded != null))
                    {
                        if (ImGui.Button(option.Label, new Vector2(cell, 0)))
                            session.SetCustomizationId(option.Id);
                    }
                    Widgets.Tooltip(option.Clans != null ? $"Only {option.Clans} players can choose this." : null, modded);
                }
            }
        }

        if (note != null) Widgets.MutedWrapped(note);
    }

    /// <summary>
    /// What the other clan sharing the model gets, on either side (Au Ra tails, and Au Ra, Hrothgar
    /// and Viera faces), or nothing.
    /// </summary>
    private string ClanNote(DetectedItem source)
    {
        if (source.GenderRace is not { } sourceRace || !ushort.TryParse(source.ModelIdPadded, out var sourceId)) return string.Empty;
        var from = new CustomizationPathEndpoint(source.Kind, sourceRace, sourceId);
        var to = new CustomizationPathEndpoint(session.TargetCustomizationKind, session.TargetRace, (ushort)session.TargetCustomizationId);
        string Name(CustomizationPathEndpoint e) => $"{CustomizationPaths.ClanOf(e)} {CustomizationKinds.Get(e.Kind).DisplayName.ToLowerInvariant()} {e.ModelId}";
        var note = string.Empty;
        if (CustomizationPaths.OtherClan(from) is { } sourceOther)
            note += $" Only the {CustomizationPaths.ClanOf(from)} materials convert; the {Name(sourceOther)} ones are an entry of their own.";
        if (CustomizationPaths.OtherClan(to) is { } targetOther)
            note += $" {Name(targetOther)} loads the same model and gets these materials only where the game has none of its own.";
        return note;
    }
}
