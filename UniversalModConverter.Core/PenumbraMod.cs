using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

/// <summary>
/// A mod written in the pre-1.7 Penumbra layout, which this converter no longer reads.
/// Its message is written for the user and needs no further explanation.
/// </summary>
public sealed class OutdatedModFormatException(string message) : IOException(message);

/// <summary>Stable address of a data container: group index (-1 = default) and container index.</summary>
public readonly record struct ContainerAddress(int Group, int Index)
{
    public static ContainerAddress Default { get; } = new(-1, -1);
    public bool IsDefault => Group < 0;
}

/// <summary>
/// An editable, lossless view of a Penumbra mod definition. Unknown properties are kept
/// untouched; only the Files, FileSwaps and Manipulations of containers are interpreted.
/// </summary>
public sealed class PenumbraMod
{
    /// <summary>
    /// The only layout this converter reads or writes: every container lives in meta.json
    /// under <c>DefaultData</c> and <c>Groups</c>, and groups and options carry GUIDs.
    /// Penumbra migrated every installed mod to it on the 1.7 release.
    /// </summary>
    public const int UnifiedFileVersion = 4;

    public const string MetaFileName = "meta.json";

    internal static readonly JsonDocumentOptions ReadOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        // A JsonObject only notices a property written twice when it is first used, far from the file;
        // refusing it while parsing says which file is wrong.
        AllowDuplicateProperties = false,
    };

    private static readonly JsonWriterOptions WriteOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private PenumbraMod(JsonObject meta, JsonObject defaultNode, List<ModGroup> groups)
    {
        Meta = meta;
        Groups = groups;
        Default = new ModContainer(defaultNode, null, ContainerAddress.Default);
    }

    /// <summary>meta.json without the DefaultData and Groups properties.</summary>
    public JsonObject Meta { get; }

    public ModContainer Default { get; }

    public List<ModGroup> Groups { get; }

    public string Name => Json.GetString(Meta["Name"]) ?? string.Empty;

    /// <summary>Default container followed by every option/combination container.</summary>
    public IEnumerable<ModContainer> Containers => Groups.SelectMany(g => g.Containers).Prepend(Default);

    public ModContainer GetContainer(ContainerAddress address)
        => address.IsDefault ? Default : Groups[address.Group].Containers[address.Index];

    // ── Loading ──────────────────────────────────────────────────────────────

    public static bool IsModDirectory(string directory, out string error)
    {
        error = string.Empty;
        if (!System.IO.Directory.Exists(directory))
        {
            error = $"Directory not found: {directory}";
            return false;
        }

        if (!File.Exists(Path.Combine(directory, MetaFileName)))
        {
            error = $"No {MetaFileName} found in {directory}; this is not a Penumbra mod folder.";
            return false;
        }

        return true;
    }

    public static PenumbraMod Load(string directory) => FromJson(ParseObject(Path.Combine(directory, MetaFileName)));

    /// <summary>
    /// The mod a meta.json holds, read from <paramref name="meta"/>, which becomes part of the
    /// mod: its DefaultData and Groups are taken out of it.
    /// </summary>
    public static PenumbraMod FromJson(JsonObject meta)
    {
        var version = Json.GetInt(meta["FileVersion"], 0);
        if (version > UnifiedFileVersion)
            throw new InvalidDataException(
                $"Mod metadata version {version} is newer than the supported version {UnifiedFileVersion}.");
        if (version < UnifiedFileVersion)
            throw new OutdatedModFormatException(
                "This mod still uses the pre-1.7 Penumbra layout. Open it in Penumbra once so it is updated, " +
                "then convert it.");

        var defaultNode = Detach(meta, "DefaultData") as JsonObject ?? new JsonObject();
        var groups = new List<ModGroup>();
        if (Detach(meta, "Groups") is JsonArray array)
        {
            var nodes = array.ToList();
            array.Clear();
            foreach (var node in nodes)
                if (node is JsonObject group)
                    groups.Add(new ModGroup(group, groups.Count));
        }

        return new PenumbraMod(meta, defaultNode, groups);
    }

    /// <summary>The JSON files that define this mod's data (used for fingerprinting).</summary>
    public static IReadOnlyList<string> DefinitionFiles(string directory)
        => [Path.Combine(directory, MetaFileName)];

    internal static JsonObject ParseObject(string path)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(File.ReadAllText(path), new JsonNodeOptions(), ReadOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is not valid JSON: {ex.Message}", ex);
        }

        return node as JsonObject ?? throw new InvalidDataException($"{Path.GetFileName(path)} must contain a JSON object.");
    }

    private static JsonNode? Detach(JsonObject obj, string property)
    {
        if (!obj.TryGetPropertyValue(property, out var value)) return null;
        obj.Remove(property);
        return value;
    }

    // ── Construction / cloning ──────────────────────────────────────────────

    /// <summary>A deep copy whose containers have the same addresses as this mod's.</summary>
    public PenumbraMod Clone()
    {
        var groups = Groups.Select((g, i) => new ModGroup((JsonObject)g.Node.DeepClone(), i)).ToList();
        return new PenumbraMod((JsonObject)Meta.DeepClone(), (JsonObject)Default.Node.DeepClone(), groups);
    }

    /// <summary>
    /// A copy of this mod with the same groups and options but empty containers. Used as
    /// the skeleton for a new mod so option IDs, conditions and default settings survive.
    /// </summary>
    public PenumbraMod CloneStructure()
    {
        var clone = Clone();
        foreach (var container in clone.Containers) container.Clear();
        return clone;
    }

    // ── Snapshots ───────────────────────────────────────────────────────────

    /// <summary>
    /// The definition as text, so a change to it can be undone. Used when several conversions
    /// build one mod together and one of them turns out to conflict with an earlier one: its
    /// edits have to come back out without disturbing the edits that were accepted.
    /// </summary>
    public ModSnapshot Snapshot()
        => new(Serialize(Meta), Serialize(Default.Node), Groups.Select(g => Serialize(g.Node)).ToList());

    /// <summary>
    /// Puts the definition back to <paramref name="snapshot"/>. The <see cref="Meta"/> and
    /// <see cref="Default"/> objects are refilled rather than replaced, and the groups go back
    /// into the same list, so every <see cref="ContainerAddress"/> handed out so far still
    /// resolves.
    /// </summary>
    public void Restore(ModSnapshot snapshot)
    {
        Refill(Meta, snapshot.Meta);
        Refill(Default.Node, snapshot.Default);
        Groups.Clear();
        foreach (var text in snapshot.Groups)
            Groups.Add(new ModGroup(ParseText(text), Groups.Count));
    }

    private static void Refill(JsonObject target, string json)
    {
        target.Clear();
        var parsed = ParseText(json);
        // A JSON node has one parent, so each value is detached before it is re-parented.
        foreach (var key in parsed.Select(property => property.Key).ToList())
        {
            var value = parsed[key];
            parsed.Remove(key);
            target[key] = value;
        }
    }

    private static JsonObject ParseText(string json)
        => JsonNode.Parse(json, new JsonNodeOptions(), ReadOptions) as JsonObject
           ?? throw new InvalidDataException("A mod snapshot must hold a JSON object.");

    // ── Saving ──────────────────────────────────────────────────────────────

    /// <summary>Writes the definition files for this mod into <paramref name="directory"/>.</summary>
    public void Save(string directory)
        => WriteJson(Path.Combine(directory, MetaFileName), writer =>
        {
            writer.WriteStartObject();
            foreach (var (key, value) in Meta)
            {
                writer.WritePropertyName(key);
                WriteNode(writer, value);
            }

            if (!Default.IsEmpty)
            {
                writer.WritePropertyName("DefaultData");
                Default.Node.WriteTo(writer);
            }

            if (Groups.Count > 0)
            {
                writer.WriteStartArray("Groups");
                foreach (var group in Groups) group.Node.WriteTo(writer);
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });

    /// <summary>The definition as the meta.json <see cref="Save"/> writes, as a copy.</summary>
    public JsonObject ToJson()
    {
        var json = new JsonObject();
        foreach (var (key, value) in Meta) json[key] = value?.DeepClone();
        if (!Default.IsEmpty) json["DefaultData"] = Default.Node.DeepClone();
        if (Groups.Count > 0) json["Groups"] = new JsonArray([.. Groups.Select(g => (JsonNode)g.Node.DeepClone())]);
        return json;
    }

    private static void WriteNode(Utf8JsonWriter writer, JsonNode? value)
    {
        if (value == null) writer.WriteNullValue();
        else value.WriteTo(writer);
    }

    private static void WriteJson(string path, Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriteOptions))
            write(writer);
        File.WriteAllBytes(path, stream.ToArray());
    }

    public static string Serialize(JsonNode node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriteOptions))
            node.WriteTo(writer);
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

