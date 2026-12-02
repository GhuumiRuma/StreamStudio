using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Engine.Contracts.Json;

/// <summary>
/// Reads one field of a JSON object, never throwing for a field that's missing or holds something unexpected. The
/// readers differ in what they give back then, so each caller picks the one whose answer it relies on. Anything that
/// isn't an object has no fields.
/// </summary>
public static class JsonRead
{
    /// <summary>The field's string; null when it's missing or anything else.</summary>
    public static string? String(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    /// <summary>Like <see cref="String(JsonElement, string)"/>, but "" instead of null.</summary>
    public static string StringOrEmpty(JsonElement element, string name) => String(element, name) ?? string.Empty;

    /// <summary>The field's string when it has more than spaces in it; null otherwise.</summary>
    public static string? NonBlankString(JsonElement element, string name) =>
        String(element, name) is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>The field as text: a string as it is, a number, true, false, an object or an array as its JSON; null when it's missing or null.</summary>
    public static string? Text(JsonElement element, string name) => Field(element, name) is { } value
        ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => value.GetRawText(),
        }
        : null;

    /// <summary>
    /// The field as <see cref="JsonElement.ToString"/> writes it: a string as it is, null as "", true and false as "True"
    /// and "False", anything else as its JSON. Null only when it's missing.
    /// </summary>
    public static string? AsString(JsonElement element, string name) =>
        Field(element, name) is { } value ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString() : null;

    /// <summary>True only when the field is JSON true.</summary>
    public static bool IsTrue(JsonElement element, string name) => Field(element, name) is { ValueKind: JsonValueKind.True };

    /// <summary>The field's true or false; null when it's missing or anything else.</summary>
    public static bool? Bool(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } value ? value.GetBoolean() : null;

    /// <summary>A whole number that fits an int (1.0 doesn't count); null for anything else.</summary>
    public static int? Int(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : null;

    /// <summary>A finite number rounded to the nearest int (halves to even) and kept within an int's range; null for anything else.</summary>
    public static int? RoundedInt(JsonElement element, string name) =>
        Double(element, name) is { } number ? (int)Math.Round(Math.Clamp(number, int.MinValue, int.MaxValue)) : null;

    /// <summary>A whole number that fits a long; null for anything else.</summary>
    public static long? Long(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : null;

    /// <summary>A finite number; null for anything else.</summary>
    public static double? Double(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    /// <summary>The field's string; null when it's missing or anything else.</summary>
    public static string? String(JsonObject? obj, string name) =>
        obj?[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    /// <summary>The field's true or false; null when it's missing or anything else.</summary>
    public static bool? Bool(JsonObject? obj, string name) => obj?[name] is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        }
        : null;

    /// <summary>A whole number that fits an int (1.0 doesn't count); null for anything else.</summary>
    public static int? Int(JsonObject? obj, string name) => obj?[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    /// <summary>A whole number that fits a long; null for anything else.</summary>
    public static long? Long(JsonObject? obj, string name) => obj?[name] is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;

    /// <summary>A number; null for anything else.</summary>
    public static double? Double(JsonObject? obj, string name) => obj?[name] is JsonValue value && value.TryGetValue<double>(out var number) ? number : null;

    /// <summary>A whole number that fits a long, even one written with a point (7.0 counts); null for anything else.</summary>
    public static long? WholeLong(JsonObject? obj, string name)
    {
        if (obj?[name] is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        if (value.TryGetValue(out int small))
        {
            return small;
        }

        if (value.TryGetValue(out uint unsigned))
        {
            return unsigned;
        }

        if (value.TryGetValue(out long whole))
        {
            return whole;
        }

        return value.TryGetValue(out double number) && double.IsFinite(number) && Math.Floor(number) == number &&
            number is >= long.MinValue and <= long.MaxValue
            ? (long)number
            : null;
    }

    /// <summary>Like <see cref="WholeLong"/>, but only a number that fits an int.</summary>
    public static int? WholeInt(JsonObject? obj, string name) =>
        WholeLong(obj, name) is { } number && number is >= int.MinValue and <= int.MaxValue ? (int)number : null;

    private static JsonElement? Field(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;
}
