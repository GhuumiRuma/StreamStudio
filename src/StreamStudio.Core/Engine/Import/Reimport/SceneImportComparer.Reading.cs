using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.Engine.Import.Reimport;

// Reads scene collections the way libobs 32 loads them, so a collection that only went through
// a load and save in the engine hashes the same as the file it came from.
internal static partial class SceneImportComparer
{
    private static readonly string[] ItemRefKeys = ["name", "source", "source_name", "sourceName"];
    private static readonly HashSet<string> DshowRuntimeKeys = new(StringComparer.Ordinal) { "active", "last_resolution", "last_video_device_id" };
    private static readonly string[] ScaleFilters = ["point", "bilinear", "bicubic", "lanczos", "area"];
    private static readonly string[] BlendMethods = ["srgb_off"];
    private static readonly string[] BlendTypes = ["additive", "subtract", "screen", "multiply", "lighten", "darken"];

    private static string Hash(JsonObject source, Category category)
    {
        var projection = category is Category.Scene or Category.Group ? ProjectContainer(source, category) : ProjectSource(source);
        var text = CanonicalObject(projection).ToJsonString();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static JsonObject ProjectSource(JsonObject source)
    {
        var kind = KindOf(source);
        return new JsonObject
        {
            ["kind"] = kind,
            ["settings"] = CleanSettings(source["settings"] as JsonObject, kind),
            ["filters"] = ProjectFilters(source["filters"]),
            ["muted"] = GetBool(source["muted"], false),
            ["enabled"] = GetBool(source["enabled"], true),
            ["volume"] = F32(GetDouble(source["volume"], 1.0)),
            ["balance"] = F32(GetDouble(source["balance"], 0.5)),
            ["monitoring_type"] = GetInt(source["monitoring_type"], 0),
            ["sync"] = GetInt(source["sync"], 0),
            ["flags"] = GetInt(source["flags"], 0),
            ["deinterlace_mode"] = GetInt(source["deinterlace_mode"], 0),
            ["deinterlace_field_order"] = GetInt(source["deinterlace_field_order"], 0),
        };
    }

    private static JsonObject ProjectContainer(JsonObject source, Category category)
    {
        var settings = source["settings"] as JsonObject;
        var result = new JsonObject
        {
            ["kind"] = category == Category.Group ? "group" : "scene",
            ["filters"] = ProjectFilters(source["filters"]),
            ["items"] = ProjectItems(settings?["items"]),
        };
        if (category == Category.Scene && GetBool(settings?["custom_size"], false))
        {
            result["custom_size"] = true;
            result["cx"] = GetInt(settings?["cx"], 0);
            result["cy"] = GetInt(settings?["cy"], 0);
        }

        return result;
    }

    private static JsonArray ProjectItems(JsonNode? node)
    {
        var result = new JsonArray();
        if (node is not JsonArray items)
        {
            return result;
        }

        foreach (var entry in items)
        {
            if (entry is not JsonObject item || GetBool(item["group_item_backup"], false))
            {
                continue;
            }

            var pos = Vec2(item["pos"], 0, 0);
            var scale = Vec2(item["scale"], 1, 1);
            var bounds = Vec2(item["bounds"], 0, 0);
            result.Add(new JsonObject
            {
                ["source"] = ItemRef(item) ?? string.Empty,
                ["visible"] = GetBool(item["visible"], false),
                ["locked"] = GetBool(item["locked"], false),
                ["rot"] = Fixed(GetDouble(item["rot"], 0), 100),
                ["pos"] = new JsonArray(JsonValue.Create(Fixed(pos.X, 10)), JsonValue.Create(Fixed(pos.Y, 10))),
                ["scale"] = new JsonArray(JsonValue.Create(Fixed(scale.X, 10000)), JsonValue.Create(Fixed(scale.Y, 10000))),
                ["bounds"] = new JsonArray(JsonValue.Create(Fixed(bounds.X, 10)), JsonValue.Create(Fixed(bounds.Y, 10))),
                ["align"] = GetInt(item["align"], 5),
                ["bounds_type"] = GetInt(item["bounds_type"], 0),
                ["bounds_align"] = GetInt(item["bounds_align"], 0),
                ["bounds_crop"] = GetBool(item["bounds_crop"], false),
                ["crop_left"] = GetInt(item["crop_left"], 0),
                ["crop_top"] = GetInt(item["crop_top"], 0),
                ["crop_right"] = GetInt(item["crop_right"], 0),
                ["crop_bottom"] = GetInt(item["crop_bottom"], 0),
                ["scale_filter"] = Pick(Text(item["scale_filter"]), ScaleFilters, "disable"),
                ["blend_method"] = Pick(Text(item["blend_method"]), BlendMethods, "default"),
                ["blend_type"] = Pick(Text(item["blend_type"]), BlendTypes, "normal"),
            });
        }

        return result;
    }

    private static JsonArray ProjectFilters(JsonNode? node)
    {
        var result = new JsonArray();
        if (node is not JsonArray filters)
        {
            return result;
        }

        foreach (var filter in filters.OfType<JsonObject>())
        {
            var kind = KindOf(filter);
            result.Add(new JsonObject
            {
                ["kind"] = kind,
                ["name"] = Text(filter["name"]) ?? string.Empty,
                ["enabled"] = GetBool(filter["enabled"], true),
                ["settings"] = CleanSettings(filter["settings"] as JsonObject, kind),
            });
        }

        return result;
    }

    // Stream Studio's own bookkeeping (ss_*) and what DirectShow writes back on its own never count as a change.
    private static JsonObject CleanSettings(JsonObject? settings, string kind)
    {
        var result = new JsonObject();
        if (settings is null)
        {
            return result;
        }

        var dshow = Unversioned(kind) == "dshow_input";
        foreach (var (key, value) in settings)
        {
            if (key.StartsWith("ss_", StringComparison.Ordinal) || (dshow && DshowRuntimeKeys.Contains(key)))
            {
                continue;
            }

            result[key] = value?.DeepClone();
        }

        return result;
    }

    private static JsonObject CanonicalObject(JsonObject source)
    {
        var result = new JsonObject();
        foreach (var (key, value) in source.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (value is not null)
            {
                result[key] = Canonical(value);
            }
        }

        return result;
    }

    private static JsonNode? Canonical(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                return CanonicalObject(obj);
            case JsonArray array:
                var result = new JsonArray();
                foreach (var item in array)
                {
                    result.Add(Canonical(item));
                }

                return result;
            case JsonValue value:
                return value.GetValueKind() switch
                {
                    JsonValueKind.String => JsonValue.Create(Text(value) ?? string.Empty),
                    JsonValueKind.True => JsonValue.Create(true),
                    JsonValueKind.False => JsonValue.Create(false),
                    JsonValueKind.Number => CanonicalNumber(value),
                    JsonValueKind.Null => null,
                    _ => JsonValue.Create("raw:" + SafeJson(value)),
                };
            default:
                return null;
        }
    }

