using System.Net;
using System.Text.Json;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Relay;

/// <summary>
/// "Allow OBS on another PC" as the relay runs it: where it listens, who may send, and what Settings shows. The home
/// network is made up (<see cref="FakeLan"/>), so nothing listens beyond this PC and nothing is looked up for real.
/// </summary>
public sealed class RelayLanIngestEngineTests
{
    private static readonly string[] ThisPcOnly = ["127.0.0.1/32", "::1/128"];

    [Fact]
    public async Task TypedAddress_ListensOnTheNetwork_LetsInOnlyThatPc_AndNeedsNoLookup()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(RelayPhase.WaitingForObs, fx.Engine.Status.Phase);
        Assert.Equal([IPAddress.Any], lan.ListenChecks);
        var config = ReadConfig(fx);
        Assert.Equal($"0.0.0.0:{port}", RtmpAddress(config));
        Assert.Equal([.. ThisPcOnly, "192.168.1.30/32"], LiveIps(config));
        Assert.False(LiveOverridesPublisher(config));
        Assert.Equal(new LanIngestStatus(true, $"rtmp://192.168.1.10:{port}", true, LanIngest.FoundMessage), fx.Engine.LanStatus);
        Assert.Empty(lan.Lookups);
        // Her OBS on this PC keeps sending to this PC's own address.
        Assert.Equal($"rtmp://127.0.0.1:{port}", fx.Engine.ObsServerUrl);
    }

    [Fact]
    public async Task ComputerName_IsLookedUpInTheBackground_ThenLetIn_WithoutRestartingTheRelay()
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lan = new FakeLan { Hold = hold };
        lan.SetName("GAMING-PC", "192.168.1.30");
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "GAMING-PC"), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        await fx.WaitForAsync(() => !lan.Lookups.IsEmpty);

        // Until her other PC is found, only this PC can send.
        Assert.Equal(new LanIngestStatus(true, $"rtmp://192.168.1.10:{port}", false, LanIngest.LookingMessage), fx.Engine.LanStatus);
        Assert.Equal(ThisPcOnly, LiveIps(ReadConfig(fx)));

        hold.SetResult();
        await fx.WaitForAsync(() => fx.Engine.LanStatus.OtherPcFound);

        Assert.Equal(new LanIngestStatus(true, $"rtmp://192.168.1.10:{port}", true, LanIngest.FoundMessage), fx.Engine.LanStatus);
        Assert.Equal([.. ThisPcOnly, "192.168.1.30/32"], LiveIps(ReadConfig(fx)));
        Assert.Single(fx.Launcher.MediaMtxProcesses);
        Assert.False(fx.Launcher.MediaMtxProcesses[0].HasExited);
        // The waits move the fake clock on, so on a busy machine the 30-second lookup can run too: count only that it looked up this name.
        Assert.NotEmpty(lan.Lookups);
        Assert.All(lan.Lookups, name => Assert.Equal("GAMING-PC", name));
    }

    [Fact]
    public async Task ComputerName_IsLookedUpAgainEvery30Seconds_AndItsNewAddressReplacesTheOldOne()
    {
        var lan = new FakeLan();
        lan.SetName("GAMING-PC", "192.168.1.30");
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "GAMING-PC"), lan: lan);
        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        await fx.WaitForAsync(() => fx.Engine.LanStatus.OtherPcFound);
        Assert.Equal([.. ThisPcOnly, "192.168.1.30/32"], LiveIps(ReadConfig(fx)));

        // The waits above move the fake clock 50 ms per check, so on a busy machine 30 s may already have passed and the periodic lookup already run.
        lan.SetName("GAMING-PC", "192.168.1.31");
        var before = lan.Lookups.Count;
        fx.Time.Advance(RelayEngine.LanLookupInterval);
        // A lookup from the earlier waits can still be running on a busy machine, and the engine skips a lookup while one runs.
        // So the clock keeps moving until a new lookup has started, and then stays still while it finishes: moving it on
        // meanwhile can run out the engine's own 5-second limit for telling the relay, which tries again and looks the name up once more.
        await fx.WaitForAsync(() => lan.Lookups.Count > before);
        await fx.WaitForAsync(() => LiveIps(ReadConfig(fx)).Contains("192.168.1.31/32"), TimeSpan.Zero);

        // The old address can't send any more.
        Assert.Equal([.. ThisPcOnly, "192.168.1.31/32"], LiveIps(ReadConfig(fx)));
        Assert.True(lan.Lookups.Count >= before + 1, "The name should have been looked up again.");
        Assert.Single(fx.Launcher.MediaMtxProcesses);
        Assert.Equal(LanIngest.FoundMessage, fx.Engine.LanStatus.Message);
    }

    [Fact]
    public async Task ComputerNameNotFound_SaysSoInPlainWords_AndOnlyThisPcCanSend()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "GAMING-PC"), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        await fx.WaitForAsync(() => fx.Engine.LanStatus.Message != LanIngest.LookingMessage);

        Assert.Equal(new LanIngestStatus(true, $"rtmp://192.168.1.10:{port}", false, LanIngest.NotFoundMessage("GAMING-PC")), fx.Engine.LanStatus);
        Assert.Equal(ThisPcOnly, LiveIps(ReadConfig(fx)));
        Assert.Single(fx.Launcher.MediaMtxProcesses);
    }

    [Fact]
    public async Task ObsOnAnotherPc_ThatPcIsLetInWithoutTypingItsAddress()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Obs.Host = "192.168.1.40"), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal([.. ThisPcOnly, "192.168.1.40/32"], LiveIps(ReadConfig(fx)));
        Assert.Equal(new LanIngestStatus(true, $"rtmp://192.168.1.10:{port}", true, LanIngest.FoundMessage), fx.Engine.LanStatus);
        // The Server shown for OBS there is this PC's address on the network that leads to it.
        Assert.Equal(IPAddress.Parse("192.168.1.40"), Assert.Single(lan.RouteQuestions));
        Assert.Empty(lan.Lookups);
    }

    [Fact]
    public async Task NoOtherPcNamed_OnlyThisPcCanSend_AndSettingsAsksForIt()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: LanSettings(), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);

        var config = ReadConfig(fx);
        Assert.Equal($"0.0.0.0:{port}", RtmpAddress(config));
        Assert.Equal(ThisPcOnly, LiveIps(config));
        Assert.False(LiveOverridesPublisher(config));
        Assert.Equal(new LanIngestStatus(true, $"rtmp://192.168.1.10:{port}", false, LanIngest.NoOtherPcMessage), fx.Engine.LanStatus);
        Assert.Empty(lan.Lookups);
    }

    [Fact]
    public async Task ThisPcsAddressUnknown_SaysSoAndShowsNoServer_ButStillLetsHerOtherPcIn()
    {
        var lan = new FakeLan { ThisPc = null };
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new LanIngestStatus(true, null, true, LanIngest.NoAddressMessage), fx.Engine.LanStatus);
        Assert.Equal([.. ThisPcOnly, "192.168.1.30/32"], LiveIps(ReadConfig(fx)));
    }

    [Fact]
    public async Task BuiltInEngine_KeepsTheRelayOnThisPc_EvenWithTheSettingOn()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: LanSettings(s =>
        {
            s.VideoEngine = VideoEngineKind.BuiltIn;
            s.Relay.LanPublisherAddress = "192.168.1.30";
        }), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal([IPAddress.Loopback], lan.ListenChecks);
        var config = ReadConfig(fx);
        Assert.Equal($"127.0.0.1:{port}", RtmpAddress(config));
        Assert.Equal(ThisPcOnly, LiveIps(config));
        Assert.Null(LiveOverridesPublisherOrNull(config));
        Assert.Equal(LanIngestStatus.Off, fx.Engine.LanStatus);
    }

    [Fact]
    public async Task PortUsedOnTheNetwork_IsAPlainError_AndNothingStarts()
    {
        var lan = new FakeLan { PortFree = false };
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(RelayPhase.Error, fx.Engine.Status.Phase);
        Assert.Contains($"Port {port}", fx.Engine.Status.Problem, StringComparison.Ordinal);
        Assert.Empty(fx.Launcher.MediaMtxProcesses);
        Assert.Equal([IPAddress.Any], lan.ListenChecks);
        Assert.Equal(LanIngestStatus.Off, fx.Engine.LanStatus);
    }

    [Fact]
    public async Task TurningTheSettingOnAndOff_WhileNothingArrives_RestartsTheRelayTheNewWay()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: RelayTestFixture.DefaultSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;
        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal($"127.0.0.1:{port}", RtmpAddress(ReadConfig(fx)));
        Assert.Equal(LanIngestStatus.Off, fx.Engine.LanStatus);

        fx.Settings.Update(s => s.Relay.AllowLanIngest = true);
        await fx.WaitForMediaMtxCountAsync(2);
        await fx.WaitForAsync(() => fx.Engine.LanStatus.Listening);

        Assert.True(fx.Launcher.MediaMtxProcesses[0].HasExited);
        var on = ReadConfig(fx);
        Assert.Equal($"0.0.0.0:{port}", RtmpAddress(on));
        Assert.Equal([.. ThisPcOnly, "192.168.1.30/32"], LiveIps(on));
        Assert.False(LiveOverridesPublisher(on));
        Assert.Equal(new LanIngestStatus(true, $"rtmp://192.168.1.10:{port}", true, LanIngest.FoundMessage), fx.Engine.LanStatus);

        fx.Settings.Update(s => s.Relay.AllowLanIngest = false);
        await fx.WaitForMediaMtxCountAsync(3);
        await fx.WaitForAsync(() => fx.Engine.Status.Phase == RelayPhase.WaitingForObs && !fx.Engine.LanStatus.Listening);

        Assert.True(fx.Launcher.MediaMtxProcesses[1].HasExited);
        var off = ReadConfig(fx);
        Assert.Equal($"127.0.0.1:{port}", RtmpAddress(off));
        Assert.Equal(ThisPcOnly, LiveIps(off));
        Assert.Null(LiveOverridesPublisherOrNull(off));
        Assert.Equal(LanIngestStatus.Off, fx.Engine.LanStatus);
        Assert.Equal([IPAddress.Loopback, IPAddress.Any, IPAddress.Loopback], lan.ListenChecks);
    }

    [Fact]
    public async Task ChangingThePort_WhileNothingArrives_RestartsTheRelayOnTheNewPort()
    {
        var fx = RelayTestFixture.Create(settings: RelayTestFixture.DefaultSettings(), lan: new FakeLan());
        var port = fx.Settings.Current.Relay.IngestPort;
        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal($"127.0.0.1:{port}", RtmpAddress(ReadConfig(fx)));

        fx.Settings.Update(s => s.Relay.IngestPort = port + 5);
        await fx.WaitForMediaMtxCountAsync(2);
        await fx.WaitForAsync(() => fx.Engine.Status.Phase == RelayPhase.WaitingForObs);

        Assert.Equal($"127.0.0.1:{port + 5}", RtmpAddress(ReadConfig(fx)));
    }

    [Fact]
    public async Task TurningTheSettingOn_WhileHerPictureArrives_WaitsUntilItStops()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: RelayTestFixture.DefaultSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;
        await fx.StartLiveAsync();

        fx.Settings.Update(s => s.Relay.AllowLanIngest = true);
        var calls = fx.Api.Calls;
        await fx.WaitForAsync(() => fx.Api.Calls >= calls + 3);

        Assert.Single(fx.Launcher.MediaMtxProcesses);
        Assert.Equal(RelayPhase.Live, fx.Engine.Status.Phase);
        Assert.Equal(LanIngestStatus.Off, fx.Engine.LanStatus);

        fx.Api.Live = null;
        await fx.WaitForMediaMtxCountAsync(2);
        await fx.WaitForAsync(() => fx.Engine.LanStatus.Listening);

        Assert.Equal($"0.0.0.0:{port}", RtmpAddress(ReadConfig(fx)));
    }

    [Fact]
    public async Task ChangingTheTypedAddress_UpdatesWhoMaySend_WithoutRestartingTheRelay()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);
        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);

        fx.Settings.Update(s => s.Relay.LanPublisherAddress = "192.168.1.31");
        await fx.WaitForAsync(() => LiveIps(ReadConfig(fx)).Contains("192.168.1.31/32"));

        Assert.Equal([.. ThisPcOnly, "192.168.1.31/32"], LiveIps(ReadConfig(fx)));
        Assert.Single(fx.Launcher.MediaMtxProcesses);
        Assert.False(fx.Launcher.MediaMtxProcesses[0].HasExited);
        Assert.Empty(lan.Lookups);
        Assert.Equal(LanIngest.FoundMessage, fx.Engine.LanStatus.Message);
    }

    [Fact]
    public async Task ChangingTheTypedAddressWhileLive_KeepsHerPictureGoing()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);
        await fx.StartLiveAsync();

        fx.Settings.Update(s => s.Relay.LanPublisherAddress = "192.168.1.31");
        await fx.WaitForAsync(() => LiveIps(ReadConfig(fx)).Contains("192.168.1.31/32"));

        Assert.Equal(RelayPhase.Live, fx.Engine.Status.Phase);
        Assert.Single(fx.Launcher.MediaMtxProcesses);
        Assert.False(fx.Launcher.MediaMtxProcesses[0].HasExited);
    }

    [Fact]
    public async Task ChangingTheTypedAddress_TellsTheRunningRelayRightAway_AndOnlyWhenTheListChanges()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);
        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        // The first list is in the file MediaMTX starts with, so there's nothing to tell it yet.
        Assert.Empty(fx.Api.UsersSent);

        fx.Settings.Update(s => s.Relay.LanPublisherAddress = "192.168.1.31");
        await fx.WaitForAsync(() => lan.RouteQuestions.Contains(IPAddress.Parse("192.168.1.31")));

        using var patch = JsonDocument.Parse(Assert.Single(fx.Api.UsersSent));
        Assert.Equal([.. ThisPcOnly, "192.168.1.31/32"], LiveIps(patch.RootElement));
        // MediaMTX is told the same list as its file says, so reloading the file later changes nothing.
        Assert.Equal(ReadConfig(fx).GetProperty("authInternalUsers").GetRawText(), patch.RootElement.GetProperty("authInternalUsers").GetRawText());

        // Looking again finds the same address, so MediaMTX isn't told again.
        var questions = lan.RouteQuestions.Count;
        fx.Time.Advance(RelayEngine.LanLookupInterval);
        await fx.WaitForAsync(() => lan.RouteQuestions.Count > questions);
        Assert.Single(fx.Api.UsersSent);
        Assert.Single(fx.Launcher.MediaMtxProcesses);
    }

    [Fact]
    public async Task WhenTheRunningRelayDoesntTakeTheNewList_SettingsWaits_AndItsToldAgain()
    {
        var lan = new FakeLan();
        lan.SetName("GAMING-PC", "192.168.1.30");
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "GAMING-PC"), lan: lan);
        fx.Api.FailNextUsersUpdates(2);

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        await fx.WaitForAsync(() => fx.Api.UsersAttempts > 0);

        // MediaMTX may not let her other PC in yet, so Settings doesn't say it can send.
        Assert.False(fx.Engine.LanStatus.OtherPcFound);
        Assert.Equal(LanIngest.LookingMessage, fx.Engine.LanStatus.Message);

        await fx.WaitForAsync(() => fx.Engine.LanStatus.OtherPcFound, TimeSpan.FromMilliseconds(500));

        Assert.Equal(3, fx.Api.UsersAttempts);
        using var patch = JsonDocument.Parse(Assert.Single(fx.Api.UsersSent));
        Assert.Equal([.. ThisPcOnly, "192.168.1.30/32"], LiveIps(patch.RootElement));
        Assert.Equal(LanIngest.FoundMessage, fx.Engine.LanStatus.Message);
        Assert.Single(fx.Launcher.MediaMtxProcesses);
    }

    [Fact]
    public async Task TypedAddress_ThisPcsOwnAddressIsCheckedAgainEvery30Seconds()
    {
        var lan = new FakeLan { ThisPc = null };
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);
        var port = fx.Settings.Current.Relay.IngestPort;
        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new LanIngestStatus(true, null, true, LanIngest.NoAddressMessage), fx.Engine.LanStatus);

        // This PC gets onto the network, or gets a new address: Settings shows the Server for OBS there without a restart.
        lan.ThisPc = IPAddress.Parse("192.168.1.10");
        fx.Time.Advance(RelayEngine.LanLookupInterval);
        await fx.WaitForAsync(() => fx.Engine.LanStatus.ServerUrl is not null);
        Assert.Equal(new LanIngestStatus(true, $"rtmp://192.168.1.10:{port}", true, LanIngest.FoundMessage), fx.Engine.LanStatus);

        lan.ThisPc = IPAddress.Parse("192.168.1.11");
        fx.Time.Advance(RelayEngine.LanLookupInterval);
        await fx.WaitForAsync(() => fx.Engine.LanStatus.ServerUrl == $"rtmp://192.168.1.11:{port}");

        Assert.Empty(lan.Lookups);
        Assert.Empty(fx.Api.UsersSent);
        Assert.Single(fx.Launcher.MediaMtxProcesses);
        Assert.Equal([.. ThisPcOnly, "192.168.1.30/32"], LiveIps(ReadConfig(fx)));
    }

    [Fact]
    public async Task Stop_TurnsTheHomeNetworkStatusOff()
    {
        var lan = new FakeLan();
        var fx = RelayTestFixture.Create(settings: LanSettings(s => s.Relay.LanPublisherAddress = "192.168.1.30"), lan: lan);
        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        Assert.True(fx.Engine.LanStatus.Listening);

        await fx.Engine.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(LanIngestStatus.Off, fx.Engine.LanStatus);
        Assert.True(fx.Launcher.MediaMtxProcesses[0].HasExited);
    }

    private static AppSettings LanSettings(Action<AppSettings>? mutate = null) => RelayTestFixture.DefaultSettings(s =>
    {
        s.Relay.AllowLanIngest = true;
        mutate?.Invoke(s);
    });

    /// <summary>The relay's settings file, as MediaMTX reads it (retried while the engine replaces it).</summary>
    private static JsonElement ReadConfig(RelayTestFixture fx)
    {
        var path = fx.Launcher.MediaMtxProcesses[^1].Arguments[0];
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(path));
                return json.RootElement.Clone();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 50)
            {
                Thread.Sleep(10);
            }
        }
    }

    private static string? RtmpAddress(JsonElement config) => config.GetProperty("rtmpAddress").GetString();

    private static bool LiveOverridesPublisher(JsonElement config)
    {
        var value = LiveOverridesPublisherOrNull(config);
        Assert.True(value.HasValue, "overridePublisher isn't set on the live path.");
        return value.Value;
    }

    private static bool? LiveOverridesPublisherOrNull(JsonElement config) =>
        config.GetProperty("paths").GetProperty(MediaMtxConfig.LivePath).TryGetProperty("overridePublisher", out var value) ? value.GetBoolean() : null;

    private static string[] LiveIps(JsonElement config)
    {
        var user = Assert.Single(
            config.GetProperty("authInternalUsers").EnumerateArray(),
            u => u.GetProperty("permissions").EnumerateArray().Any(p => p.GetProperty("action").GetString() == "publish" && p.TryGetProperty("path", out var path) && path.GetString() == MediaMtxConfig.LivePath));
        return [.. user.GetProperty("ips").EnumerateArray().Select(i => i.GetString() ?? string.Empty)];
    }
}