/// <summary>A mod definition captured as text, for <see cref="PenumbraMod.Restore"/>.</summary>
public sealed record ModSnapshot(string Meta, string Default, IReadOnlyList<string> Groups);

public sealed class ModGroup
{
    /// <summary>
    /// The empty option every single-select group the converter creates starts with. Such a group
    /// always has one option selected, so without it the group could never be switched off.
    /// </summary>
    public const string OffOptionName = "-";

    internal ModGroup(JsonObject node, int index)
    {
        Node = node;
        Index = index;
        var list = new List<ModContainer>();
        var array = IsCombining ? node["Containers"] as JsonArray
            : IsImc ? null
            : node["Options"] as JsonArray;
        if (array != null)
            for (var i = 0; i < array.Count; i++)
                if (array[i] is JsonObject container)
                    list.Add(new ModContainer(container, this, new ContainerAddress(index, list.Count)));
        Containers = list;
    }

    public JsonObject Node { get; }

    public int Index { get; }

    public string Type => Json.GetString(Node["Type"]) ?? "Single";

    public string Name => Json.GetString(Node["Name"]) ?? string.Empty;

    public bool IsSingle => Type.Equals("Single", StringComparison.OrdinalIgnoreCase);

    public bool IsMulti => Type.Equals("Multi", StringComparison.OrdinalIgnoreCase);

