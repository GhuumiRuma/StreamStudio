using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.IntegrationTests.Relay;

public sealed class RelayEngineIntegrationTests
{
    // Every wait below has its own deadline and a descriptive failure. This overall limit is only a safety net and
    // must stay above the sum of the waits, so a slow (busy) PC fails with the step that stalled, not a bare timeout.
    [Fact(Timeout = 600000)]
    public async Task RealBinariesRelayCopyAndVerticalAndMaskSecrets()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run relay integration tests.");
        var mediamtx = RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX");
        var ffmpeg = RequiredFile("STREAMSTUDIO_TEST_FFMPEG");
        var ffprobe = RequiredFile("STREAMSTUDIO_TEST_FFPROBE");
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "relay-int-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var usedPorts = new HashSet<int>();
        var sinkRtmp = FreePort(usedPorts);
        var sinkApi = FreePort(usedPorts);
        var ingestPort = FreePort(usedPorts);
        var processes = new List<Process>();
        RelayEngine? engine = null;
        var clock = Stopwatch.StartNew();
        var output = TestContext.Current.TestOutputHelper;
        var sinkLog = new StringBuilder();
        void Log(string message)
        {
            try { output?.WriteLine($"[{clock.Elapsed.TotalSeconds,6:0.0}s] {message}"); }
            catch (InvalidOperationException) { }
        }
        string Describe() => (engine is null ? "Relay not started." : $"Relay {engine.Status.Phase}; " + string.Join("; ", engine.Status.Destinations.Select(d => $"{d.Id} {d.Phase} attempt {d.Attempt}{(d.LastError is null ? string.Empty : " (" + d.LastError + ")")}"))) + " Sink log: " + Tail(sinkLog, 3);
        Task Until(string what, Func<bool> predicate, TimeSpan timeout) => UntilAsync(what, () => Task.FromResult(predicate()), timeout);
        async Task UntilAsync(string what, Func<Task<bool>> predicate, TimeSpan timeout)
        {
            var started = clock.Elapsed;
            await WaitUntilAsync(what, predicate, timeout, Describe, ct);
            Log($"{what} after {(clock.Elapsed - started).TotalSeconds:0.0}s");
        }
        try
        {
            var sinkConfig = Path.Combine(root, "sink.yml");
            var sinkText = "{\"logLevel\":\"info\",\"api\":true,\"apiAddress\":\"127.0.0.1:__API__\",\"metrics\":false,\"pprof\":false,\"rtsp\":false,\"hls\":false,\"webrtc\":false,\"srt\":false,\"moq\":false,\"rtmp\":true,\"rtmpAddress\":\"127.0.0.1:__RTMP__\",\"authMethod\":\"internal\",\"authInternalUsers\":[{\"user\":\"any\",\"pass\":\"\",\"ips\":[\"127.0.0.1/32\",\"::1/128\"],\"permissions\":[{\"action\":\"publish\"},{\"action\":\"read\"},{\"action\":\"api\"}]}],\"paths\":{\"all_others\":{}}}".Replace("__API__", sinkApi.ToString(CultureInfo.InvariantCulture)).Replace("__RTMP__", sinkRtmp.ToString(CultureInfo.InvariantCulture));
            await File.WriteAllTextAsync(sinkConfig, sinkText, ct);
            var sink = Start(mediamtx, [sinkConfig], root, sinkLog);
            processes.Add(sink);
            await WaitForSinkAsync(sink, sinkApi, sinkLog, ct);
            Log("Sink ready");

            var settings = new AppSettings();
            settings.Relay.IngestPort = ingestPort;
            settings.Relay.Encoder = EncoderPreference.X264;
            settings.Destinations[0].Enabled = true;
            settings.Destinations[0].ServerUrl = $"rtmp://127.0.0.1:{sinkRtmp}/app";
            settings.Destinations[0].Mode = DestinationMode.Copy;
            settings.Destinations[1].Enabled = true;
            settings.Destinations[1].ServerUrl = $"rtmp://127.0.0.1:{sinkRtmp}/live";
            settings.Destinations[1].Mode = DestinationMode.Vertical;
            var closedPort = FreePort(usedPorts);
            settings.Destinations[2].Enabled = true;
            settings.Destinations[2].DisplayName = "Closed";
            settings.Destinations[2].ServerUrl = $"rtmp://127.0.0.1:{closedPort}/app";
            settings.Destinations[2].Mode = DestinationMode.Copy;
            var secrets = new FakeSecrets();
            var firstTikTok = "stream-123?expire=1700000000&sign=fakefakefake";
            var secondTikTok = "stream-456?expire=1700000001&sign=fakefake2";
            var thirdTikTok = "stream-789?expire=1700000002&sign=fakefake3";
            secrets.Set(SecretNames.DestinationKey("twitch"), "live_123456789_FAKEFAKEFAKE");
            secrets.Set(SecretNames.DestinationKey("tiktok"), firstTikTok);
            secrets.Set(SecretNames.DestinationKey("youtube"), "closed_123456_FAKE");
            var paths = AppPaths.ForRoot(root);
            var services = new ServiceCollection();
            services.AddStreamStudioMasking();
            services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
            await using var provider = services.BuildServiceProvider();
            var masker = (ISecretMasker)provider.GetRequiredService<ISecretMasker>();
            var registry = provider.GetRequiredService<ISecretRegistry>();
            foreach (var secret in secrets.Values) registry.Register(secret);
            var logger = provider.GetRequiredService<ILogger<RelayEngine>>();
            engine = new RelayEngine(new FakeSettings(settings), secrets, new FakeTools(mediamtx, ffmpeg, ffprobe), registry, masker, paths, TimeProvider.System, logger);
            var lastPhases = new Dictionary<string, string>(StringComparer.Ordinal);
            engine.StatusChanged += (_, _) =>
            {
                foreach (var d in engine.Status.Destinations)
                {
                    var phase = $"{d.Phase} attempt {d.Attempt}";
                    lock (lastPhases)
                    {
                        if (lastPhases.TryGetValue(d.Id, out var previous) && previous == phase) continue;
                        lastPhases[d.Id] = phase;
                    }
                    Log($"{d.Id}: {phase}");
                }
            };
            await engine.StartAsync(ct);
            Log("Relay started");
            Assert.True(engine.Status.Phase == RelayPhase.WaitingForObs, engine.Status.Problem ?? engine.Status.Phase.ToString());
            var publisher = StartPublisher(ffmpeg, engine, root);
            processes.Add(publisher);
            Log("Publisher started");
            await Until("Twitch and TikTok live", () => engine.Status.Destinations.Count(d => d.Phase == DestinationPhase.Live) >= 2, TimeSpan.FromSeconds(60));
            await UntilAsync("both sink paths available", async () => await SinkPathAvailableAsync(sinkApi, "app/live_123456789_FAKEFAKEFAKE", ct) && await SinkPathAvailableAsync(sinkApi, "live/stream-123", ct), TimeSpan.FromSeconds(30));
            var copy = await ProbeSizeAsync(ffprobe, $"rtmp://127.0.0.1:{sinkRtmp}/app/live_123456789_FAKEFAKEFAKE", root, ct);
            Log($"Probed copy stream {copy}");
            var vertical = await ProbeSizeAsync(ffprobe, $"rtmp://127.0.0.1:{sinkRtmp}/live/stream-123", root, ct);
            Log($"Probed vertical stream {vertical}");
            Assert.Equal((1920, 1080), copy);
            Assert.Equal((1080, 1920), vertical);
            await Until("closed destination retrying with a masked error", () => engine.Status.Destinations.Any(d => d.Id == "youtube" && d.Phase == DestinationPhase.Retrying && d.Attempt >= 2 && d.LastError is not null && !d.LastError.Contains("closed_123456_FAKE", StringComparison.Ordinal)), TimeSpan.FromSeconds(60));

            Stop(publisher);
            Log("Publisher stopped");
            await Until("relay waiting for OBS again", () => engine.Status.Phase == RelayPhase.WaitingForObs, TimeSpan.FromSeconds(30));
            secrets.Set(SecretNames.DestinationKey("tiktok"), secondTikTok);
            registry.Register(secondTikTok);
            publisher = StartPublisher(ffmpeg, engine, root);
            processes.Add(publisher);
            Log("Publisher restarted with a new TikTok key");
            await UntilAsync("second TikTok key on the sink", async () => await SinkPathAvailableAsync(sinkApi, "live/stream-456", ct), TimeSpan.FromSeconds(60));
            Assert.False(await SinkPathAvailableAsync(sinkApi, "live/stream-123", ct));

            await Until("Twitch process running", () => engine.DestinationProcessIds.TryGetValue("twitch", out var pid) && pid is not null, TimeSpan.FromSeconds(20));
            var twitchPid = engine.DestinationProcessIds["twitch"];
            secrets.Set(SecretNames.DestinationKey("tiktok"), thirdTikTok);
            registry.Register(thirdTikTok);
            await engine.ApplyNowAsync("tiktok", ct);
            Log("Applied the third TikTok key");
            await UntilAsync("third TikTok key on the sink", async () => await SinkPathAvailableAsync(sinkApi, "live/stream-789", ct), TimeSpan.FromSeconds(60));
            Assert.Equal(twitchPid, engine.DestinationProcessIds["twitch"]);

            var publishKey = engine.ObsStreamKey.Split("pass=")[1];
            var statusText = JsonSerializer.Serialize(engine.Status);
            var allDiagnostics = statusText + "\n" + string.Join("\n", provider.GetRequiredService<ILogHistory>().Recent(1000)) + "\n" + ReadLogs(paths.LogsDir);
            foreach (var secret in secrets.Values.Append(publishKey))
            {
                Assert.DoesNotContain(secret, allDiagnostics);
            }
        }
        finally
        {
            int sinkChars;
            lock (sinkLog) sinkChars = sinkLog.Length;
            Log($"Sink MediaMTX wrote {sinkChars} characters of log output");
            if (engine is not null) await engine.StopAsync(CancellationToken.None);
            foreach (var process in processes) Stop(process);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static string RequiredFile(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(value) && File.Exists(value), $"Set {variable} to the research binary path.");
        return value!;
    }

