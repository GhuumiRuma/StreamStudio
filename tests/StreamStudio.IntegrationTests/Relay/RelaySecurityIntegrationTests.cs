using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

/// <summary>
/// The 0.8 security fixes against the real MediaMTX and FFmpeg, on 127.0.0.1 only (ports from <see cref="TestPorts"/>).
/// The secure test server's certificates are made here and trusted only through FFmpeg's ca_file and a custom trust list
/// in .NET: nothing is added to Windows' certificate stores, and nothing connects to a real platform.
/// </summary>
public sealed partial class RelaySecurityIntegrationTests
{
    private const string FakeTwitchKey = "live_123456789_FAKEFAKEFAKE";

    [Fact(Timeout = 300000)]
    public async Task FfmpegSendsNothingToASecureServerItDoesNotTrust()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run relay integration tests.");
        var mediamtx = RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX");
        var ffmpeg = RequiredFile("STREAMSTUDIO_TEST_FFMPEG");
        var ct = TestContext.Current.CancellationToken;
        var root = NewRoot("relay-sec-tls");
        var ports = new HashSet<int>();
        var processes = new List<Process>();
        try
        {
            using var certificates = TestCertificates.Create(root);
            var sink = await StartSecureSinkAsync(mediamtx, certificates.ServerPath, certificates.ServerKeyPath, root, "sink", ports, processes, ct);
            var destination = new AppSettings().Destinations[0];
            var refusedKeys = new List<string>();
            async Task FfmpegRefusesAsync(string because, string server, string key, string? trustedRoots)
            {
                refusedKeys.Add(key);
                var (exit, text) = await RunAsync(ffmpeg, SenderArgs(RelayOutputArgs(destination, server + "/" + key, trustedRoots), seconds: 5), root, TimeSpan.FromSeconds(60), ct);
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                Assert.True(exit != 0, $"FFmpeg streamed to a secure server it shouldn't trust ({because}).");
                Assert.True(RelayErrorMapper.FindSecureProblem(lines) is not null, $"FFmpeg didn't say it refused the certificate ({because}): {string.Join(" | ", lines.TakeLast(5))}");
            }

            // FFmpeg, with the options the relay gives it for a secure platform address.
            var server = $"rtmps://127.0.0.1:{sink.RtmpsPort}/app";
            await FfmpegRefusesAsync("Windows doesn't trust the test authority", server, "refused_store_FAKE", trustedRoots: null);
            await FfmpegRefusesAsync("another authority signed it", server, "refused_other_FAKE", certificates.OtherAuthorityPath);
            await FfmpegRefusesAsync("it's for 127.0.0.1, not localhost", $"rtmps://localhost:{sink.RtmpsPort}/app", "refused_name_FAKE", certificates.AuthorityPath);

            // Trusted through the list FFmpeg is given: it connects, and the picture arrives.
            const string acceptedKey = "accepted_123_FAKE";
            var pushLog = new StringBuilder();
            var push = Start(ffmpeg, SenderArgs(RelayOutputArgs(destination, server + "/" + acceptedKey, certificates.AuthorityPath), seconds: 8), root, pushLog);
            processes.Add(push);
            await WaitUntilAsync("the trusted push to arrive", () => SinkPathAvailableAsync(sink.ApiPort, "app/" + acceptedKey, ct), TimeSpan.FromSeconds(30), () => $"FFmpeg: {Tail(pushLog, 5)} Sink: {Tail(sink.Log, 5)}", ct);
            await WaitForExitAsync(push, TimeSpan.FromSeconds(60), ct);
            Assert.True(push.ExitCode == 0, $"The trusted push failed ({push.ExitCode}): {Tail(pushLog, 5)}");

            // The sink logs every path it's sent to: it never saw the refused keys.
            var sinkText = Text(sink.Log);
            Assert.Contains(acceptedKey, sinkText);
            foreach (var key in refusedKeys) Assert.DoesNotContain(key, sinkText);

            // The check Stream Studio makes with Windows right before FFmpeg connects.
            var trusted = new WindowsSecureConnectionCheck(new X509Certificate2Collection(certificates.Authority), TimeSpan.FromSeconds(5));
            var other = new WindowsSecureConnectionCheck(new X509Certificate2Collection(certificates.OtherAuthority), TimeSpan.FromSeconds(5));
            Assert.Equal(SecureConnectionOutcome.Ok, (await trusted.CheckAsync("127.0.0.1", sink.RtmpsPort, ct)).Outcome);
            var untrusted = await other.CheckAsync("127.0.0.1", sink.RtmpsPort, ct);
            Assert.Equal(SecureConnectionOutcome.CertificateRejected, untrusted.Outcome);
            Assert.False(untrusted.ClockLooksWrong, untrusted.Detail);
            Assert.Equal(SecureConnectionOutcome.CertificateRejected, (await trusted.CheckAsync("localhost", sink.RtmpsPort, ct)).Outcome);
            Assert.Equal(SecureConnectionOutcome.Unreachable, (await trusted.CheckAsync("127.0.0.1", TestPorts.Next(ports), ct)).Outcome);
            Assert.Equal(SecureConnectionOutcome.Unreachable, (await trusted.CheckAsync("127.0.0.1", sink.ApiPort, ct)).Outcome);

            // An expired certificate: usually the PC's clock is wrong, and Go Live says to check it.
            var expired = await StartSecureSinkAsync(mediamtx, certificates.ExpiredServerPath, certificates.ServerKeyPath, root, "expired", ports, processes, ct);
            var stale = await trusted.CheckAsync("127.0.0.1", expired.RtmpsPort, ct);
            Assert.Equal(SecureConnectionOutcome.CertificateRejected, stale.Outcome);
            Assert.True(stale.ClockLooksWrong, stale.Detail);
            await FfmpegRefusesAsync("its certificate has expired", $"rtmps://127.0.0.1:{expired.RtmpsPort}/app", "refused_expired_FAKE", certificates.AuthorityPath);
            Assert.DoesNotContain("refused_expired_FAKE", Text(expired.Log));
        }
        finally
        {
            foreach (var process in processes) Stop(process);
            DeleteRoot(root);
        }
    }

    [Fact(Timeout = 300000)]
    public async Task OnlyHerOtherPcMaySendAndNobodyCanPushHerPictureOff()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run relay integration tests.");
        var mediamtx = RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX");
        var ffmpeg = RequiredFile("STREAMSTUDIO_TEST_FFMPEG");
        var ffprobe = RequiredFile("STREAMSTUDIO_TEST_FFPROBE");
        var ct = TestContext.Current.CancellationToken;
        var root = NewRoot("relay-sec-publishers");
        var ports = new HashSet<int>();
        var processes = new List<Process>();
        var log = Logger();
        try
        {
            var secrets = new MediaMtxRuntimeSecrets("publish_" + Guid.NewGuid().ToString("N"), "reader_" + Guid.NewGuid().ToString("N"), "api_" + Guid.NewGuid().ToString("N"));
            var key = secrets.PublishKey;

            // "Allow OBS on another PC", with her other PC at 127.0.0.3. For real the relay listens on every network; here
            // only on 127.0.0.1, which every 127.x address on this PC can reach.
            var home = await StartRelayServerAsync(mediamtx, new MediaMtxIngestOptions(TestPorts.Next(ports), OnHomeNetwork: true, [IPAddress.Parse("127.0.0.3")]), root, "home", TestPorts.Next(ports), secrets, processes, ct);
            Assert.Contains("\"overridePublisher\":false", home.Config.Text);
            await TurnedAwayAsync("a PC that isn't hers, even with the key", ffmpeg, home, MediaMtxConfig.LivePath, "127.0.0.2", key, root, ct);
            log("Another PC was turned away");
            var otherPc = await SendAsync(ffmpeg, home, MediaMtxConfig.LivePath, "127.0.0.3", key, replacing: null, root, processes, TimeSpan.FromSeconds(30), ct);
            log("Her other PC is sending");

            // This PC still reads it: the relay forwards it, and TikTok's fallback crops the middle of it.
            Assert.Equal((640, 360), await ProbeSizeAsync(ffprobe, home.Config.ReaderUrl, root, ct));
            await TurnedAwayAsync("TikTok's own picture only comes from this PC", ffmpeg, home, MediaMtxConfig.VerticalPath, "127.0.0.3", key, root, ct);
            await TurnedAwayAsync("a second sender can't push hers off", ffmpeg, home, MediaMtxConfig.LivePath, "127.0.0.1", key, root, ct);
            Assert.False(otherPc.Process.HasExited, "Her other PC's picture was pushed off.");
            Assert.Equal(otherPc.ConnectionId, (await PublisherAsync(home, MediaMtxConfig.LivePath, ct))?.Id);
            log("A second sender was turned away, and hers kept going");

            // She stops and starts streaming again: the new connection takes over within seconds.
            Stop(otherPc.Process);
            var since = Stopwatch.StartNew();
            var thisPc = await SendAsync(ffmpeg, home, MediaMtxConfig.LivePath, "127.0.0.1", key, otherPc.ConnectionId, root, processes, TimeSpan.FromSeconds(20), ct);
            log($"After her sender stopped, a new one took over in {since.Elapsed.TotalSeconds:0.0}s");

            // Her sender stalls (its connection stays open, but nothing arrives): MediaMTX drops it after its 10 s read
            // timeout, and then a new connection takes over.
            Suspend(thisPc.Process);
            since.Restart();
            try
            {
                var afterStall = await SendAsync(ffmpeg, home, MediaMtxConfig.LivePath, "127.0.0.1", key, thisPc.ConnectionId, root, processes, TimeSpan.FromSeconds(40), ct);
                log($"After her sender stalled, a new one took over in {since.Elapsed.TotalSeconds:0.0}s");
                Assert.True(since.Elapsed < TimeSpan.FromSeconds(30), $"A new sender took {since.Elapsed.TotalSeconds:0}s to take over from a stalled one.");
                Stop(afterStall.Process);
            }
            finally
            {
                Resume(thisPc.Process);
                Stop(thisPc.Process);
            }

            Stop(home.Process);

            // This PC only: other addresses are turned away too, and a new sender replaces a stalled one at once
            // (MediaMTX's default, kept on purpose: only this PC can send).
            var local = await StartRelayServerAsync(mediamtx, new MediaMtxIngestOptions(TestPorts.Next(ports), OnHomeNetwork: false, []), root, "local", TestPorts.Next(ports), secrets, processes, ct);
            Assert.DoesNotContain("overridePublisher", local.Config.Text);
            await TurnedAwayAsync("another address", ffmpeg, local, MediaMtxConfig.LivePath, "127.0.0.2", key, root, ct);
            var first = await SendAsync(ffmpeg, local, MediaMtxConfig.LivePath, "127.0.0.1", key, replacing: null, root, processes, TimeSpan.FromSeconds(30), ct);
            Suspend(first.Process);
            since.Restart();
            try
            {
                // Under MediaMTX's 10 s read timeout, so the new sender didn't just wait for the stalled one to be dropped.
                var second = await SendAsync(ffmpeg, local, MediaMtxConfig.LivePath, "127.0.0.1", key, first.ConnectionId, root, processes, TimeSpan.FromSeconds(9), ct);
                log($"On this PC only, a new sender replaced the stalled one in {since.Elapsed.TotalSeconds:0.0}s");
                Stop(second.Process);
            }
            finally
            {
                Resume(first.Process);
                Stop(first.Process);
            }

            // The built-in engine's own TikTok picture still comes in from this PC, and only from this PC.
            await TurnedAwayAsync("TikTok's own picture from another address", ffmpeg, local, MediaMtxConfig.VerticalPath, "127.0.0.2", key, root, ct);
            var vertical = await SendAsync(ffmpeg, local, MediaMtxConfig.VerticalPath, "127.0.0.1", key, replacing: null, root, processes, TimeSpan.FromSeconds(30), ct);
            Assert.Equal((640, 360), await ProbeSizeAsync(ffprobe, local.Config.VerticalReaderUrl, root, ct));
            log("TikTok's own picture still comes in from this PC");
            Stop(vertical.Process);
        }
        finally
        {
            foreach (var process in processes) Stop(process);
            DeleteRoot(root);
        }
    }

    [Fact(Timeout = 300000)]
    public async Task ANewAddressForHerOtherPcIsLetInRightAway_AndHerPictureKeepsGoing()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run relay integration tests.");
        var mediamtx = RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX");
        var ffmpeg = RequiredFile("STREAMSTUDIO_TEST_FFMPEG");
        var ct = TestContext.Current.CancellationToken;
        var root = NewRoot("relay-sec-moved");
        var ports = new HashSet<int>();
        var processes = new List<Process>();
        var log = Logger();
        try
        {
            var secrets = new MediaMtxRuntimeSecrets("publish_" + Guid.NewGuid().ToString("N"), "reader_" + Guid.NewGuid().ToString("N"), "api_" + Guid.NewGuid().ToString("N"));
            var key = secrets.PublishKey;
            var home = await StartRelayServerAsync(mediamtx, new MediaMtxIngestOptions(TestPorts.Next(ports), OnHomeNetwork: true, [IPAddress.Parse("127.0.0.3")]), root, "home", TestPorts.Next(ports), secrets, processes, ct);
            var fileBefore = await File.ReadAllTextAsync(home.Config.ConfigPath, ct);
            var sending = await SendAsync(ffmpeg, home, MediaMtxConfig.LivePath, "127.0.0.3", key, replacing: null, root, processes, TimeSpan.FromSeconds(30), ct);
            log("Her other PC is sending");

            // Her other PC gets a new address. The relay is told only through its control port (the new list's file is
            // written to another folder), as when MediaMTX misses its rewritten settings file.
            var moved = MediaMtxConfig.Create(new MediaMtxIngestOptions(home.IngestPort, OnHomeNetwork: true, [IPAddress.Parse("127.0.0.4")]), Path.Combine(root, "moved"), home.Config.ApiPort, secrets);
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                await new MediaMtxApi(http).SetUsersAsync(moved, secrets.ApiPassword, ct);
            }

            Assert.Equal(fileBefore, await File.ReadAllTextAsync(home.Config.ConfigPath, ct));
            log("The relay took the new list through its control port");

            // The picture that's already arriving keeps going, on the same connection.
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            Assert.False(sending.Process.HasExited, "Her picture stopped when the list changed.");
            Assert.Equal(sending.ConnectionId, (await PublisherAsync(home, MediaMtxConfig.LivePath, ct))?.Id);

            // Once it stops, the old address can't start again, and the new one can, without restarting the relay.
            Stop(sending.Process);
            await WaitUntilAsync("her picture to stop", async () => await PublisherAsync(home, MediaMtxConfig.LivePath, ct) is null, TimeSpan.FromSeconds(20), () => Tail(home.Log, 5), ct);
            await TurnedAwayAsync("her other PC's old address", ffmpeg, home, MediaMtxConfig.LivePath, "127.0.0.3", key, root, ct);
            var fromNewAddress = await SendAsync(ffmpeg, home, MediaMtxConfig.LivePath, "127.0.0.4", key, replacing: null, root, processes, TimeSpan.FromSeconds(30), ct);
            log("Her other PC's new address was let in");
            Stop(fromNewAddress.Process);
            Assert.False(home.Process.HasExited, "The relay stopped.");
        }
        finally
        {
            foreach (var process in processes) Stop(process);
            DeleteRoot(root);
        }
    }

    // Every wait has its own deadline and a descriptive failure; this overall limit is only a safety net.
    [Fact(Timeout = 600000)]
    public async Task RelayKeepsReconnectingSecurelyAndNeverSendsToAServerItDoesNotTrust()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run relay integration tests.");
        var mediamtx = RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX");
        var ffmpeg = RequiredFile("STREAMSTUDIO_TEST_FFMPEG");
        var ffprobe = RequiredFile("STREAMSTUDIO_TEST_FFPROBE");
        var ct = TestContext.Current.CancellationToken;
        var root = NewRoot("relay-sec-reconnect");
        var ports = new HashSet<int>();
        var processes = new List<Process>();
        var log = Logger();
        RelayEngine? engine = null;
        try
        {
            using var certificates = TestCertificates.Create(root);
            var sink = await StartSecureSinkAsync(mediamtx, certificates.ServerPath, certificates.ServerKeyPath, root, "sink", ports, processes, ct);
            var settings = new AppSettings();
            settings.Relay.IngestPort = TestPorts.Next(ports);
            settings.Relay.Encoder = EncoderPreference.X264;
            var twitch = settings.Destinations.First(d => d.Id == "twitch");
            twitch.Enabled = true;
            twitch.ServerUrl = $"rtmps://127.0.0.1:{sink.RtmpsPort}/app";
            twitch.Mode = DestinationMode.Copy;
            var secrets = new FakeSecrets();
            secrets.Set(SecretNames.DestinationKey("twitch"), FakeTwitchKey);
            var dataRoot = Path.Combine(root, "data");
            var paths = AppPaths.ForRoot(dataRoot);
            var services = new ServiceCollection();
            services.AddStreamStudioMasking();
            services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
            await using var provider = services.BuildServiceProvider();
            var masker = provider.GetRequiredService<ISecretMasker>();
            var registry = provider.GetRequiredService<ISecretRegistry>();
            foreach (var secret in secrets.Values) registry.Register(secret);
            var check = new SwitchableCheck(certificates.Authority, certificates.OtherAuthority);
            var trustedRoots = new SwitchableRoots(Path.Combine(root, "trusted-roots.pem"), certificates.AuthorityPem);
            var apiPort = TestPorts.Next(ports).ToString(CultureInfo.InvariantCulture);
            var relay = new RelayEngine(new FakeSettings(settings), secrets, new FakeTools(mediamtx, ffmpeg, ffprobe), registry, masker, paths, TimeProvider.System, provider.GetRequiredService<ILogger<RelayEngine>>(), secureCheck: check, trustedRoots: trustedRoots)
            {
                ReadEnvironment = name => name switch
                {
                    AppPaths.DataRootVariable => dataRoot,
                    RelayEngine.TestApiPortVariable => apiPort,
                    _ => Environment.GetEnvironmentVariable(name),
                },
            };
            engine = relay;
            DestinationStatus Twitch() => relay.Status.Destinations.First(d => d.Id == "twitch");
            string Describe() => $"Twitch {Twitch().Phase}, attempt {Twitch().Attempt}: {Twitch().LastError} ({Twitch().LastErrorDetail}). Sink: {Tail(sink.Log, 3)}";
            Task Until(string what, Func<bool> predicate, TimeSpan timeout) => WaitUntilAsync(what, () => Task.FromResult(predicate()), timeout, Describe, ct);
            var refusedSecurely = $"Couldn't make a secure connection to {twitch.DisplayName}, so your stream key wasn't sent.";

            // Windows doesn't trust the server: FFmpeg isn't even started.
            check.Trusts = false;
            await relay.StartAsync(ct);
            Assert.True(relay.Status.Phase == RelayPhase.WaitingForObs, relay.Status.Problem ?? relay.Status.Phase.ToString());
            processes.Add(Start(ffmpeg, SenderArgs(["-f", "flv", relay.ObsServerUrl + "/" + relay.ObsStreamKey], seconds: 900), root));
            await Until("Windows' check to refuse the server", () => Twitch() is { Phase: DestinationPhase.Retrying, LastErrorDetail: { } d } && d.StartsWith("Windows didn't trust", StringComparison.Ordinal), TimeSpan.FromSeconds(60));
            Assert.StartsWith(refusedSecurely, Twitch().LastError);
            Assert.Null(relay.DestinationProcessIds["twitch"]);
            log("Windows' check refused the server; FFmpeg didn't start");

            // Windows trusts it, but FFmpeg's list doesn't: FFmpeg refuses it too, and Go Live says so in plain words.
            trustedRoots.Pem = certificates.OtherAuthorityPem;
            check.Trusts = true;
            await Until("FFmpeg to refuse the server", () => Twitch() is { Phase: DestinationPhase.Retrying, LastErrorDetail: { } d } && !d.StartsWith("Windows didn't trust", StringComparison.Ordinal) && d.Contains("certificate", StringComparison.OrdinalIgnoreCase), TimeSpan.FromSeconds(60));
            Assert.StartsWith(refusedSecurely, Twitch().LastError);
            Assert.DoesNotContain(FakeTwitchKey, Text(sink.Log));
            log("FFmpeg refused the server: " + Twitch().LastErrorDetail);

            // Both trust it: Twitch goes live over the secure connection.
            trustedRoots.Pem = certificates.AuthorityPem;
            await Until("Twitch to go live", () => Twitch().Phase == DestinationPhase.Live, TimeSpan.FromSeconds(60));
            await WaitUntilAsync("the picture to arrive", () => SinkPathAvailableAsync(sink.ApiPort, "app/" + FakeTwitchKey, ct), TimeSpan.FromSeconds(30), Describe, ct);
            log("Twitch is live over a secure connection");

            // The platform's server goes away and comes back.
            await Until("30 s live, so the next retry is quick", () => Twitch().LiveSince is { } live && DateTimeOffset.UtcNow - live > TimeSpan.FromSeconds(31), TimeSpan.FromSeconds(60));
            var cutAt = DateTimeOffset.UtcNow;
            sink = await RestartSinkAsync(mediamtx, sink, root, processes, () => Until("Twitch to notice", () => Twitch().Phase != DestinationPhase.Live, TimeSpan.FromSeconds(30)), ct);
            await Until("Twitch to go live again", () => Twitch() is { Phase: DestinationPhase.Live, LiveSince: { } live } && live > cutAt, TimeSpan.FromSeconds(90));
            await WaitUntilAsync("the picture to arrive again", () => SinkPathAvailableAsync(sink.ApiPort, "app/" + FakeTwitchKey, ct), TimeSpan.FromSeconds(30), Describe, ct);
            log("Twitch reconnected after its server came back");

            // FFmpeg itself stops.
            var pid = relay.DestinationProcessIds["twitch"] ?? throw new InvalidOperationException("Twitch is live without FFmpeg.");
            cutAt = DateTimeOffset.UtcNow;
            using (var relayFfmpeg = Process.GetProcessById(pid)) relayFfmpeg.Kill();
            await Until("Twitch to go live again after FFmpeg stopped", () => Twitch() is { Phase: DestinationPhase.Live, LiveSince: { } live } && live > cutAt && relay.DestinationProcessIds["twitch"] is { } next && next != pid, TimeSpan.FromSeconds(90));
            log("Twitch reconnected after FFmpeg stopped");
            Assert.True(check.Calls >= 5, $"Windows' check ran {check.Calls} times; it should run before every connection.");

            var publishKey = relay.ObsStreamKey.Split("pass=")[1];
            var diagnostics = JsonSerializer.Serialize(relay.Status) + "\n" + string.Join("\n", provider.GetRequiredService<ILogHistory>().Recent(1000)) + "\n" + ReadLogs(paths.LogsDir);
            Assert.Contains("certificate", diagnostics, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(FakeTwitchKey, diagnostics);
            Assert.DoesNotContain(publishKey, diagnostics);
        }
        finally
        {
            if (engine is not null) await engine.StopAsync(CancellationToken.None);
            foreach (var process in processes) Stop(process);
            DeleteRoot(root);
        }
    }

    private sealed record Sink(Process Process, string ConfigPath, int ApiPort, int RtmpsPort, StringBuilder Log);

    private sealed record RelayServer(Process Process, MediaMtxConfigDocument Config, int IngestPort, string ApiPassword, StringBuilder Log);

    private sealed record Sender(Process Process, string ConnectionId);

    /// <summary>A stand-in for a platform's secure server: MediaMTX taking secure connections only, with a test certificate.</summary>
    private static async Task<Sink> StartSecureSinkAsync(string mediamtx, string certificatePath, string keyPath, string root, string name, ISet<int> ports, List<Process> processes, CancellationToken ct)
    {
        var rtmp = TestPorts.Next(ports);
        var rtmps = TestPorts.Next(ports);
        var api = TestPorts.Next(ports);
        var config = Path.Combine(root, name + ".yml");
        // "strict": MediaMTX only listens on rtmpsAddress (rtmpAddress stays on 127.0.0.1 all the same).
        var text = "{\"logLevel\":\"info\",\"api\":true,\"apiAddress\":\"127.0.0.1:" + api + "\",\"metrics\":false,\"pprof\":false,\"rtsp\":false,\"hls\":false,\"webrtc\":false,\"srt\":false,\"moq\":false,"
            + "\"rtmp\":true,\"rtmpAddress\":\"127.0.0.1:" + rtmp + "\",\"rtmpEncryption\":\"strict\",\"rtmpsAddress\":\"127.0.0.1:" + rtmps + "\","
            + "\"rtmpServerKey\":" + JsonSerializer.Serialize(keyPath.Replace('\\', '/')) + ",\"rtmpServerCert\":" + JsonSerializer.Serialize(certificatePath.Replace('\\', '/')) + ","
            + "\"authMethod\":\"internal\",\"authInternalUsers\":[{\"user\":\"any\",\"pass\":\"\",\"ips\":[\"127.0.0.1/32\",\"::1/128\"],\"permissions\":[{\"action\":\"publish\"},{\"action\":\"read\"},{\"action\":\"api\"}]}],\"paths\":{\"all_others\":{}}}";
        await File.WriteAllTextAsync(config, text, ct);
        var sink = new Sink(null!, config, api, rtmps, new StringBuilder());
        return sink with { Process = await StartSinkProcessAsync(mediamtx, sink, root, processes, ct) };
    }

    private static async Task<Process> StartSinkProcessAsync(string mediamtx, Sink sink, string root, List<Process> processes, CancellationToken ct)
    {
        var process = Start(mediamtx, [sink.ConfigPath], root, sink.Log);
        processes.Add(process);
        await WaitForApiAsync(process, sink.ApiPort, password: null, sink.Log, ct);
        await WaitUntilAsync("the secure port to open", () => Task.FromResult(CanConnect(sink.RtmpsPort)), TimeSpan.FromSeconds(30), () => Tail(sink.Log, 5), ct);
        return process;
    }

    /// <summary>Stops the stand-in server, waits with <paramref name="whileStopped"/>, and starts it again on the same ports.</summary>
    private static async Task<Sink> RestartSinkAsync(string mediamtx, Sink sink, string root, List<Process> processes, Func<Task> whileStopped, CancellationToken ct)
    {
        Stop(sink.Process);
        await WaitForExitAsync(sink.Process, TimeSpan.FromSeconds(10), ct);
        await whileStopped();
        return sink with { Process = await StartSinkProcessAsync(mediamtx, sink, root, processes, ct) };
    }

    /// <summary>The relay's own MediaMTX settings, as Stream Studio writes them, but listening on 127.0.0.1 only.</summary>
    private static async Task<RelayServer> StartRelayServerAsync(string mediamtx, MediaMtxIngestOptions ingest, string root, string name, int apiPort, MediaMtxRuntimeSecrets secrets, List<Process> processes, CancellationToken ct)
    {
        var config = MediaMtxConfig.Create(ingest, Path.Combine(root, name), apiPort, secrets);
        if (ingest.OnHomeNetwork)
        {
            var everywhere = $"\"rtmpAddress\":\"0.0.0.0:{ingest.IngestPort}\"";
            Assert.Contains(everywhere, config.Text);
            config = config with { Text = config.Text.Replace(everywhere, $"\"rtmpAddress\":\"127.0.0.1:{ingest.IngestPort}\"", StringComparison.Ordinal) };
            await File.WriteAllTextAsync(config.ConfigPath, config.Text, ct);
        }

        var log = new StringBuilder();
        var process = Start(mediamtx, [config.ConfigPath], root, log);
        processes.Add(process);
        await WaitForApiAsync(process, apiPort, secrets.ApiPassword, log, ct);
        return new RelayServer(process, config, ingest.IngestPort, secrets.ApiPassword, log);
    }

    private static string PublishUrl(RelayServer relay, string path, string key) => $"rtmp://127.0.0.1:{relay.IngestPort}/{path}?user=publisher&pass={key}";

    private static async Task TurnedAwayAsync(string because, string ffmpeg, RelayServer relay, string path, string from, string key, string root, CancellationToken ct)
    {
        var (exit, _) = await RunAsync(ffmpeg, SenderArgs(["-f", "flv", PublishUrl(relay, path, key)], seconds: 5, from), root, TimeSpan.FromSeconds(60), ct);
        Assert.True(exit != 0, $"The relay took a picture it should have turned away ({because}).");
        Assert.NotEqual(from, (await PublisherAsync(relay, path, ct))?.Host);
    }

    /// <summary>Starts a sender from <paramref name="from"/>, again while it's turned away, until the relay takes its picture.</summary>
    private static async Task<Sender> SendAsync(string ffmpeg, RelayServer relay, string path, string from, string key, string? replacing, string root, List<Process> processes, TimeSpan timeout, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        var lastTry = "(no try)";
        while (DateTimeOffset.UtcNow < until)
        {
            var output = new StringBuilder();
            var process = Start(ffmpeg, SenderArgs(["-f", "flv", PublishUrl(relay, path, key)], seconds: 300, from), root, output);
            processes.Add(process);
            while (!process.HasExited && DateTimeOffset.UtcNow < until)
            {
                if (await PublisherAsync(relay, path, ct) is { } publisher && publisher.Host == from && publisher.Id != replacing) return new Sender(process, publisher.Id);
                await Task.Delay(200, ct);
            }

            lastTry = Tail(output, 3);
            Stop(process);
            if (DateTimeOffset.UtcNow < until) await Task.Delay(500, ct);
        }

        throw new TimeoutException($"The relay didn't take the picture from {from} on '{path}' within {timeout.TotalSeconds:0}s. Sender: {lastTry} Relay: {Tail(relay.Log, 5)}");
    }

    /// <summary>The connection whose picture the relay takes on <paramref name="path"/>, and where it comes from.</summary>
    private static async Task<(string Id, string Host)?> PublisherAsync(RelayServer relay, string path, CancellationToken ct)
    {
        using var item = await ApiGetAsync(relay.Config.ApiPort, relay.ApiPassword, "/v3/paths/get/" + path, ct);
        if (item is null || !Available(item.RootElement) || !item.RootElement.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object) return null;
        var id = source.GetProperty("id").GetString()!;
        using var connection = await ApiGetAsync(relay.Config.ApiPort, relay.ApiPassword, "/v3/rtmpconns/get/" + id, ct);
        return connection is null ? null : (id, IPEndPoint.Parse(connection.RootElement.GetProperty("remoteAddr").GetString()!).Address.ToString());
    }

    private static bool Available(JsonElement item) => item.TryGetProperty("available", out var available) ? available.GetBoolean() : item.TryGetProperty("ready", out var ready) && ready.GetBoolean();

    private static async Task<JsonDocument?> ApiGetAsync(int apiPort, string? password, string pathAndQuery, CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{apiPort}{pathAndQuery}");
        if (password is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes("studio:" + password)));
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private static async Task WaitForApiAsync(Process server, int apiPort, string? password, StringBuilder log, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTimeOffset.UtcNow < until)
        {
            if (server.HasExited) throw new InvalidOperationException($"MediaMTX exited with code {server.ExitCode}: {Tail(log, 5)}");
            try
            {
                using var list = await ApiGetAsync(apiPort, password, "/v3/paths/list", ct);
                if (list is not null && list.RootElement.TryGetProperty("items", out _)) return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested) { }
            await Task.Delay(200, ct);
        }

        throw new TimeoutException($"MediaMTX's API didn't answer on port {apiPort}: {Tail(log, 5)}");
    }

    private static async Task<bool> SinkPathAvailableAsync(int apiPort, string path, CancellationToken ct)
    {
        using var list = await ApiGetAsync(apiPort, password: null, "/v3/paths/list", ct);
        if (list is null || !list.RootElement.TryGetProperty("items", out var items)) return false;
        return items.EnumerateArray().Any(item => item.TryGetProperty("name", out var name) && string.Equals(name.GetString(), path, StringComparison.Ordinal) && Available(item));
    }

    /// <summary>The options the relay gives FFmpeg for a platform address, from the certificate check on.</summary>
    private static List<string> RelayOutputArgs(DestinationSettings destination, string target, string? trustedRoots)
    {
        var arguments = FfmpegArgs.BuildVerticalCopy("rtmp://127.0.0.1:1/unused", destination, target, 0, trustedRoots).Arguments;
        var from = arguments.ToList().IndexOf("-tls_verify");
        Assert.True(from >= 0, "The relay didn't ask FFmpeg to check the certificate of a secure server.");
        return [.. arguments.Skip(from)];
    }

    /// <summary>A test picture and sound for <paramref name="seconds"/>, from the address <paramref name="from"/> when given.</summary>
    private static List<string> SenderArgs(IEnumerable<string> output, int seconds, string? from = null)
    {
        List<string> args = ["-hide_banner", "-loglevel", "warning", "-re", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-pix_fmt", "yuv420p", "-b:v", "800k", "-g", "30", "-c:a", "aac", "-b:a", "96k", "-t", seconds.ToString(CultureInfo.InvariantCulture)];
        if (from is not null) args.AddRange(["-local_addr", from]);
        args.AddRange(output);
        return args;
    }

    private static async Task<(int Exit, string Output)> RunAsync(string file, IEnumerable<string> args, string root, TimeSpan timeout, CancellationToken ct)
    {
        var output = new StringBuilder();
        using var process = Start(file, args, root, output);
        try
        {
            await WaitForExitAsync(process, timeout, ct);
        }
        finally
        {
            Stop(process);
        }

        return (process.ExitCode, Text(output));
    }

    private static async Task WaitForExitAsync(Process process, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"{Path.GetFileName(process.StartInfo.FileName)} didn't finish within {timeout.TotalSeconds:0}s.");
        }
    }

    private static bool CanConnect(int port)
    {
        try
        {
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    // A stalled sender: its connection stays open, but nothing more arrives.
    private static void Suspend(Process process) => Assert.Equal(0, NtSuspendProcess(process.Handle));

    private static void Resume(Process process)
    {
        if (!process.HasExited) _ = NtResumeProcess(process.Handle);
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtSuspendProcess(IntPtr processHandle);

    [LibraryImport("ntdll.dll")]
    private static partial int NtResumeProcess(IntPtr processHandle);

    private static Action<string> Logger()
    {
        var output = TestContext.Current.TestOutputHelper;
        var clock = Stopwatch.StartNew();
        return message =>
        {
            try { output?.WriteLine($"[{clock.Elapsed.TotalSeconds,6:0.0}s] {message}"); }
            catch (InvalidOperationException) { }
        };
    }

    // Short, so every path stays well under Windows' old 260-character limit (FFmpeg opens its list of trusted
    // certificates with the old file functions).
    private static string NewRoot(string name)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", name + "-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        return root;
    }

    private static void DeleteRoot(string root)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(300); // A process that was just stopped may still hold a file for a moment.
            }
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
        // Always drain both pipes: an unread pipe fills after about 4 KB and then blocks the child.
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

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
    }

    private static string Text(StringBuilder log)
    {
        lock (log) return log.ToString();
    }

    private static string Tail(StringBuilder log, int lines)
    {
        var all = Text(log).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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

    private static string ReadLogs(string logsDir) => Directory.Exists(logsDir) ? string.Join('\n', Directory.EnumerateFiles(logsDir, "*.log").Select(ReadShared)) : string.Empty;

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task<(int Width, int Height)> ProbeSizeAsync(string ffprobe, string url, string root, CancellationToken ct)
    {
        var start = new ProcessStartInfo(ffprobe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
        foreach (var arg in new[] { "-v", "error", "-rw_timeout", "10000000", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "json", url }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        var textTask = process.StandardOutput.ReadToEndAsync(limit.Token);
        var errorTask = process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Stop(process);
            throw new TimeoutException("ffprobe didn't finish reading " + RedactPath(url));
        }

        var text = await textTask;
        var error = await errorTask;
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
        {
            throw new InvalidOperationException($"ffprobe found no video in {RedactPath(url)} (exit {process.ExitCode}): {error.Trim()}");
        }

        return (streams[0].GetProperty("width").GetInt32(), streams[0].GetProperty("height").GetInt32());
    }

    private static string RedactPath(string url) => url[..(url.LastIndexOf('/') + 1)] + "...";

    /// <summary>
    /// A test certificate authority, another one, and certificates for a secure server on 127.0.0.1 (one valid, one
    /// expired), written as files in the test's folder. Nothing goes in Windows' certificate stores.
    /// </summary>
    private sealed class TestCertificates : IDisposable
    {
        private TestCertificates(string folder, X509Certificate2 authority, X509Certificate2 otherAuthority)
        {
            Authority = authority;
            OtherAuthority = otherAuthority;
            AuthorityPem = authority.ExportCertificatePem() + "\n";
            OtherAuthorityPem = otherAuthority.ExportCertificatePem() + "\n";
            AuthorityPath = Path.Combine(folder, "authority.pem");
            OtherAuthorityPath = Path.Combine(folder, "other-authority.pem");
            ServerPath = Path.Combine(folder, "server.pem");
            ExpiredServerPath = Path.Combine(folder, "expired.pem");
            ServerKeyPath = Path.Combine(folder, "server.key");
        }

        public X509Certificate2 Authority { get; }
        public X509Certificate2 OtherAuthority { get; }
        public string AuthorityPem { get; }
        public string OtherAuthorityPem { get; }
        public string AuthorityPath { get; }
        public string OtherAuthorityPath { get; }
        public string ServerPath { get; }
        public string ExpiredServerPath { get; }
        public string ServerKeyPath { get; }

        public static TestCertificates Create(string root)
        {
            var folder = Path.Combine(root, "certificates");
            Directory.CreateDirectory(folder);
            var now = DateTimeOffset.UtcNow;
            var result = new TestCertificates(folder, CreateAuthority("CN=Stream Studio Test Authority", now), CreateAuthority("CN=Stream Studio Other Test Authority", now));
            using var key = RSA.Create(2048);
            using var server = Issue(result.Authority, key, now.AddDays(-1), now.AddDays(2));
            using var expired = Issue(result.Authority, key, now.AddDays(-20), now.AddDays(-10));
            File.WriteAllText(result.AuthorityPath, result.AuthorityPem, Encoding.ASCII);
            File.WriteAllText(result.OtherAuthorityPath, result.OtherAuthorityPem, Encoding.ASCII);
            File.WriteAllText(result.ServerPath, server.ExportCertificatePem() + "\n", Encoding.ASCII);
            File.WriteAllText(result.ExpiredServerPath, expired.ExportCertificatePem() + "\n", Encoding.ASCII);
            File.WriteAllText(result.ServerKeyPath, key.ExportPkcs8PrivateKeyPem() + "\n", Encoding.ASCII);
            return result;
        }

        public void Dispose()
        {
            Authority.Dispose();
            OtherAuthority.Dispose();
        }

        private static X509Certificate2 CreateAuthority(string name, DateTimeOffset now)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
            return request.CreateSelfSigned(now.AddDays(-30), now.AddDays(30));
        }

        // For 127.0.0.1 only (no "localhost"), and only for servers.
        private static X509Certificate2 Issue(X509Certificate2 authority, RSA key, DateTimeOffset notBefore, DateTimeOffset notAfter)
        {
            var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
            request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(authority, includeKeyIdentifier: true, includeIssuerAndSerial: false));
            var serial = RandomNumberGenerator.GetBytes(16);
            serial[0] &= 0x7F;
            serial[0] |= 0x01;
            return request.Create(authority, notBefore, notAfter, serial);
        }
    }

    /// <summary>The check Stream Studio makes with Windows, trusting either the test authority or another one.</summary>
    private sealed class SwitchableCheck(X509Certificate2 trusted, X509Certificate2 untrusted) : ISecureConnectionCheck
    {
        private readonly WindowsSecureConnectionCheck _trusting = new(new X509Certificate2Collection(trusted), TimeSpan.FromSeconds(5));
        private readonly WindowsSecureConnectionCheck _refusing = new(new X509Certificate2Collection(untrusted), TimeSpan.FromSeconds(5));
        private volatile bool _trusts = true;
        private int _calls;

        public bool Trusts { get => _trusts; set => _trusts = value; }

        public int Calls => Volatile.Read(ref _calls);

        public Task<SecureConnectionResult> CheckAsync(string host, int port, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return (_trusts ? _trusting : _refusing).CheckAsync(host, port, cancellationToken);
        }
    }

    /// <summary>FFmpeg's list of trusted authorities, as the relay refreshes it before each secure connection.</summary>
    private sealed class SwitchableRoots(string path, string pem) : ITrustedRootsFile
    {
        private readonly Lock _gate = new();
        private string _pem = pem;

        public string Pem
        {
            get { lock (_gate) return _pem; }
            set { lock (_gate) _pem = value; }
        }

        public string? Refresh()
        {
            lock (_gate)
            {
                File.WriteAllText(path, _pem, Encoding.ASCII);
                return path;
            }
        }
    }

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
