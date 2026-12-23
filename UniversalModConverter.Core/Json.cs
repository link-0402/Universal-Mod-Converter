using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

/// <summary>Lenient helpers for Penumbra JSON, which may store numbers as strings.</summary>
public static class Json
{
    // JsonValue.TryGetValue<T> only succeeds for the exact CLR type a value was created
    // with, so numbers are read through their JSON text instead.
    private static string? NumberText(JsonNode? node) => node switch
    {
        JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.Number => v.ToJsonString(),
        JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.String => v.GetValue<string>(),
        _ => null,
    };

    public static bool TryGetInt(JsonNode? node, out int value)
    {
        value = 0;
        var text = NumberText(node);
        if (text == null) return false;
        if (int.TryParse(text, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out value)) return true;
        return double.TryParse(text, System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture, out var d) &&
               d == Math.Floor(d) && d is >= int.MinValue and <= int.MaxValue &&
               (value = (int)d) == value;
    }

    public static int GetInt(JsonNode? node, int fallback) => TryGetInt(node, out var value) ? value : fallback;

    public static bool TryGetULong(JsonNode? node, out ulong value)
    {
        value = 0;
        var text = NumberText(node);
        return text != null && ulong.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    public static string? GetString(JsonNode? node)
        => node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? v.GetValue<string>()
            : null;

    public static bool TryGetBool(JsonNode? node, out bool value)
    {
        value = false;
        if (node is not JsonValue v) return false;
        switch (v.GetValueKind())
        {
            case System.Text.Json.JsonValueKind.True: value = true; return true;
            case System.Text.Json.JsonValueKind.False: return true;
            default: return false;
        }
    }

    public static bool StringEquals(JsonNode? node, string expected)
        => string.Equals(GetString(node), expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes a number back in the representation (number or string) the original used.</summary>
    public static JsonNode SameKindNumber(JsonNode? original, long value)
        => original is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? JsonValue.Create(value.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : JsonValue.Create(value);
}
