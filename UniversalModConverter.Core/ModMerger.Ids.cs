using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public static partial class ModMerger
{
    private sealed partial class Builder
    {
        // Groups and options carry GUIDs that conditions and parent links refer to. Two packs
        // cut from the same mod share them, so an appended copy may need new ones, and whatever
        // referred to a merged option must now refer to the option it was merged into.

        private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);

        private void CollectIds()
        {
            foreach (var group in _result.Groups)
            {
                if (Json.GetString(group.Node["Id"]) is { } id) _ids.Add(id);
                foreach (var option in group.Options)
                    if (Json.GetString(option["Id"]) is { } optionId) _ids.Add(optionId);
            }
        }

        private void FreshId(JsonObject node)
        {
            if (Json.GetString(node["Id"]) is not { } id) return;
            if (_ids.Add(id)) return;
            var fresh = Guid.NewGuid().ToString();
            _idRemap[id] = fresh;
            node["Id"] = fresh;
            _ids.Add(fresh);
        }

        /// <summary>Points references to the top pack's <paramref name="from"/> at the lower pack's <paramref name="to"/>, which gets an ID when it has none.</summary>
        private void MapId(JsonObject from, JsonObject to)
        {
            if (Json.GetString(from["Id"]) is not { } source) return;
            if (Json.GetString(to["Id"]) is not { } target)
            {
                to["Id"] = source;
                FreshId(to);
                return;
            }
            if (!string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) _idRemap[source] = target;
        }

        /// <summary>Gives a copy of a group or option of the top pack the ID of the lower pack's it replaces, or one nothing else has.</summary>
        private void TakeId(JsonObject copy, JsonObject? replaced)
        {
            if (Json.GetString(replaced?["Id"]) is not { } id)
            {
                FreshId(copy);
                return;
            }
            if (Json.GetString(copy["Id"]) is { } own && !string.Equals(own, id, StringComparison.OrdinalIgnoreCase)) _idRemap[own] = id;
            copy["Id"] = id;
        }

        private void RemapReferences()
        {
            foreach (var node in _result.Groups.SelectMany(g => g.Options.Prepend(g.Node)))
            {
                var ids = _topNodes.Contains(node) ? _idRemap : _baseIdRemap;
                if (ids.Count == 0) continue;
                Remap(node["ParentSetting"], v => node["ParentSetting"] = v, ids);
                RemapTree(node["Condition"], ids);
            }
        }

        private static void RemapTree(JsonNode? node, Dictionary<string, string> ids)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var key in obj.Select(p => p.Key).ToList())
                    {
                        if (obj[key] is JsonValue) Remap(obj[key], v => obj[key] = v, ids);
                        else RemapTree(obj[key], ids);
                    }
                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        var index = i;
                        if (array[i] is JsonValue) Remap(array[i], v => array[index] = v, ids);
                        else RemapTree(array[i], ids);
                    }
                    break;
            }
        }

        private static void Remap(JsonNode? value, Action<string> set, Dictionary<string, string> ids)
        {
            if (Json.GetString(value) is { } text && ids.TryGetValue(text, out var mapped)) set(mapped);
        }
    }
}
