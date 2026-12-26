using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public static class ModGroupPruning
{
    /// <summary>
    /// Removes groups, and options of the other groups (see <see cref="RemoveEmptyOptions"/>), that
    /// ended up without data. An IMC group holds no files but changes an
    /// item's metadata, so it stays only when a conversion retargeted it: one still exactly as
    /// it is in <paramref name="source"/> is about an item the new mod does not carry. Deciding
    /// that here, once every conversion of a run has planned, leaves the groups untouched while
    /// they plan, so no conversion appears to change a group it has no part in. Groups
    /// referenced by the conditions or parent links of kept groups stay, because Penumbra
    /// refuses mods with dangling GUIDs.
    /// </summary>
    /// <param name="kept">
    /// IMC groups (serialized) that stay although unchanged: a race conversion keeps the item they
    /// are about (see <see cref="ModPlanContext.KeepGroup"/>).
    /// </param>
    public static void Prune(PenumbraMod result, PenumbraMod source, Action<PlanChange>? report = null,
        IReadOnlySet<string>? kept = null)
    {
        var untouched = source.Groups.Where(g => g.IsImc).Select(g => PenumbraMod.Serialize(g.Node))
            .Where(g => kept?.Contains(g) != true)
            .ToHashSet(StringComparer.Ordinal);
        var keep = result.Groups.Where(g => g.IsImc
            ? !untouched.Contains(PenumbraMod.Serialize(g.Node))
            : g.Containers.Any(c => !c.IsEmpty)).ToHashSet();
        var changed = true;
        while (changed)
        {
            changed = false;
            var referenced = new HashSet<Guid>();
            foreach (var group in keep) CollectReferences(group.Node, referenced, topLevel: true);
            foreach (var group in result.Groups)
            {
                if (keep.Contains(group)) continue;
                var ids = group.Options.Select(o => Json.GetString(o["Id"])).Append(Json.GetString(group.Node["Id"]));
                if (!ids.Any(id => Guid.TryParse(id, out var guid) && referenced.Contains(guid))) continue;
                keep.Add(group);
                changed = true;
            }
        }

        foreach (var group in result.Groups.Where(g => !keep.Contains(g)))
            report?.Invoke(new PlanChange("Group", group.Name, "option group", LeftOut));
        result.Groups.RemoveAll(g => !keep.Contains(g));
        RemoveEmptyOptions(result, source, report);
        UnwrapLoneOption(result, source, report);
    }

    private const string LeftOut = "not included (nothing converted is in it)";

    /// <summary>
    /// Moves an option that is all the mod holds into Default and removes its group: switching it
    /// does what enabling the mod does, and its name is about what the option was in the source.
    /// A group the conversion made itself stays, as the choice it was asked for.
    /// </summary>
    private static void UnwrapLoneOption(PenumbraMod result, PenumbraMod source, Action<PlanChange>? report)
    {
        if (!result.Default.IsEmpty || result.Groups is not [var group] || !group.IsSingle && !group.IsMulti ||
            group.Containers.Where(o => !o.IsEmpty).ToList() is not [var lone] ||
            !source.Groups.Any(g => g.Index == group.Index && g.Name == group.Name))
            return;
        foreach (var property in new[] { "Files", "FileSwaps", "Manipulations" })
            if (lone.Node[property] is { } data)
            {
                lone.Node.Remove(property);
                result.Default.Node[property] = data;
            }
        result.Groups.Clear();
        report?.Invoke(new PlanChange("Group", group.Name, "option group", $"no group: all the mod holds is from '{lone.Label}', now in Default"));
    }

    /// <summary>
    /// Removes the options that hold nothing from the groups that hold something. A single-select
    /// group keeps one of them, because choosing it switches the group off: one that was empty in
    /// <paramref name="source"/> already if there is one, and rather its default. Options that a
    /// condition or parent link names stay (Penumbra refuses dangling GUIDs), and so do a combining
    /// group's, whose containers are combinations of all of them.
    /// </summary>
    private static void RemoveEmptyOptions(PenumbraMod result, PenumbraMod source, Action<PlanChange>? report)
    {
        var referenced = new HashSet<Guid>();
        foreach (var group in result.Groups) CollectReferences(group.Node, referenced, topLevel: true);
        foreach (var group in result.Groups.Where(g => g.IsSingle || g.IsMulti))
        {
            var options = group.Containers.ToList();
            if (options.All(o => o.IsEmpty)) continue;
            Json.TryGetULong(group.Node["DefaultSettings"], out var defaults);
            var chosen = group.IsSingle ? options.ElementAtOrDefault((int)Math.Min(defaults, int.MaxValue)) : null;
            var off = group.IsSingle
                ? options.Where(o => o.IsEmpty).OrderByDescending(WasEmpty).ThenByDescending(o => o == chosen).FirstOrDefault()
                : null;
            var stay = options.Where(o => !o.IsEmpty || o == off ||
                Guid.TryParse(Json.GetString(o.Node["Id"]), out var id) && referenced.Contains(id)).ToList();
            if (stay.Count == options.Count) continue;

            if (chosen != null) defaults = (ulong)stay.IndexOf(stay.Contains(chosen) ? chosen : off!);
            else if (group.IsMulti)
            {
                var moved = 0UL;
                for (var i = 0; i < Math.Min(stay.Count, 64); i++)
                    if (options.IndexOf(stay[i]) is var old and < 64 && (defaults >> old & 1) != 0) moved |= 1UL << i;
                defaults = moved;
            }
            else defaults = 0;
            group.Node["DefaultSettings"] = defaults;
            foreach (var option in options.Except(stay))
            {
                report?.Invoke(new PlanChange("Group", option.Label, "option", LeftOut));
                group.RemoveOption(option);
            }
        }

        // An option new in the result has no counterpart and is as empty as it was made.
        bool WasEmpty(ModContainer option)
            => source.Containers.FirstOrDefault(c => c.Address == option.Address && c.Label == option.Label)?.IsEmpty ?? true;
    }

    /// <summary>
    /// Removes the group whose definition is <paramref name="group"/> from <paramref name="result"/>
    /// when a conversion left every option of it empty, unless another group's condition or parent
    /// link names it (Penumbra refuses dangling GUIDs). Returns the removed group's name, or null.
    /// </summary>
    public static string? RemoveEmptied(PenumbraMod result, JsonObject group)
    {
        if (result.Groups.FirstOrDefault(g => ReferenceEquals(g.Node, group)) is not { } emptied ||
            emptied.IsImc || emptied.Containers.Any(c => !c.IsEmpty))
            return null;
        var referenced = new HashSet<Guid>();
        foreach (var other in result.Groups.Where(g => g != emptied)) CollectReferences(other.Node, referenced, topLevel: true);
        var ids = emptied.Options.Select(o => Json.GetString(o["Id"])).Append(Json.GetString(emptied.Node["Id"]));
        if (ids.Any(id => Guid.TryParse(id, out var guid) && referenced.Contains(guid))) return null;
        result.Groups.Remove(emptied);
        return emptied.Name;
    }

    private static void CollectReferences(JsonNode? node, HashSet<Guid> output, bool topLevel)
    {
        if (node is not JsonObject obj) return;
        if (Guid.TryParse(Json.GetString(obj["ParentSetting"]), out var parent)) output.Add(parent);
        CollectGuids(obj["Condition"], output);
        if (topLevel && obj["Options"] is JsonArray options)
            foreach (var option in options) CollectReferences(option, output, false);
    }

    private static void CollectGuids(JsonNode? node, HashSet<Guid> output)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (_, value) in obj) CollectGuids(value, output);
                break;
            case JsonArray array:
                foreach (var value in array) CollectGuids(value, output);
                break;
            case JsonValue value when Guid.TryParse(Json.GetString(value), out var guid):
                output.Add(guid);
                break;
        }
    }
}
