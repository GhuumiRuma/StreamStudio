using System.Diagnostics;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Spike;

internal sealed partial class SpikeRunner
{
    private CpuSample _idleCpu;

    // --- Step 5: the preview on its own ---------------------------------------------------------------------

    private async Task IdlePreviewAsync()
    {
        var probe = _probe!;
        var renderer = _renderer!;
        var before = FrameCounters.Read();
        var rendererBefore = renderer.GetStats();
        probe.Reset();
        _cpu!.Reset();
        await Task.Delay(TimeSpan.FromSeconds(_config.PreviewSeconds));

        var stats = probe.GetStats();
        _idleCpu = _cpu.Total();
        var canvas = FrameCounters.Read() - before;
        _report["idlePreview"] = new JsonObject
        {
            ["probe"] = ProbeJson(stats),
            ["renderer"] = RendererJson(renderer.GetStats(), rendererBefore),
            ["cpu"] = CpuJson(_idleCpu),
            ["canvas"] = canvas.ToJson(),
        };

        Check("The preview runs at about 30 fps", stats.FramesPerSecond is >= 27 and <= 33,
            $"{Text(stats.FramesPerSecond, "0.0")} fps over {Text(stats.Seconds, "0")} s; gaps between frames: {Text(stats.IntervalAverageMs, "0.0")} ms on average, {Text(stats.IntervalP95Ms, "0.0")} ms for 95% of them.");
        Check("The preview misses almost no frames", stats.MissedFrames <= Math.Max(1, stats.FramesRead / 100),
            $"{stats.MissedFrames} of {stats.FramesRead + stats.MissedFrames} frames were never read; {stats.LateFrames} came more than 50 ms after the one before.");
        Check("Preview frames are picked up quickly", stats.LatencyP95Ms < 10,
            $"95% were read within {Text(stats.LatencyP95Ms, "0.0")} ms of being written (slowest {Text(stats.LatencyMaxMs, "0.0")} ms). "
            + "Each frame shows the canvas as it was one frame (33 ms) earlier, so the graphics card never has to wait.");
    }

    // --- Step 6: stream to the local test server ------------------------------------------------------------

