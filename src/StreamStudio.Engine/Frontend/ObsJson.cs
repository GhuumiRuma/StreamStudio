using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Frontend;

/// <summary>A source reference this code owns; releasing it is what <see cref="Dispose"/> is for.</summary>
internal readonly struct SourceRef(nint handle) : IDisposable
{
    public nint Handle { get; } = handle;

    public bool IsNull => Handle == 0;

    public static implicit operator nint(SourceRef reference) => reference.Handle;

    public void Dispose()
    {
        if (Handle != 0)
        {
            Obs.obs_source_release(Handle);
        }
    }
}

/// <summary>An obs_data_t reference this code owns.</summary>
internal readonly struct DataRef(nint handle) : IDisposable
{
    public nint Handle { get; } = handle;

    public bool IsNull => Handle == 0;

    public static implicit operator nint(DataRef reference) => reference.Handle;

    public void Dispose()
    {
        if (Handle != 0)
        {
            Obs.obs_data_release(Handle);
        }
    }
}

/// <summary>An obs_data_array_t reference this code owns.</summary>
internal readonly struct ArrayRef(nint handle) : IDisposable
{
    public nint Handle { get; } = handle;

    public bool IsNull => Handle == 0;

    public static implicit operator nint(ArrayRef reference) => reference.Handle;

    public void Dispose()
    {
        if (Handle != 0)
        {
            Obs.obs_data_array_release(Handle);
        }
    }
}

/// <summary>An obs_scene_t reference this code owns (a scene or a group's scene).</summary>
internal readonly struct SceneRef(nint handle) : IDisposable
{
    public nint Handle { get; } = handle;

    public bool IsNull => Handle == 0;

    public static implicit operator nint(SceneRef reference) => reference.Handle;

    public void Dispose()
    {
        if (Handle != 0)
        {
            Obs.obs_scene_release(Handle);
        }
    }
}

/// <summary>An obs_sceneitem_t reference this code owns.</summary>
internal readonly struct SceneItemRef(nint handle) : IDisposable
{
    public nint Handle { get; } = handle;

    public bool IsNull => Handle == 0;

    public static implicit operator nint(SceneItemRef reference) => reference.Handle;

    public void Dispose()
    {
        if (Handle != 0)
        {
            Obs.obs_sceneitem_release(Handle);
        }
    }
}

/// <summary>Moves settings between libobs' obs_data and System.Text.Json, as JSON text (no reflection).</summary>
internal static class ObsJson
{
    /// <summary>The values set in <paramref name="data"/> (with defaults too when <paramref name="withDefaults"/>).</summary>
    public static JsonObject ToJson(nint data, bool withDefaults = false)
    {
        if (data == 0)
        {
            return new JsonObject();
        }

        return Parse(Utf8.Read(withDefaults ? Obs.obs_data_get_json_with_defaults(data) : Obs.obs_data_get_json(data)));
    }

    public static JsonObject Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new JsonObject();
        }

        try
        {
            return JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    /// <summary>A new obs_data holding <paramref name="json"/> (or empty). The caller releases it.</summary>
    public static DataRef ToData(JsonObject? json)
    {
        if (json is null || json.Count == 0)
        {
            return new DataRef(Obs.obs_data_create());
        }

        var data = Obs.obs_data_create_from_json(json.ToJsonString());
        return new DataRef(data != 0 ? data : Obs.obs_data_create());
    }

    /// <summary>A new obs_data from a request's settings object (or empty).</summary>
    public static DataRef ToData(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object ? ToData(JsonNode.Parse(element.GetRawText()) as JsonObject) : new DataRef(Obs.obs_data_create());

    public static JsonObject SourceSettings(nint source)
    {
        using var settings = new DataRef(Obs.obs_source_get_settings(source));
        return ToJson(settings);
    }

    /// <summary>A kind's default settings, as obs-websocket reports them (defaults included).</summary>
    public static JsonObject DefaultSettings(string kind)
    {
        using var defaults = new DataRef(Obs.obs_get_source_defaults(kind));
        return ToJson(defaults, withDefaults: true);
    }

    public static string? GetString(nint data, string name) => data == 0 ? null : Utf8.ReadOrNull(Obs.obs_data_get_string(data, name));

    /// <summary>A string value, or null when it's missing or not a string.</summary>
    public static string? ReadString(JsonObject? obj, string name) =>
        obj?[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    /// <summary>A whole-number value, or null when it's missing, not a number or not whole.</summary>
    public static long? ReadLong(JsonObject? obj, string name)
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

    public static bool? ReadBool(JsonObject? obj, string name) => obj?[name] is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        }
        : null;
}
