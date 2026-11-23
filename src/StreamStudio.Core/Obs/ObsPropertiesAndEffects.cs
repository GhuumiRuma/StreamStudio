using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.FaceLooks;

namespace StreamStudio.Core.Obs;

public sealed record ObsPropertyForm(string SourceName, string? FilterName, string Kind, IReadOnlyList<ObsPropertyField> Properties)
{
    public static ObsPropertyForm FromJson(JsonElement response)
    {
        static string ReadString(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
        var properties = response.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Select(ObsPropertyField.FromJson).ToArray()
            : [];
        return new ObsPropertyForm(ReadString(response, "sourceName"), ReadString(response, "filterName") is { Length: > 0 } f ? f : null, ReadString(response, "kind"), properties);
    }
}

public sealed record ObsPropertyField(
    string Name,
    string Label,
    string Type,
    bool Visible,
    bool Enabled,
    JsonElement? Value,
    JsonElement? DefaultValue,
    double? Min,
    double? Max,
    double? Step,
    string? Suffix,
    bool Slider,
    bool Password,
    bool Multiline,
    bool Info,
    string? PathType,
    string? Filter,
    string? DefaultPath,
    string? ListType,
    string? ListFormat,
    IReadOnlyList<ObsPropertyListItem> Items,
    IReadOnlyList<ObsPropertyField> Children,
    bool Checkable,
    bool Checked)
{
    public static ObsPropertyField FromJson(JsonElement e)
    {
        static string ReadString(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
        static string? ReadMaybeString(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static bool ReadBool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False && v.GetBoolean();
        static double? ReadDouble(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
        static JsonElement? CloneValue(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Undefined ? v.Clone() : null;
        var items = e.TryGetProperty("items", out var its) && its.ValueKind == JsonValueKind.Array ? its.EnumerateArray().Select(ObsPropertyListItem.FromJson).ToArray() : [];
        var children = e.TryGetProperty("children", out var kids) && kids.ValueKind == JsonValueKind.Array ? kids.EnumerateArray().Select(FromJson).ToArray() : [];
        return new ObsPropertyField(
            ReadString(e, "name"),
            ReadString(e, "label"),
            ReadString(e, "type"),
            !e.TryGetProperty("visible", out var visible) || visible.GetBoolean(),
            !e.TryGetProperty("enabled", out var enabled) || enabled.GetBoolean(),
            CloneValue(e, "value"),
            CloneValue(e, "defaultValue"),
            ReadDouble(e, "min"),
            ReadDouble(e, "max"),
            ReadDouble(e, "step"),
            ReadMaybeString(e, "suffix"),
            ReadBool(e, "slider"),
            ReadBool(e, "password"),
            ReadBool(e, "multiline"),
            ReadBool(e, "info"),
            ReadMaybeString(e, "pathType"),
            ReadMaybeString(e, "filter"),
            ReadMaybeString(e, "defaultPath"),
            ReadMaybeString(e, "listType"),
            ReadMaybeString(e, "listFormat"),
            items,
            children,
            ReadBool(e, "checkable"),
            ReadBool(e, "checked"));
    }
}

public sealed record ObsPropertyListItem(string Name, JsonElement Value, bool Enabled)
{
    public static ObsPropertyListItem FromJson(JsonElement e)
    {
        var name = e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? string.Empty : string.Empty;
        var value = e.TryGetProperty("value", out var v) ? v.Clone() : JsonSerializer.SerializeToElement(string.Empty);
        var enabled = !e.TryGetProperty("enabled", out var en) || en.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || en.GetBoolean();
        return new ObsPropertyListItem(name, value, enabled);
    }
}

public sealed record ObsSourceFilterInfo(string Name, string Kind, bool Enabled, int Index, JsonElement Settings)
{
    public static ObsSourceFilterInfo FromJson(JsonElement e)
    {
        static string ReadString(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
        static int ReadInt(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
        var enabled = !e.TryGetProperty("filterEnabled", out var en) || en.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || en.GetBoolean();
        var settings = e.TryGetProperty("filterSettings", out var s) ? s.Clone() : JsonSerializer.SerializeToElement(new JsonObject());
        return new ObsSourceFilterInfo(ReadString(e, "filterName"), ReadString(e, "filterKind"), enabled, ReadInt(e, "filterIndex"), settings);
    }
}

public enum ObsEffectChannel { Video, Sound }

public sealed record ObsEffectCatalogItem(string Id, string FriendlyName, ObsEffectChannel Channel, bool FriendlyGreenScreen = false);

public static class ObsEffects
{
    private static readonly ObsEffectCatalogItem[] Catalog =
    [
        new("chroma_key_filter_v2", "Green screen", ObsEffectChannel.Video, true),
        new("crop_filter", "Crop / pad", ObsEffectChannel.Video),
        new("color_filter_v2", "Colour correction", ObsEffectChannel.Video),
        new("scale_filter", "Scale / aspect ratio", ObsEffectChannel.Video),
        new("sharpness_filter_v2", "Sharpen", ObsEffectChannel.Video),
        new("luma_key_filter_v2", "Luma key", ObsEffectChannel.Video),
        new("mask_filter_v2", "Image mask / blend", ObsEffectChannel.Video),
        new(FaceLookFilter.Kind, FaceLookFilter.DefaultName, ObsEffectChannel.Video),
        new("noise_suppress_filter_v2", "Remove background noise", ObsEffectChannel.Sound),
        new("noise_gate_filter", "Noise gate", ObsEffectChannel.Sound),
        new("gain_filter", "Gain", ObsEffectChannel.Sound),
        new("compressor_filter", "Compressor", ObsEffectChannel.Sound),
        new("limiter_filter", "Limiter", ObsEffectChannel.Sound),
        new("expander_filter", "Expander", ObsEffectChannel.Sound),
        new("basic_eq_filter", "3-band EQ", ObsEffectChannel.Sound),
    ];

    private static readonly Dictionary<string, string> LegacyNames = new(StringComparer.Ordinal)
    {
        ["chroma_key_filter"] = "Green screen",
        ["color_filter"] = "Colour correction",
        ["sharpness_filter"] = "Sharpen",
        ["luma_key_filter"] = "Luma key",
        ["mask_filter"] = "Image mask / blend",
        ["noise_suppress_filter"] = "Remove background noise",
    };

    public static IReadOnlyList<ObsEffectCatalogItem> Available(IReadOnlyCollection<string> engineKinds, ObsEffectChannel channel)
    {
        var kinds = engineKinds.ToHashSet(StringComparer.Ordinal);
        return Catalog.Where(i => i.Channel == channel && kinds.Contains(i.Id)).ToArray();
    }

    public static string FriendlyName(string kind, string? fallback = null) =>
        Catalog.FirstOrDefault(i => string.Equals(i.Id, kind, StringComparison.Ordinal))?.FriendlyName
        ?? (LegacyNames.TryGetValue(kind, out var legacy) ? legacy : null)
        ?? fallback
        ?? kind;

    public static bool IsGreenScreen(string kind) => string.Equals(kind, "chroma_key_filter_v2", StringComparison.Ordinal) || string.Equals(kind, "chroma_key_filter", StringComparison.Ordinal);

    public static JsonObject GreenScreenSettings(string colorType, string? customColor, int similarity, int smoothness, int spill)
    {
        var json = new JsonObject
        {
            ["key_color_type"] = colorType,
            ["similarity"] = Math.Clamp(similarity, 1, 1000),
            ["smoothness"] = Math.Clamp(smoothness, 1, 1000),
            ["spill"] = Math.Clamp(spill, 1, 1000),
        };
        if (string.Equals(colorType, "custom", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(customColor))
        {
            json["key_color"] = HexToObsColor(customColor);
        }
        return json;
    }

    public static string ColorType(JsonElement settings) => ObsSources.ReadString(settings, "key_color_type") ?? "green";
    public static int Similarity(JsonElement settings) => ObsSources.ReadInt(settings, "similarity") ?? 400;
    public static int Smoothness(JsonElement settings) => ObsSources.ReadInt(settings, "smoothness") ?? 80;
    public static int Spill(JsonElement settings) => ObsSources.ReadInt(settings, "spill") ?? 100;

    public static string ObsColorToHex(JsonElement settings, string property = "key_color")
    {
        var value = ObsSources.ReadInt(settings, property) ?? 0x00ff00;
        var r = value & 0xff;
        var g = (value >> 8) & 0xff;
        var b = (value >> 16) & 0xff;
        return $"#{r:x2}{g:x2}{b:x2}";
    }

    public static int HexToObsColor(string hex)
    {
        var clean = hex.Trim().TrimStart('#');
        if (clean.Length != 6 || !int.TryParse(clean, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var rgb))
        {
            return 0x00ff00;
        }
        var r = (rgb >> 16) & 0xff;
        var g = (rgb >> 8) & 0xff;
        var b = rgb & 0xff;
        return r | (g << 8) | (b << 16);
    }
}