    private static Process Start(string fileName, IEnumerable<string> args, string workDir, StringBuilder? capture = null)
    {
        var start = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = workDir };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var process = Process.Start(start)!;
        // Always drain both pipes. An unread pipe fills after about 4 KB and then blocks the child on its next write;
        // the sink MediaMTX logs every connection, so a busy run used to freeze it part-way through the test.
        DataReceivedEventHandler append = (_, e) =>
        {
            if (e.Data is null || capture is null) return;
            lock (capture) capture.AppendLine(e.Data);
        };
        process.OutputDataReceived += append;
        process.ErrorDataReceived += append;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }


    private static Process StartPublisher(string ffmpeg, IRelayEngine engine, string root) => Start(ffmpeg, ["-hide_banner", "-loglevel", "warning", "-re", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=30", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-b:v", "1500k", "-g", "60", "-c:a", "aac", "-b:a", "96k", "-f", "flv", engine.ObsServerUrl + "/" + engine.ObsStreamKey], root);

    private static string ReadLogs(string logsDir) => Directory.Exists(logsDir) ? string.Join('\n', Directory.EnumerateFiles(logsDir, "*.log").Select(ReadShared)) : string.Empty;
    private static string ReadShared(string path) { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); using var reader = new StreamReader(stream); return reader.ReadToEnd(); }
    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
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
                if (res.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("items", out _)) return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested) { }
            await Task.Delay(200, ct);
        }
        throw new TimeoutException($"The sink MediaMTX API did not answer on port {apiPort}: {Tail(sinkLog, 5)}");
    }

    private static string Tail(StringBuilder log, int lines)
    {
        string text;
        lock (log) text = log.ToString();
        var all = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return all.Length == 0 ? "(no output)" : string.Join(" | ", all.TakeLast(lines));
    }

    private static async Task WaitUntilAsync(string what, Func<Task<bool>> predicate, TimeSpan timeout, Func<string> describe, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < until)
        {
            if (await predicate()) return;
            await Task.Delay(250, ct);
        }
        throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0}s waiting for {what}. {describe()}");
    }


    private static async Task<bool> SinkPathAvailableAsync(int apiPort, string path, CancellationToken ct)
    {
        using var client = new HttpClient();
        var json = await client.GetStringAsync($"http://127.0.0.1:{apiPort}/v3/paths/list", ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items)) return false;
        foreach (var item in items.EnumerateArray())
        {
            if (item.TryGetProperty("name", out var name) && string.Equals(name.GetString(), path, StringComparison.Ordinal)
                && item.TryGetProperty("available", out var available) && available.GetBoolean())
            {
                return true;
            }
        }
        return false;
    }

    private static async Task<(int Width, int Height)> ProbeSizeAsync(string ffprobe, string url, string root, CancellationToken ct)
    {
        var start = new ProcessStartInfo(ffprobe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
        foreach (var arg in new[] { "-v", "error", "-rw_timeout", "10000000", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "json", url }) start.ArgumentList.Add(arg);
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
            throw new TimeoutException("ffprobe did not finish reading " + RedactPath(url));
        }
        var text = await textTask;
        var error = await errorTask;
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
        {
            throw new InvalidOperationException($"ffprobe found no video in {RedactPath(url)} (exit {process.ExitCode}): {error.Trim()}");
        }
        var stream = streams[0];
        return (stream.GetProperty("width").GetInt32(), stream.GetProperty("height").GetInt32());
    }

    private static string RedactPath(string url) => url[..(url.LastIndexOf('/') + 1)] + "...";

    private sealed class FakeSettings(AppSettings current) : ISettingsService
    {
        public AppSettings Current { get; } = current;
        public string? LoadWarning => null;
        public event EventHandler? Changed { add { } remove { } }
        public AppSettings Update(Action<AppSettings> mutate) { mutate(Current); return Current; }
    }

    private sealed class FakeSecrets : ISecretStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public IEnumerable<string> Values => _values.Values;
        public string? LoadWarning => null;
        public event EventHandler<string>? Changed { add { } remove { } }
        public string? Get(string name) => _values.GetValueOrDefault(name);
        public bool Has(string name) => _values.ContainsKey(name);
        public void Set(string name, string? value) { if (value is null) _values.Remove(name); else _values[name] = value; }
    }

    private sealed class FakeTools(string mediamtx, string ffmpeg, string ffprobe) : IToolLocator
    {
        public string? MediaMtxPath => mediamtx;
        public string? FfmpegPath => ffmpeg;
        public string? FfprobePath => ffprobe;
        public bool IsReady => true;
        public event EventHandler? Changed { add { } remove { } }
    }
}










