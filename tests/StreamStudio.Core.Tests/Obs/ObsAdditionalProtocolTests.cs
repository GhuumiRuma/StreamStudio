#pragma warning disable CS0067
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tests.Storage;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsAdditionalProtocolTests
{
    [Fact]
    public async Task NoAuthServerConnectsWithoutPassword()
    {
        await using var server = await FlexibleObsServer.StartAsync();
        var controller = CreateController(server.Port);
        var status = await controller.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ObsConnectionState.Connected, status.State);
        Assert.Null(status.Error);
    }

    [Fact]
    public async Task ConcurrentRequestsAreCorrelatedWhenResponsesArriveInReverseOrder()
    {
        await using var server = await FlexibleObsServer.StartAsync(s => s.ReverseFirstTwoResponses = true);
        await using var client = new ObsWebSocketClient(NullLogger.Instance, new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, RequestTimeout = TimeSpan.FromSeconds(1) });
        await client.ConnectAsync("127.0.0.1", server.Port, null, TestContext.Current.CancellationToken);
        var first = client.RequestAsync("GetVersion", cancellationToken: TestContext.Current.CancellationToken);
        var second = client.RequestAsync("GetStreamStatus", cancellationToken: TestContext.Current.CancellationToken);
        var results = await Task.WhenAll(first, second);
        Assert.Equal("GetVersion", results[0].GetProperty("marker").GetString());
        Assert.Equal("GetStreamStatus", results[1].GetProperty("marker").GetString());
    }

    [Fact]
    public async Task RequestTimeoutIsFastAndDoesNotHang()
    {
        await using var server = await FlexibleObsServer.StartAsync(s => s.NeverRespond = true);
        await using var client = new ObsWebSocketClient(NullLogger.Instance, new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, RequestTimeout = TimeSpan.FromMilliseconds(50) });
        await client.ConnectAsync("127.0.0.1", server.Port, null, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<TimeoutException>(() => client.RequestAsync("GetVersion", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task StreamStateChangedEventUpdatesStreamingStatus()
    {
        await using var server = await FlexibleObsServer.StartAsync();
        var controller = CreateController(server.Port);
        await controller.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.False(controller.Status.Streaming);

        // Each event is sent only after the previous state was seen, so a slow machine can't miss the short "streaming" state.
        await server.SendStreamStateAsync(true);
        await EventuallyAsync(() => controller.Status.Streaming);
        await server.SendStreamStateAsync(false);
        await EventuallyAsync(() => !controller.Status.Streaming);
    }

    [Fact]
    public async Task StreamStateEventDuringRefreshIsNotOverwrittenByOlderStreamStatus()
    {
        await using var server = await FlexibleObsServer.StartAsync();
        var controller = CreateController(server.Port);
        await controller.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.False(controller.Status.Streaming);

        // OBS answers GetStreamStatus with "not streaming", then starts streaming while the refresh is still reading other settings
        // (what happens after StartStream: the output becomes active a moment later).
        server.StreamEventBeforeAnswer = ("GetStreamServiceSettings", true);
        await controller.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.True(controller.Status.Streaming);
    }

    [Fact]
    public async Task DropRightAfterIdentifyEndsDisconnectedNotConnectedOrFailed()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await using var server = await FlexibleObsServer.StartAsync(s => s.CloseFirstConnectionAfterIdentify = true);
            var controller = CreateController(server.Port, options: new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, RequestTimeout = TimeSpan.FromMilliseconds(500) });
            await controller.ConnectAsync(TestContext.Current.CancellationToken);
            await EventuallyAsync(() => controller.Status.State == ObsConnectionState.Disconnected);
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.Equal(ObsConnectionState.Disconnected, controller.Status.State);
            await controller.DisposeAsync();
        }
    }

    [Fact]
    public async Task ConnectionDropBecomesDisconnectedAndAutoConnectReconnects()
    {
        await using var server = await FlexibleObsServer.StartAsync(s => s.CloseFirstConnectionAfterRequests = 6);
        var options = new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout, AutoConnectRetryDelay = TimeSpan.FromMilliseconds(20), ConnectedRefreshInterval = TimeSpan.FromSeconds(10) };
        var settings = ObsOnThisPc(server.Port);
        var secrets = new FakeSecrets();
        var controller = CreateController(server.Port, secrets, options, settings);
        await controller.ConnectAsync(TestContext.Current.CancellationToken);
        await EventuallyAsync(() => controller.Status.State == ObsConnectionState.Disconnected);
        using var service = new ObsAutoConnectService(controller, settings, secrets, options, NullLogger<ObsAutoConnectService>.Instance);
        await service.StartAsync(TestContext.Current.CancellationToken);
        await EventuallyAsync(() => controller.Status.State == ObsConnectionState.Connected);
        await service.StopAsync(TestContext.Current.CancellationToken);
        Assert.True(server.ConnectionCount >= 2);
    }

    [Fact]
    public async Task SetupFailingStreamStepFailsAndSkipsLaterSteps()
    {
        await using var server = await FlexibleObsServer.StartAsync(s => s.FailRequestType = "SetStreamServiceSettings");
        var controller = CreateController(server.Port);
        await controller.ConnectAsync(TestContext.Current.CancellationToken);
        var result = await controller.SetUpAsync(new ObsSetupOptions(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        var stream = Assert.Single(result.Steps, s => s.Id == "stream");
        Assert.Equal(ObsSetupStepState.Failed, stream.State);
        Assert.Equal("OBS couldn't finish this step. Check OBS and try again.", stream.Detail);
        Assert.All(result.Steps.SkipWhile(s => s.Id != "stream").Skip(1), s => Assert.Equal(ObsSetupStepState.Skipped, s.State));
    }

    [Theory]
    [InlineData(null, "6000")]
    [InlineData("9000", "6000")]
    public async Task SetupSendsExactRequestSequenceAndPayloads(string? currentBitrate, string expectedBitrate)
    {
        await using var server = await FlexibleObsServer.StartAsync(s => s.VideoBitrate = currentBitrate);
        var controller = CreateController(server.Port);
        await controller.ConnectAsync(TestContext.Current.CancellationToken);
        server.ClearRequests();
        var result = await controller.SetUpAsync(new ObsSetupOptions(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        Assert.Equal([
            "GetVersion", "GetStreamStatus", "GetStreamServiceSettings", "GetVideoSettings", "GetProfileParameter", "GetInputList",
            "GetStreamServiceSettings", "SetStreamServiceSettings", "GetVideoSettings", "GetSceneList", "GetInputList", "CreateInput", "GetSceneItemId", "GetSceneItemList", "SetSceneItemIndex", "SetSceneItemLocked",
            "SetInputAudioMonitorType", "GetProfileParameter", "GetProfileParameter", "SetProfileParameter", "SetProfileParameter",
            "GetVersion", "GetStreamStatus", "GetStreamServiceSettings", "GetVideoSettings", "GetProfileParameter", "GetInputList", "GetInputSettings"], server.RequestTypes);
        var stream = server.Payload("SetStreamServiceSettings").GetProperty("streamServiceSettings");
        Assert.Equal("rtmp://127.0.0.1:1935", stream.GetProperty("server").GetString());
        Assert.Equal(FakeRelay.StreamKey, stream.GetProperty("key").GetString());
        var create = server.Payload("CreateInput");
        Assert.Equal("browser_source", create.GetProperty("inputKind").GetString());
        var inputSettings = create.GetProperty("inputSettings");
        Assert.Equal("http://127.0.0.1:17645/overlay?token=fake", inputSettings.GetProperty("url").GetString());
        Assert.Equal(1920, inputSettings.GetProperty("width").GetInt32());
        Assert.Equal(1080, inputSettings.GetProperty("height").GetInt32());
        Assert.True(server.Payload("SetSceneItemLocked").GetProperty("sceneItemLocked").GetBoolean());
        Assert.Equal(0, server.Payload("SetSceneItemIndex").GetProperty("sceneItemIndex").GetInt32());
        Assert.Equal("OBS_MONITORING_TYPE_MONITOR_AND_OUTPUT", server.Payload("SetInputAudioMonitorType").GetProperty("monitorType").GetString());
        var bitrates = server.Payloads("SetProfileParameter").ToArray();
        Assert.Contains(bitrates, p => p.GetProperty("parameterName").GetString() == "VBitrate" && p.GetProperty("parameterValue").GetString() == expectedBitrate);
        Assert.Contains(bitrates, p => p.GetProperty("parameterName").GetString() == "ABitrate" && p.GetProperty("parameterValue").GetString() == "160");
    }

    [Fact]
    public async Task LogsDoNotContainSecretsDuringConnectSetupAndRestore()
    {
        const string password = "obs-password-super-secret";
        await using var server = await FlexibleObsServer.StartAsync(s => s.AuthPassword = password);
        var logger = new CaptureLogger<ObsController>();
        var secrets = new FakeSecrets();
        secrets.Set(SecretNames.ObsPassword, password);
        secrets.Set(SecretNames.ObsBackup, "{ \"streamServiceType\": \"rtmp_custom\", \"streamServiceSettings\": { \"server\": \"rtmp://old.example/app\", \"key\": \"old-publish-secret\" } }");
        var controller = CreateController(server.Port, secrets, logger: logger);
        await controller.ConnectAsync(TestContext.Current.CancellationToken);
        await controller.SetUpAsync(new ObsSetupOptions(), cancellationToken: TestContext.Current.CancellationToken);
        await controller.RestoreBackupAsync(TestContext.Current.CancellationToken);
        var logs = string.Join('\n', logger.Messages);
        Assert.DoesNotContain(password, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeRelay.StreamKey, logs, StringComparison.Ordinal);
        Assert.DoesNotContain("old-publish-secret", logs, StringComparison.Ordinal);
    }

    private static ObsController CreateController(int port, FakeSecrets? secrets = null, ObsWebSocketOptions? options = null, InMemorySettings? settings = null, ILogger<ObsController>? logger = null) =>
        new(settings ?? ObsOnThisPc(port), secrets ?? new FakeSecrets(), new FakeRelay(), new FakeOverlay(), logger ?? NullLogger<ObsController>.Instance, options ?? new ObsWebSocketOptions { ConnectTimeout = ObsTestFactory.ConnectTimeout });

    private static InMemorySettings ObsOnThisPc(int port) => new(new AppSettings { Obs = new ObsSettings { Host = "127.0.0.1", Port = port } });

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(3);
        while (DateTimeOffset.UtcNow < until)
        {
            if (condition()) return;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        Assert.True(condition());
    }

    private sealed class FlexibleObsServer : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly Lock _gate = new();
        private readonly SemaphoreSlim _send = new(1, 1);
        private WebSocket? _socket;
        private (string RequestType, bool Active)? _streamEventBeforeAnswer;
        private int _sceneItemId;
        private FlexibleObsServer(WebApplication app) => _app = app;
        public int Port { get; private set; }
        public string? AuthPassword { get; set; }
        public bool ReverseFirstTwoResponses { get; set; }
        public bool NeverRespond { get; set; }
        /// <summary>One-shot: the next time this request arrives, send StreamStateChanged(active) just before answering it.</summary>
        public (string RequestType, bool Active)? StreamEventBeforeAnswer { get { lock (_gate) return _streamEventBeforeAnswer; } set { lock (_gate) _streamEventBeforeAnswer = value; } }
        public bool CloseFirstConnectionAfterIdentify { get; set; }
        public int? CloseFirstConnectionAfterRequests { get; set; }
        public string? FailRequestType { get; set; }
        public string? VideoBitrate { get; set; } = "8000";
        public int ConnectionCount { get; private set; }
        public List<(string Type, JsonElement Payload)> Requests { get; } = [];
        public IReadOnlyList<string> RequestTypes { get { lock (_gate) return Requests.Select(r => r.Type).ToArray(); } }
        public JsonElement Payload(string type) { lock (_gate) return Requests.First(r => r.Type == type).Payload; }
        public IEnumerable<JsonElement> Payloads(string type) { lock (_gate) return Requests.Where(r => r.Type == type).Select(r => r.Payload).ToArray(); }
        public void ClearRequests() { lock (_gate) Requests.Clear(); }

        public static async Task<FlexibleObsServer> StartAsync(Action<FlexibleObsServer>? configure = null)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.UseWebSockets();
            var server = new FlexibleObsServer(app);
            configure?.Invoke(server);
            app.Map("/", server.HandleAsync);
            await app.StartAsync(TestContext.Current.CancellationToken);
            server.Port = new Uri(app.Urls.Single()).Port;
            return server;
        }

        private async Task HandleAsync(HttpContext context)
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            lock (_gate) _socket = socket;
            ConnectionCount++;
            var helloD = new JsonObject { ["obsWebSocketVersion"] = "5.1.0", ["rpcVersion"] = 1 };
            if (AuthPassword is not null) helloD["authentication"] = new JsonObject { ["challenge"] = "challenge", ["salt"] = "salt" };
            await SendAsync(socket, new JsonObject { ["op"] = 0, ["d"] = helloD });
            using var identify = await ReceiveAsync(socket);
            if (AuthPassword is not null)
            {
                var got = identify.RootElement.GetProperty("d").GetProperty("authentication").GetString();
                if (got != ObsWebSocketClient.ComputeAuthentication(AuthPassword, "salt", "challenge")) { await socket.CloseAsync((WebSocketCloseStatus)4009, "bad", CancellationToken.None); return; }
            }
            await SendAsync(socket, new JsonObject { ["op"] = 2, ["d"] = new JsonObject { ["negotiatedRpcVersion"] = 1 } });
            if (CloseFirstConnectionAfterIdentify && ConnectionCount == 1) { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "drop", CancellationToken.None); return; }
            var held = new List<(string Type, string Id)>();
            while (socket.State == WebSocketState.Open)
            {
                using var doc = await ReceiveAsync(socket);
                var d = doc.RootElement.GetProperty("d");
                var type = d.GetProperty("requestType").GetString()!;
                var id = d.GetProperty("requestId").GetString()!;
                var payload = d.GetProperty("requestData").Clone();
                lock (_gate) Requests.Add((type, payload));
                if (NeverRespond) continue;
                if (TakeStreamEventBeforeAnswer(type) is bool active) await SendStreamStateAsync(socket, active);
                if (ReverseFirstTwoResponses && held.Count < 2)
                {
                    held.Add((type, id));
                    if (held.Count == 2)
                    {
                        await RespondAsync(socket, held[1].Type, held[1].Id);
                        await RespondAsync(socket, held[0].Type, held[0].Id);
                    }
                    continue;
                }
                await RespondAsync(socket, type, id, payload);
                if (ConnectionCount == 1 && CloseFirstConnectionAfterRequests is int closeAfter && RequestTypes.Count >= closeAfter)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "drop", CancellationToken.None);
                    return;
                }
            }
        }

        private async Task RespondAsync(WebSocket socket, string type, string id, JsonElement payload = default)
        {
            if (type == FailRequestType)
            {
                await SendAsync(socket, new JsonObject { ["op"] = 7, ["d"] = new JsonObject { ["requestType"] = type, ["requestId"] = id, ["requestStatus"] = new JsonObject { ["result"] = false, ["code"] = 500, ["comment"] = "fake failure" } } });
                return;
            }
            await SendAsync(socket, new JsonObject { ["op"] = 7, ["d"] = new JsonObject { ["requestType"] = type, ["requestId"] = id, ["requestStatus"] = new JsonObject { ["result"] = true, ["code"] = 100 }, ["responseData"] = Response(type, payload) } });
        }

        private JsonNode Response(string type, JsonElement payload = default) => type switch
        {
            "GetVersion" => new JsonObject { ["obsVersion"] = "29.1.3", ["obsWebSocketVersion"] = "5.1.0", ["marker"] = type },
            "GetStreamStatus" => new JsonObject { ["outputActive"] = false, ["marker"] = type },
            "GetStreamServiceSettings" => new JsonObject { ["streamServiceType"] = "rtmp_custom", ["streamServiceSettings"] = new JsonObject { ["server"] = "rtmp://localhost:1935/", ["key"] = FakeRelay.StreamKey } },
            "GetVideoSettings" => new JsonObject { ["baseWidth"] = 1920, ["baseHeight"] = 1080 },
            "GetProfileParameter" => new JsonObject { ["parameterValue"] = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("parameterCategory", out var category) && category.GetString() == "Output" ? "Simple" : VideoBitrate ?? "" },
            "GetInputList" => new JsonObject { ["inputs"] = _sceneItemId == 0 ? [] : new JsonArray(new JsonObject { ["inputName"] = "Stream Studio Overlay", ["inputKind"] = "browser_source" }) },
            "GetInputSettings" => new JsonObject { ["inputSettings"] = new JsonObject { ["url"] = "http://127.0.0.1:17645/overlay?token=fake" } },
            "GetSceneList" => new JsonObject { ["currentProgramSceneName"] = "Scene", ["scenes"] = new JsonArray(new JsonObject { ["sceneName"] = "Scene" }) },
            "CreateInput" => CreateInputResponse(),
            "GetSceneItemId" => _sceneItemId == 0 ? new JsonObject() : new JsonObject { ["sceneItemId"] = _sceneItemId },
            "CreateSceneItem" => CreateInputResponse(),
            "GetSceneItemList" => new JsonObject { ["sceneItems"] = new JsonArray(new JsonObject { ["sceneItemId"] = _sceneItemId }) },
            _ => new JsonObject(),
        };

        private JsonNode CreateInputResponse() { _sceneItemId = 42; return new JsonObject { ["sceneItemId"] = _sceneItemId }; }

        public Task SendStreamStateAsync(bool active)
        {
            WebSocket? socket;
            lock (_gate) socket = _socket;
            return SendStreamStateAsync(socket ?? throw new InvalidOperationException("No OBS client is connected."), active);
        }

        private bool? TakeStreamEventBeforeAnswer(string requestType)
        {
            lock (_gate)
            {
                if (_streamEventBeforeAnswer is not { } pending || pending.RequestType != requestType) return null;
                _streamEventBeforeAnswer = null;
                return pending.Active;
            }
        }

        private Task SendStreamStateAsync(WebSocket socket, bool active) => SendAsync(socket, new JsonObject { ["op"] = 5, ["d"] = new JsonObject { ["eventType"] = "StreamStateChanged", ["eventIntent"] = 64, ["eventData"] = new JsonObject { ["outputActive"] = active } } });

        // A WebSocket allows one send at a time; test-driven events can overlap with request answers.
        private async Task SendAsync(WebSocket socket, JsonObject payload)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, StudioJson.Wire);
            await _send.WaitAsync();
            try { await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
            finally { _send.Release(); }
        }
        private static async Task<JsonDocument> ReceiveAsync(WebSocket socket)
        {
            var buffer = new byte[8192]; using var ms = new MemoryStream(); WebSocketReceiveResult result;
            do { result = await socket.ReceiveAsync(buffer, TestContext.Current.CancellationToken); if (result.MessageType == WebSocketMessageType.Close) throw new WebSocketException(); ms.Write(buffer, 0, result.Count); } while (!result.EndOfMessage);
            ms.Position = 0; return await JsonDocument.ParseAsync(ms, cancellationToken: TestContext.Current.CancellationToken);
        }
        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }

    private sealed class FakeSecrets : ISecretStore { private readonly Dictionary<string, string> _values = []; public string? LoadWarning => null; public event EventHandler<string>? Changed; public string? Get(string name) => _values.GetValueOrDefault(name); public bool Has(string name) => _values.ContainsKey(name); public void Set(string name, string? value) { if (string.IsNullOrEmpty(value)) _values.Remove(name); else _values[name] = value; Changed?.Invoke(this, name); } }
    private sealed class FakeRelay : IRelayEngine { public const string StreamKey = "stream-123?expire=1700000000&sign=fakefakefake"; public RelayStatus Status => RelayStatus.Initial; public DateTimeOffset? LiveSince => null; public event EventHandler? StatusChanged; public event EventHandler? Changed; public string ObsServerUrl => "rtmp://127.0.0.1:1935"; public string ObsStreamKey => StreamKey; public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask; public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, ""); public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null)); }
    private sealed class FakeOverlay : IOverlayInfo { public string OverlayUrl => "http://127.0.0.1:17645/overlay?token=fake"; public int Port => 17645; public bool PortChanged => false; public int ObsClientCount => 0; public int BrowserClientCount => 0; public event EventHandler? Changed; public void ResetOverlayLink() { } }
    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception) + "\n" + exception);
    }
}
