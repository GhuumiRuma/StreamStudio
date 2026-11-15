using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Preview;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// Live with the built-in engine while the layout is edited. Twitch's 1080p60 stream and TikTok's own stream both go to
/// a MediaMTX on 127.0.0.1, so nothing leaves the PC, while the test sits still and then moves items 60 times a second:
/// first on Twitch's picture, then on TikTok's picture with its preview showing. Stream Studio itself sends about 8 moves
/// a second while she drags (COMMIT_MS in obs-arrange.js), so this is harder than her mouse. Opt-in twice over
/// (STREAMSTUDIO_INTEGRATION=1 and STREAMSTUDIO_PERF=1). It never starts while anyone on this PC is live and stops as soon
/// as someone goes live. Writes plain numbers to the test output, and adds them to STREAMSTUDIO_PERF_OUT when that's set.
/// </summary>
public sealed partial class LayoutEditorPerfTests
{
    private const string TwitchKey = "perf-twitch";
    private const string TikTokKey = "perf-tiktok";

    // The engine's names for the two streams (StreamOutput), which libobs's log lines use.
    private const string TwitchOutput = "Stream Studio stream";
    private const string TikTokOutput = "Stream Studio TikTok stream";
    private const double FrameMs = 1000.0 / 60;
    private const double Radius = 150;
    private const double PeriodSeconds = 3;
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
    private const string AlertsPage = "<!doctype html><html><body style=\"margin:0;color:#fff;font:64px sans-serif\"><div id=\"t\"></div>"
        + "<script>setInterval(function () { document.getElementById('t').textContent = new Date().toISOString(); }, 100);</script></body></html>";

    private static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(20);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly string[] OtherApps = ["StreamStudio", "Streamlabs OBS", "obs64", "obs32", "ffmpeg", "mediamtx"];
    private static readonly string[] HelperNames = ["obs-browser-page", "obs-ffmpeg-mux", "obs-nvenc-test"];
    private static readonly string[] TwitchDragged = ["Webcam", "Logo", "Title"];
    private static readonly string[] TikTokDragged = ["Webcam", "Alerts"];

    /// <summary>0.5.0's measurement: Twitch at 1080p60 and 6000 kbps, TikTok's Light picture (720x1280 at 30 fps, 3000 kbps).</summary>
    private static readonly LiveSetup Editing = new("Editing the layout while live", "the live editing test", "ss05-perf-", 1080, 60, 6000, 720, 1280, 3000, 30);

    [Fact(Timeout = 900000)]
    public async Task EditingWhileLiveDropsNoFrames()
    {
        var phases = (await RunLiveAsync(Editing, TestContext.Current.CancellationToken)).Phases;
        Assert.Equal(3, phases.Count);
        foreach (var phase in phases)
        {
            Assert.True(phase.ActiveFps > 58, Invariant($"{phase.Name}: the engine should keep 60 fps while live, but averaged {phase.ActiveFps:0.0}."));
            if (phase.Drag is not { } drag)
            {
                continue;
            }

            Assert.True(phase.Lagged + phase.EncoderSkipped + phase.Dropped == 0,
                Invariant($"{phase.Name}: {phase.Lagged} frames lagged, {phase.EncoderSkipped} were skipped by the encoder and {phase.Dropped} were dropped on the way out."));
            Assert.True(drag.Moves > 0, $"{phase.Name}: nothing moved.");
            Assert.True(drag.Failures == 0, Invariant($"{phase.Name}: {drag.Failures} of {drag.Moves} moves failed, the first with: {drag.FirstFailure}"));
        }
    }

