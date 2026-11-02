using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Session;

/// <summary>Output requests: going live to Stream Studio's relay, and the outputs the engine doesn't have.</summary>
internal sealed partial class EngineSession
{
    private void RegisterOutputs()
    {
        _router.Add("GetStreamStatus", GetStreamStatus);
        _router.Add("StartStream", StartStream);
        _router.Add("StopStream", StopStream);
        _router.Add("ToggleStream", ToggleStream);
        _router.Add("GetRecordStatus", GetRecordStatus);
        _router.Add("GetReplayBufferStatus", InactiveOutput);
        _router.Add("GetVirtualCamStatus", InactiveOutput);
    }

    private JsonNode? GetStreamStatus(RequestArgs args)
    {
        var stats = _stream?.GetStats() ?? default;
        var durationMs = 0L;
        if (stats.Active)
        {
            durationMs = (long)(stats.TotalFrames * (double)FrameInterval().Ticks * 100 / 1_000_000);
        }

        return new JsonObject
        {
            ["outputActive"] = stats.Active,
            ["outputReconnecting"] = stats.Reconnecting,
            ["outputTimecode"] = ObsNames.Timecode((ulong)durationMs),
            ["outputDuration"] = durationMs,
            ["outputCongestion"] = double.IsFinite(stats.Congestion) ? stats.Congestion : 0,
            ["outputBytes"] = stats.TotalBytes,
            ["outputSkippedFrames"] = stats.DroppedFrames,
            ["outputTotalFrames"] = stats.TotalFrames,
        };
    }

    private JsonNode? StartStream(RequestArgs args)
    {
        if (_stream is not null)
        {
            throw new RequestFailure(EngineStatus.OutputRunning, string.Empty);
        }

        StartStreamCore();
        return null;
    }

    private JsonNode? StopStream(RequestArgs args)
    {
        if (_stream is null)
        {
            throw new RequestFailure(EngineStatus.OutputNotRunning, string.Empty);
        }

        StopStreamCore();
        return null;
    }

    private JsonNode? ToggleStream(RequestArgs args)
    {
        var active = _stream is not null;
        if (active)
        {
            StopStreamCore();
        }
        else
        {
            StartStreamCore();
        }

        return new JsonObject { ["outputActive"] = !active };
    }

    private void StartStreamCore()
    {
        if (string.IsNullOrEmpty(_streamServer) || string.IsNullOrEmpty(_streamKey))
        {
            throw new RequestFailure(EngineStatus.CannotAct, "Stream Studio hasn't told the video engine where to stream yet.");
        }

        var quality = Settings.Quality;
        var options = new StreamOutputOptions(_streamServer, _streamKey, quality.Encoder, quality.VideoBitrateKbps, quality.AudioBitrateKbps);
        EmitStreamState(false, ObsNames.OutputStarting);
        var output = new StreamOutput();
        output.Changed += e => _dispatcher.Post(_ => OnStreamEvent(output, e), null);
        _stream = output;
        string? error;
        bool started;
        try
        {
            started = output.Start(options, Runtime.EncoderTypes, out error);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Starting the stream threw.", ex);
            started = false;
            error = "The video engine couldn't start the stream.";
        }

        if (!started)
        {
            _stream = null;
            output.Dispose();
            EmitStreamState(false, ObsNames.OutputStopped);
            throw new RequestFailure(EngineStatus.ResourceActionFailed, error ?? "The stream couldn't start.");
        }

        EngineLog.Current.Info(Category, $"Going live: {options}");
    }

    private void StopStreamCore()
    {
        EmitStreamState(false, ObsNames.OutputStopping);
        StopVertical();
        _stream?.Stop();
    }

    private void OnStreamEvent(StreamOutput output, StreamOutputEvent e)
    {
        if (_shuttingDown || !ReferenceEquals(output, _stream))
        {
            return;
        }

        switch (e.Kind)
        {
            case StreamOutputEventKind.Started:
                EmitStreamState(true, ObsNames.OutputStarted);
                StartVertical();
                break;
            case StreamOutputEventKind.Reconnecting:
                EmitStreamState(true, ObsNames.OutputReconnecting);
                Notice(NoticeWarning, "The picture lost its connection to Stream Studio's relay. Trying again…");
                break;
            case StreamOutputEventKind.Reconnected:
                EmitStreamState(true, ObsNames.OutputReconnected);
                Notice(NoticeInfo, "The picture is reaching Stream Studio's relay again.");
                break;
            case StreamOutputEventKind.Stopped:
                StopVertical();
                _stream = null;
                output.Dispose();
                EmitStreamState(false, ObsNames.OutputStopped);
                if (e.Code != ObsConst.OutputSuccess)
                {
                    Notice(NoticeError, $"The stream stopped: {StreamOutput.DescribeStopCode(e.Code)}");
                }

                break;
        }
    }

    private void EmitStreamState(bool active, string state) =>
        Emit("StreamStateChanged", new JsonObject { ["outputActive"] = active, ["outputState"] = state });

    private JsonNode? GetRecordStatus(RequestArgs args) => new JsonObject
    {
        ["outputActive"] = false,
        ["outputPaused"] = false,
        ["outputTimecode"] = ObsNames.Timecode(0),
        ["outputDuration"] = 0,
        ["outputBytes"] = 0,
    };

    private JsonNode? InactiveOutput(RequestArgs args) => new JsonObject { ["outputActive"] = false };
}
