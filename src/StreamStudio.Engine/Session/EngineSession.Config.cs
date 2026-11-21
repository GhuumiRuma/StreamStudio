using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Session;

/// <summary>Config requests: the profile (quality), video size and frame rate, and where the stream goes.</summary>
internal sealed partial class EngineSession
{
    internal const string ProfileName = "Stream Studio";
    internal const string StreamServiceType = "rtmp_custom";

    private void RegisterConfig()
    {
        _router.Add("GetProfileList", GetProfileList);
        _router.Add("GetSceneCollectionList", GetSceneCollectionList);
        _router.Add("GetProfileParameter", GetProfileParameter);
        _router.Add("SetProfileParameter", SetProfileParameter);
        _router.Add("GetVideoSettings", GetVideoSettings);
        _router.Add("SetVideoSettings", SetVideoSettings);
        _router.Add("GetStreamServiceSettings", GetStreamServiceSettings);
        _router.Add("SetStreamServiceSettings", SetStreamServiceSettings);
    }

    private JsonNode? GetProfileList(RequestArgs args) => new JsonObject
    {
        ["currentProfileName"] = ProfileName,
        ["profiles"] = new JsonArray((JsonNode?)ProfileName),
    };

    private JsonNode? GetSceneCollectionList(RequestArgs args) => new JsonObject
    {
        ["currentSceneCollectionName"] = Collection.Name,
        ["sceneCollections"] = new JsonArray((JsonNode?)Collection.Name),
    };

    private JsonNode? GetProfileParameter(RequestArgs args)
    {
        var category = args.String("parameterCategory");
        var name = args.String("parameterName");
        var settings = Settings;
        var hasValue = settings.HasProfileValue(category, name);
        var value = hasValue ? settings.GetProfileValue(category, name) : null;
        if (settings.GetProfileDefault(category, name) is { } defaultValue)
        {
            return new JsonObject { ["parameterValue"] = value ?? defaultValue, ["defaultParameterValue"] = defaultValue };
        }

        return new JsonObject { ["parameterValue"] = value, ["defaultParameterValue"] = null };
    }

    private JsonNode? SetProfileParameter(RequestArgs args)
    {
        var category = args.String("parameterCategory");
        var name = args.String("parameterName");
        var settings = Settings;
        if (!args.Data.TryGetProperty("parameterValue", out var value) || value.ValueKind == JsonValueKind.Null)
        {
            if (!settings.HasProfileValue(category, name))
            {
                throw new RequestFailure(EngineStatus.ResourceNotFound, "There are no existing instances of that profile parameter.");
            }

            settings.SetProfileValue(category, name, null);
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            settings.SetProfileValue(category, name, value.GetString());
        }
        else
        {
            throw new RequestFailure(EngineStatus.InvalidRequestFieldType, "The field `parameterValue` must be a string.");
        }

        settings.Save();
        return null;
    }

    private unsafe JsonNode? GetVideoSettings(RequestArgs args)
    {
        ObsVideoInfo info;
        if (!Obs.obs_get_video_info(&info))
        {
            throw new RequestFailure(EngineStatus.RequestProcessingFailed, "The video engine couldn't read its video settings.");
        }

        return new JsonObject
        {
            ["fpsNumerator"] = info.FpsNum,
            ["fpsDenominator"] = info.FpsDen,
            ["baseWidth"] = info.BaseWidth,
            ["baseHeight"] = info.BaseHeight,
            ["outputWidth"] = info.OutputWidth,
            ["outputHeight"] = info.OutputHeight,
        };
    }