    /// <summary>Goes live with <paramref name="setup"/>, measures the three phases and reports them; skips when anyone on this PC is live.</summary>
    private static async Task<LiveResult> RunLiveAsync(LiveSetup setup, CancellationToken ct)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", $"Set STREAMSTUDIO_INTEGRATION=1 to run {setup.Test}.");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_PERF") == "1", $"Set STREAMSTUDIO_PERF=1 to run {setup.Test}.");
        var obsZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        var mediamtxZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX_ZIP", "mediamtx_v1.21.1_windows_amd64.zip");
        var live = LiveReason(null, 0);
        Assert.SkipWhen(live is not null, $"{live}, so {setup.Test} waits.");

        var used = new HashSet<int>();
        var api = TestPorts.Next(used);
        var rtmp = TestPorts.Next(used);
        var report = new List<string>();
        var phases = new List<PhaseResult>();
        (WholeRun? Twitch, WholeRun? TikTok, long EncodingLag) wholeRun = default;
        try
        {
            await GameCaptureE2ETests.WithEngineAsync(obsZip, async run => wholeRun = await BodyAsync(run, setup, mediamtxZip, api, rtmp, report, phases, ct), ct, new PerfRelay(rtmp), setup.FolderPrefix);
        }
        finally
        {
            foreach (var line in report)
            {
                TestContext.Current.TestOutputHelper?.WriteLine(line);
            }

            if (Environment.GetEnvironmentVariable("STREAMSTUDIO_PERF_OUT") is { Length: > 0 } outFile)
            {
                await File.AppendAllLinesAsync(outFile, report, CancellationToken.None);
            }
        }

        return new LiveResult(phases, wholeRun.Twitch, wholeRun.TikTok, wholeRun.EncodingLag);
    }

    private static async Task<(WholeRun? Twitch, WholeRun? TikTok, long EncodingLag)> BodyAsync(
        GameCaptureE2ETests.EngineRun run, LiveSetup setup, string mediamtxZip, int api, int rtmp, List<string> report, List<PhaseResult> phases, CancellationToken ct)
    {
        var sinkDir = Path.Combine(run.Root, "sink");
        Directory.CreateDirectory(sinkDir);
        var sinkExe = Path.Combine(sinkDir, "mediamtx.exe");
        using (var zip = ZipFile.OpenRead(mediamtxZip))
        {
            var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.Name, "mediamtx.exe", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("The MediaMTX zip has no mediamtx.exe.");
            entry.ExtractToFile(sinkExe, overwrite: true);
        }

        var config = Path.Combine(sinkDir, "sink.yml");
        await File.WriteAllTextAsync(config, SinkConfig(api, rtmp), ct);
        var sinkLog = new StringBuilder();
        using var sink = StartProcess(sinkExe, [config], sinkDir, sinkLog);
        var live = false;
        try
        {
            await WaitForSinkAsync(sink, api, sinkLog, ct);
            var c = run.Controller;
            var width = setup.TwitchHeight * 16 / 9;
            await c.RequestAsync("SetVideoSettings", new JsonObject { ["baseWidth"] = 1920, ["baseHeight"] = 1080, ["outputWidth"] = width, ["outputHeight"] = setup.TwitchHeight, ["fpsNumerator"] = setup.TwitchFps, ["fpsDenominator"] = 1 }, ct);
            await c.RequestAsync("SetProfileParameter", new JsonObject { ["parameterCategory"] = "SimpleOutput", ["parameterName"] = "VBitrate", ["parameterValue"] = setup.TwitchKbps.ToString(CultureInfo.InvariantCulture) }, ct);
            var encoder = ProfileValue(await c.RequestAsync("GetProfileParameter", new JsonObject { ["parameterCategory"] = "SimpleOutput", ["parameterName"] = "StreamEncoder" }, ct)) ?? "?";
            var ids = await SetUpSceneAsync(run, ct);

            // The live picture shows the whole time, as it does in Studio.
            const int capacityWidth = PreviewBufferLayout.DefaultCapacityWidth;
            const int capacityHeight = PreviewBufferLayout.DefaultCapacityHeight;
            var length = PreviewBufferLayout.TotalSize(capacityWidth, capacityHeight);
            using var memory = MemoryMappedFile.CreateNew(null, length);
            using var preview = new EnginePreviewService(run.Supervisor, new AlwaysVisible(), NullLogger<EnginePreviewService>.Instance);
            preview.SetBuffer(new PreviewBufferInfo(memory.SafeMemoryMappedFileHandle.DangerousGetHandle(), length, capacityWidth, capacityHeight));
            using var viewer = preview.Show();
            await preview.Settled;
            Assert.True(await UntilAsync(() => Task.FromResult(preview.Available), TimeSpan.FromSeconds(15), ct), "The live picture didn't start in the engine.");

            if (LiveReason(run.Root, 0) is { } before)
            {
                Assert.Skip($"{before}, so {setup.Test} waits.");
            }

            live = true;
            await c.StartStreamingAsync(ct);
            Assert.True(
                await UntilAsync(async () => Bool(await c.RequestAsync("GetStreamStatus", null, ct), "outputActive") && await SinkPathAvailableAsync(api, "app/" + TwitchKey, ct), TimeSpan.FromSeconds(30), ct),
                $"Twitch's stream didn't reach the test server: {Tail(sinkLog, 5)}");
            var tiktok = await RequestEngineAsync(run, EngineProtocol.SetTikTokStream, new JsonObject
            {
                ["enabled"] = true, ["key"] = TikTokKey, ["width"] = setup.TikTokWidth, ["height"] = setup.TikTokHeight, ["bitrateKbps"] = setup.TikTokKbps, ["maxFps"] = setup.TikTokMaxFps, ["encoder"] = "auto",
            }, ct);
            Assert.True(Bool(tiktok, "active"), "TikTok's own stream didn't start.");
            Assert.True(await UntilAsync(() => SinkPathAvailableAsync(api, "app/" + TikTokKey, ct), TimeSpan.FromSeconds(30), ct), $"TikTok's stream didn't reach the test server: {Tail(sinkLog, 5)}");

            // TikTok's picture gets its own places for the webcam and the alerts; the rest follows Twitch's picture.
            var tiktokStarts = new (double X, double Y)[] { (140, 1300), (140, 200) };
            var layout = await RequestEngineAsync(run, EngineProtocol.SetTikTokLayout, new JsonObject
            {
                ["sceneName"] = run.Scene,
                ["items"] = new JsonArray(TikTokMove(ids["Webcam"], tiktokStarts[0].X, tiktokStarts[0].Y, 1.25), TikTokMove(ids["Alerts"], tiktokStarts[1].X, tiktokStarts[1].Y)),
            }, ct);
            var custom = layout.GetProperty("items").EnumerateArray().Where(i => Bool(i, "custom")).Select(i => i.GetProperty("sourceName").GetString()).ToList();
            Assert.Contains("Webcam", custom);
            Assert.Contains("Alerts", custom);

            await Task.Delay(2000, ct);
            var info = run.Supervisor.Current?.Info;
            var expected = (encoder.Contains("nvenc", StringComparison.OrdinalIgnoreCase) ? 1 : 0) + (info?.NvencAvailable == true ? 1 : 0);
            var own = GameCaptureE2ETests.NvencSessions();
            if (own > expected)
            {
                Assert.Skip(Invariant($"The graphics card has {own} encoding sessions and this test made {expected}, so someone else is live; {setup.Test} stopped."));
            }

            report.Add(Invariant($"{setup.Title}, built-in engine (libobs {info?.ObsVersion ?? "?"}), on a PC with {Environment.ProcessorCount} logical processors."));
            report.Add(Invariant($"Twitch: {width}x{setup.TwitchHeight} at {setup.TwitchFps} fps, {setup.TwitchKbps} kbps, encoder {encoder}. TikTok's own picture: {setup.TikTokWidth}x{setup.TikTokHeight} at up to {setup.TikTokMaxFps} fps, {setup.TikTokKbps} kbps, encoder auto (NVENC {(info?.NvencAvailable == true ? "available" : "not available")})."));
            report.Add("Scene: a full-canvas colour, a 640x360 colour (Webcam), a 256x256 picture (Logo), a text (Title) and an 800x600 browser page that changes 10 times a second (Alerts). TikTok's picture has its own places for Webcam and Alerts.");
            report.Add("Both streams go to a test server on 127.0.0.1, so nothing leaves the PC. The 960x540 live picture shows the whole time.");
            report.Add(Invariant($"Encoding sessions on the graphics card while live: {own}, all this test's."));

            var starts = new Dictionary<string, ObsTransform>(StringComparer.Ordinal);
            foreach (var name in TwitchDragged)
            {
                var answer = await c.RequestAsync("GetSceneItemTransform", new JsonObject { ["sceneName"] = run.Scene, ["sceneItemId"] = ids[name] }, ct);
                starts[name] = ObsTransform.FromJson(answer.GetProperty("sceneItemTransform"));
            }

            async Task MeasureAsync(string name, Func<double, Task<string?>>? move)
            {
                var phase = await MeasurePhaseAsync(run, name, api, own, move, ct);
                phases.Add(phase);
                report.Add(phase.Describe());
                if (phase.Stopped is { } why)
                {
                    Assert.Skip($"{why}, so {setup.Test} stopped.");
                }
            }

            await MeasureAsync("A. Live, nothing moving", null);
            await MeasureAsync("B1. Moving 3 items on Twitch's picture 60 times a second", async seconds =>
            {
                var requests = new List<ObsBatchRequest>(TwitchDragged.Length);
                for (var i = 0; i < TwitchDragged.Length; i++)
                {
                    var start = starts[TwitchDragged[i]];
                    var (x, y) = Circle(start.PositionX, start.PositionY, seconds, i);
                    requests.Add(new ObsBatchRequest("SetSceneItemTransform", new JsonObject
                    {
                        ["sceneName"] = run.Scene,
                        ["sceneItemId"] = ids[TwitchDragged[i]],
                        ["sceneItemTransform"] = (start with { PositionX = x, PositionY = y }).ToRequestJson(),
                    }));
                }

                var results = await c.RequestBatchAsync(requests, false, ct);
                if (results.Count != requests.Count)
                {
                    return Invariant($"{results.Count} answers to {requests.Count} moves");
                }

                return results.FirstOrDefault(r => !r.Success) is { } failed ? Invariant($"{failed.RequestType} failed ({failed.Code}): {failed.Comment}") : null;
            });

            await RequestEngineAsync(run, EngineProtocol.SetTikTokPreview, new JsonObject { ["enabled"] = true, ["sceneName"] = run.Scene }, ct);
            await MeasureAsync("B2. Moving 2 items on TikTok's picture 60 times a second, with its preview showing", async seconds =>
            {
                var items = new JsonArray();
                for (var i = 0; i < TikTokDragged.Length; i++)
                {
                    var (x, y) = Circle(tiktokStarts[i].X, tiktokStarts[i].Y, seconds, i);
                    items.Add(TikTokMove(ids[TikTokDragged[i]], x, y));
                }

                await RequestEngineAsync(run, EngineProtocol.SetTikTokLayout, new JsonObject { ["sceneName"] = run.Scene, ["items"] = items }, ct);
                return null;
            });
            await RequestEngineAsync(run, EngineProtocol.SetTikTokPreview, new JsonObject { ["enabled"] = false }, ct);

            await StopLiveAsync(run, ct);
            live = false;
            var lines = LogLines(run.Root);
            for (var waited = 0; waited < 10 && (WholeRun.From(lines, TwitchOutput) is null || WholeRun.From(lines, TikTokOutput) is null); waited++)
            {
                await Task.Delay(1000, ct);
                lines = LogLines(run.Root);
            }

            report.Add(lines.Count == 0 ? "The engine's log has no lines about the streams." : "What the engine's log says about the streams:");
            report.AddRange(lines);
            var twitchRun = WholeRun.From(lines, TwitchOutput);
            var tiktokRun = WholeRun.From(lines, TikTokOutput);
            var encodingLag = WholeRun.EncodingLag(lines);
            report.Add(Invariant($"From going live to stopping: Twitch {twitchRun?.Describe() ?? "isn't in the log"}; TikTok {tiktokRun?.Describe() ?? "isn't in the log"}; {encodingLag} frames skipped by an encoder that fell behind (either stream)."));
            return (twitchRun, tiktokRun, encodingLag);
        }
        finally
        {
            if (live)
            {
                await StopLiveQuietlyAsync(run);
            }

            GameCaptureE2ETests.Stop(sink);
            sink.WaitForExit(5000);
        }
    }

    /// <summary>Adds the scene's five items and puts them in place; returns each item's id by name.</summary>
    private static async Task<Dictionary<string, long>> SetUpSceneAsync(GameCaptureE2ETests.EngineRun run, CancellationToken ct)
    {
        var c = run.Controller;
        var logo = Path.Combine(run.Root, "logo.png");
        await File.WriteAllBytesAsync(logo, Convert.FromBase64String(OnePixelPng), ct);
        var page = Path.Combine(run.Root, "alerts.html");
        await File.WriteAllTextAsync(page, AlertsPage, ct);
        await CreateInputAsync(c, run.Scene, "Backdrop", "color_source_v3", new JsonObject { ["color"] = 0xFF402010, ["width"] = 1920, ["height"] = 1080 }, ct);
        await CreateInputAsync(c, run.Scene, "Webcam", "color_source_v3", new JsonObject { ["color"] = 0xFFC08020, ["width"] = 640, ["height"] = 360 }, ct);
        await CreateInputAsync(c, run.Scene, "Logo", "image_source", new JsonObject { ["file"] = logo }, ct);
        await CreateInputAsync(c, run.Scene, "Title", "text_gdiplus_v3", new JsonObject { ["text"] = "Layout editor perf test" }, ct);
        await CreateInputAsync(c, run.Scene, "Alerts", "browser_source", new JsonObject { ["is_local_file"] = true, ["local_file"] = page, ["width"] = 800, ["height"] = 600, ["reroute_audio"] = true }, ct);

        var ids = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var item in (await c.RequestAsync("GetSceneItemList", new JsonObject { ["sceneName"] = run.Scene }, ct)).GetProperty("sceneItems").EnumerateArray())
        {
            ids[item.GetProperty("sourceName").GetString()!] = item.GetProperty("sceneItemId").GetInt64();
        }

        await PlaceAsync(c, run.Scene, ids["Webcam"], 1200, 640, 1, ct);
        await PlaceAsync(c, run.Scene, ids["Logo"], 400, 620, 256, ct);
        await PlaceAsync(c, run.Scene, ids["Title"], 100, 100, 1, ct);
        await PlaceAsync(c, run.Scene, ids["Alerts"], 560, 240, 1, ct);
        return ids;
    }

    private static async Task CreateInputAsync(ObsController controller, string scene, string name, string kind, JsonObject settings, CancellationToken ct) =>
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = scene, ["inputName"] = name, ["inputKind"] = kind, ["inputSettings"] = settings, ["sceneItemEnabled"] = true }, ct);

    private static async Task PlaceAsync(ObsController controller, string scene, long id, double x, double y, double scale, CancellationToken ct) =>
        await controller.RequestAsync("SetSceneItemTransform", new JsonObject
        {
            ["sceneName"] = scene,
            ["sceneItemId"] = id,
            ["sceneItemTransform"] = new JsonObject { ["positionX"] = x, ["positionY"] = y, ["scaleX"] = scale, ["scaleY"] = scale },
        }, ct);

    private static JsonObject TikTokMove(long id, double x, double y, double? scale = null)
    {
        var transform = new JsonObject { ["positionX"] = x, ["positionY"] = y };
        if (scale is { } s)
        {
            transform["scaleX"] = s;
            transform["scaleY"] = s;
        }

        return new JsonObject { ["sceneItemId"] = id, ["sceneItemTransform"] = transform };
    }

    /// <summary>Where item <paramref name="index"/> is after <paramref name="seconds"/>: on a circle through its start, a third of a turn apart.</summary>
    private static (double X, double Y) Circle(double startX, double startY, double seconds, int index)
    {
        var phase = index * 2 * Math.PI / 3;
        var angle = (2 * Math.PI * seconds / PeriodSeconds) + phase;
        return (startX + (Radius * (Math.Sin(angle) - Math.Sin(phase))), startY + (Radius * (Math.Cos(angle) - Math.Cos(phase))));
    }

    private static Task<JsonElement> RequestEngineAsync(GameCaptureE2ETests.EngineRun run, string type, JsonObject data, CancellationToken ct) =>
        (run.Supervisor.Current ?? throw new InvalidOperationException("The engine isn't running.")).Channel.RequestAsync(type, data, TimeSpan.FromSeconds(10), ct);

    private static async Task<PhaseResult> MeasurePhaseAsync(GameCaptureE2ETests.EngineRun run, string name, int api, int own, Func<double, Task<string?>>? move, CancellationToken ct)
    {
        await Task.Delay(WarmUp, ct);
        if (LiveReason(run.Root, own) is { } before)
        {
            return new PhaseResult { Name = name, Stopped = before };
        }

        using var gpu = GameCaptureE2ETests.GpuSampler.Start(encoder: true);
        var cpuStart = CpuSnapshot(run);
        var statsStart = await run.Controller.RequestAsync("GetStats", null, ct);
        var streamStart = await run.Controller.RequestAsync("GetStreamStatus", null, ct);
        var bytesStart = await SinkBytesAsync(api, ct);
        var preview = new PreviewTally();
        preview.Add(statsStart);
        var watch = Stopwatch.StartNew();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var drag = move is null ? null : Task.Run(() => DragAsync(move, stop.Token, ct), ct);
        var fps = new List<double>();
        var render = new List<double>();
        Task<string?>? check = null;
        var nextCheck = TimeSpan.FromSeconds(5);
        string? stopped = null;
        try
        {
            while (watch.Elapsed < Window)
            {
                await Task.Delay(1000, ct);
                var stats = await run.Controller.RequestAsync("GetStats", null, ct);
                fps.Add(stats.GetProperty("activeFps").GetDouble());
                render.Add(stats.GetProperty("averageFrameRenderTime").GetDouble());
                preview.Add(stats);
                if (check is { IsCompleted: true })
                {
                    stopped = await check;
                    check = null;
                    if (stopped is not null)
                    {
                        break;
                    }
                }

                // Checking takes a moment (nvidia-smi), so it runs beside the moves, never in their way.
                if (check is null && watch.Elapsed >= nextCheck)
                {
                    check = Task.Run(() => LiveReason(run.Root, own), ct);
                    nextCheck += TimeSpan.FromSeconds(5);
                }
            }

            if (stopped is null && check is not null)
            {
                stopped = await check;
            }
        }
        finally
        {
            await stop.CancelAsync();
        }

        var dragged = drag is null ? null : await drag;
        if (stopped is not null)
        {
            return new PhaseResult { Name = name, Stopped = stopped };
        }

        var cpuEnd = CpuSnapshot(run);
        var seconds = watch.Elapsed.TotalSeconds;
        var statsEnd = await run.Controller.RequestAsync("GetStats", null, ct);
        var streamEnd = await run.Controller.RequestAsync("GetStreamStatus", null, ct);
        var bytesEnd = await SinkBytesAsync(api, ct);
        var (gpuAverage, gpuMax) = gpu.Stop();
        var (encoderAverage, encoderMax) = gpu.Encoder;
        preview.Add(statsEnd);
        var cpu = TimeSpan.Zero;
        foreach (var (pid, time) in cpuEnd)
        {
            cpu += cpuStart.TryGetValue(pid, out var start) ? time - start : time;
        }

        return new PhaseResult
        {
            Name = name,
            Cores = cpu.TotalSeconds / seconds,
            Processes = cpuEnd.Count,
            GpuAverage = gpuAverage,
            GpuMax = gpuMax,
            VideoEncoderAverage = encoderAverage,
            VideoEncoderMax = encoderMax,
            ActiveFps = fps.Count == 0 ? 0 : fps.Average(),
            LowestFps = fps.Count == 0 ? 0 : fps.Min(),
            RenderMs = render.Count == 0 ? 0 : render.Average(),
            Lagged = Delta(statsStart, statsEnd, "renderSkippedFrames"),
            RenderFrames = Delta(statsStart, statsEnd, "renderTotalFrames"),
            EncoderSkipped = Delta(statsStart, statsEnd, "outputSkippedFrames"),
            EncoderFrames = Delta(statsStart, statsEnd, "outputTotalFrames"),
            Dropped = Delta(streamStart, streamEnd, "outputSkippedFrames"),
            StreamFrames = Delta(streamStart, streamEnd, "outputTotalFrames"),
            TwitchKbps = Kbps(bytesStart, bytesEnd, "app/" + TwitchKey, seconds),
            TikTokKbps = Kbps(bytesStart, bytesEnd, "app/" + TikTokKey, seconds),
            PreviewFps = preview.Frames / seconds,
            PreviewSize = preview.Size,
            PreviewAverageMs = preview.AverageMs,
            PreviewWorstMs = preview.WorstMs,
            PreviewMapFailures = preview.MapFailures,
            Drag = dragged,
        };
    }

    /// <summary>
    /// Calls <paramref name="move"/> at every 60 fps frame until <paramref name="stop"/>, one at a time (a slow answer
    /// skips frames rather than piling moves up). Moves themselves use <paramref name="ct"/>, so stopping never cuts one off.
    /// </summary>
    private static async Task<DragResult> DragAsync(Func<double, Task<string?>> move, CancellationToken stop, CancellationToken ct)
    {
        using var resolution = TimerResolution.Raise();
        var trips = new List<double>();
        var failures = 0;
        string? firstFailure = null;
        long frame = 0;
        var watch = Stopwatch.StartNew();
        while (!stop.IsCancellationRequested)
        {
            var started = watch.Elapsed.TotalMilliseconds;
            string? failure;
            try
            {
                failure = await move(started / 1000);
            }
            catch (Exception ex) when (ex is EngineRequestException or ObsRequestException or ObsException or TimeoutException)
            {
                failure = ex.Message;
            }

            trips.Add(watch.Elapsed.TotalMilliseconds - started);
            if (failure is not null)
            {
                failures++;
                firstFailure ??= failure;
            }

            var elapsed = watch.Elapsed.TotalMilliseconds;
            frame = Math.Max(frame + 1, (long)Math.Ceiling(elapsed / FrameMs));
            var wait = (frame * FrameMs) - elapsed;
            if (wait >= 1)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(wait), stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        var seconds = watch.Elapsed.TotalSeconds;
        return new DragResult(trips.Count, trips.Count / seconds, Percentile(trips, 0.5), Percentile(trips, 0.95), trips.Count == 0 ? 0 : trips.Max(), failures, firstFailure);
    }

    private static double Percentile(List<double> values, double fraction)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToList();
        return sorted[(int)Math.Clamp(Math.Ceiling(fraction * sorted.Count) - 1, 0, sorted.Count - 1)];
    }

    /// <summary>CPU time so far of the engine and its helpers (the browser page, the muxer, the NVENC check) started from this test's folder.</summary>
    private static Dictionary<int, TimeSpan> CpuSnapshot(GameCaptureE2ETests.EngineRun run)
    {
        run.EngineProcess.Refresh();
        var snapshot = new Dictionary<int, TimeSpan> { [run.EngineProcess.Id] = run.EngineProcess.TotalProcessorTime };
        var prefix = Path.GetFullPath(run.Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var name in HelperNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.MainModule?.FileName is { } file && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            snapshot[process.Id] = process.TotalProcessorTime;
                        }
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                    {
                    }
                }
            }
        }

        return snapshot;
    }

    /// <summary>
    /// Why someone on this PC may be live (null when nobody is): a connection on port 1935, OBS, Streamlabs, Stream Studio,
    /// FFmpeg or MediaMTX running from anywhere but <paramref name="root"/>, or more NVENC sessions than this test's own.
    /// </summary>
    internal static string? LiveReason(string? root, int ownSessions)
    {
        var streaming = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
            .Any(c => c.State == TcpState.Established && (c.RemoteEndPoint.Port == 1935 || c.LocalEndPoint.Port == 1935));
        if (streaming)
        {
            return "Something on this PC is streaming (a connection on port 1935)";
        }

        if (OtherAppRunning(root) is { } app)
        {
            return app + " is running";
        }

        var sessions = GameCaptureE2ETests.NvencSessions();
        return sessions > ownSessions ? Invariant($"The graphics card is encoding {sessions - ownSessions} more stream(s) than this test's") : null;
    }

    private static string? OtherAppRunning(string? root)
    {
        var prefix = root is null ? null : Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var name in OtherApps)
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                {
                    // One that has ended isn't running, even while Windows still lists it (another program holding it
                    // open, or the copy Windows makes of a frozen app to report it, which never runs).
                    if (HasEnded(process))
                    {
                        continue;
                    }

                    string? file = null;
                    try
                    {
                        file = process.MainModule?.FileName;
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                    {
                    }

                    if (prefix is null || file is null || !file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return Invariant($"{name} (process {process.Id})");
                    }
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        return null;
    }

    private static bool HasEnded(Process process)
    {
        try
        {
            return process.Threads.Count == 0 || process.HasExited;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            // It can't be looked at (OBS running as administrator, say), so it counts as running.
            return false;
        }
    }

    private static async Task StopLiveAsync(GameCaptureE2ETests.EngineRun run, CancellationToken ct)
    {
        await RequestEngineAsync(run, EngineProtocol.SetTikTokStream, new JsonObject { ["enabled"] = false }, ct);
        await run.Controller.StopStreamingAsync(ct);
        Assert.True(await UntilAsync(async () => !Bool(await run.Controller.RequestAsync("GetStreamStatus", null, ct), "outputActive"), TimeSpan.FromSeconds(15), ct), "The stream didn't stop.");

        // The outputs write their frame counts to the log as they stop.
        await Task.Delay(1500, ct);
    }

    private static async Task StopLiveQuietlyAsync(GameCaptureE2ETests.EngineRun run)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await RequestEngineAsync(run, EngineProtocol.SetTikTokStream, new JsonObject { ["enabled"] = false }, timeout.Token);
        }
        catch (Exception ex) when (ex is EngineRequestException or IOException or TimeoutException or OperationCanceledException or InvalidOperationException)
        {
        }

        try
        {
            await run.Controller.StopStreamingAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is ObsException or ObsRequestException or IOException or TimeoutException or OperationCanceledException or InvalidOperationException)
        {
        }
    }

    /// <summary>The lines in the engine's logs about the outputs: frames sent, lagged, skipped and dropped, and TikTok's stream starting and stopping.</summary>
    private static List<string> LogLines(string root)
    {
        var lines = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (line.Contains("Output '", StringComparison.Ordinal) || line.Contains("encoding lag", StringComparison.Ordinal) || line.Contains("TikTok's own stream", StringComparison.Ordinal))
                    {
                        lines.Add("  " + line.Trim());
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return lines;
    }

    private static string SinkConfig(int apiPort, int rtmpPort) =>
        "{\"logLevel\":\"info\",\"api\":true,\"apiAddress\":\"127.0.0.1:__API__\",\"metrics\":false,\"pprof\":false,\"rtsp\":false,\"hls\":false,\"webrtc\":false,\"srt\":false,\"moq\":false,\"rtmp\":true,\"rtmpAddress\":\"127.0.0.1:__RTMP__\",\"authMethod\":\"internal\",\"authInternalUsers\":[{\"user\":\"any\",\"pass\":\"\",\"ips\":[\"127.0.0.1/32\",\"::1/128\"],\"permissions\":[{\"action\":\"publish\"},{\"action\":\"read\"},{\"action\":\"api\"}]}],\"paths\":{\"all_others\":{}}}"
            .Replace("__API__", apiPort.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__RTMP__", rtmpPort.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static Process StartProcess(string fileName, IEnumerable<string> args, string workDir, StringBuilder capture)
    {
        var start = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = workDir };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        var process = Process.Start(start)!;
        DataReceivedEventHandler append = (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            lock (capture)
            {
                capture.AppendLine(e.Data);
            }
        };
        process.OutputDataReceived += append;
        process.ErrorDataReceived += append;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static async Task WaitForSinkAsync(Process sink, int apiPort, StringBuilder sinkLog, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (sink.HasExited)
            {
                throw new InvalidOperationException($"The test server (MediaMTX) exited with code {sink.ExitCode}: {Tail(sinkLog, 5)}");
            }

            try
            {
                using var answer = await Http.GetAsync(new Uri($"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}/v3/paths/list"), ct);
                if (answer.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
            }

            await Task.Delay(200, ct);
        }

        throw new TimeoutException($"The test server (MediaMTX) didn't answer on port {apiPort}: {Tail(sinkLog, 5)}");
    }

    private static async Task<JsonDocument> SinkPathsAsync(int apiPort, CancellationToken ct) =>
        JsonDocument.Parse(await Http.GetStringAsync(new Uri($"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}/v3/paths/list"), ct));

    private static async Task<bool> SinkPathAvailableAsync(int apiPort, string path, CancellationToken ct)
    {
        using var doc = await SinkPathsAsync(apiPort, ct);
        return doc.RootElement.TryGetProperty("items", out var items) && items.EnumerateArray().Any(item =>
            item.TryGetProperty("name", out var name) && name.GetString() == path
            && item.TryGetProperty("available", out var available) && available.ValueKind == JsonValueKind.True);
    }

    /// <summary>Bytes the test server has received so far on each path.</summary>
    private static async Task<Dictionary<string, long>> SinkBytesAsync(int apiPort, CancellationToken ct)
    {
        using var doc = await SinkPathsAsync(apiPort, ct);
        var bytes = new Dictionary<string, long>(StringComparer.Ordinal);
        if (doc.RootElement.TryGetProperty("items", out var items))
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var name) && name.GetString() is { } path)
                {
                    bytes[path] = Long(item, "inboundBytes") is var inbound && inbound > 0 ? inbound : Long(item, "bytesReceived");
                }
            }
        }

        return bytes;
    }

    private static double Kbps(Dictionary<string, long> start, Dictionary<string, long> end, string path, double seconds) =>
        end.TryGetValue(path, out var after) ? (after - start.GetValueOrDefault(path)) * 8 / 1000.0 / seconds : 0;

    private static string Tail(StringBuilder log, int lines)
    {
        string text;
        lock (log)
        {
            text = log.ToString();
        }

        var all = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return all.Length == 0 ? "(no output)" : string.Join(" | ", all.TakeLast(lines));
    }

    private static async Task<bool> UntilAsync(Func<Task<bool>> condition, TimeSpan timeout, CancellationToken ct)
    {
        async Task<bool> CheckAsync()
        {
            try
            {
                return await condition();
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                return false;
            }
        }

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (await CheckAsync())
            {
                return true;
            }

            await Task.Delay(250, ct);
        }

        return await CheckAsync();
    }

    /// <summary>A GetProfileParameter answer: the value set, or the engine's default when nothing was set.</summary>
    private static string? ProfileValue(JsonElement answer) =>
        answer.TryGetProperty("parameterValue", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()
        : answer.TryGetProperty("defaultParameterValue", out var fallback) && fallback.ValueKind == JsonValueKind.String ? fallback.GetString()
        : null;

    private static bool Bool(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static long Long(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.TryGetInt64(out var result) ? result : 0;

    private static double Real(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.TryGetDouble(out var result) ? result : 0;

    private static long Delta(JsonElement start, JsonElement end, string name) => Long(end, name) - Long(start, name);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static string Number(double? value, string format) => value is { } v ? v.ToString(format, CultureInfo.InvariantCulture) : "?";

    private sealed record DragResult(int Moves, double PerSecond, double P50, double P95, double Max, int Failures, string? FirstFailure);

    /// <summary>What a live measurement sends: Twitch's picture (16:9, made from 1920x1080) and TikTok's own picture.</summary>
    /// <param name="Title">How the report starts.</param>
    /// <param name="Test">What the skip messages call the test.</param>
    /// <param name="FolderPrefix">The test folder's name in %TEMP%.</param>
    /// <param name="TikTokMaxFps">The most frames a second TikTok's picture sends (every frame up to it).</param>
    private sealed record LiveSetup(string Title, string Test, string FolderPrefix, int TwitchHeight, int TwitchFps, int TwitchKbps, int TikTokWidth, int TikTokHeight, int TikTokKbps, int TikTokMaxFps);

    /// <summary>The measured phases, and what the engine's log says about each stream from going live to stopping.</summary>
    /// <param name="EncodingLag">Frames skipped because an encoder fell behind, either stream (libobs only logs it when there are some).</param>
    private sealed record LiveResult(List<PhaseResult> Phases, WholeRun? Twitch, WholeRun? TikTok, long EncodingLag);

    /// <summary>One stream from going live to stopping, from the lines libobs logs as it stops.</summary>
    /// <param name="Sent">Frames sent.</param>
    /// <param name="Lagged">Frames the engine drew late while it was live (the whole picture's, not just this stream's).</param>
    /// <param name="Dropped">Frames dropped because the connection couldn't keep up.</param>
    private sealed record WholeRun(long Sent, long Lagged, long Dropped)
    {
        /// <summary>The stream libobs calls <paramref name="output"/> ("Stream Studio stream" is Twitch's), or null when it isn't in the log.</summary>
        public static WholeRun? From(IEnumerable<string> lines, string output)
        {
            var marker = $"Output '{output}': ";
            long? sent = null;
            long lagged = 0, dropped = 0;
            foreach (var text in Once(lines, marker))
            {
                var rest = text[marker.Length..];
                if (FramesOutputLine().Match(rest) is { Success: true } frames)
                {
                    sent = (sent ?? 0) + long.Parse(frames.Groups["n"].Value, CultureInfo.InvariantCulture);
                }
                else if (LaggedLine().Match(rest) is { Success: true } late)
                {
                    lagged += long.Parse(late.Groups["n"].Value, CultureInfo.InvariantCulture);
                }
                else if (DroppedLine().Match(rest) is { Success: true } lost)
                {
                    dropped += long.Parse(lost.Groups["n"].Value, CultureInfo.InvariantCulture);
                }
            }

            return sent is { } total ? new WholeRun(total, lagged, dropped) : null;
        }

        public static long EncodingLag(IEnumerable<string> lines) =>
            Once(lines, "Video stopped, ").Sum(l => EncodingLagLine().Match(l) is { Success: true } m ? long.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 0);

        public string Describe() => Invariant($"{Sent} frames sent, {Lagged} lagged, {Dropped} dropped");

        /// <summary>Each line's text from <paramref name="marker"/> on, once (the same line can be in more than one log).</summary>
        private static IEnumerable<string> Once(IEnumerable<string> lines, string marker) => lines
            .Select(l => l.IndexOf(marker, StringComparison.Ordinal) is var i and >= 0 ? l[i..] : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal);
    }

    // libobs's lines as an output stops ("Total frames output: 3550 (3600 attempted)" counts the sent ones first).
    [GeneratedRegex(@"^Total frames output: (?<n>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex FramesOutputLine();

    [GeneratedRegex(@"^Number of lagged frames due to rendering lag/stalls: (?<n>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex LaggedLine();

    [GeneratedRegex(@"^Number of dropped frames due to insufficient bandwidth/connection stalls: (?<n>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex DroppedLine();

    [GeneratedRegex(@"skipped frames due to encoding lag: (?<n>\d+)/\d+", RegexOptions.CultureInvariant)]
    private static partial Regex EncodingLagLine();

    private sealed class PhaseResult
    {
        public required string Name { get; init; }

        /// <summary>Why the phase stopped early (someone went live), or null.</summary>
        public string? Stopped { get; init; }

        public double Cores { get; init; }

        public int Processes { get; init; }

        public double? GpuAverage { get; init; }

        public double? GpuMax { get; init; }

        /// <summary>The graphics card's video encoder (NVENC) for both streams together, or null without an NVIDIA card.</summary>
        public double? VideoEncoderAverage { get; init; }

        public double? VideoEncoderMax { get; init; }

        public double ActiveFps { get; init; }

        public double LowestFps { get; init; }

        public double RenderMs { get; init; }

        public long Lagged { get; init; }

        public long RenderFrames { get; init; }

        public long EncoderSkipped { get; init; }

        public long EncoderFrames { get; init; }

        public long Dropped { get; init; }

        public long StreamFrames { get; init; }

        public double TwitchKbps { get; init; }

        public double TikTokKbps { get; init; }

        public double PreviewFps { get; init; }

        public string PreviewSize { get; init; } = "none";

        public double PreviewAverageMs { get; init; }

        public double PreviewWorstMs { get; init; }

        public long PreviewMapFailures { get; init; }

        public DragResult? Drag { get; init; }

        public string Describe()
        {
            if (Stopped is not null)
            {
                return $"{Name}: stopped early. {Stopped}.";
            }

            var text = new StringBuilder(Name).Append(": ");
            text.Append(Invariant($"engine CPU {Cores * 100 / Environment.ProcessorCount:0.00} % of the PC ({Cores:0.00} of a core, {Processes} processes), "));
            text.Append(Invariant($"GPU {Number(GpuAverage, "0.0")} % average / {Number(GpuMax, "0")} % peak (its video encoder {Number(VideoEncoderAverage, "0.0")} % / {Number(VideoEncoderMax, "0")} %), {ActiveFps:0.0} fps (lowest {LowestFps:0.0}), frame render {RenderMs:0.000} ms; "));
            text.Append(Invariant($"Twitch: {Lagged} of {RenderFrames} frames lagged, {EncoderSkipped} of {EncoderFrames} skipped by the encoder, {Dropped} of {StreamFrames} dropped on the way out, {TwitchKbps:0} kbps arrived; "));
            text.Append(Invariant($"TikTok: {TikTokKbps:0} kbps arrived; live picture {PreviewFps:0.0} fps at {PreviewSize} ({PreviewAverageMs:0.000} ms average, {PreviewWorstMs:0.000} ms worst since that picture started"));
            text.Append(PreviewMapFailures > 0 ? Invariant($", {PreviewMapFailures} copy failures)") : ")");
            if (Drag is { } d)
            {
                text.Append(Invariant($"; moves: {d.Moves} ({d.PerSecond:0.0} a second), answered in {d.P50:0.0} ms typically, {d.P95:0.0} ms for 95 %, {d.Max:0.0} ms at worst, {d.Failures} failed"));
            }

            return text.Append('.').ToString();
        }
    }

    /// <summary>The engine's live picture as the page would count it: frames written (across restarts of the picture) and their cost.</summary>
    private sealed class PreviewTally
    {
        private long? _last;

        public long Frames { get; private set; }

        public string Size { get; private set; } = "none";

        public double AverageMs { get; private set; }

        public double WorstMs { get; private set; }

        public long MapFailures { get; private set; }

        public void Add(JsonElement stats)
        {
            if (!stats.TryGetProperty("preview", out var preview) || preview.ValueKind != JsonValueKind.Object)
            {
                _last = null;
                return;
            }

            var written = Long(preview, "framesWritten");
            if (_last is { } last)
            {
                // A new picture (TikTok's preview turned on or off) starts counting again from 0.
                Frames += written >= last ? written - last : written;
            }

            _last = written;
            Size = Invariant($"{Long(preview, "width")}x{Long(preview, "height")}");
            AverageMs = Real(preview, "averageCostMs");

            // The engine's worst is since the picture started, not just this phase.
            WorstMs = Math.Max(WorstMs, Real(preview, "maxCostMs"));
            MapFailures = Math.Max(MapFailures, Long(preview, "mapFailures"));
        }
    }

    /// <summary>Stream Studio's relay as the engine sees it, pointed at the test server instead of 127.0.0.1:1935.</summary>
    private sealed class PerfRelay(int rtmp) : IRelayEngine
    {
        public RelayStatus Status => RelayStatus.Initial;

        public DateTimeOffset? LiveSince => null;

        public string ObsServerUrl => Invariant($"rtmp://127.0.0.1:{rtmp}/app");

        public string ObsStreamKey => TwitchKey;

        public event EventHandler? StatusChanged { add { } remove { } }

        public event EventHandler? Changed { add { } remove { } }

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, string.Empty);

        public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));
    }

    /// <summary>Asks Windows for 1 ms timers while the moves run, so they really come every 16.7 ms.</summary>
    internal sealed partial class TimerResolution : IDisposable
    {
        private bool _raised;

        private TimerResolution(bool raised) => _raised = raised;

        public static TimerResolution Raise() => new(TimeBeginPeriod(1) == 0);

        public void Dispose()
        {
            if (_raised)
            {
                _raised = false;
                _ = TimeEndPeriod(1);
            }
        }

        [LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static partial uint TimeBeginPeriod(uint period);

        [LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static partial uint TimeEndPeriod(uint period);
    }
}