    // 60, 60.0 and 6e1 are the same number to libobs.
    private static JsonNode CanonicalNumber(JsonValue value)
    {
        if (ReadNumber(value) is { } number && double.IsFinite(number))
        {
            return Math.Abs(number) < 9e15 && number == Math.Floor(number) ? JsonValue.Create((long)number) : JsonValue.Create(number);
        }

        return JsonValue.Create("n:" + SafeJson(value));
    }

    private static string SafeJson(JsonNode node)
    {
        try
        {
            return node.ToJsonString();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return "?";
        }
    }

    private static double? ReadNumber(JsonValue value)
    {
        if (value.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        if (double.TryParse(SafeJson(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        if (value.TryGetValue<double>(out var asDouble))
        {
            return asDouble;
        }

        return value.TryGetValue<float>(out var asFloat) ? (double?)asFloat : null;
    }

    private static string? Text(JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
        {
            return null;
        }

        if (value.TryGetValue<string>(out var text))
        {
            return text;
        }

        try
        {
            return JsonSerializer.Deserialize<string>(value.ToJsonString());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? NonEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    // libobs: a missing key or JSON null gives the default, any other non-number gives 0.
    private static double GetDouble(JsonNode? node, double fallback)
    {
        if (node is null)
        {
            return fallback;
        }

        if (node is not JsonValue value)
        {
            return 0;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.Null => fallback,
            JsonValueKind.Number => ReadNumber(value) ?? 0,
            _ => 0,
        };
    }

    private static long GetInt(JsonNode? node, long fallback)
    {
        var number = GetDouble(node, fallback);
        return double.IsFinite(number) ? (long)Math.Truncate(Math.Clamp(number, -9e15, 9e15)) : 0;
    }

    private static bool GetBool(JsonNode? node, bool fallback)
    {
        if (node is null)
        {
            return fallback;
        }

        if (node is not JsonValue value)
        {
            return false;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.Null => fallback,
            JsonValueKind.True => true,
            _ => false,
        };
    }

    // libobs keeps the default when pos/scale/bounds isn't an object, and reads a missing x or y as 0.
    private static (double X, double Y) Vec2(JsonNode? node, double defaultX, double defaultY) =>
        node is JsonObject obj ? (GetDouble(obj["x"], 0), GetDouble(obj["y"], 0)) : (defaultX, defaultY);

    // Scene items hold floats, so compare them as floats, rounded to a fixed step.
    private static long Fixed(double value, double factor)
    {
        var scaled = F32(value) * factor;
        return double.IsFinite(scaled) ? (long)Math.Round(Math.Clamp(scaled, -9e15, 9e15), MidpointRounding.AwayFromZero) : 0;
    }

    private static double F32(double value)
    {
        var single = (float)value;
        return float.IsFinite(single) ? single : 0;
    }

    private static string Pick(string? value, string[] allowed, string fallback) =>
        value is null ? fallback : allowed.FirstOrDefault(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase)) ?? fallback;

    private static string KindOf(JsonObject source) => NonEmpty(Text(source["versioned_id"])) ?? Text(source["id"]) ?? string.Empty;

    private static string Unversioned(string kind)
    {
        var at = kind.LastIndexOf("_v", StringComparison.Ordinal);
        if (at <= 0 || at + 2 >= kind.Length)
        {
            return kind;
        }

        for (var i = at + 2; i < kind.Length; i++)
        {
            if (!char.IsAsciiDigit(kind[i]))
            {
                return kind;
            }
        }

        return kind[..at];
    }

    private static Category Classify(JsonObject source) =>
        (NonEmpty(Text(source["id"])) ?? Text(source["versioned_id"])) switch
        {
            "scene" => Category.Scene,
            "group" => Category.Group,
            _ => Category.Input,
        };

    private static string? ItemRef(JsonObject item)
    {
        foreach (var key in ItemRefKeys)
        {
            if (NonEmpty(Text(item[key])) is { } name)
            {
                return name;
            }
        }

        return null;
    }

    private static List<string> ItemRefs(JsonObject container)
    {
        var refs = new List<string>();
        if ((container["settings"] as JsonObject)?["items"] is not JsonArray items)
        {
            return refs;
        }

        foreach (var item in items.OfType<JsonObject>())
        {
            if (!GetBool(item["group_item_backup"], false) && ItemRef(item) is { } name)
            {
                refs.Add(name);
            }
        }

        return refs;
    }

    // What a source points at (a device, a file, a web page, a window), used to tell "the same thing, set up
    // differently" apart from "two different things with the same name". Never shown to her.
    private static string? Identity(JsonObject source)
    {
        var kind = Unversioned(KindOf(source));
        var settings = source["settings"] as JsonObject;
        var value = kind switch
        {
            "dshow_input" => Text(settings?["video_device_id"]),
            "wasapi_input_capture" or "wasapi_output_capture" => (NonEmpty(Text(settings?["device_id"])) ?? "default").ToLowerInvariant(),
            "browser_source" => GetBool(settings?["is_local_file"], false) ? Text(settings?["local_file"]) : Text(settings?["url"]),
            "image_source" => Text(settings?["file"]),
            "ffmpeg_source" => GetBool(settings?["is_local_file"], true) ? Text(settings?["local_file"]) : Text(settings?["input"]),
            "game_capture" or "window_capture" => WindowIdentity(settings),
            "monitor_capture" => NonEmpty(Text(settings?["monitor_id"])) ?? (settings?["monitor"] is { } monitor ? SafeJson(monitor) : null),
            _ => null,
        };
        return string.IsNullOrEmpty(value) ? null : kind + "|" + value;
    }

    private static string? WindowIdentity(JsonObject? settings)
    {
        var mode = Text(settings?["capture_mode"]) ?? string.Empty;
        var window = Text(settings?["window"]) ?? string.Empty;
        return mode.Length == 0 && window.Length == 0 ? null : mode + "|" + window;
    }

    // The physical device a source opens. Two sources on one device fight over it, so reuse hers instead.
    private static string? DeviceIdentity(JsonObject source)
    {
        var kind = Unversioned(KindOf(source));
        var settings = source["settings"] as JsonObject;
        return kind switch
        {
            "dshow_input" => NonEmpty(Text(settings?["video_device_id"])) is { } device ? "dshow_input|" + device : null,
            "wasapi_input_capture" or "wasapi_output_capture" => kind + "|" + (NonEmpty(Text(settings?["device_id"])) ?? "default").ToLowerInvariant(),
            _ => null,
        };
    }
}