    private async Task StreamAsync(string name)
    {
        VideoEncoderChoice? choice =
            string.Equals(name, "nvenc", StringComparison.OrdinalIgnoreCase) ? VideoEncoderChoice.Nvenc
            : string.Equals(name, "x264", StringComparison.OrdinalIgnoreCase) ? VideoEncoderChoice.X264
            : null;
        if (choice is null)
        {
            Check($"Streams with {name}", false, "Unknown encoder (use nvenc or x264).");
            return;
        }

        var nvenc = choice == VideoEncoderChoice.Nvenc;
        var label = nvenc ? "NVENC" : "x264";
        var checkName = $"Streams {_config.StreamSeconds} s with {label}";
        if (nvenc && !_runtime!.EncoderTypes.Contains(StreamOutput.NvencEncoderId))
        {
            Check(checkName, false, "NVENC isn't available on this PC.");
            return;
        }

        var (safe, state) = await LiveGuard.WaitUntilSafeAsync(nvenc, TimeSpan.FromSeconds(_config.LiveWaitSeconds), message => Log.Info(Category, message));
        if (!safe)
        {
            Check(checkName, false, "Skipped to keep the owner's stream safe: " + state.Reason);
            return;
        }

        using var output = new StreamOutput();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource<StreamOutputEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnects = 0;
        output.Changed += e =>
        {
            switch (e.Kind)
            {
                case StreamOutputEventKind.Started:
                    started.TrySetResult();
                    break;
                case StreamOutputEventKind.Stopped:
                    stopped.TrySetResult(e);
                    started.TrySetResult();
                    break;
                case StreamOutputEventKind.Reconnecting:
                    Interlocked.Increment(ref reconnects);
                    break;
            }
        };

        var options = new StreamOutputOptions(_config.Server!, _config.Key!, choice.Value, _config.VideoBitrateKbps);
        var connect = Stopwatch.StartNew();
        if (!output.Start(options, _runtime!.EncoderTypes, out var error))
        {
            Check(checkName, false, error ?? "The stream couldn't start.");
            return;
        }

        if (!await CompletesWithin(started.Task, TimeSpan.FromSeconds(10)) || stopped.Task.IsCompleted)
        {
            var reason = stopped.Task.IsCompleted ? StreamOutput.DescribeStopCode(stopped.Task.Result.Code) : "it didn't connect within 10 s";
            await StopOutputAsync(output, stopped.Task);
            Check(checkName, false, "The stream didn't start: " + reason);
            return;
        }

        var connectMs = connect.Elapsed.TotalMilliseconds;
        var probe = _probe!;
        var before = FrameCounters.Read();
        probe.Reset();
        _cpu!.Reset();
        var samples = new JsonArray();
        var watch = Stopwatch.StartNew();
        var startBytes = output.GetStats().TotalBytes;
        var lastBytes = startBytes;
        var lastSeconds = 0.0;
        var lastFrames = 0L;
        string? endedEarly = null;
        for (var second = 1; second <= _config.StreamSeconds; second++)
        {
            var wait = TimeSpan.FromSeconds(second) - watch.Elapsed;
            if (wait > TimeSpan.Zero)
            {
                await Task.WhenAny(stopped.Task, Task.Delay(wait));
            }

            if (stopped.Task.IsCompleted)
            {
                endedEarly = "The stream stopped by itself: " + StreamOutput.DescribeStopCode(stopped.Task.Result.Code) + ".";
                break;
            }

            var stats = output.GetStats();
            var now = watch.Elapsed.TotalSeconds;
            var preview = probe.GetStats();
            var counters = FrameCounters.Read() - before;
            samples.Add((JsonNode)new JsonObject
            {
                ["t"] = Number(now),
                ["kbps"] = Number((stats.TotalBytes - lastBytes) * 8 / 1000.0 / (now - lastSeconds), 0),
                ["dropped"] = stats.DroppedFrames,
                ["activeFps"] = Number(Obs.obs_get_active_fps()),
                ["frameMs"] = Number(Obs.obs_get_average_frame_time_ns() / 1e6, 2),
                ["lagged"] = counters.Lagged,
                ["skipped"] = counters.Skipped,
                ["previewFps"] = Number((preview.FramesRead - lastFrames) / (now - lastSeconds)),
                ["cpuPercent"] = Number(_cpu.Sample().MachinePercent),
            });
            lastBytes = stats.TotalBytes;
            lastSeconds = now;
            lastFrames = preview.FramesRead;

            if (second % 5 == 0)
            {
                var live = await Task.Run(() => LiveGuard.Check(nvenc ? 1 : 0));
                if (live.Live)
                {
                    endedEarly = "Stopped early because the owner may be going live: " + live.Reason;
                    break;
                }
            }
        }

        var final = output.GetStats();
        var seconds = watch.Elapsed.TotalSeconds;
        var previewStats = probe.GetStats();
        var cpu = _cpu.Total();
        var frames = FrameCounters.Read() - before;
        var kbps = (final.TotalBytes - startBytes) * 8 / 1000.0 / seconds;
        var encoderId = output.VideoEncoderId;
        var stop = await StopOutputAsync(output, stopped.Task);

        var target = options.VideoBitrateKbps + options.AudioBitrateKbps;
        _report["stream" + label] = new JsonObject
        {
            ["server"] = options.Server,
            ["videoEncoder"] = encoderId,
            ["settings"] = options.ToString(),
            ["connectMs"] = Number(connectMs, 0),
            ["seconds"] = Number(seconds),
            ["framesSent"] = final.TotalFrames,
            ["framesDropped"] = final.DroppedFrames,
            ["reconnects"] = reconnects,
            ["averageKbps"] = Number(kbps, 0),
            ["stop"] = stop is { } s ? StreamOutput.DescribeStopCode(s.Code) : "didn't stop",
            ["endedEarly"] = endedEarly,
            ["canvas"] = frames.ToJson(),
            ["preview"] = ProbeJson(previewStats),
            ["cpu"] = CpuJson(cpu),
            ["samples"] = samples,
        };

        Check(checkName, endedEarly is null && stop?.Code == ObsConst.OutputSuccess && final.DroppedFrames == 0 && reconnects == 0,
            $"{encoderId}: connected in {Text(connectMs, "0")} ms, streamed {Text(seconds, "0.0")} s, sent {final.TotalFrames} frames, dropped {final.DroppedFrames}, "
            + $"reconnected {reconnects} times; {(stop is { } e ? StreamOutput.DescribeStopCode(e.Code) : "it didn't stop when asked")}.{(endedEarly is null ? string.Empty : " " + endedEarly)}");
        Check($"The bitrate is close to {target} kbps with {label}", Math.Abs(kbps - target) <= target * 0.2,
            $"{Text(kbps, "0")} kbps on average ({options.VideoBitrateKbps} kbps video + {options.AudioBitrateKbps} kbps audio requested).");
        var hiccups = frames.Lagged + frames.Skipped;
        Check($"The preview and canvas stay smooth while streaming with {label}",
            previewStats.FramesPerSecond >= 27 && hiccups <= Math.Max(1, frames.Rendered / 200),
            $"Preview {Text(previewStats.FramesPerSecond, "0.0")} fps ({previewStats.MissedFrames} frames missed); canvas: {frames.Lagged} lagged and {frames.Skipped} skipped "
            + $"of {frames.Rendered} frames; engine and page helpers used {Text(cpu.MachinePercent, "0.0")}% of the CPU.");

        // Let the test server close its recording before the next run.
        await Task.Delay(TimeSpan.FromSeconds(2));
    }

    private static async Task<StreamOutputEvent?> StopOutputAsync(StreamOutput output, Task<StreamOutputEvent> stopped)
    {
        if (!stopped.IsCompleted)
        {
            output.Stop();
            if (!await CompletesWithin(stopped, TimeSpan.FromSeconds(10)))
            {
                output.Stop(force: true);
                await CompletesWithin(stopped, TimeSpan.FromSeconds(5));
            }
        }

        return stopped.IsCompleted ? await stopped : null;
    }

    // --- Step 7: pausing the preview ------------------------------------------------------------------------

    private async Task PauseAsync()
    {
        var renderer = _renderer!;
        var probe = _probe!;
        renderer.Paused = true;
        await Task.Delay(300);
        var sequence = probe.LastSequence;
        var written = renderer.GetStats().FramesWritten;
        _cpu!.Reset();
        await Task.Delay(TimeSpan.FromSeconds(2));
        var paused = _cpu.Total();
        var noNewFrames = probe.LastSequence == sequence && renderer.GetStats().FramesWritten == written;
        var markedPaused = !probe.ReaderActive;
        _report["pausedPreview"] = new JsonObject { ["cpu"] = CpuJson(paused), ["cpuWithPreview"] = CpuJson(_idleCpu) };
        Check("The preview pauses while nobody is looking", noNewFrames && markedPaused,
            $"No new frames for 2 s: {noNewFrames}; marked as paused for the app: {markedPaused}. The engine and page helpers used "
            + $"{Text(paused.MachinePercent, "0.0")}% of the CPU paused, {Text(_idleCpu.MachinePercent, "0.0")}% with the preview running.");

        renderer.Paused = false;
        probe.Reset();
        await Task.Delay(TimeSpan.FromSeconds(1));
        var resumed = probe.GetStats();
        Check("The preview comes back right away", resumed.FramesRead >= 15 && probe.ReaderActive,
            $"{resumed.FramesRead} frames in the first second after resuming.");
    }

    // --- Report helpers -------------------------------------------------------------------------------------

    private static JsonObject ProbeJson(PreviewProbeStats s) => new()
    {
        ["seconds"] = Number(s.Seconds),
        ["framesRead"] = s.FramesRead,
        ["fps"] = Number(s.FramesPerSecond),
        ["missed"] = s.MissedFrames,
        ["failedReads"] = s.FailedReads,
        ["late"] = s.LateFrames,
        ["latencyAvgMs"] = Number(s.LatencyAverageMs, 2),
        ["latencyP95Ms"] = Number(s.LatencyP95Ms, 2),
        ["latencyMaxMs"] = Number(s.LatencyMaxMs, 2),
        ["intervalAvgMs"] = Number(s.IntervalAverageMs, 2),
        ["intervalP95Ms"] = Number(s.IntervalP95Ms, 2),
        ["intervalMaxMs"] = Number(s.IntervalMaxMs, 2),
        ["copyAvgMs"] = Number(s.CopyAverageMs, 3),
    };

    private static JsonObject RendererJson(PreviewStats now, PreviewStats before) => new()
    {
        ["size"] = $"{now.Width}x{now.Height}",
        ["framesWritten"] = now.FramesWritten - before.FramesWritten,
        ["mapFailures"] = now.MapFailures - before.MapFailures,
        ["graphicsThreadAvgMs"] = Number(now.AverageCostMs, 3),
        ["graphicsThreadMaxMs"] = Number(now.MaxCostMs, 3),
    };

    private static JsonObject CpuJson(CpuSample s) => new()
    {
        ["seconds"] = Number(s.Seconds),
        ["engineCores"] = Number(s.EngineCores, 3),
        ["browserCores"] = Number(s.BrowserCores, 3),
        ["machinePercent"] = Number(s.MachinePercent),
        ["browserProcesses"] = s.BrowserProcesses,
        ["engineWorkingSetMb"] = Number(s.EngineWorkingSet / 1048576.0, 0),
        ["browserWorkingSetMb"] = Number(s.BrowserWorkingSet / 1048576.0, 0),
    };

    /// <summary>libobs's frame counters: canvas frames rendered and lagged, video output frames and skipped ones.</summary>
    private readonly record struct FrameCounters(uint Rendered, uint Lagged, uint Output, uint Skipped)
    {
        public static FrameCounters Read()
        {
            var video = Obs.obs_get_video();
            return new FrameCounters(
                Obs.obs_get_total_frames(),
                Obs.obs_get_lagged_frames(),
                video == 0 ? 0 : Obs.video_output_get_total_frames(video),
                video == 0 ? 0 : Obs.video_output_get_skipped_frames(video));
        }

        public static FrameCounters operator -(FrameCounters a, FrameCounters b) =>
            new(a.Rendered - b.Rendered, a.Lagged - b.Lagged, a.Output - b.Output, a.Skipped - b.Skipped);

        public JsonObject ToJson() => new()
        {
            ["rendered"] = Rendered,
            ["lagged"] = Lagged,
            ["outputFrames"] = Output,
            ["skipped"] = Skipped,
            ["activeFps"] = Number(Obs.obs_get_active_fps()),
            ["averageFrameMs"] = Number(Obs.obs_get_average_frame_time_ns() / 1e6, 2),
        };
    }
}
