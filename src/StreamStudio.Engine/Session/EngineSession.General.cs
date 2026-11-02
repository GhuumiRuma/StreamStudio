using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Session;

/// <summary>General requests: version, stats and studio mode.</summary>
internal sealed partial class EngineSession
{
    /// <summary>The obs-websocket version whose requests and events this engine answers like.</summary>
    internal const string CompatibleWebSocketVersion = "5.6.3";

    private void RegisterGeneral()
    {
        _router.Add("GetVersion", GetVersion, RouteFlags.AnyTime);
        _router.Add("GetStats", GetStats);
        _router.Add("GetStudioModeEnabled", GetStudioModeEnabled);
        _router.Add("SetStudioModeEnabled", SetStudioModeEnabled, RouteFlags.Mutates);
    }

    private JsonNode? GetVersion(RequestArgs args)
    {
        var requests = new JsonArray();
        foreach (var name in _router.AvailableRequests())
        {
            requests.Add((JsonNode?)name);
        }

        return new JsonObject
        {
            ["obsVersion"] = _runtime is { Started: true } ? ObsRuntime.LoadedVersion : Obs.ExpectedVersionString,
            ["obsWebSocketVersion"] = CompatibleWebSocketVersion,
            ["rpcVersion"] = 1,
            ["availableRequests"] = requests,
            ["supportedImageFormats"] = new JsonArray((JsonNode?)"png"),
            ["platform"] = "windows",
            ["platformDescription"] = RuntimeInformation.OSDescription,
        };
    }

    private JsonNode? GetStats(RequestArgs args)
    {
        double memory;
        using (var process = Process.GetCurrentProcess())
        {
            memory = process.WorkingSet64 / 1048576.0;
        }

        var video = Obs.obs_get_video();
        var preview = _renderer?.GetStats();
        return new JsonObject
        {
            ["cpuUsage"] = SampleCpu(),
            ["memoryUsage"] = memory,
            ["availableDiskSpace"] = AvailableDiskSpace(),
            ["activeFps"] = Obs.obs_get_active_fps(),
            ["averageFrameRenderTime"] = Obs.obs_get_average_frame_time_ns() / 1_000_000.0,
            ["renderSkippedFrames"] = Obs.obs_get_lagged_frames(),
            ["renderTotalFrames"] = Obs.obs_get_total_frames(),
            ["outputSkippedFrames"] = video == 0 ? 0 : Obs.video_output_get_skipped_frames(video),
            ["outputTotalFrames"] = video == 0 ? 0 : Obs.video_output_get_total_frames(video),
            ["webSocketSessionIncomingMessages"] = null,
            ["webSocketSessionOutgoingMessages"] = null,
            ["preview"] = preview is not { } stats ? null : new JsonObject
            {
                ["framesWritten"] = stats.FramesWritten,
                ["mapFailures"] = stats.MapFailures,
                ["averageCostMs"] = Math.Round(stats.AverageCostMs, 3),
                ["maxCostMs"] = Math.Round(stats.MaxCostMs, 3),
                ["width"] = stats.Width,
                ["height"] = stats.Height,
                ["paused"] = stats.Paused,
            },
            ["droppedEvents"] = _channel.DroppedEvents,
        };
    }

    /// <summary>
    /// The engine process's share of the whole CPU since the last sample, in percent (like OBS's own figure, it is
    /// divided by the number of logical processors).
    /// </summary>
    private double SampleCpu()
    {
        TimeSpan used;
        using (var process = Process.GetCurrentProcess())
        {
            used = process.TotalProcessorTime;
        }

        var now = Stopwatch.GetTimestamp();
        var usage = 0.0;
        if (_cpuSampleTimestamp != 0)
        {
            var wall = Stopwatch.GetElapsedTime(_cpuSampleTimestamp, now);
            if (wall > TimeSpan.Zero)
            {
                usage = (used - _cpuSampleTime).TotalMilliseconds / wall.TotalMilliseconds / Environment.ProcessorCount * 100;
            }
        }

        _cpuSampleTimestamp = now;
        _cpuSampleTime = used;
        return Math.Round(Math.Clamp(usage, 0, 100), 2);
    }

    private double? AvailableDiskSpace()
    {
        try
        {
            var root = Path.GetPathRoot(_dataDirectory ?? ObsRuntime.EngineDirectory);
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace / 1048576.0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private JsonNode? GetStudioModeEnabled(RequestArgs args) => new JsonObject { ["studioModeEnabled"] = Collection.StudioMode };

    private JsonNode? SetStudioModeEnabled(RequestArgs args)
    {
        var enabled = args.Bool("studioModeEnabled");
        if (Collection.StudioMode != enabled)
        {
            Collection.SetStudioMode(enabled);
        }

        return null;
    }

    private static RequestFailure StudioModeNotActive() => new(EngineStatus.StudioModeNotActive, string.Empty);
}
