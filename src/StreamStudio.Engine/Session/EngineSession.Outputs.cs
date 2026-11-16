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
        _router.Add("EngineStartRecording", StartRecording);
        _router.Add("EngineStopRecording", StopRecording);
        _router.Add("EnginePauseRecording", PauseRecording);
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
        if (_recording is not null)
            throw new RequestFailure(EngineStatus.OutputRunning, "Stop your recording before going live.");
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

    private JsonNode? StartRecording(RequestArgs args)
    {
        if (_recording is not null || _stream is not null)
            throw new RequestFailure(EngineStatus.OutputRunning, "Stop the current recording or stream first.");
        var path = args.String("path");
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase) || File.Exists(path))
            throw new RequestFailure(EngineStatus.InvalidRequestFieldType, "Choose a new MP4 file on this PC.");
        var voiceNames = new HashSet<string>(StringComparer.Ordinal);
        if (args.Contains("voiceSources"))
        {
            foreach (var name in args.Array("voiceSources", allowEmpty: true).EnumerateArray())
            {
                if (name.ValueKind == System.Text.Json.JsonValueKind.String && name.GetString() is { Length: > 0 } text) voiceNames.Add(text);
            }
        }

        var voiceCount = AssignVoiceSources(voiceNames);
        var quality = Settings.Quality;
        var output = new RecordOutput();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _recordingStopped = stopped;
        _recordingPath = path;
        _recording = output;
        output.Changed += e =>
        {
            if (e.Kind == StreamOutputEventKind.Stopped) stopped.TrySetResult();
            _dispatcher.Post(_ => OnRecordingEvent(output, e), null);
        };
        try
        {
            if (!output.Start(path, quality.Encoder, Runtime.EncoderTypes, Math.Max(quality.AudioBitrateKbps, 160), voiceCount > 0, out var error))
                throw new RequestFailure(EngineStatus.ResourceActionFailed, error ?? "The recording couldn't start.");
        }
        catch
        {
            _recording = null;
            _recordingPath = null;
            _recordingStopped = null;
            output.Dispose();
            throw;
        }

        return new JsonObject { ["voiceTrack"] = output.HasVoiceTrack };
    }

    /// <summary>Puts the named microphones (and only them) on the recording's voice track; returns how many there are.</summary>
    private static int AssignVoiceSources(IReadOnlySet<string> names)
    {
        var sources = Frontend.ObsEnum.Sources();
        try
        {
            return RecordOutput.AssignVoiceSources(names, sources.Select(source =>
            {
                nint handle = source;
                return (ObsObjects.Name(handle), Obs.obs_source_get_output_flags(handle), Obs.obs_source_get_audio_mixers(handle),
                    (Action<uint>)(mixers => Obs.obs_source_set_audio_mixers(handle, mixers)));
            }).ToList());
        }
        finally
        {
            Frontend.ObsEnum.DisposeAll(sources);
        }
    }

    private JsonNode? StopRecording(RequestArgs args)
    {
        if (_recording is null)
            throw new RequestFailure(EngineStatus.OutputNotRunning, "There is no recording to stop.");
        _recording.Stop();
        return null;
    }

    private JsonNode? PauseRecording(RequestArgs args)
    {
        if (_recording is null)
            throw new RequestFailure(EngineStatus.OutputNotRunning, "There is no recording to pause.");
        var paused = args.Bool("paused");
        if (_recording.IsPaused != paused && !_recording.SetPaused(paused))
            throw new RequestFailure(EngineStatus.ResourceActionFailed, paused ? "The recording couldn't pause." : "The recording couldn't resume.");
        Emit("RecordStateChanged", RecordState(true, paused ? "OBS_WEBSOCKET_OUTPUT_PAUSED" : "OBS_WEBSOCKET_OUTPUT_RESUMED"));
        return GetRecordStatus(args);
    }

    private JsonObject RecordState(bool active, string state) => new()
    {
        ["outputActive"] = active,
        ["outputState"] = state,
        ["outputPath"] = _recordingPath,
        ["outputPaused"] = _recording?.IsPaused ?? false,
    };

    private void OnRecordingEvent(RecordOutput output, StreamOutputEvent e)
    {
        if (_shuttingDown || !ReferenceEquals(output, _recording)) return;
        if (e.Kind == StreamOutputEventKind.Started)
            Emit("RecordStateChanged", RecordState(true, ObsNames.OutputStarted));
        else if (e.Kind == StreamOutputEventKind.Stopped)
        {
            var state = RecordState(false, ObsNames.OutputStopped);
            state["success"] = e.Code == ObsConst.OutputSuccess;
            _recording = null;
            _recordingStopped = null;
            output.Dispose();
            Emit("RecordStateChanged", state);
            _recordingPath = null;
        }
    }

    private JsonNode? GetRecordStatus(RequestArgs args)
    {
        var recorded = (ulong)(_recording?.Recorded.TotalMilliseconds ?? 0);
        return new JsonObject
        {
            ["outputActive"] = _recording is not null,
            ["outputPaused"] = _recording?.IsPaused ?? false,
            ["outputTimecode"] = ObsNames.Timecode(recorded),
            ["outputDuration"] = recorded,
            ["outputBytes"] = _recording?.TotalBytes ?? 0,
            ["outputPath"] = _recordingPath,
            ["voiceTrack"] = _recording?.HasVoiceTrack ?? false,
        };
    }

    private JsonNode? InactiveOutput(RequestArgs args) => new JsonObject { ["outputActive"] = false };
}
