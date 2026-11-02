using System.Globalization;
using System.Text.Json;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Requests;

/// <summary>
/// A request's data, checked the way obs-websocket 5 checks it (Request.cpp): the same status codes and the same
/// comments, so the app's OBS code sees no difference between the built-in engine and OBS itself.
/// </summary>
internal sealed class RequestArgs
{
    public RequestArgs(JsonElement data, bool hasRequestData = true, int executionType = BatchExecution.None)
    {
        HasRequestData = hasRequestData && data.ValueKind == JsonValueKind.Object;
        Data = HasRequestData ? data : EngineMessages.EmptyObject;
        ExecutionType = executionType;
    }

    public static RequestArgs Empty { get; } = new(EngineMessages.EmptyObject);

    /// <summary>The request data; always an object (empty when the request had none).</summary>
    public JsonElement Data { get; }

    /// <summary>False when the request had no data or its data wasn't an object.</summary>
    public bool HasRequestData { get; }

    /// <summary>How the batch this request is part of runs; <see cref="BatchExecution.None"/> outside a batch.</summary>
    public int ExecutionType { get; }

    /// <summary>True when <paramref name="key"/> is present and not null (obs-websocket's Contains).</summary>
    public bool Contains(string key) => Data.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null;

    // --- Required fields -----------------------------------------------------------------------------------

    public string String(string key, bool allowEmpty = false)
    {
        RequireField(key);
        return CheckString(key, allowEmpty);
    }

    public double Number(string key, double min = double.NegativeInfinity, double max = double.PositiveInfinity)
    {
        RequireField(key);
        return CheckNumber(key, min, max);
    }

    /// <summary>A number converted the way obs-websocket's JSON library does it (fractions are dropped).</summary>
    public long Long(string key, double min = double.NegativeInfinity, double max = double.PositiveInfinity) =>
        ToInt64(Number(key, min, max));

    public bool Bool(string key)
    {
        RequireField(key);
        return CheckBool(key);
    }

    public JsonElement Object(string key, bool allowEmpty = false)
    {
        RequireField(key);
        return CheckObject(key, allowEmpty);
    }

    public JsonElement Array(string key, bool allowEmpty = false)
    {
        RequireField(key);
        return CheckArray(key, allowEmpty);
    }

    // --- Optional fields (null when missing; still checked when present) ----------------------------------

    public string? OptionalString(string key, bool allowEmpty = false) => Contains(key) ? CheckString(key, allowEmpty) : null;

    public double? OptionalNumber(string key, double min = double.NegativeInfinity, double max = double.PositiveInfinity) =>
        Contains(key) ? CheckNumber(key, min, max) : null;

    public bool? OptionalBool(string key) => Contains(key) ? CheckBool(key) : null;

    public JsonElement? OptionalObject(string key, bool allowEmpty = false) => Contains(key) ? CheckObject(key, allowEmpty) : null;