    public bool IsImc => Type.Equals("Imc", StringComparison.OrdinalIgnoreCase);

    public bool IsCombining => Type.Equals("Combining", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The data containers of this group: options for Single/Multi groups, the 2^n
    /// combination containers for Combining groups, and none for IMC groups.
    /// </summary>
    public IReadOnlyList<ModContainer> Containers { get; }

    public IEnumerable<JsonObject> Options
        => (Node["Options"] as JsonArray)?.OfType<JsonObject>() ?? [];
}

public sealed class ModContainer
{
    internal ModContainer(JsonObject node, ModGroup? group, ContainerAddress address)
    {
        Node = node;
        Group = group;
        Address = address;
    }

    public JsonObject Node { get; }

    public ModGroup? Group { get; }

    public ContainerAddress Address { get; }

    public string Label
    {
        get
        {
            if (Group == null) return "Default";
            var name = Json.GetString(Node["Name"]);
            return $"{Group.Name} / {(string.IsNullOrEmpty(name) ? $"#{Address.Index + 1}" : name)}";
        }
    }

    public JsonObject? Files => Node["Files"] as JsonObject;

    public JsonObject? FileSwaps => Node["FileSwaps"] as JsonObject;

    public JsonArray? Manipulations => Node["Manipulations"] as JsonArray;

    public bool IsEmpty => (Files?.Count ?? 0) == 0 && (FileSwaps?.Count ?? 0) == 0 && (Manipulations?.Count ?? 0) == 0;

    public JsonObject GetOrCreateFiles() => GetOrCreate("Files", () => new JsonObject());

    public JsonObject GetOrCreateFileSwaps() => GetOrCreate("FileSwaps", () => new JsonObject());

    public JsonArray GetOrCreateManipulations() => GetOrCreate("Manipulations", () => new JsonArray());

    public void Clear()
    {
        Node.Remove("Files");
        Node.Remove("FileSwaps");
        Node.Remove("Manipulations");
    }

    /// <summary>Iterates Files entries as (key, relative local path).</summary>
    public IEnumerable<(string Key, string Local)> FileEntries()
    {
        if (Files is not { } files) yield break;
        foreach (var (key, value) in files)
            if (Json.GetString(value) is { Length: > 0 } local)
                yield return (key, local);
    }

    public IEnumerable<(string Key, string Target)> SwapEntries()
    {
        if (FileSwaps is not { } swaps) yield break;
        foreach (var (key, value) in swaps)
            if (Json.GetString(value) is { Length: > 0 } target)
                yield return (key, target);
    }

    /// <summary>The manipulations, leaving out anything in the list that is no manipulation at all.</summary>
    public IEnumerable<JsonObject> ManipulationEntries() => Manipulations?.OfType<JsonObject>() ?? [];

    private T GetOrCreate<T>(string property, Func<T> create) where T : JsonNode
    {
        if (Node[property] is T existing) return existing;
        var created = create();
        Node[property] = created;
        return created;
    }
}

/// <summary>Normalization shared by every game-path comparison.</summary>
public static class GamePath
{
    public static string Normalize(string path)
        => path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();

    /// <summary>Normalizes a mod-relative local path for case-insensitive comparisons.</summary>
    public static string NormalizeLocal(string path)
    {
        var normalized = path.Replace('/', '\\').Trim();
        while (normalized.StartsWith(".\\", StringComparison.Ordinal)) normalized = normalized[2..];
        return normalized.TrimStart('\\').ToLowerInvariant();
    }

    /// <summary>Local paths are written the way Penumbra writes them on Windows.</summary>
    public static string ToLocal(string path) => path.Replace('/', '\\').TrimStart('\\');

    /// <summary>
    /// The key of a Files or FileSwaps object that names <paramref name="gamePath"/>, however
    /// either is written; null when there is none.
    /// </summary>
    public static string? FindKey(JsonObject redirects, string gamePath)
    {
        var normalized = Normalize(gamePath);
        foreach (var (key, _) in redirects)
            if (Normalize(key) == normalized) return key;
        return null;
    }
}
