using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

internal static partial class CustomizationExecutor
{
    private static void ApplyJsonChange(PlannedJsonChange jc, Action<string> log)
    {
        if (jc.Changes.Count == 0) return;

        var node = ApplyJsonChanges(File.ReadAllText(jc.FilePath), jc.Changes, out var applied)
                   ?? throw new InvalidDataException($"JSON document is empty: {jc.FilePath}");
        if (applied != jc.Changes.Count)
            throw new InvalidDataException($"Only {applied} of {jc.Changes.Count} planned JSON changes applied in {jc.FilePath}.");
        var opts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(jc.FilePath, node.ToJsonString(opts), Encoding.UTF8);
        log($"Updated JSON: {Path.GetFileName(jc.FilePath)} ({applied} changes)");
    }

    /// <summary>
    /// The JSON document <paramref name="raw"/> with <paramref name="changes"/> made to it, or null
    /// when it is empty; <paramref name="applied"/> counts the changes that could be made. The
    /// preview of a customization plan makes them in memory to see what they add up to.
    /// </summary>
    /// <param name="onConvertedOption">Told where each converted item's own option went.</param>
    internal static JsonNode? ApplyJsonChanges(string raw, IReadOnlyList<JsonFieldChange> changes, out int applied,
        Action<JsonFieldChange, ConvertedOptionOutcome>? onConvertedOption = null)
    {
        applied = 0;
        var node = ParseJson(raw);
        if (node == null) return null;
        // Key renames and copies go last so value edits can still find their original key, and the
        // converted item's own option after everything, since it moves what the others added.
        foreach (var change in changes.OrderBy(c => c.ChangeType switch
                 {
                     JsonChangeTypes.PathKey or JsonChangeTypes.PathKeyCopy or JsonChangeTypes.PathKeyRemove => 1,
                     JsonChangeTypes.ConvertedOption => 2,
                     _ => 0,
                 }))
        {
            if (change.ChangeType != JsonChangeTypes.ConvertedOption)
            {
                if (ApplyJsonChangeAtPath(node!, change)) applied++;
                continue;
            }
            if (ApplyConvertedOption(raw, ref node, change) is not { } outcome) continue;
            applied++;
            onConvertedOption?.Invoke(change, outcome);
        }
        return node;
    }

