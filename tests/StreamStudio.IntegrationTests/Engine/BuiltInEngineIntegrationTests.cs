using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// The built-in video engine end to end, the way the app runs it: the pinned OBS runtime installed from its official
/// zip, StreamStudio.Engine.exe started and supervised, one-click Go Live through the relay to a platform (a local
/// MediaMTX standing in for Twitch), then a clean shutdown with nothing left running. Test sources and x264 only: no
/// cameras, microphones, desktop audio or graphics-card encoder, and nothing leaves 127.0.0.1.
/// </summary>
public sealed class BuiltInEngineIntegrationTests
{
    private const string TwitchKey = "live_987654321_ENGINEFAKEKEY";
    private const string TestText = "Stream Studio engine test";
    private const int VideoKbps = 2500;
    private const int AudioKbps = 160;
    private static readonly TimeSpan StreamFor = TimeSpan.FromSeconds(20);
    private static readonly string[] EngineProcessNames = ["StreamStudio.Engine", "obs-browser-page", "obs-ffmpeg-mux", "obs-nvenc-test"];

    // Every wait below has its own deadline and a descriptive failure. This overall limit is only a safety net and
    // must stay above the sum of the waits, so a slow (busy) PC fails with the step that stalled, not a bare timeout.
    [Fact(Timeout = 600000)]
    public async Task GoesLiveThroughTheRelayAndShutsDownCleanly()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the built-in engine integration test.");
        var mediamtxZip = RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX_ZIP", "the pinned MediaMTX zip");
        var ffmpegZip = RequiredFile("STREAMSTUDIO_TEST_FFMPEG_ZIP", "the pinned FFmpeg zip");
        var obsZip = RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        var hostFiles = EngineHostFiles.ForApp();
        Assert.True(File.Exists(Path.Combine(hostFiles.SourceDirectory, EngineHostFiles.ExecutableName)), $"The engine host should be built into {hostFiles.SourceDirectory}.");

        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "ss-engine-int-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var clock = Stopwatch.StartNew();
        var output = TestContext.Current.TestOutputHelper;
        var sinkLog = new StringBuilder();
        var usedPorts = new HashSet<int>();
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        var provider = services.BuildServiceProvider();
        var providerDisposed = false;
        using var http = new HttpClient();
        Process? sink = null;
        Process? engineProcess = null;
        RelayEngine? relay = null;
        EngineSupervisor? supervisor = null;
        ObsController? controller = null;

        void Log(string message)
        {
            try { output?.WriteLine($"[{clock.Elapsed.TotalSeconds,6:0.0}s] {message}"); }
            catch (InvalidOperationException) { }
        }

        string Describe() =>
            $"Engine {supervisor?.Status.State} ({supervisor?.Status.Message}). "
            + (relay is null ? "Relay not started." : $"Relay {relay.Status.Phase} ({relay.Status.Problem}); " + string.Join("; ", relay.Status.Destinations.Select(d => $"{d.Id} {d.Phase}{(d.LastError is null ? string.Empty : " (" + d.LastError + ")")}")))
            + " Sink log: " + Tail(sinkLog, 3);

        async Task Until(string what, Func<Task<bool>> condition, TimeSpan timeout)
        {
            var started = clock.Elapsed;
            var until = DateTimeOffset.UtcNow + timeout;
            while (!await condition())
            {
                if (DateTimeOffset.UtcNow > until) throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0}s waiting for {what}. {Describe()}");
                await Task.Delay(250, ct);
            }

