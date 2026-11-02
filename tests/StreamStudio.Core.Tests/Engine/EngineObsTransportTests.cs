using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Tests.Engine;

public sealed class EngineObsTransportTests
{
    private const string Skipped = "The video engine skipped this request.";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RequestsGoThroughTheEngine()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: "32.2.2");
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        var connection = await harness.StartRunningAsync();
        await using var transport = new EngineObsTransport(connection, RequestTimeout);

        var version = await transport.RequestAsync("GetVersion", cancellationToken: Ct);
        await transport.RequestAsync("SetCurrentProgramScene", new JsonObject { ["sceneName"] = "Scene" }, Ct);

        Assert.Equal("32.2.2", version.GetProperty("obsVersion").GetString());
        Assert.Equal("Scene", obs.Payload("SetCurrentProgramScene").GetProperty("sceneName").GetString());
        Assert.Equal(["GetVersion", "SetCurrentProgramScene"], harness.Launcher.Latest!.HandledTypes);
        Assert.True(transport.IsBuiltInEngine);
        Assert.False(transport.IsClosed);
        Assert.Same(connection, transport.Connection);
        Assert.Equal(EngineEventSubscription.None, transport.EventSubscriptions);
    }

    [Fact]
    public async Task EngineErrorsBecomeObsRequestErrors()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: "32.2.2");
        obs.FailRequestType = "GetSceneList";
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        var connection = await harness.StartRunningAsync();
        await using var transport = new EngineObsTransport(connection, RequestTimeout);

        var ex = await Assert.ThrowsAsync<ObsRequestException>(() => transport.RequestAsync("GetSceneList", cancellationToken: Ct));

        Assert.Equal("GetSceneList", ex.RequestType);
        Assert.Equal(500, ex.Code);
        Assert.Equal("fake failure", ex.Comment);
    }

    [Fact]
    public async Task BatchesStopAtTheFirstFailureWhenAsked()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: "32.2.2");
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        var connection = await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        await using var transport = new EngineObsTransport(connection, RequestTimeout);

        var results = await transport.RequestBatchAsync(
            [new ObsBatchRequest("GetVersion"), new ObsBatchRequest("NoSuchRequest"), new ObsBatchRequest("GetSceneList")],
            haltOnFailure: true,
            Ct);

        Assert.Equal(["GetVersion", "NoSuchRequest", "GetSceneList"], results.Select(r => r.RequestType));
        Assert.True(results[0].Success);
        Assert.Equal("32.2.2", results[0].ResponseData.GetProperty("obsVersion").GetString());
        Assert.False(results[1].Success);
        Assert.Equal(ObsRequestException.UnknownRequestType, results[1].Code);
        Assert.Equal("unknown request", results[1].Comment);
        Assert.False(results[2].Success);
        Assert.Equal(0, results[2].Code);
        Assert.Equal(Skipped, results[2].Comment);
        Assert.Equal(["GetVersion", "NoSuchRequest"], engine.HandledTypes);
        Assert.Single(engine.RequestTypes, t => t == "RequestBatch");
    }

    [Fact]
    public async Task BatchesCarryOnAfterAFailureByDefault()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: "32.2.2");
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        var connection = await harness.StartRunningAsync();
        await using var transport = new EngineObsTransport(connection, RequestTimeout);

        var results = await transport.RequestBatchAsync(
            [new ObsBatchRequest("GetVersion"), new ObsBatchRequest("NoSuchRequest"), new ObsBatchRequest("GetSceneList")],
            cancellationToken: Ct);

        Assert.Equal([true, false, true], results.Select(r => r.Success));
        Assert.Equal("Scene", results[2].ResponseData.GetProperty("currentProgramSceneName").GetString());
    }

    [Fact]
    public async Task AnEmptyBatchSendsNothing()
    {
        await using var harness = new EngineTestHarness();
        var connection = await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        await using var transport = new EngineObsTransport(connection, RequestTimeout);

        var results = await transport.RequestBatchAsync([], cancellationToken: Ct);
        await transport.RequestAsync("GetStreamStatus", cancellationToken: Ct);

        Assert.Empty(results);
        Assert.DoesNotContain("RequestBatch", engine.RequestTypes);
    }

    [Fact]
    public async Task OnlyPassesOnTheEventsItAskedFor()
    {
        await using var obs = await FakeObsServer.StartAsync(obsVersion: "32.2.2");
        await using var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        var connection = await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        await using var transport = new EngineObsTransport(connection, RequestTimeout);
        var received = new List<ObsEvent>();
        transport.EventReceived += (_, e) => { lock (received) received.Add(e); };

        // Nothing was asked for yet. A request after the event is a barrier: the pipe keeps its order.
        Assert.True(engine.SendEvent("CurrentProgramSceneChanged", new JsonObject { ["sceneName"] = "Before" }));
        await transport.RequestAsync("GetVersion", cancellationToken: Ct);
        lock (received) Assert.Empty(received);

        await transport.ReidentifyAsync(EngineEventSubscription.Scenes, Ct);

        Assert.Equal(EngineEventSubscription.Scenes, transport.EventSubscriptions);
        Assert.Equal([EngineEventSubscription.Scenes | EngineEventSubscription.Outputs], engine.SubscriptionChanges);

        // Stream changes still come from the engine (the supervisor needs them) but weren't asked for here; notices are the supervisor's.
        Assert.True(engine.SendEvent("StreamStateChanged", new JsonObject { ["outputActive"] = false, ["outputState"] = "OBS_WEBSOCKET_OUTPUT_STOPPED" }));
        Assert.True(engine.SendEvent(EngineProtocol.NoticeEvent, new JsonObject { ["level"] = "info", ["message"] = "Hello." }));
        Assert.True(engine.SendEvent("CurrentProgramSceneChanged", new JsonObject { ["sceneName"] = "After" }));
        await transport.RequestAsync("GetVersion", cancellationToken: Ct);

        ObsEvent only;
        lock (received) only = Assert.Single(received);
        Assert.Equal("CurrentProgramSceneChanged", only.EventType);
        Assert.Equal("After", only.EventData.GetProperty("sceneName").GetString());
    }

    [Fact]
    public async Task ACrashEndsTheConnectionOnce()
    {
        await using var harness = new EngineTestHarness(EngineTestHarness.DefaultOptions with { RestartDelays = [TimeSpan.FromMinutes(5)] });
        var connection = await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        await using var transport = new EngineObsTransport(connection, RequestTimeout);
        var disconnects = 0;
        transport.Disconnected += (_, _) =>
        {
            Assert.True(transport.IsClosed);
            Interlocked.Increment(ref disconnects);
        };

        engine.Crash();

        await EngineTestHarness.EventuallyAsync(() => Volatile.Read(ref disconnects) == 1, "Disconnected to be raised");
        Assert.True(transport.IsClosed);
        await Assert.ThrowsAnyAsync<IOException>(() => transport.RequestAsync("GetVersion", cancellationToken: Ct));
        await Task.Delay(100, Ct);
        Assert.Equal(1, Volatile.Read(ref disconnects));
    }

    [Fact]
    public async Task AfterDisposingNothingMoreArrives()
    {
        await using var harness = new EngineTestHarness(EngineTestHarness.DefaultOptions with { RestartDelays = [TimeSpan.FromMinutes(5)] });
        var connection = await harness.StartRunningAsync();
        var engine = harness.Launcher.Latest!;
        var disposed = new EngineObsTransport(connection, RequestTimeout);
        await disposed.ReidentifyAsync(EngineEventSubscription.Scenes, Ct);
        var events = 0;
        var disconnects = 0;
        disposed.EventReceived += (_, _) => Interlocked.Increment(ref events);
        disposed.Disconnected += (_, _) => Interlocked.Increment(ref disconnects);

        // A second listener on the same engine shows when the event and the crash have arrived.
        await using var other = new EngineObsTransport(connection, RequestTimeout);
        await other.ReidentifyAsync(EngineEventSubscription.Scenes, Ct);
        var otherEvents = 0;
        var otherDisconnects = 0;
        other.EventReceived += (_, _) => Interlocked.Increment(ref otherEvents);
        other.Disconnected += (_, _) => Interlocked.Increment(ref otherDisconnects);

        await disposed.DisposeAsync();
        engine.SendEvent("CurrentProgramSceneChanged", new JsonObject { ["sceneName"] = "After" });
        await EngineTestHarness.EventuallyAsync(() => Volatile.Read(ref otherEvents) == 1, "the other listener to get the event");
        engine.Crash();
        await EngineTestHarness.EventuallyAsync(() => Volatile.Read(ref otherDisconnects) == 1, "the other listener to see the crash");
        await Task.Delay(100, Ct);

        Assert.Equal(0, Volatile.Read(ref events));
        Assert.Equal(0, Volatile.Read(ref disconnects));
    }
}