    /// <summary>A definition file's JSON, or null for one that holds only <c>null</c>.</summary>
    internal static JsonNode? ParseJson(string raw)
        => JsonNode.Parse(raw, new JsonNodeOptions { PropertyNameCaseInsensitive = false },
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

    /// <summary>What <see cref="JsonChangeTypes.ConvertedOption"/> needs: the option, and the files the conversion makes, mod-relative.</summary>
    internal sealed record ConvertedOptionData(string Name, string Description, string[] Files);

    /// <summary>
    /// Moves what the other changes added and made new into the converted item's own option. It
    /// is worked out again from the definition before (<paramref name="raw"/>) and after them, which
    /// the source's fingerprint holds to what the preview saw. Null when nothing moved.
    /// </summary>
    private static ConvertedOptionOutcome? ApplyConvertedOption(string raw, ref JsonNode? node, JsonFieldChange change)
    {
        if (node is not JsonObject json || change.Data == null ||
            JsonSerializer.Deserialize<ConvertedOptionData>(change.Data) is not { } data ||
            ParseJson(raw) is not JsonObject original) return null;
        var after = PenumbraMod.FromJson((JsonObject)json.DeepClone());
        var outcome = ConvertedOption.Move(PenumbraMod.FromJson(original), after,
            data.Files.ToHashSet(StringComparer.Ordinal), data.Name, data.Description);
        if (!outcome.Moved) return null;
        node = after.ToJson();
        return outcome;
    }

    /// <summary>Makes one change; false when what it is about is not there, or not as planned.</summary>
    private static bool ApplyJsonChangeAtPath(JsonNode root, JsonFieldChange change)
    {
        try
        {
            switch (change.ChangeType)
            {
                case JsonChangeTypes.ManipulationInsert: return InsertManipulation(root, change);
                case JsonChangeTypes.DependencyFiles:    return AddRedirects(root, change, "Files");
                case JsonChangeTypes.DependencySwaps:    return AddRedirects(root, change, "FileSwaps");
            }

            var path = change.JsonPath;
            if (!path.StartsWith("<root>")) return false;
            path = path[6..]; // strip "<root>"

            bool isKeyChange = path.EndsWith("[key]");
            if (isKeyChange) path = path[..^5];

            var segments = ParseJsonPath(path);
            if (segments.Count == 0) return false;

            // Navigate to the parent
            JsonNode? current = root;
            for (int i = 0; i < segments.Count - 1; i++)
            {
                var seg = segments[i];
                current = seg.Kind switch
                {
                    PathSegKind.Property => (current as JsonObject)?[seg.Name],
                    PathSegKind.Index    => (current as JsonArray)?[seg.Index],
                    PathSegKind.Key      => (current as JsonObject)?[seg.Name],
                    _ => null,
                };
                if (current == null) return false;
            }

            var last = segments[^1];
            // A text in a list, such as one of the mod's tags.
            if (last.Kind == PathSegKind.Index)
            {
                if (current is not JsonArray list || Replaced(list[last.Index]!, change) is not { } text) return false;
                list[last.Index] = text;
                return true;
            }
            if (current is not JsonObject parent) return false;
            if (isKeyChange) return parent[last.Name] is JsonObject redirects && ChangeKey(redirects, change);
            if (parent[last.Name] is not { } value) return false;
            switch (change.ChangeType)
            {
                case JsonChangeTypes.NumericId when last.Kind == PathSegKind.Property:       return ReplaceId(parent, last.Name, value, change);
                case JsonChangeTypes.NumericIdString when last.Kind == PathSegKind.Property: return ReplaceIdText(parent, last.Name, value, change);
            }
            if (Replaced(value, change) is not { } replaced) return false;
            parent[last.Name] = replaced;
            return true;
        }
        catch { return false; }
    }

    private static bool InsertManipulation(JsonNode root, JsonFieldChange change)
    {
        if (Container(root, change.JsonPath) is not { } target) return false;
        if (target["Manipulations"] is not JsonArray manipulations)
            target["Manipulations"] = manipulations = new JsonArray();
        var manipulation = (JsonObject)JsonNode.Parse(change.NewValue)!;
        var identity = GearManipulations.Identity(manipulation);
        if (!manipulations.OfType<JsonObject>().Any(m => GearManipulations.Identity(m) == identity))
            manipulations.Add(manipulation);
        return true;
    }

    /// <summary>Adds to the exact option containing the model, or to Default, and never over a redirect that is there.</summary>
    /// <param name="dictionary">What they are added to: the option's Files or FileSwaps.</param>
    private static bool AddRedirects(JsonNode root, JsonFieldChange change, string dictionary)
    {
        if (Container(root, change.JsonPath) is not { } container) return false;
        if (container[dictionary] is not JsonObject redirects) container[dictionary] = redirects = new JsonObject();
        foreach (var (key, value) in JsonNode.Parse(change.NewValue)!.AsObject())
        {
            if (redirects.ContainsKey(key)) return false;
            redirects[key] = value?.DeepClone();
        }
        return true;
    }

    private static bool ChangeKey(JsonObject redirects, JsonFieldChange change)
    {
        if (redirects.Select(r => r.Key).FirstOrDefault(k => string.Equals(k, change.OldValue, StringComparison.OrdinalIgnoreCase))
            is not { } key) return false;
        var value = redirects[key];
        // Keys under shared material roots are copied: other customizations still load them.
        if (change.ChangeType == JsonChangeTypes.PathKeyCopy)
        {
            redirects[change.NewValue] = value?.DeepClone();
            return true;
        }
        redirects.Remove(key);
        // Keys nothing loads once the conversion is done go.
        if (change.ChangeType != JsonChangeTypes.PathKeyRemove) redirects[change.NewValue] = value;
        return true;
    }

    private static bool ReplaceId(JsonObject parent, string name, JsonNode value, JsonFieldChange change)
    {
        if (value.GetValue<int>() != int.Parse(change.OldValue)) return false;
        parent[name] = int.Parse(change.NewValue);
        return true;
    }

    /// <summary>SetId/PrimaryId serialised as a quoted string keeps that format.</summary>
    private static bool ReplaceIdText(JsonObject parent, string name, JsonNode value, JsonFieldChange change)
    {
        if (!int.TryParse(value.GetValue<string>(), out var id) || id != int.Parse(change.OldValue)) return false;
        parent[name] = change.NewValue;
        return true;
    }

    /// <summary>A text with the change made, or null when it does not hold what the change replaces.</summary>
    private static string? Replaced(JsonNode value, JsonFieldChange change)
    {
        var text = value.GetValue<string>();
        var replaced = text.Replace(change.OldValue, change.NewValue, StringComparison.OrdinalIgnoreCase);
        return replaced == text ? null : replaced;
    }

    /// <summary>
    /// The container a change adds to, created if needed (Penumbra 1.7 omits DefaultData when the
    /// default option is empty).
    /// </summary>
    private static JsonObject? Container(JsonNode root, string path)
    {
        JsonNode? container = root;
        foreach (var segment in ParseJsonPath(path[6..]))
        {
            if (segment.Kind == PathSegKind.Property && container is JsonObject parent)
            {
                // Only a missing container is created; Groups is an array on the way to an option.
                var child = parent[segment.Name];
                if (child == null) parent[segment.Name] = child = new JsonObject();
                container = child;
            }
            else container = segment.Kind == PathSegKind.Index ? (container as JsonArray)?[segment.Index] : null;
        }
        return container as JsonObject;
    }

    private enum PathSegKind { Property, Index, Key }

    private record PathSeg(PathSegKind Kind, string Name, int Index);

    private static List<PathSeg> ParseJsonPath(string path)
    {
        var segs = new List<PathSeg>();
        int i    = 0;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                i++;
                int start = i;
                while (i < path.Length && path[i] != '.' && path[i] != '[') i++;
                if (i > start)
                    segs.Add(new PathSeg(PathSegKind.Property, path[start..i], 0));
            }
            else if (path[i] == '[')
            {
                i++;
                int start = i;
                // A redirect's game path comes last, and may hold any sign, brackets too.
                var isGamePath = segs is [.., { Kind: PathSegKind.Property, Name: "Files" or "FileSwaps" }];
                i = isGamePath ? path.LastIndexOf(']') : path.IndexOf(']', i);
                if (i < start) i = path.Length;
                var inner = path[start..i];
                i++; // skip ']'
                if (!isGamePath && int.TryParse(inner, out int idx))
                    segs.Add(new PathSeg(PathSegKind.Index, string.Empty, idx));
                else
                    segs.Add(new PathSeg(PathSegKind.Key, inner, 0));
            }
            else i++;
        }
        return segs;
    }
}