            Log($"{what} after {(clock.Elapsed - started).TotalSeconds:0.0}s");
        }

        try
        {
            // 1. Install the relay's tools and the engine's runtime from the pinned zips, as the setup wizard does.
            var settings = new SettingsService(paths, provider.GetRequiredService<ILogger<SettingsService>>());
            var tools = new ToolsManager(paths, settings, http, TimeProvider.System, provider.GetRequiredService<ILogger<ToolsManager>>());
            await tools.ImportZipAsync(mediamtxZip, null, ct);
            await tools.ImportZipAsync(ffmpegZip, null, ct);
            await tools.ImportZipAsync(obsZip, null, ct);
            Assert.True(tools.IsReady, tools.Status.Error);
            Assert.True(tools.Status.EngineState == ToolsState.Ready, tools.Status.EngineError);
            var runtimeDir = Path.GetFullPath(tools.EngineRuntimeDirectory!);
            var ffprobe = tools.FfprobePath!;
            Log($"Installed MediaMTX {tools.Status.MediaMtxVersion}, FFmpeg {tools.Status.FfmpegVersion} and OBS {tools.Status.EngineVersion}");

            // 2. A local MediaMTX stands in for Twitch; every other destination is off.
            var sinkRtmp = FreePort(usedPorts);
            var sinkApi = FreePort(usedPorts);
            var ingestPort = FreePort(usedPorts);
            var sinkConfig = Path.Combine(root, "sink.yml");
            await File.WriteAllTextAsync(sinkConfig, SinkConfig(sinkApi, sinkRtmp), ct);
            sink = Start(tools.MediaMtxPath!, [sinkConfig], root, sinkLog);
            await WaitForSinkAsync(sink, sinkApi, sinkLog, ct);
            Log("Sink ready");
            settings.Update(s =>
            {
                s.VideoEngine = VideoEngineKind.BuiltIn;
                s.Relay.IngestPort = ingestPort;
                foreach (var destination in s.Destinations) destination.Enabled = false;
                s.Destinations[0].Enabled = true;
                s.Destinations[0].ServerUrl = $"rtmp://127.0.0.1:{sinkRtmp}/app";
                s.Destinations[0].Mode = DestinationMode.Copy;
            });

            var twitchId = settings.Current.Destinations[0].Id;
            var secrets = new FakeSecrets();
            secrets.Set(SecretNames.DestinationKey(twitchId), TwitchKey);
            var registry = provider.GetRequiredService<ISecretRegistry>();
            registry.Register(TwitchKey);
            relay = new RelayEngine(settings, secrets, tools, registry, provider.GetRequiredService<ISecretMasker>(), paths, TimeProvider.System, provider.GetRequiredService<ILogger<RelayEngine>>());
            await relay.StartAsync(ct);
            Assert.True(relay.Status.Phase == RelayPhase.WaitingForObs, relay.Status.Problem ?? relay.Status.Phase.ToString());
            var publishPass = relay.ObsStreamKey.Split("pass=")[1];
            Log("Relay waiting for the picture");

            // 3. The engine, supervised as in the app (without desktop audio or a microphone, which a test mustn't open).
            supervisor = new EngineSupervisor(settings, tools, relay, paths, provider.GetRequiredService<ILogger<EngineSupervisor>>(), new EngineSupervisorOptions { CreateAudioDefaults = false });
            await supervisor.StartAsync(ct);
            controller = new ObsController(settings, secrets, relay, new FakeOverlay(), provider.GetRequiredService<ILogger<ObsController>>(), engine: supervisor);
            var status = await controller.ConnectAsync(ct);
            Assert.True(status.State == ObsConnectionState.Connected, status.Error ?? Describe());
            Assert.True(status.BuiltInEngine);
            var connection = supervisor.Current ?? throw new InvalidOperationException("Connected without a running engine. " + Describe());
            engineProcess = Process.GetProcessById(connection.ProcessId);
            _ = engineProcess.SafeHandle; // Keeps a handle open, so the exit code can still be read after the engine quits.
            var info = connection.Info;
            var loaded = info.Modules.Where(m => m.Loaded).Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Log($"Engine running as process {connection.ProcessId}: OBS {info.ObsVersion}, NVENC {(info.NvencAvailable ? "available" : "not available")}, plugins {string.Join(", ", loaded.Order(StringComparer.Ordinal))}");
            Assert.Equal("32.2.2", info.ObsVersion);
            Assert.StartsWith(runtimeDir, engineProcess.MainModule!.FileName, StringComparison.OrdinalIgnoreCase);
            foreach (var needed in new[] { "image-source", "obs-browser", "obs-ffmpeg", "obs-outputs", "obs-text", "obs-x264" }) Assert.Contains(needed, loaded);
            foreach (var never in new[] { "obs-websocket", "frontend-tools", "obs-scripting", "rtmp-services" }) Assert.DoesNotContain(never, loaded);

            // 4. Quality settings, and a scene made of test sources (a color, a text and a local web page).
            await controller.RequestAsync("SetVideoSettings", new JsonObject { ["baseWidth"] = 1280, ["baseHeight"] = 720, ["outputWidth"] = 1280, ["outputHeight"] = 720, ["fpsNumerator"] = 30, ["fpsDenominator"] = 1 }, ct);
            await SetProfileAsync(controller, "SimpleOutput", "StreamEncoder", "x264", ct);
            await SetProfileAsync(controller, "SimpleOutput", "VBitrate", VideoKbps.ToString(CultureInfo.InvariantCulture), ct);
            await SetProfileAsync(controller, "SimpleOutput", "ABitrate", AudioKbps.ToString(CultureInfo.InvariantCulture), ct);
            var scene = (await controller.RequestAsync("GetCurrentProgramScene", null, ct)).GetProperty("currentProgramSceneName").GetString()!;
            var page = Path.Combine(root, "page.html");
            await File.WriteAllTextAsync(page, "<!doctype html><html><body style=\"margin:0;background:transparent\"><div id=\"t\" style=\"font:48px sans-serif;color:#fff\"></div><script>setInterval(()=>{document.getElementById('t').textContent=new Date().toISOString()},100)</script></body></html>", ct);
            await CreateInputAsync(controller, scene, "Engine test color", "color_source_v3", new JsonObject { ["color"] = 0xFF8A3C2EL, ["width"] = 1280, ["height"] = 720 }, ct);
            await CreateInputAsync(controller, scene, "Engine test text", "text_gdiplus_v3", new JsonObject { ["text"] = TestText }, ct);
            await CreateInputAsync(controller, scene, "Engine test page", "browser_source", new JsonObject { ["is_local_file"] = true, ["local_file"] = page, ["width"] = 640, ["height"] = 180, ["reroute_audio"] = true }, ct);
            Log($"Scene \"{scene}\" has a color, a text and a web page");

            // The web page stands in for her microphone, so the recording gets a voice-only second sound track.
            var voice = new ObsAudioState(true, false, [new ObsAudioChannel("Engine test page", ObsSourceKind.Microphone, 0, false, ObsAudioMath.MonitorNone, true, false, true, null, null)]);
            using (var offline = new OfflineRecording(controller, controller, relay, paths, provider.GetRequiredService<ILogger<OfflineRecording>>(), new VoiceOnly(voice)))
            {
                await offline.StartAsync(ct);
                await Until("offline recording starts", () => Task.FromResult(offline.Status.Phase == StreamRecordingPhase.Recording), TimeSpan.FromSeconds(30));
                Assert.True(offline.Status.VoiceTrack, offline.Status.ToString());
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
                Assert.Equal(RelayPhase.WaitingForObs, relay.Status.Phase);
                Assert.False(await SinkPathAvailableAsync(sinkApi, "app/" + TwitchKey, ct));
                await Assert.ThrowsAsync<ObsException>(() => controller.StartStreamingAsync(ct));
                var mark = Assert.IsType<TimeSpan>(await offline.MarkAsync(ct));
                await offline.SetPausedAsync(true, ct);
                Assert.True(offline.Status.Paused, offline.Status.Problem);
                var pausedAt = offline.Status.Elapsed;
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
                await offline.SetPausedAsync(false, ct);
                Assert.False(offline.Status.Paused, offline.Status.Problem);
                Assert.InRange((offline.Status.Elapsed - pausedAt).TotalSeconds, 0, 0.5);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                await offline.StopAsync(ct);
                await Until("offline recording finishes", () => Task.FromResult(offline.Status.Phase == StreamRecordingPhase.Idle), TimeSpan.FromSeconds(30));
                var recordingFile = Assert.IsType<string>(offline.Status.FilePath);
                Assert.True(File.Exists(recordingFile));
                var library = new StreamRecording(settings, tools, paths, provider.GetRequiredService<ISecretMasker>(), provider.GetRequiredService<ILogger<StreamRecording>>());
                Assert.Contains(library.Files(), file => file.FilePath == recordingFile);
                var details = RecordingDetails.Read(recordingFile);
                Assert.True(details.VoiceTrack);
                Assert.Equal(Math.Round(mark.TotalSeconds, 3), Assert.Single(details.Marks));
                using var recorded = await ProbeAsync(ffprobe, ["-show_entries", "stream=codec_type,codec_name,width,height:format=duration", recordingFile], root, ct);
                var tracks = recorded.RootElement.GetProperty("streams").EnumerateArray().ToArray();
                Assert.Contains(tracks, track => Text(track, "codec_type") == "video" && Text(track, "codec_name") == "h264");
                Assert.Equal(2, tracks.Count(track => Text(track, "codec_type") == "audio" && Text(track, "codec_name") == "aac"));

                // The paused seconds aren't in the file: about 5 s recorded, not 8.
                var fileSeconds = double.Parse(Text(recorded.RootElement.GetProperty("format"), "duration")!, CultureInfo.InvariantCulture);
                Log($"Recorded {fileSeconds:0.0} s with a 3 s pause; the mark is at {mark.TotalSeconds:0.0} s");
                Assert.InRange(fileSeconds, 4, 6.5);
            }

            // 5. One click: the engine goes live and the stream reaches the platform through the relay.
            // Like OBS, the engine answers StartStream at once and reports the stream as running (StreamStateChanged)
            // when its RTMP connection is up.
            await controller.StartStreamingAsync(ct);
            await Until("the engine is streaming", () => Task.FromResult(controller.Status.Streaming), TimeSpan.FromSeconds(30));
            await Assert.ThrowsAsync<ObsRequestException>(() => controller.RequestAsync("EngineStartRecording", new JsonObject { ["path"] = Path.Combine(root, "refused.mp4") }, ct));
            Assert.False(File.Exists(Path.Combine(root, "refused.mp4")));
            var streamingSince = Stopwatch.StartNew();
            var cpuAtStart = engineProcess.TotalProcessorTime;
            await Until("the relay is live", () => Task.FromResult(relay.Status.Phase == RelayPhase.Live), TimeSpan.FromSeconds(30));
            await Until("Twitch is live", () => Task.FromResult(relay.Status.Destinations.Any(d => d.Id == twitchId && d.Phase == DestinationPhase.Live)), TimeSpan.FromSeconds(60));
            await Until("the stream is on the platform", () => SinkPathAvailableAsync(sinkApi, "app/" + TwitchKey, ct), TimeSpan.FromSeconds(30));
            var platformUrl = $"rtmp://127.0.0.1:{sinkRtmp}/app/{TwitchKey}";

            using (var probe = await ProbeAsync(ffprobe, ["-show_entries", "stream=codec_type,codec_name,profile,width,height,sample_rate,channels", platformUrl], root, ct))
            {
                var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToList();
                var video = streams.Single(s => s.GetProperty("codec_type").GetString() == "video");
                var audio = streams.Single(s => s.GetProperty("codec_type").GetString() == "audio");
                Log($"Platform gets {video.GetProperty("codec_name")} {Text(video, "profile")} {video.GetProperty("width")}x{video.GetProperty("height")} and {audio.GetProperty("codec_name")} {Text(audio, "sample_rate")} Hz, {audio.GetProperty("channels")} channels");
                Assert.Equal("h264", video.GetProperty("codec_name").GetString());
                Assert.Equal(1280, video.GetProperty("width").GetInt32());
                Assert.Equal(720, video.GetProperty("height").GetInt32());
                Assert.Equal("aac", audio.GetProperty("codec_name").GetString());
                Assert.Equal("48000", Text(audio, "sample_rate"));
                Assert.Equal(2, audio.GetProperty("channels").GetInt32());
            }

            using (var probe = await ProbeAsync(ffprobe, ["-select_streams", "v:0", "-show_entries", "packet=pts_time,size,flags", "-read_intervals", "%+10", platformUrl], root, ct))
            {
                var packets = probe.RootElement.GetProperty("packets").EnumerateArray()
                    .Select(p => (Time: double.Parse(Text(p, "pts_time") ?? "0", CultureInfo.InvariantCulture), Size: long.Parse(Text(p, "size") ?? "0", CultureInfo.InvariantCulture), Key: Text(p, "flags")?.StartsWith('K') == true))
                    .ToList();
                var keyframes = packets.Where(p => p.Key).Select(p => p.Time).ToList();
                var gaps = keyframes.Zip(keyframes.Skip(1), (a, b) => Math.Round(b - a, 3)).ToList();
                var span = keyframes.Count > 1 ? keyframes[^1] - keyframes[0] : 0;
                var platformVideoKbps = span > 0 ? packets.Where(p => p.Time >= keyframes[0] && p.Time < keyframes[^1]).Sum(p => p.Size) * 8 / span / 1000 : 0;
                Log($"Keyframes every {string.Join(", ", gaps.Select(g => g.ToString("0.000", CultureInfo.InvariantCulture)))} s; video {platformVideoKbps:0} kbps on the platform");
                Assert.True(keyframes.Count >= 3, $"Expected at least 3 keyframes in 10 seconds, got {keyframes.Count}.");
                Assert.All(gaps, gap => Assert.InRange(gap, 1.9, 2.1));
            }

            engineProcess.Refresh();
            Assert.Equal(IntPtr.Zero, engineProcess.MainWindowHandle);

            var rest = StreamFor - streamingSince.Elapsed;
            if (rest > TimeSpan.Zero) await Task.Delay(rest, ct);
            var stream = await controller.RequestAsync("GetStreamStatus", null, ct);
            var stats = await controller.RequestAsync("GetStats", null, ct);
            engineProcess.Refresh();
            var cpu = (engineProcess.TotalProcessorTime - cpuAtStart).TotalMilliseconds / streamingSince.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
            var durationMs = stream.GetProperty("outputDuration").GetInt64();
            var sentKbps = durationMs > 0 ? stream.GetProperty("outputBytes").GetInt64() * 8.0 / durationMs : 0;
            var dropped = stream.GetProperty("outputSkippedFrames").GetInt64();
            var sent = stream.GetProperty("outputTotalFrames").GetInt64();
            var lagged = stats.GetProperty("renderSkippedFrames").GetInt64();
            var rendered = stats.GetProperty("renderTotalFrames").GetInt64();
            var skipped = stats.GetProperty("outputSkippedFrames").GetInt64();
            var encoded = stats.GetProperty("outputTotalFrames").GetInt64();
            var fps = stats.GetProperty("activeFps").GetDouble();
            Log($"After {streamingSince.Elapsed.TotalSeconds:0} s live: {sentKbps:0} kbps sent, {dropped}/{sent} frames dropped, {skipped}/{encoded} skipped by the encoder, {lagged}/{rendered} rendered late, {fps:0.0} fps, engine CPU {cpu:0.0}% (engine says {stats.GetProperty("cpuUsage").GetDouble():0.0}%), {stats.GetProperty("averageFrameRenderTime").GetDouble():0.00} ms per frame");
            Assert.True(stream.GetProperty("outputActive").GetBoolean(), "The stream should still be running.");
            Assert.InRange(sentKbps, 0.7 * (VideoKbps + AudioKbps), 1.3 * (VideoKbps + AudioKbps));
            Assert.True(dropped * 100 <= sent, $"{dropped} of {sent} frames were dropped.");
            Assert.True(skipped * 50 <= encoded, $"{skipped} of {encoded} frames were skipped by the encoder.");
            Assert.True(fps >= 25, $"The engine ran at {fps:0.0} fps.");

            // 6. Stop, then quit: the engine saves the scenes and exits with all its helpers.
            await controller.StopStreamingAsync(ct);
            await Until("the engine stopped streaming", () => Task.FromResult(!controller.Status.Streaming), TimeSpan.FromSeconds(30));
            await Until("the relay waits for the picture again", () => Task.FromResult(relay.Status.Phase == RelayPhase.WaitingForObs), TimeSpan.FromSeconds(30));
            var quitRecording = Path.Combine(root, "quit-recording.mp4");
            await controller.RequestAsync("EngineStartRecording", new JsonObject { ["path"] = quitRecording }, ct);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            await controller.DisposeAsync();
            controller = null;
            var quitting = Stopwatch.StartNew();
            await supervisor.ShutdownAsync(TimeSpan.FromSeconds(15));
            using (var exitWait = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                exitWait.CancelAfter(TimeSpan.FromSeconds(10));
                await engineProcess.WaitForExitAsync(exitWait.Token);
            }

            Log($"Engine exited with code {engineProcess.ExitCode} {quitting.ElapsedMilliseconds} ms after Stream Studio asked it to");
            Assert.Equal(0, engineProcess.ExitCode);
            using (var afterQuit = await ProbeAsync(ffprobe, ["-show_entries", "stream=codec_type", quitRecording], root, ct))
                Assert.Contains(afterQuit.RootElement.GetProperty("streams").EnumerateArray(), track => Text(track, "codec_type") == "video");
            await Until("no engine helper processes are left", () => Task.FromResult(CountAndRelease(ProcessesUnder(root)) == 0), TimeSpan.FromSeconds(10));
            var saved = await File.ReadAllTextAsync(paths.EngineScenesFile, ct);
            Assert.Contains("Engine test text", saved);
            Assert.Contains(TestText, saved);

            // 7. No stream key or relay password in any log or in the saved engine data.
            await relay.StopAsync(CancellationToken.None);
            relay = null;
            await provider.DisposeAsync();
            providerDisposed = true;
            var written = ReadAll(paths.LogsDir) + "\n" + ReadAll(paths.EngineDir) + "\n" + ReadAll(paths.EngineCacheDir);
            Assert.Contains("[x264 encoder: 'Stream Studio video']", written);
            Assert.Contains("Engine exiting", written);
            Assert.DoesNotContain(TwitchKey, written);
            Assert.DoesNotContain(publishPass, written);
        }
        finally
        {
            if (controller is not null) await controller.DisposeAsync();
            if (supervisor is not null) await supervisor.DisposeAsync();
            if (relay is not null) await relay.StopAsync(CancellationToken.None);
            if (sink is not null) Stop(sink);

            // Only processes this test started: the engine and its helpers run from this test's own folder.
            foreach (var leftover in ProcessesUnder(root))
            {
                Log($"Stopping leftover {leftover.ProcessName} (process {leftover.Id})");
                Stop(leftover);
                leftover.Dispose();
            }

            engineProcess?.Dispose();
            sink?.Dispose();
            if (!providerDisposed) await provider.DisposeAsync();
            DeleteFolder(root);
        }
    }

    private static string RequiredFile(string variable, string what)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(value) && File.Exists(value), $"Set {variable} to {what}.");
        return value!;
    }

    private static async Task SetProfileAsync(ObsController controller, string category, string name, string value, CancellationToken ct) =>
        await controller.RequestAsync("SetProfileParameter", new JsonObject { ["parameterCategory"] = category, ["parameterName"] = name, ["parameterValue"] = value }, ct);

    private static async Task CreateInputAsync(ObsController controller, string scene, string name, string kind, JsonObject settings, CancellationToken ct) =>
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = scene, ["inputName"] = name, ["inputKind"] = kind, ["inputSettings"] = settings, ["sceneItemEnabled"] = true }, ct);

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText() : null;

    private static string SinkConfig(int apiPort, int rtmpPort) =>
        "{\"logLevel\":\"info\",\"api\":true,\"apiAddress\":\"127.0.0.1:__API__\",\"metrics\":false,\"pprof\":false,\"rtsp\":false,\"hls\":false,\"webrtc\":false,\"srt\":false,\"moq\":false,\"rtmp\":true,\"rtmpAddress\":\"127.0.0.1:__RTMP__\",\"authMethod\":\"internal\",\"authInternalUsers\":[{\"user\":\"any\",\"pass\":\"\",\"ips\":[\"127.0.0.1/32\",\"::1/128\"],\"permissions\":[{\"action\":\"publish\"},{\"action\":\"read\"},{\"action\":\"api\"}]}],\"paths\":{\"all_others\":{}}}"
            .Replace("__API__", apiPort.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__RTMP__", rtmpPort.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static Process Start(string fileName, IEnumerable<string> args, string workDir, StringBuilder capture)
    {
        var start = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = workDir };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var process = Process.Start(start)!;
        DataReceivedEventHandler append = (_, e) =>
        {
            if (e.Data is null) return;
            lock (capture) capture.AppendLine(e.Data);
        };
        process.OutputDataReceived += append;
        process.ErrorDataReceived += append;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }

    /// <summary>The engine's processes (and their helpers) started from <paramref name="folder"/>; nothing else on the PC.</summary>
    private static List<Process> ProcessesUnder(string folder)
    {
        var prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var found = new List<Process>();
        foreach (var name in EngineProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                string? file = null;
                try { file = process.MainModule?.FileName; }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }

                if (file is not null && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) found.Add(process);
                else process.Dispose();
            }
        }

        return found;
    }

    private static int CountAndRelease(List<Process> processes)
    {
        foreach (var process in processes) process.Dispose();
        return processes.Count;
    }

    private static int FreePort(HashSet<int> used)
    {
        while (true)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            if (used.Add(port)) return port;
        }
    }

    private static async Task WaitForSinkAsync(Process sink, int apiPort, StringBuilder sinkLog, CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTimeOffset.UtcNow < until)
        {
            if (sink.HasExited) throw new InvalidOperationException($"The sink MediaMTX exited with code {sink.ExitCode}: {Tail(sinkLog, 5)}");
            try
            {
                using var res = await client.GetAsync($"http://127.0.0.1:{apiPort}/v3/paths/list", ct);
                if (res.IsSuccessStatusCode) return;
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested)) { }
            await Task.Delay(200, ct);
        }

        throw new TimeoutException($"The sink MediaMTX API did not answer on port {apiPort}: {Tail(sinkLog, 5)}");
    }

    private static async Task<bool> SinkPathAvailableAsync(int apiPort, string path, CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        using var doc = JsonDocument.Parse(await client.GetStringAsync($"http://127.0.0.1:{apiPort}/v3/paths/list", ct));
        return doc.RootElement.TryGetProperty("items", out var items) && items.EnumerateArray().Any(item =>
            item.TryGetProperty("name", out var name) && name.GetString() == path
            && item.TryGetProperty("available", out var available) && available.GetBoolean());
    }

    private static async Task<JsonDocument> ProbeAsync(string ffprobe, IEnumerable<string> args, string root, CancellationToken ct)
    {
        var start = new ProcessStartInfo(ffprobe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
        foreach (var arg in new[] { "-v", "error", "-rw_timeout", "10000000", "-of", "json" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(45));
        var textTask = process.StandardOutput.ReadToEndAsync(cts.Token);
        var errorTask = process.StandardError.ReadToEndAsync(cts.Token);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Stop(process);
            throw new TimeoutException("ffprobe didn't finish reading the platform's stream.");
        }

        var text = await textTask;
        var error = await errorTask;
        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException($"ffprobe couldn't read the platform's stream (exit {process.ExitCode}): {error.Replace(TwitchKey, "...", StringComparison.Ordinal).Trim()}");
        }

        return JsonDocument.Parse(text);
    }

    private static string Tail(StringBuilder log, int lines)
    {
        string text;
        lock (log) text = log.ToString();
        var all = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return all.Length == 0 ? "(no output)" : string.Join(" | ", all.TakeLast(lines));
    }

    private static string ReadAll(string folder)
    {
        if (!Directory.Exists(folder)) return string.Empty;
        var text = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            text.AppendLine(reader.ReadToEnd());
        }

        return text.ToString();
    }

    private static void DeleteFolder(string folder)
    {
        for (var attempt = 0; attempt < 10 && Directory.Exists(folder); attempt++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
        }
    }

    private sealed class FakeSecrets : ISecretStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public string? LoadWarning => null;
        public event EventHandler<string>? Changed { add { } remove { } }
        public string? Get(string name) => _values.GetValueOrDefault(name);
        public bool Has(string name) => _values.ContainsKey(name);
        public void Set(string name, string? value) { if (value is null) _values.Remove(name); else _values[name] = value; }
    }

    /// <summary>Only the mixer's list of sources matters to the recorder (it picks the voice track from it).</summary>
    private sealed class VoiceOnly(ObsAudioState state) : IObsAudio
    {
        public ObsAudioState State => state;
        public event EventHandler? StateChanged { add { } remove { } }
        public IReadOnlyDictionary<string, ObsAudioLevel> Levels => new Dictionary<string, ObsAudioLevel>();
        public event EventHandler? LevelsChanged { add { } remove { } }
        public IDisposable WatchLevels() => throw new NotSupportedException();
        public Task SetVolumeDbAsync(string inputName, double volumeDb, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetMutedAsync(string inputName, bool muted, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetMonitoringAsync(string inputName, bool hearInHeadphones, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetMonitorTypeAsync(string inputName, string monitorType, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetNoiseSuppressionAsync(string inputName, bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetNoiseGateAsync(string inputName, bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool?> ToggleMicMuteAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeOverlay : IOverlayInfo
    {
        public string OverlayUrl => "http://127.0.0.1:9/overlay?token=engine-test";
        public int Port => 9;
        public bool PortChanged => false;
        public int ObsClientCount => 0;
        public int BrowserClientCount => 0;
        public event EventHandler? Changed { add { } remove { } }
        public void ResetOverlayLink() { }
    }
}