    /// <summary>obs-websocket's ValidateString without the failure: true when the field is a usable string.</summary>
    public bool TryString(string key, out string value, bool allowEmpty = false)
    {
        value = string.Empty;
        if (!HasRequestData || !Data.TryGetProperty(key, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString() ?? string.Empty;
        return allowEmpty || value.Length > 0;
    }

    // --- Resources (each returns a new reference the caller disposes) -------------------------------------

    /// <summary>
    /// obs-websocket's AcquireSource: by UUID when one is given, otherwise by name. The built-in engine has a single
    /// canvas, so the canvas field is accepted and ignored.
    /// </summary>
    public SourceRef Source(string nameKey, string uuidKey, string canvasKey = "canvasUuid")
    {
        if (TryString(uuidKey, out var uuid))
        {
            var byUuid = Obs.obs_get_source_by_uuid(uuid);
            return byUuid != 0
                ? new SourceRef(byUuid)
                : throw new RequestFailure(EngineStatus.ResourceNotFound, $"No source was found by the UUID of `{uuid}`.");
        }

        if (TryString(nameKey, out var name))
        {
            var byName = Obs.obs_get_source_by_name(name);
            return byName != 0
                ? new SourceRef(byName)
                : throw new RequestFailure(EngineStatus.ResourceNotFound, $"No source was found by the name of `{name}` within the canvas `Main`.");
        }

        throw new RequestFailure(EngineStatus.MissingRequestField,
            $"Your request must contain at least one of the following fields: `{nameKey}` with optional `{canvasKey}` or `{uuidKey}`.");
    }

    /// <summary>obs-websocket's AcquireScene: a scene (or group) source from sceneName/sceneUuid.</summary>
    public SourceRef Scene(SceneFilter filter = SceneFilter.SceneOnly) =>
        CheckScene(Source("sceneName", "sceneUuid"), filter);

    /// <summary>obs-websocket's AcquireScene2: the obs_scene_t of a scene or group, from sceneName/sceneUuid.</summary>
    public SceneRef Scene2(SceneFilter filter = SceneFilter.SceneOnly)
    {
        using var source = CheckScene(Source("sceneName", "sceneUuid"), filter);
        var scene = Obs.obs_source_is_group(source) ? Obs.obs_group_from_source(source) : Obs.obs_scene_from_source(source);
        return new SceneRef(scene != 0 ? Obs.obs_scene_get_ref(scene) : 0);
    }

    /// <summary>obs-websocket's AcquireInput: an input from inputName/inputUuid.</summary>
    public SourceRef Input()
    {
        var source = Source("inputName", "inputUuid");
        if (Obs.obs_source_get_type(source) != ObsSourceType.Input)
        {
            source.Dispose();
            throw new RequestFailure(EngineStatus.InvalidResourceType, "The specified source is not an input.");
        }

        return source;
    }

    /// <summary>obs-websocket's AcquireFilter: the source (sourceName/sourceUuid) and its filter (filterName).</summary>
    public (SourceRef Source, SourceRef Filter) Filter()
    {
        var source = Source("sourceName", "sourceUuid");
        try
        {
            var filterName = String("filterName");
            var filter = Obs.obs_source_get_filter_by_name(source, filterName);
            if (filter == 0)
            {
                throw new RequestFailure(EngineStatus.ResourceNotFound,
                    $"No filter was found in the source `{Utf8.Read(Obs.obs_source_get_name(source))}` with the name `{filterName}`.");
            }

            return (source, new SourceRef(filter));
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>obs-websocket's AcquireSceneItem: an item of the scene, from sceneItemId.</summary>
    public SceneItemRef SceneItem(SceneFilter filter = SceneFilter.SceneOnly)
    {
        using var scene = Scene2(filter);
        if (scene.IsNull)
        {
            throw new RequestFailure(EngineStatus.ResourceNotFound, "The scene is being removed.");
        }

        var id = Long("sceneItemId", 0);
        var item = Obs.obs_scene_find_sceneitem_by_id(scene, id);
        if (item == 0)
        {
            var sceneName = Utf8.Read(Obs.obs_source_get_name(Obs.obs_scene_get_source(scene)));
            throw new RequestFailure(EngineStatus.ResourceNotFound,
                $"No scene items were found in scene `{sceneName}` with the ID `{id.ToString(CultureInfo.InvariantCulture)}`.");
        }

        Obs.obs_sceneitem_addref(item);
        return new SceneItemRef(item);
    }

    // --- Checks --------------------------------------------------------------------------------------------

    /// <summary>obs-websocket formats limits with std::to_string(double), which prints six decimals.</summary>
    internal static string FormatLimit(double value) => double.IsPositiveInfinity(value)
        ? "inf"
        : double.IsNegativeInfinity(value)
            ? "-inf"
            : value.ToString("F6", CultureInfo.InvariantCulture);

    internal static long ToInt64(double value)
    {
        if (double.IsNaN(value))
        {
            return 0;
        }

        if (value >= long.MaxValue)
        {
            return long.MaxValue;
        }

        return value <= long.MinValue ? long.MinValue : (long)value;
    }

    private void RequireField(string key)
    {
        if (!HasRequestData)
        {
            throw new RequestFailure(EngineStatus.MissingRequestData, "Your request data is missing or invalid (non-object)");
        }

        if (!Contains(key))
        {
            throw new RequestFailure(EngineStatus.MissingRequestField, $"Your request is missing the `{key}` field.");
        }
    }

    private string CheckString(string key, bool allowEmpty)
    {
        var element = Data.GetProperty(key);
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new RequestFailure(EngineStatus.InvalidRequestFieldType, $"The field value of `{key}` must be a string.");
        }

        var value = element.GetString() ?? string.Empty;
        if (value.Length == 0 && !allowEmpty)
        {
            throw new RequestFailure(EngineStatus.RequestFieldEmpty, $"The field value of `{key}` must not be empty.");
        }

        return value;
    }

    private double CheckNumber(string key, double min, double max)
    {
        var element = Data.GetProperty(key);
        if (element.ValueKind != JsonValueKind.Number)
        {
            throw new RequestFailure(EngineStatus.InvalidRequestFieldType, $"The field value of `{key}` must be a number.");
        }

        if (!element.TryGetDouble(out var value))
        {
            // Too big for a double: treat it as infinite, which the range checks below then reject.
            value = element.GetRawText().StartsWith('-') ? double.NegativeInfinity : double.PositiveInfinity;
        }

        if (value < min)
        {
            throw new RequestFailure(EngineStatus.RequestFieldOutOfRange,
                $"The field value of `{key}` is below the minimum of `{FormatLimit(min)}`");
        }

        if (value > max)
        {
            throw new RequestFailure(EngineStatus.RequestFieldOutOfRange,
                $"The field value of `{key}` is above the maximum of `{FormatLimit(max)}`");
        }

        return value;
    }

    private bool CheckBool(string key) => Data.GetProperty(key).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new RequestFailure(EngineStatus.InvalidRequestFieldType, $"The field value of `{key}` must be boolean."),
    };

    private JsonElement CheckObject(string key, bool allowEmpty)
    {
        var element = Data.GetProperty(key);
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new RequestFailure(EngineStatus.InvalidRequestFieldType, $"The field value of `{key}` must be an object.");
        }

        if (!allowEmpty && !element.EnumerateObject().Any())
        {
            throw new RequestFailure(EngineStatus.RequestFieldEmpty, $"The field value of `{key}` must not be empty.");
        }

        return element;
    }

    private JsonElement CheckArray(string key, bool allowEmpty)
    {
        var element = Data.GetProperty(key);
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new RequestFailure(EngineStatus.InvalidRequestFieldType, $"The field value of `{key}` must be an array.");
        }

        if (!allowEmpty && element.GetArrayLength() == 0)
        {
            throw new RequestFailure(EngineStatus.RequestFieldEmpty, $"The field value of `{key}` must not be empty.");
        }

        return element;
    }

    private static SourceRef CheckScene(SourceRef source, SceneFilter filter)
    {
        string? problem = null;
        if (Obs.obs_source_get_type(source) != ObsSourceType.Scene)
        {
            problem = "The specified source is not a scene.";
        }
        else
        {
            var isGroup = Obs.obs_source_is_group(source);
            if (filter == SceneFilter.SceneOnly && isGroup)
            {
                problem = "The specified source is not a scene. (Is group)";
            }
            else if (filter == SceneFilter.GroupOnly && !isGroup)
            {
                problem = "The specified source is not a group. (Is scene)";
            }
        }

        if (problem is null)
        {
            return source;
        }

        source.Dispose();
        throw new RequestFailure(EngineStatus.InvalidResourceType, problem);
    }
}
