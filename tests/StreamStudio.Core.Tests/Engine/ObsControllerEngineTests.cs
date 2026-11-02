using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Core.Tools;
using StreamStudio.Engine.Contracts;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Tests.Engine;

/// <summary>
/// <see cref="ObsController"/> (what every page talks to) on the built-in engine: the same requests as with her own
/// OBS, but over the engine's pipe, with the engine's own words while it isn't running.
/// </summary>
public sealed class ObsControllerEngineTests
{
    private const string Starting = "Starting the video engine…";
    private const string NotDownloaded = "The video engine isn't downloaded yet. Open Setup to download it.";
    private const string Downloading = "Downloading the video engine…";
    private const string Crashed = "The video engine crashed. Starting it again…";
    private const string LiveAgain = "The video engine stopped unexpectedly and was restarted. Your scenes are back and you're live again; viewers may have seen a short pause.";
    private const string EngineVersion = "32.2.2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Connecting ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ConnectsThroughTheBuiltInEngine()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        await harness.StartAsync();
        await using var controller = NewController(harness);

        var status = await controller.ConnectAsync(Ct);

        Assert.Equal(ObsConnectionState.Connected, status.State);
        Assert.Null(status.Error);
        Assert.True(status.BuiltInEngine);
        Assert.Equal(EngineVersion, status.ObsVersion);
        Assert.True(status.StreamSettingsMatch);
        Assert.True(controller.ConnectedThroughBuiltInEngine);
        Assert.True(controller.IsConnected);
        var engine = Assert.Single(harness.Launcher.Started);
        Assert.Equal([EngineProtocol.Initialize, EngineProtocol.SetEventSubscriptions, "GetVersion"], engine.RequestTypes.Take(3));
        Assert.Equal([ObsEventSubscriptions.Default | EngineEventSubscription.Outputs], engine.SubscriptionChanges);
        Assert.DoesNotContain("SetStreamServiceSettings", obs.RequestTypes);
        Assert.Equal(0, obs.ConnectionCount);
    }

    [Fact]
    public async Task PointsTheEngineAtTheRelayWhenItStreamsSomewhereElse()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion, initialServer: "rtmp://127.0.0.1:19450/live", initialKey: "old-key");
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        await harness.StartAsync();
        await using var controller = NewController(harness);

        var status = await controller.ConnectAsync(Ct);

        Assert.True(status.StreamSettingsMatch);
        AssertPointsAtRelay(Assert.Single(obs.Payloads("SetStreamServiceSettings")));
    }

    [Fact]
    public async Task LeavesTheStreamSettingsAloneWhileLive()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion, initialKey: "old-key", streaming: true);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        await harness.StartAsync();
        await using var controller = NewController(harness);

        var status = await controller.ConnectAsync(Ct);

        Assert.Equal(ObsConnectionState.Connected, status.State);
        Assert.True(status.Streaming);
        Assert.False(status.StreamSettingsMatch);
        Assert.DoesNotContain("SetStreamServiceSettings", obs.RequestTypes);
    }

    [Fact]
    public async Task PutsTheOverlayInAFreshSceneCollectionOnce()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        harness.Launcher.DefaultPlan = new FakeEnginePlan { CreatedDefaultCollection = true };
        await harness.StartAsync();
        await using var controller = NewController(harness);

        var status = await controller.ConnectAsync(Ct);

        Assert.True(status.OverlayInstalled);
        var overlay = obs.Inputs[FakeObsServer.OverlayName];
        Assert.Equal("browser_source", overlay.Kind);
        Assert.Equal(new TestOverlay().OverlayUrl, overlay.Settings["url"]!.GetValue<string>());
        Assert.True(overlay.Settings["reroute_audio"]!.GetValue<bool>());
        Assert.Equal("OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT", overlay.MonitorType);
        Assert.True(Assert.Single(obs.Scenes[0].Items, i => i.SourceName == FakeObsServer.OverlayName).Locked);

        // Connecting again (or a second window) doesn't add it again: she may have changed it since.
        await controller.DisconnectAsync();
        status = await controller.ConnectAsync(Ct);

        Assert.Equal(ObsConnectionState.Connected, status.State);
        Assert.Single(obs.Payloads("CreateInput"));
        Assert.Single(obs.Payloads("SetInputAudioMonitorType"));
    }

    [Fact]
    public async Task LeavesAnExistingSceneCollectionAlone()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        await harness.StartAsync();
        await using var controller = NewController(harness);

        var status = await controller.ConnectAsync(Ct);

        Assert.False(status.OverlayInstalled);
        Assert.Empty(obs.Inputs);
        Assert.DoesNotContain("CreateInput", obs.RequestTypes);
    }

    // --- Going live ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GoesLiveToTheRelayAndStops()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        await harness.StartAsync();
        await using var controller = NewController(harness);
        await controller.ConnectAsync(Ct);
        obs.ClearRequests();

        await controller.StartStreamingAsync(Ct);

        // The relay's key can change while the engine runs, so it's handed over right before every start.
        Assert.Equal(["SetStreamServiceSettings", "StartStream"], obs.RequestTypes.Take(2));
        AssertPointsAtRelay(obs.Payload("SetStreamServiceSettings"));
        Assert.True(obs.Streaming);
        Assert.True(controller.Status.Streaming);

        await controller.StopStreamingAsync(Ct);

        Assert.False(obs.Streaming);
        Assert.False(controller.Status.Streaming);
    }

    [Fact]
    public async Task StartsAStoppedRelayAgainBeforeGoingLive()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        await harness.StartAsync();
        var relay = new CountingRelay { Status = RelayStatus.Initial, StatusAfterStart = Waiting };
        await using var controller = NewController(harness, relay: relay);
        await controller.ConnectAsync(Ct);

        await controller.StartStreamingAsync(Ct);

        Assert.Equal(1, relay.StartCalls);
        Assert.True(obs.Streaming);
    }

    [Fact]
    public async Task LeavesAWaitingRelayAloneWhenGoingLive()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        await harness.StartAsync();
        var relay = new CountingRelay { Status = Waiting };
        await using var controller = NewController(harness, relay: relay);
        await controller.ConnectAsync(Ct);

        await controller.StartStreamingAsync(Ct);

        Assert.Equal(0, relay.StartCalls);
        Assert.True(obs.Streaming);
    }

    [Fact]
    public async Task SaysWhyTheRelayIsBrokenInsteadOfGoingLive()
    {
        const string Problem = "Port 19450 is already used by another program. Close it, or choose port 1936 in Settings.";
        var broken = new RelayStatus(RelayPhase.Error, null, null, [], Problem, []);
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        await harness.StartAsync();
        var relay = new CountingRelay { Status = broken, StatusAfterStart = broken };
        await using var controller = NewController(harness, relay: relay);
        await controller.ConnectAsync(Ct);
        obs.ClearRequests();

        var ex = await Assert.ThrowsAsync<ObsException>(() => controller.StartStreamingAsync(Ct));

        Assert.Equal(Problem, ex.Message);
        Assert.Equal(1, relay.StartCalls);
        Assert.DoesNotContain("StartStream", obs.RequestTypes);
        Assert.False(obs.Streaming);
    }

    [Fact]
    public async Task SaysPlainlyWhenTheEngineCannotGoLive()
    {
        const string Problem = "Stream Studio's relay isn't running.";
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        harness.Launcher.DefaultPlan = new FakeEnginePlan { StartStreamFailure = Problem };
        await harness.StartAsync();
        await using var controller = NewController(harness);
        await controller.ConnectAsync(Ct);

        var ex = await Assert.ThrowsAsync<ObsException>(() => controller.StartStreamingAsync(Ct));

        Assert.Equal($"The video engine couldn't start streaming: {Problem}", ex.Message);
        Assert.False(obs.Streaming);
        Assert.False(controller.Status.Streaming);
    }

    [Fact]
    public async Task GoesLiveAgainThroughTheRestartedEngine()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness(EngineTestHarness.DefaultOptions with { RestartDelays = [TimeSpan.FromMilliseconds(300)] });
        harness.Launcher.Obs = obs;
        await harness.StartAsync();
        await using var controller = NewController(harness);
        var statuses = new List<ObsStatus>();
        controller.StatusChanged += (_, _) => { lock (statuses) statuses.Add(controller.Status); };
        await controller.ConnectAsync(Ct);
        await controller.StartStreamingAsync(Ct);

        harness.Launcher.Latest!.Crash();
        obs.Streaming = false; // a new engine process starts off the air
        await EngineTestHarness.EventuallyAsync(() => !controller.IsConnected, "the controller to notice the crash");
        var status = await controller.ConnectAsync(Ct);
        await harness.WaitUntilAsync(() => harness.Notices.Count > 0, "the notice about the restart");

        lock (statuses)
        {
            // Disconnected, or Connecting if she pressed Connect: either way it says what happened.
            Assert.Contains(statuses, s => s is { State: not ObsConnectionState.Connected, Error: Crashed, BuiltInEngine: true });
        }

        Assert.Equal(ObsConnectionState.Connected, status.State);
        Assert.True(status.Streaming);
        Assert.True(obs.Streaming);
        Assert.Equal(2, harness.Launcher.Started.Count);
        var engine2 = harness.Launcher.Latest!;
        Assert.Equal("StartStream", engine2.HandledTypes[0]);
        Assert.Single(engine2.HandledTypes, t => t == "StartStream");
        Assert.Equal(LiveAgain, Assert.Single(harness.Notices).Message);
    }

    // --- While the engine isn't running ------------------------------------------------------------------------------

    [Fact]
    public async Task SaysTheEngineIsStartingBeforeItConnects()
    {
        await using var harness = new EngineTestHarness();
        await using var controller = NewController(harness);

        Assert.Equal(ObsStatus.Disconnected with { Error = Starting, BuiltInEngine = true }, controller.Status);
        Assert.False(controller.IsConnected);
        Assert.Null(controller.ConnectedThroughBuiltInEngine);
        var ex = await Assert.ThrowsAsync<ObsException>(() => controller.StartStreamingAsync(Ct));
        Assert.Equal("The video engine isn't running yet.", ex.Message);
    }

    [Theory]
    [InlineData(VideoEngineKind.OwnObs)]
    [InlineData(null)]
    public async Task WithHerOwnObsTheStatusIsAboutObs(VideoEngineKind? kind)
    {
        await using var harness = new EngineTestHarness();
        harness.Settings.Current.VideoEngine = kind;
        await using var controller = NewController(harness);

        Assert.Equal(ObsStatus.Disconnected, controller.Status);
        Assert.False(controller.UsesBuiltInEngine);
        var ex = await Assert.ThrowsAsync<ObsException>(() => controller.StartStreamingAsync(Ct));
        Assert.Equal("Stream Studio isn't connected to OBS.", ex.Message);
    }

    [Fact]
    public async Task SwitchingEnginesWhileDisconnectedStartsTheStatusAfresh()
    {
        await using var harness = new EngineTestHarness();
        harness.Settings.Current.VideoEngine = VideoEngineKind.OwnObs;
        await using var controller = NewController(harness);

        harness.Settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);

        Assert.Equal(ObsStatus.Disconnected with { Error = Starting, BuiltInEngine = true }, controller.Status);

        harness.Settings.Update(s => s.VideoEngine = VideoEngineKind.OwnObs);

        Assert.Equal(ObsStatus.Disconnected, controller.Status);
    }

    [Fact]
    public async Task SaysWhenTheEngineIsNotDownloadedOrStillDownloading()
    {
        await using var harness = new EngineTestHarness();
        harness.Tools.EngineRuntimeDirectory = null;
        harness.Tools.Status = harness.Tools.Status with { EngineState = ToolsState.NotInstalled, EngineVersion = null };
        await harness.StartAsync();
        await using var controller = NewController(harness);

        var status = await controller.ConnectAsync(Ct);

        Assert.Equal(ObsStatus.Disconnected with { Error = NotDownloaded, BuiltInEngine = true }, status);
        Assert.Equal(ObsConnectFailureKind.EngineUnavailable, controller.LastConnectFailure);

        harness.Tools.Status = harness.Tools.Status with { EngineState = ToolsState.Installing };
        harness.Tools.RaiseChanged();
        await EngineTestHarness.EventuallyAsync(() => controller.Status.Error == Downloading, "the status to say the engine is downloading");

        Assert.Equal(ObsStatus.Disconnected with { Error = Downloading, BuiltInEngine = true }, controller.Status);
        Assert.Empty(harness.Launcher.Started);
    }

    [Fact]
    public async Task ShowsWhyTheEngineCannotStartAndConnectsOnceItIsFixed()
    {
        var broken = EngineExitCodes.Describe(EngineExitCodes.LibobsLoadFailed);
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        harness.Launcher.Enqueue(new FakeEnginePlan { ExitBeforeConnect = EngineExitCodes.LibobsLoadFailed });
        await using var controller = NewController(harness);
        await harness.StartAsync();

        // Without being asked to connect, the status already says what's wrong.
        await EngineTestHarness.EventuallyAsync(() => controller.Status.State == ObsConnectionState.Failed, "the status to show the engine's failure");
        Assert.Equal(ObsStatus.Disconnected with { State = ObsConnectionState.Failed, Error = broken, BuiltInEngine = true }, controller.Status);

        var status = await controller.ConnectAsync(Ct);

        Assert.Equal(ObsConnectionState.Failed, status.State);
        Assert.Equal(broken, status.Error);
        Assert.Equal(ObsConnectFailureKind.EngineUnavailable, controller.LastConnectFailure);
        Assert.Single(harness.Launcher.Started);

        harness.Supervisor.Retry();
        await harness.WaitForRunningEngineAsync(2);
        await EngineTestHarness.EventuallyAsync(() => controller.Status is { State: ObsConnectionState.Disconnected, Error: Starting }, "the status to say the engine is starting");
        status = await controller.ConnectAsync(Ct);

        Assert.Equal(ObsConnectionState.Connected, status.State);
        Assert.Null(controller.LastConnectFailure);
    }

    // --- Connecting by itself ----------------------------------------------------------------------------------------

    [Fact]
    public async Task AutoConnectFollowsTheEngineThroughCrashesAndSwitches()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion);
        await using var harness = new EngineTestHarness(EngineTestHarness.DefaultOptions with { RestartDelays = [TimeSpan.FromMilliseconds(200)] });
        harness.Launcher.Obs = obs;
        harness.Settings.Current.Obs.AutoConnect = false; // her own OBS is never tried here
        // A one-minute retry means every reconnect below comes from the engine saying it's ready, not from polling.
        var options = new ObsWebSocketOptions
        {
            RequestTimeout = TimeSpan.FromSeconds(5),
            AutoConnectRetryDelay = TimeSpan.FromMinutes(1),
            ConnectedRefreshInterval = TimeSpan.FromSeconds(30),
        };
        await using var controller = NewController(harness, options);
        using var service = new ObsAutoConnectService(controller, harness.Settings, new TestSecrets(), options, NullLogger<ObsAutoConnectService>.Instance, harness.Supervisor);
        await harness.StartAsync();
        await service.StartAsync(Ct);
        try
        {
            var engine1 = await harness.WaitForRunningEngineAsync(1);
            await EngineTestHarness.EventuallyAsync(() => ConnectedTo(controller, engine1), "the controller to connect to the engine by itself");
            Assert.True(controller.ConnectedThroughBuiltInEngine);

            engine1.Crash();
            var engine2 = await harness.WaitForRunningEngineAsync(2);
            await EngineTestHarness.EventuallyAsync(() => ConnectedTo(controller, engine2), "the controller to reconnect to the restarted engine");

            // She switches to her own OBS: the engine closes and the controller lets go of it.
            harness.Settings.Update(s => s.VideoEngine = VideoEngineKind.OwnObs);
            await harness.WaitForStateAsync(BuiltInEngineState.Off);
            await EngineTestHarness.EventuallyAsync(
                () => controller.ConnectedThroughBuiltInEngine is null && controller.Status == ObsStatus.Disconnected,
                "the controller to let go of the engine");
            Assert.False(controller.IsConnected);
            Assert.True(engine2.ShutdownRequested);

            // And back again.
            harness.Settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
            var engine3 = await harness.WaitForRunningEngineAsync(3);
            await EngineTestHarness.EventuallyAsync(() => ConnectedTo(controller, engine3), "the controller to connect to the engine again");
            Assert.True(controller.ConnectedThroughBuiltInEngine);
            Assert.Equal(0, obs.ConnectionCount);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    // --- Helpers -----------------------------------------------------------------------------------------------------

    private static ObsController NewController(EngineTestHarness harness, ObsWebSocketOptions? options = null, IRelayEngine? relay = null) =>
        new(
            harness.Settings,
            new TestSecrets(),
            relay ?? harness.Relay,
            new TestOverlay(),
            NullLogger<ObsController>.Instance,
            options ?? new ObsWebSocketOptions { RequestTimeout = TimeSpan.FromSeconds(5) },
            harness.Supervisor);

    private static readonly RelayStatus Waiting = RelayStatus.Initial with { Phase = RelayPhase.WaitingForObs };

    /// <summary>A relay that counts how often it was asked to start, and what it says afterwards.</summary>
    private sealed class CountingRelay : IRelayEngine
    {
        public RelayStatus Status { get; set; } = RelayStatus.Initial;
        public RelayStatus? StatusAfterStart { get; init; }
        public int StartCalls { get; private set; }
        public DateTimeOffset? LiveSince => Status.LiveSince;
        public event EventHandler? StatusChanged { add { } remove { } }
        public event EventHandler? Changed { add { } remove { } }
        public string ObsServerUrl => new TestRelay().ObsServerUrl;
        public string ObsStreamKey => TestRelay.StreamKey;

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            StartCalls++;
            if (StatusAfterStart is { } after) Status = after;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, string.Empty);
        public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));
    }

    /// <summary>Connected, and the refresh after connecting went to this engine (not one that has since stopped).</summary>
    private static bool ConnectedTo(ObsController controller, FakeEngineProcess engine) =>
        controller.Status.State == ObsConnectionState.Connected && engine.HandledTypes.Contains("GetVersion");

    private static void AssertPointsAtRelay(System.Text.Json.JsonElement request)
    {
        Assert.Equal("rtmp_custom", request.GetProperty("streamServiceType").GetString());
        var settings = request.GetProperty("streamServiceSettings");
        Assert.Equal(new TestRelay().ObsServerUrl, settings.GetProperty("server").GetString());
        Assert.Equal(TestRelay.StreamKey, settings.GetProperty("key").GetString());
        Assert.False(settings.GetProperty("use_auth").GetBoolean());
    }
}