    private JsonNode? SetVideoSettings(RequestArgs args)
    {
        if (Obs.obs_video_active())
        {
            throw new RequestFailure(EngineStatus.OutputRunning, "Video settings cannot be changed while an output is active.");
        }

        var current = Settings.Video;
        var next = current;
        var changeFps = args.Contains("fpsNumerator") && args.Contains("fpsDenominator");
        var changeBase = args.Contains("baseWidth") && args.Contains("baseHeight");
        var changeOutput = args.Contains("outputWidth") && args.Contains("outputHeight");
        if (changeFps)
        {
            next = next with
            {
                FpsNumerator = (uint)args.Number("fpsNumerator", 1, uint.MaxValue),
                FpsDenominator = (uint)args.Number("fpsDenominator", 1, uint.MaxValue),
            };
        }

        if (changeBase)
        {
            next = next with { BaseWidth = (int)args.Number("baseWidth", 8, 4096), BaseHeight = (int)args.Number("baseHeight", 8, 4096) };
        }

        if (changeOutput)
        {
            next = next with { OutputWidth = (int)args.Number("outputWidth", 8, 4096), OutputHeight = (int)args.Number("outputHeight", 8, 4096) };
        }

        if (!changeFps && !changeBase && !changeOutput)
        {
            throw new RequestFailure(EngineStatus.MissingRequestField, "You must specify at least one video-changing pair.");
        }

        if (next != current)
        {
            ApplyVideo(next);
        }

        return null;
    }

    /// <summary>Resets libobs's video to new settings; on failure puts the old ones back.</summary>
    private void ApplyVideo(VideoSettings next)
    {
        var runtime = Runtime;
        var previous = Settings.Video;
        _renderer?.Dispose();
        _renderer = null;
        try
        {
            runtime.ResetVideo(next);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, $"The video settings {Describe(next)} didn't work.", ex);
            try
            {
                runtime.ResetVideo(previous);
            }
            catch (Exception inner)
            {
                EngineLog.Current.Error(Category, "The old video settings couldn't be put back either.", inner);
            }

            RecreateRenderer();
            UpdateFrameFeedVideo();
            throw new RequestFailure(EngineStatus.RequestProcessingFailed, "Those video settings didn't work, so the old ones were kept.");
        }

        Settings.SetVideo(next);
        Settings.Save();
        RecreateRenderer();
        UpdateFrameFeedVideo();
        MarkDirty();
        EngineLog.Current.Info(Category, $"Video is now {Describe(next)}.");
    }

    private static string Describe(VideoSettings video) =>
        $"{video.BaseWidth}x{video.BaseHeight} → {video.OutputWidth}x{video.OutputHeight} at {video.FpsNumerator}/{video.FpsDenominator} fps";

    private JsonNode? GetStreamServiceSettings(RequestArgs args) => new JsonObject
    {
        ["streamServiceType"] = StreamServiceType,
        ["streamServiceSettings"] = new JsonObject
        {
            ["server"] = _streamServer ?? string.Empty,
            ["key"] = _streamKey ?? string.Empty,
            ["use_auth"] = false,
        },
    };

    private JsonNode? SetStreamServiceSettings(RequestArgs args)
    {
        if (_stream is not null)
        {
            throw new RequestFailure(EngineStatus.OutputRunning, "You cannot change stream service settings while streaming.");
        }

        var type = args.String("streamServiceType");
        var settings = args.Object("streamServiceSettings", allowEmpty: true);
        if (type != StreamServiceType)
        {
            throw new RequestFailure(EngineStatus.ResourceCreationFailed,
                "Failed to create the stream service with the requested streamServiceType. It may be an invalid type.");
        }

        var server = settings.TryGetProperty("server", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : _streamServer;
        var key = settings.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : _streamKey;
        if (server is null || !IsLoopbackRtmp(server))
        {
            throw new RequestFailure(EngineStatus.InvalidRequestField, "The built-in engine only streams to Stream Studio's relay on this PC.");
        }

        if (string.IsNullOrEmpty(key))
        {
            throw new RequestFailure(EngineStatus.InvalidRequestField, "The stream key is missing.");
        }

        RelayService.RegisterSecret(key);
        _streamServer = server;
        _streamKey = key;
        return null;
    }

    /// <summary>True for an rtmp:// address on this PC; the built-in engine never streams anywhere else.</summary>
    internal static bool IsLoopbackRtmp(string? server) =>
        Uri.TryCreate(server, UriKind.Absolute, out var uri)
        && string.Equals(uri.Scheme, "rtmp", StringComparison.OrdinalIgnoreCase)
        && uri.IsLoopback;
}
