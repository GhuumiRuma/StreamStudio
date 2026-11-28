using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

internal sealed class FakeObsServer : IAsyncDisposable
{
    public const string Obs29Version = "29.1.3";
    public const string WebSocket52Version = "5.2.3";
    public const string CurrentObsVersion = "31.1.0";
    public const string CurrentWebSocketVersion = "5.6.2";
    public const string OverlayName = "Stream Studio Overlay";

    private readonly WebApplication _app;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private WebSocket? _socket;
    private string? _authPassword;
    private string _obsVersion;
    private string _webSocketVersion;
    private int _rpcVersion;
    private HashSet<string> _availableRequests;
    private HashSet<string> _supportedImageFormats;
    private bool _advancedOutput;
    private string _serviceType;
    private string _serverUrl;
    private string _streamKey;
    private readonly Queue<(string Type, JsonObject Data, int Intent)> _outbox = new();

    /// <summary>Sends the scene and item events a real engine sends when scenes and items are made or removed (off by default).</summary>
    public bool EmitStructureEvents { get; set; }
    private bool _studioMode;
    private string? _programScene = "Scene";
    private string? _previewScene;
    private string _currentProfileName = "Untitled";
    private string _currentTransitionName = "Fade";
    private int _currentTransitionDuration = 400;
    private int _baseWidth = 1920;
    private int _baseHeight = 1080;
    private int _outputWidth = 1920;
    private int _outputHeight = 1080;
    private int _fpsNumerator = 30;
    private int _fpsDenominator = 1;
    private int _subscriptions = ObsEventSubscriptions.Default;
    private readonly List<int> _identifies = [];
    private BatchHold? _batchHold;

    /// <summary>Profile values she has set (basic.ini). Output/Mode lives in <see cref="_advancedOutput"/>.</summary>
    private readonly Dictionary<(string Category, string Name), string> _profileValues = new() { [("SimpleOutput", "VBitrate")] = "8000" };

    /// <summary>OBS's built-in defaults, reported as defaultParameterValue (OBS 29 picks NVENC by default when the PC has it).</summary>
    private static readonly Dictionary<(string Category, string Name), string> ProfileDefaults = new()
    {
        [("Output", "Mode")] = "Simple",
        [("SimpleOutput", "StreamEncoder")] = "x264",
        [("SimpleOutput", "VBitrate")] = "2500",
        [("AdvOut", "Encoder")] = "obs_x264",
        [("AdvOut", "ApplyServiceSettings")] = "true",
    };

    private FakeObsServer(WebApplication app)
    {
        _app = app;
        _obsVersion = Obs29Version;
        _webSocketVersion = WebSocket52Version;
        _rpcVersion = 1;
        _availableRequests = new HashSet<string>(AllRequestTypes, StringComparer.Ordinal);
        _supportedImageFormats = new HashSet<string>(["jpg", "jpeg", "png"], StringComparer.OrdinalIgnoreCase);
        _serviceType = "rtmp_custom";
        _serverUrl = "rtmp://localhost:1935/";
        _streamKey = "stream-123?expire=1700000000&sign=fakefakefake";
        Scenes.Add(new FakeScene("Scene", 0));
    }

    public int Port { get; private set; }
    public List<string> Requests { get; } = [];
    public List<(string Type, JsonElement Payload)> RequestLog { get; } = [];

    /// <summary>The request types that ran inside a one-frame (executionType 1) batch, in order.</summary>
    public List<string> OneFrameTypes { get; } = [];

    /// <summary>Makes this look like OBS itself: no engine-only requests, so the place and on/off sent with a new effect are ignored.</summary>
    public void BecomeHerObs() => _availableRequests.ExceptWith(["GetSceneItemExtras", "SetSceneItemExtras"]);

    /// <summary>What OBS reports as the defaults of each effect kind. Effect settings only list what differs from these.</summary>
    public Dictionary<string, JsonObject> FilterDefaults { get; } = new(StringComparer.Ordinal);
    public IReadOnlyList<string> RequestTypes { get { lock (_gate) return RequestLog.Select(x => x.Type).ToArray(); } }
    public IReadOnlyList<int> Identifies { get { lock (_gate) return _identifies.ToArray(); } }
    public List<FakeScene> Scenes { get; } = [];
    public Dictionary<string, FakeInput> Inputs { get; } = new(StringComparer.Ordinal);
    public bool Streaming { get; set; }
    public bool Recording { get; set; }
    public bool ReplayBufferActive { get; set; }
    public bool VirtualCamActive { get; set; }
    public bool ScreenshotFails { get; set; }
    public string? FailRequestType { get; set; }

    /// <summary>Fails only the first call of this request type, then works again.</summary>
    public string? FailRequestTypeOnce { get; set; }

    /// <summary>How many calls of <see cref="FailRequestTypeOnce"/> go through before the one that fails.</summary>
    public int FailRequestTypeOnceAfter { get; set; }

    /// <summary>Like OBS, which holds a removed source for a moment (its mixer still has it) and deletes it right after.</summary>
    public TimeSpan RemovedInputLingers { get; set; }

    private Random? _jitter;

    /// <summary>
    /// When set, every answer and the events before it are held back by a random few milliseconds (the same seed gives the same
    /// delays), so a refresh the app scheduled can land before, between or after them, as it does on a busy PC.
    /// </summary>
    public int? JitterSeed
    {
        get => _jitterSeed;
        set { _jitterSeed = value; _jitter = value is { } seed ? new Random(seed) : null; }
    }

    private int? _jitterSeed;

    private Task JitterAsync()
    {
        int ms;
        lock (_gate) ms = _jitter?.Next(0, 9) ?? -1;
        return ms < 0 ? Task.CompletedTask : Task.Delay(ms);
    }

    /// <summary>Group sources and the names of the sources inside them.</summary>
    public Dictionary<string, List<string>> GroupMembers { get; } = new(StringComparer.Ordinal);
    public int ConnectionCount { get; private set; }
    public bool StudioMode { get { lock (_gate) return _studioMode; } set { lock (_gate) _studioMode = value; } }
    /// <summary>Null is how OBS reports "no scene on air" (Studio Mode right after a new scene collection).</summary>
    public string? ProgramScene { get { lock (_gate) return _programScene; } set { lock (_gate) _programScene = value; } }
    public string? PreviewScene { get { lock (_gate) return _previewScene; } set { lock (_gate) _previewScene = value; } }
    public IReadOnlyList<string> TransitionNames { get; set; } = ["Cut", "Fade"];
    public string CurrentTransitionName { get { lock (_gate) return _currentTransitionName; } set { lock (_gate) _currentTransitionName = value; } }
    public int CurrentTransitionDuration { get { lock (_gate) return _currentTransitionDuration; } set { lock (_gate) _currentTransitionDuration = value; } }

    public static IReadOnlyCollection<string> AllRequestTypes { get; } =
    [
        "GetVersion", "GetStreamStatus", "GetStreamServiceSettings", "SetStreamServiceSettings", "GetVideoSettings", "SetVideoSettings",
        "GetProfileParameter", "SetProfileParameter", "GetProfileList", "GetInputList", "GetInputSettings", "SetInputSettings",
        "GetSceneList", "CreateInput", "SetInputAudioMonitorType", "GetSceneItemId", "CreateSceneItem", "GetSceneItemList",
        "StartStream", "StopStream", "GetStudioModeEnabled", "SetStudioModeEnabled", "SetCurrentProgramScene", "CreateScene", "SetSceneName",
        "GetSceneTransitionList", "GetCurrentSceneTransition", "SetCurrentSceneTransition", "SetCurrentSceneTransitionDuration",
        "RemoveScene", "DuplicateSceneItem", "SetSceneItemEnabled", "SetSceneItemLocked", "SetSceneItemIndex", "RemoveSceneItem",
        "SetInputName", "GetSceneItemTransform", "SetSceneItemTransform", "GetInputKindList", "GetInputDefaultSettings",
        "GetInputPropertiesListPropertyItems", "RemoveInput", "GetSourceFilterList", "GetSourceFilterDefaultSettings", "CreateSourceFilter", "RemoveSourceFilter", "SetSourceFilterEnabled", "SetSourceFilterSettings", "SetSourceFilterIndex",
        "GetInputVolume", "SetInputVolume", "GetInputMute", "SetInputMute", "ToggleInputMute", "GetInputAudioMonitorType",
        "GetSceneItemBlendMode", "SetSceneItemBlendMode", "GetSceneItemExtras", "SetSceneItemExtras", "GetGroupSceneItemList", "GetSourceScreenshot", "GetRecordStatus", "GetReplayBufferStatus", "GetVirtualCamStatus", "GetSpecialInputs", "OpenInputPropertiesDialog"
    ];

    public static async Task<FakeObsServer> StartAsync(
        string? authPassword = null,
        bool streaming = false,
        bool advancedOutput = false,
        string initialServer = "rtmp://localhost:1935/",
        string initialKey = "stream-123?expire=1700000000&sign=fakefakefake",
        string serviceType = "rtmp_custom",
        bool overlay = false,
        string overlayKind = "browser_source",
        string overlayUrl = "http://127.0.0.1:17645/overlay?token=fake",
        string obsVersion = Obs29Version,
        string obsWebSocketVersion = WebSocket52Version,
        int rpcVersion = 1,
        IEnumerable<string>? availableRequests = null,
        IEnumerable<string>? supportedImageFormats = null,
        Action<FakeObsServer>? configure = null,
        int port = 0)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var app = builder.Build();
        app.UseWebSockets();
        var server = new FakeObsServer(app)
        {
            _authPassword = authPassword,
            Streaming = streaming,
            _advancedOutput = advancedOutput,
            _serverUrl = initialServer,
            _streamKey = initialKey,
            _serviceType = serviceType,
            _obsVersion = obsVersion,
            _webSocketVersion = obsWebSocketVersion,
            _rpcVersion = rpcVersion,
        };
        if (availableRequests is not null) server._availableRequests = new HashSet<string>(availableRequests, StringComparer.Ordinal);
        if (supportedImageFormats is not null) server._supportedImageFormats = new HashSet<string>(supportedImageFormats, StringComparer.OrdinalIgnoreCase);
        if (overlay)
        {
            server.AddInput(OverlayName, overlayKind, new JsonObject { ["url"] = overlayUrl }, server.Scenes[0].Name);
        }

        configure?.Invoke(server);
        app.Map("/", server.HandleAsync);
        await app.StartAsync(TestContext.Current.CancellationToken);
        server.Port = new Uri(app.Urls.Single()).Port;
        return server;
    }

    public static Task<FakeObsServer> StartCurrentAsync(Action<FakeObsServer>? configure = null) =>
        StartAsync(obsVersion: CurrentObsVersion, obsWebSocketVersion: CurrentWebSocketVersion, configure: configure);

    public void ClearRequests() { lock (_gate) { Requests.Clear(); RequestLog.Clear(); } }
    public JsonElement Payload(string type) { lock (_gate) return RequestLog.First(r => r.Type == type).Payload.Clone(); }
    public IEnumerable<JsonElement> Payloads(string type) { lock (_gate) return RequestLog.Where(r => r.Type == type).Select(r => r.Payload.Clone()).ToArray(); }

    public FakeInput AddInput(string name, string kind, JsonObject? settings = null, string? sceneName = null, bool enabled = true)
    {
        lock (_gate)
        {
            var input = new FakeInput(name, kind, settings ?? new JsonObject());
            Inputs[name] = input;
            if (sceneName is not null) AddSceneItemNoLock(sceneName, name, enabled);
            return input;
        }
    }

    public FakeScene AddScene(string name)
    {
        lock (_gate)
        {
            if (Scenes.Any(s => s.Name == name)) throw new InvalidOperationException("Scene exists.");
            var scene = new FakeScene(name, Scenes.Count);
            Scenes.Add(scene);
            return scene;
        }
    }

    /// <summary>Puts an existing source into a scene, on top, the way dragging it in from OBS's list does.</summary>
    public FakeSceneItem AddSceneItem(string sceneName, string sourceName, bool enabled = true)
    {
        lock (_gate) return AddSceneItemNoLock(sceneName, sourceName, enabled);
    }

    /// <summary>Every request so far, in the order OBS got them, with what each asked for.</summary>
    public IReadOnlyList<(string Type, JsonElement Payload)> RequestsInOrder
    {
        get { lock (_gate) return RequestLog.Select(r => (r.Type, r.Payload.Clone())).ToArray(); }
    }

    /// <summary>Changes a source's setting the way OBS's own settings window does, without announcing it (like OBS 29).</summary>
    public void SetInputSettingQuietly(string inputName, string key, JsonNode? value)
    {
        lock (_gate) Inputs[inputName].Settings[key] = value;
    }

    /// <summary>Changes OBS's scenes directly, the way something done in OBS itself would, without announcing it.</summary>
    public void ChangeQuietly(Action change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate) change();
    }

    /// <summary>Sets a profile value the way OBS's settings window does. Null removes it, so OBS reports only its default.</summary>
    public void SetProfileParameter(string category, string name, string? value)
    {
        lock (_gate) SetProfileValueNoLock(category, name, value);
    }

    /// <summary>The profile value she has set, or null when OBS uses its default.</summary>
    public string? ProfileParameter(string category, string name)
    {
        lock (_gate) return ProfileValueNoLock(category, name);
    }

    /// <summary>OBS's video settings now (what GetVideoSettings answers).</summary>
    public ObsVideoSettings VideoSettings
    {
        get { lock (_gate) return new ObsVideoSettings(_baseWidth, _baseHeight, _outputWidth, _outputHeight, _fpsNumerator, _fpsDenominator); }
    }

    public void SetVideoSettings(int baseWidth, int baseHeight, int outputWidth, int outputHeight, int fpsNumerator, int fpsDenominator)
    {
        lock (_gate)
        {
            _baseWidth = baseWidth;
            _baseHeight = baseHeight;
            _outputWidth = outputWidth;
            _outputHeight = outputHeight;
            _fpsNumerator = fpsNumerator;
            _fpsDenominator = fpsDenominator;
        }
    }

    /// <summary>
    /// Works out the answer to the next batch that includes <paramref name="requestType"/> straight away, but sends it
    /// only once the hold is released, the way a busy OBS answers late. Events sent meanwhile arrive before the answer.
    /// With <paramref name="answerOthersMeanwhile"/>, other requests are answered while it waits, so a change made
    /// meanwhile is confirmed before the late answer arrives.
    /// </summary>
    public BatchHold HoldNextBatch(string requestType, bool answerOthersMeanwhile = false)
    {
        var hold = new BatchHold(requestType, answerOthersMeanwhile);
        lock (_gate) _batchHold = hold;
        return hold;
    }

    public async Task EmitEventAsync(string type, JsonObject? data = null, int intent = ObsEventSubscriptions.General)
    {
        WebSocket? socket;
        lock (_gate)
        {
            if ((_subscriptions & intent) == 0) return;
            socket = _socket;
        }

        if (socket is not null && socket.State == WebSocketState.Open)
        {
            await SendAsync(socket, EventMessage(type, data ?? new JsonObject(), intent));
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        lock (_gate) _socket = socket;
        ConnectionCount++;
        var helloD = new JsonObject { ["obsWebSocketVersion"] = _webSocketVersion, ["rpcVersion"] = _rpcVersion };
        if (_authPassword is not null) helloD["authentication"] = new JsonObject { ["challenge"] = "challenge", ["salt"] = "salt" };
        await SendAsync(socket, new JsonObject { ["op"] = 0, ["d"] = helloD });
        using var identify = await ReceiveAsync(socket);
        if (_authPassword is not null)
        {
            var got = identify.RootElement.GetProperty("d").GetProperty("authentication").GetString();
            if (got != ObsWebSocketClient.ComputeAuthentication(_authPassword, "salt", "challenge"))
            {
                await socket.CloseAsync((WebSocketCloseStatus)4009, "bad", CancellationToken.None);
                return;
            }
        }

        lock (_gate)
        {
            _subscriptions = identify.RootElement.GetProperty("d").TryGetProperty("eventSubscriptions", out var s) ? s.GetInt32() : ObsEventSubscriptions.Legacy;
            _identifies.Add(_subscriptions);
        }

        await SendAsync(socket, new JsonObject { ["op"] = 2, ["d"] = new JsonObject { ["negotiatedRpcVersion"] = _rpcVersion } });
        while (socket.State == WebSocketState.Open)
        {
            using var doc = await ReceiveAsync(socket);
            var op = doc.RootElement.GetProperty("op").GetInt32();
            if (op == 3)
            {
                var mask = doc.RootElement.GetProperty("d").GetProperty("eventSubscriptions").GetInt32();
                lock (_gate) { _subscriptions = mask; _identifies.Add(mask); }
                await SendAsync(socket, new JsonObject { ["op"] = 2, ["d"] = new JsonObject { ["negotiatedRpcVersion"] = _rpcVersion } });
            }
            else if (op == 6)
            {
                var d = doc.RootElement.GetProperty("d");
                var type = d.GetProperty("requestType").GetString()!;
                var id = d.GetProperty("requestId").GetString()!;
                var payload = d.GetProperty("requestData").Clone();
                lock (_gate) { Requests.Add(type); RequestLog.Add((type, payload)); }
                await RespondAsync(socket, type, id, payload);
            }
            else if (op == 8)
            {
                var d = doc.RootElement.GetProperty("d");
                var id = d.GetProperty("requestId").GetString()!;
                var halt = d.TryGetProperty("haltOnFailure", out var h) && h.GetBoolean();
                var oneFrame = d.TryGetProperty("executionType", out var exec) && exec.GetInt32() == 1;
                var results = new JsonArray();
                var types = new HashSet<string>(StringComparer.Ordinal);
                foreach (var request in d.GetProperty("requests").EnumerateArray())
                {
                    var type = request.GetProperty("requestType").GetString()!;
                    var rid = request.GetProperty("requestId").GetString()!;
                    var payload = request.GetProperty("requestData").Clone();
                    types.Add(type);
                    lock (_gate) { Requests.Add(type); RequestLog.Add((type, payload)); if (oneFrame) OneFrameTypes.Add(type); }
                    var (ok, code, comment, data) = HandleRequest(type, payload);
                    var item = new JsonObject { ["requestType"] = type, ["requestId"] = rid, ["requestStatus"] = Status(ok, code, comment) };
                    if (data is not null) item["responseData"] = data;
                    results.Add(item);
                    if (!ok && halt) break;
                }

                await JitterAsync();
                await FlushEventsAsync(socket);
                BatchHold? hold = null;
                lock (_gate)
                {
                    if (_batchHold is { } armed && types.Contains(armed.RequestType) && armed.TryTake()) hold = armed;
                }

                var answer = new JsonObject { ["op"] = 9, ["d"] = new JsonObject { ["requestId"] = id, ["results"] = results } };
                if (hold is { AnswerOthersMeanwhile: true })
                {
                    _ = SendWhenReleasedAsync(socket, hold, answer);
                    continue;
                }

                if (hold is not null) await hold.HoldAsync();
                await SendAsync(socket, answer);
            }
        }
    }

    private async Task SendWhenReleasedAsync(WebSocket socket, BatchHold hold, JsonObject answer)
    {
        try
        {
            await hold.HoldAsync();
            if (socket.State == WebSocketState.Open) await SendAsync(socket, answer);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private void Raise(string type, JsonObject data, int intent)
    {
        if (!EmitStructureEvents) return;
        lock (_outbox) _outbox.Enqueue((type, data, intent));
    }

    // Events come before the answer to the request that caused them, as they do from a real engine.
    private async Task FlushEventsAsync(WebSocket socket)
    {
        while (true)
        {
            (string Type, JsonObject Data, int Intent) next;
            lock (_outbox)
            {
                if (_outbox.Count == 0) return;
                next = _outbox.Dequeue();
            }

            bool wanted;
            lock (_gate) wanted = (_subscriptions & next.Intent) != 0;
            if (wanted && socket.State == WebSocketState.Open) await SendAsync(socket, EventMessage(next.Type, next.Data, next.Intent));
        }
    }

    private async Task RespondAsync(WebSocket socket, string type, string id, JsonElement data)
    {
        var (ok, code, comment, response) = HandleRequest(type, data);
        await JitterAsync();
        await FlushEventsAsync(socket);
        var d = new JsonObject { ["requestType"] = type, ["requestId"] = id, ["requestStatus"] = Status(ok, code, comment) };
        if (response is not null) d["responseData"] = response;
        await SendAsync(socket, new JsonObject { ["op"] = 7, ["d"] = d });
    }

    /// <summary>Answers a request that came through the built-in engine's pipe (see FakeEngine) instead of the WebSocket.</summary>
    internal (bool Ok, int Code, string? Comment, JsonNode? Response) HandleFromEngine(string type, JsonElement data)
    {
        var payload = data.ValueKind == JsonValueKind.Object ? data.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
        lock (_gate) { Requests.Add(type); RequestLog.Add((type, payload)); }
        return HandleRequest(type, payload);
    }

    private (bool Ok, int Code, string? Comment, JsonNode? Response) HandleRequest(string type, JsonElement data)
    {
        lock (_gate)
        {
            if (type == FailRequestType) return (false, 500, "fake failure", null);
            if (type == FailRequestTypeOnce)
            {
                if (FailRequestTypeOnceAfter > 0) FailRequestTypeOnceAfter--;
                else
                {
                    FailRequestTypeOnce = null;
                    return (false, 500, "fake failure", null);
                }
            }

            if (!_availableRequests.Contains(type)) return (false, ObsRequestException.UnknownRequestType, "unknown request", null);
            try { return HandleKnownRequest(type, data); }
            catch (ObsRequestException ex) { return (false, ex.Code, ex.Comment, null); }
        }
    }

    private (bool Ok, int Code, string? Comment, JsonNode? Response) HandleKnownRequest(string type, JsonElement data)
    {
        JsonNode response = new JsonObject();
        switch (type)
        {
            case "GetVersion":
                response = new JsonObject { ["obsVersion"] = _obsVersion, ["obsWebSocketVersion"] = _webSocketVersion, ["rpcVersion"] = _rpcVersion, ["availableRequests"] = Array(_availableRequests), ["supportedImageFormats"] = Array(_supportedImageFormats) };
                break;
            case "GetStreamStatus": response = new JsonObject { ["outputActive"] = Streaming }; break;
            case "GetRecordStatus": response = new JsonObject { ["outputActive"] = Recording }; break;
            case "GetReplayBufferStatus": response = new JsonObject { ["outputActive"] = ReplayBufferActive }; break;
            case "GetVirtualCamStatus": response = new JsonObject { ["outputActive"] = VirtualCamActive }; break;
            case "StartStream": Streaming = true; break;
            case "StopStream": Streaming = false; break;
            case "GetStreamServiceSettings": response = new JsonObject { ["streamServiceType"] = _serviceType, ["streamServiceSettings"] = new JsonObject { ["server"] = _serverUrl, ["key"] = _streamKey } }; break;
            case "SetStreamServiceSettings":
                _serviceType = S(data, "streamServiceType") ?? _serviceType;
                if (data.TryGetProperty("streamServiceSettings", out var ss)) { _serverUrl = S(ss, "server") ?? _serverUrl; _streamKey = S(ss, "key") ?? _streamKey; }
                break;
            case "GetVideoSettings": response = new JsonObject { ["baseWidth"] = _baseWidth, ["baseHeight"] = _baseHeight, ["outputWidth"] = _outputWidth, ["outputHeight"] = _outputHeight, ["fpsNumerator"] = _fpsNumerator, ["fpsDenominator"] = _fpsDenominator }; break;
            case "SetVideoSettings":
                if (Streaming || Recording || VirtualCamActive) return (false, 500, "output active", null);
                _baseWidth = I(data, "baseWidth") ?? _baseWidth; _baseHeight = I(data, "baseHeight") ?? _baseHeight;
                _outputWidth = I(data, "outputWidth") ?? _outputWidth; _outputHeight = I(data, "outputHeight") ?? _outputHeight; _fpsNumerator = I(data, "fpsNumerator") ?? _fpsNumerator; _fpsDenominator = I(data, "fpsDenominator") ?? _fpsDenominator;
                break;
            case "GetProfileParameter":
                {
                    var key = (RequiredS(data, "parameterCategory"), RequiredS(data, "parameterName"));
                    response = new JsonObject { ["parameterValue"] = ProfileValueNoLock(key.Item1, key.Item2), ["defaultParameterValue"] = ProfileDefaults.GetValueOrDefault(key) };
                    break;
                }
            case "SetProfileParameter": SetProfileValueNoLock(RequiredS(data, "parameterCategory"), RequiredS(data, "parameterName"), S(data, "parameterValue")); break;
            case "GetProfileList": response = new JsonObject { ["currentProfileName"] = _currentProfileName, ["profiles"] = new JsonArray(_currentProfileName) }; break;
            case "GetSceneList": response = SceneList(); break;
            case "GetStudioModeEnabled": response = new JsonObject { ["studioModeEnabled"] = _studioMode }; break;
            case "SetStudioModeEnabled": _studioMode = B(data, "studioModeEnabled") ?? false; if (!_studioMode) _previewScene = null; break;
            case "GetSceneTransitionList":
                response = new JsonObject
                {
                    ["currentSceneTransitionName"] = _currentTransitionName,
                    ["currentSceneTransitionKind"] = TransitionKind(_currentTransitionName),
                    ["transitions"] = new JsonArray(TransitionNames.Select(name => (JsonNode)new JsonObject
                    {
                        ["transitionName"] = name,
                        ["transitionKind"] = TransitionKind(name),
                        ["transitionFixed"] = name == "Cut",
                        ["transitionConfigurable"] = false,
                    }).ToArray()),
                };
                break;
            case "GetCurrentSceneTransition":
                response = new JsonObject
                {
                    ["transitionName"] = _currentTransitionName,
                    ["transitionKind"] = TransitionKind(_currentTransitionName),
                    ["transitionFixed"] = _currentTransitionName == "Cut",
                    ["transitionDuration"] = _currentTransitionName == "Cut" ? null : _currentTransitionDuration,
                    ["transitionConfigurable"] = false,
                    ["transitionSettings"] = new JsonObject(),
                };
                break;
            case "SetCurrentSceneTransition": _currentTransitionName = RequiredS(data, "transitionName"); break;
            case "SetCurrentSceneTransitionDuration":
                {
                    var duration = I(data, "transitionDuration") ?? _currentTransitionDuration;
                    if (duration is < 50 or > 20_000) throw new ObsRequestException(type, 402, "transitionDuration is out of range");
                    _currentTransitionDuration = duration;
                    break;
                }
            case "SetCurrentProgramScene": _programScene = RequiredS(data, "sceneName"); break;
            case "CreateScene": CreateSceneCore(RequiredS(data, "sceneName")); break;
            case "SetSceneName": RenameScene(RequiredS(data, "sceneName"), RequiredS(data, "newSceneName")); break;
            case "RemoveScene": RemoveSceneCore(RequiredS(data, "sceneName")); break;
            case "GetInputList":
                response = new JsonObject { ["inputs"] = new JsonArray(Inputs.Values.Select(i => new JsonObject { ["inputName"] = i.Name, ["inputKind"] = i.Kind, ["unversionedInputKind"] = ObsSources.Unversioned(i.Kind) }).ToArray<JsonNode>()) };
                break;
            case "GetInputKindList": response = new JsonObject { ["inputKinds"] = Array(InputKinds()) }; break;
            case "GetInputSettings": { var input = FindInput(RequiredS(data, "inputName")); response = new JsonObject { ["inputKind"] = input.Kind, ["inputSettings"] = input.Settings.DeepClone() }; break; }
            case "SetInputSettings": { var input = FindInput(RequiredS(data, "inputName")); if (data.TryGetProperty("inputSettings", out var st))
                    {
                        var incoming = JsonNode.Parse(st.GetRawText())!.AsObject();
                        if (data.TryGetProperty("overlay", out var overlay) && overlay.ValueKind == JsonValueKind.True)
                        {
                            foreach (var (key, value) in incoming) input.Settings[key] = value?.DeepClone();
                        }
                        else
                        {
                            input.Settings = incoming;
                        }
                    }

                    break;
                }
            case "GetInputDefaultSettings": response = new JsonObject { ["defaultInputSettings"] = new JsonObject() }; break;
            case "CreateInput": response = CreateInput(data); break;
            case "RemoveInput": RemoveInputCore(RequiredS(data, "inputName")); break;
            case "SetInputName": RenameInput(RequiredS(data, "inputName"), RequiredS(data, "newInputName")); break;
            case "GetSceneItemList":
                response = new JsonObject { ["sceneItems"] = new JsonArray(FindScene(RequiredS(data, "sceneName")).Items.OrderByDescending(i => i.Index).Select(ItemJson).ToArray<JsonNode>()) };
                break;
            case "GetSceneItemId":
                response = new JsonObject { ["sceneItemId"] = FindScene(RequiredS(data, "sceneName")).Items.FirstOrDefault(i => i.SourceName == RequiredS(data, "sourceName"))?.Id ?? throw new ObsRequestException(type, 600, "not found") };
                break;
            case "CreateSceneItem": response = new JsonObject { ["sceneItemId"] = AddSceneItemNoLock(RequiredS(data, "sceneName"), RequiredS(data, "sourceName"), B(data, "sceneItemEnabled") ?? true).Id }; break;
            case "DuplicateSceneItem": response = DuplicateSceneItem(data); break;
            case "RemoveSceneItem": RemoveSceneItemCore(RequiredS(data, "sceneName"), I(data, "sceneItemId") ?? 0); break;
            case "SetSceneItemEnabled": FindItem(data).Enabled = B(data, "sceneItemEnabled") ?? false; break;
            case "GetSceneItemBlendMode": response = new JsonObject { ["sceneItemBlendMode"] = FindItem(data).BlendMode }; break;
            case "SetSceneItemBlendMode": FindItem(data).BlendMode = RequiredS(data, "sceneItemBlendMode"); break;
            case "GetSceneItemExtras":
                var extrasItem = FindItem(data);
                response = new JsonObject { ["sceneItemScaleFilter"] = extrasItem.ScaleFilter, ["sceneItemTikTok"] = extrasItem.TikTok?.DeepClone() };
                break;
            case "SetSceneItemExtras":
                var extrasTarget = FindItem(data);
                if (data.TryGetProperty("sceneItemScaleFilter", out var scaleFilter)) extrasTarget.ScaleFilter = scaleFilter.GetString() ?? extrasTarget.ScaleFilter;
                if (data.TryGetProperty("sceneItemTikTok", out var tikTok)) extrasTarget.TikTok = tikTok.ValueKind == JsonValueKind.Object ? JsonNode.Parse(tikTok.GetRawText()) as JsonObject : null;
                break;
            case "GetGroupSceneItemList":
                response = new JsonObject { ["sceneItems"] = new JsonArray(GroupMembers.GetValueOrDefault(RequiredS(data, "sceneName"), []).Select(n => (JsonNode)new JsonObject { ["sourceName"] = n }).ToArray()) };
                break;
            case "SetSceneItemLocked": FindItem(data).Locked = B(data, "sceneItemLocked") ?? false; break;
            case "SetSceneItemIndex": SetItemIndex(RequiredS(data, "sceneName"), I(data, "sceneItemId") ?? 0, I(data, "sceneItemIndex") ?? 0); break;
            case "GetSceneItemTransform": response = new JsonObject { ["sceneItemTransform"] = FindItem(data).Transform.DeepClone() }; break;
            case "SetSceneItemTransform":
                // Like obs-websocket: only the fields sent change, so the source's own size stays.
                if (data.TryGetProperty("sceneItemTransform", out var tr))
                {
                    var item = FindItem(data);
                    foreach (var field in tr.EnumerateObject()) item.Transform[field.Name] = JsonNode.Parse(field.Value.GetRawText());
                }
                break;
            case "GetInputPropertiesListPropertyItems": response = PropertyItems(S(data, "propertyName")); break;
            case "GetSourceFilterList":
                var sourceName = RequiredS(data, "sourceName");
                var sourceFilters = Scenes.FirstOrDefault(s => s.Name == sourceName)?.Filters ?? FindInput(sourceName).Filters;
                response = new JsonObject { ["filters"] = new JsonArray(sourceFilters.Select(f => new JsonObject { ["filterName"] = f.Name, ["filterKind"] = f.Kind, ["filterIndex"] = sourceFilters.IndexOf(f), ["filterEnabled"] = f.Enabled, ["filterSettings"] = f.Settings.DeepClone() }).ToArray<JsonNode>()) };
                break;
            case "GetSourceFilterDefaultSettings":
                response = new JsonObject { ["defaultFilterSettings"] = FilterDefaults.TryGetValue(RequiredS(data, "filterKind"), out var defaults) ? defaults.DeepClone() : new JsonObject() };
                break;
            case "CreateSourceFilter":
                {
                    var input = FindInput(RequiredS(data, "sourceName"));
                    var made = new FakeFilter(RequiredS(data, "filterName"), RequiredS(data, "filterKind"), data.TryGetProperty("filterSettings", out var fs) ? JsonNode.Parse(fs.GetRawText())!.AsObject() : new JsonObject());
                    // Like obs-websocket 5.x, which takes no place or on/off with the creation: it joins at the end, switched on.
                    // The built-in engine (which advertises the extras requests) honours both.
                    if (_availableRequests.Contains("SetSceneItemExtras"))
                    {
                        made.Enabled = B(data, "filterEnabled") ?? true;
                        input.Filters.Insert(Math.Clamp(I(data, "filterIndex") ?? input.Filters.Count, 0, input.Filters.Count), made);
                    }
                    else input.Filters.Add(made);
                    break;
                }
            case "SetSourceFilterSettings":
                {
                    var target = FindInput(RequiredS(data, "sourceName")).Filters.First(f => f.Name == RequiredS(data, "filterName"));
                    foreach (var field in data.GetProperty("filterSettings").EnumerateObject()) target.Settings[field.Name] = JsonNode.Parse(field.Value.GetRawText());
                    break;
                }
            case "SetSourceFilterIndex":
                {
                    var list = FindInput(RequiredS(data, "sourceName")).Filters;
                    var moving = list.First(f => f.Name == RequiredS(data, "filterName"));
                    list.Remove(moving);
                    list.Insert(Math.Clamp(I(data, "filterIndex") ?? 0, 0, list.Count), moving);
                    break;
                }
            case "RemoveSourceFilter": FindInput(RequiredS(data, "sourceName")).Filters.RemoveAll(f => f.Name == RequiredS(data, "filterName")); break;
            case "SetSourceFilterEnabled": FindInput(RequiredS(data, "sourceName")).Filters.First(f => f.Name == RequiredS(data, "filterName")).Enabled = B(data, "filterEnabled") ?? false; break;
            case "GetInputVolume": { var input = FindInput(RequiredS(data, "inputName")); response = new JsonObject { ["inputVolumeMul"] = input.VolumeMul, ["inputVolumeDb"] = input.VolumeDb }; break; }
            case "SetInputVolume": { var input = FindInput(RequiredS(data, "inputName")); if (D(data, "inputVolumeMul") is { } mul) { input.VolumeMul = mul; input.VolumeDb = 20 * Math.Log10(Math.Max(mul, 1e-9)); } else if (D(data, "inputVolumeDb") is { } db) { input.VolumeDb = db; input.VolumeMul = Math.Pow(10, db / 20); } break; }
            case "GetInputMute": response = new JsonObject { ["inputMuted"] = FindInput(RequiredS(data, "inputName")).Muted }; break;
            case "SetInputMute": FindInput(RequiredS(data, "inputName")).Muted = B(data, "inputMuted") ?? false; break;
            case "ToggleInputMute": { var input = FindInput(RequiredS(data, "inputName")); input.Muted = !input.Muted; response = new JsonObject { ["inputMuted"] = input.Muted }; break; }
            case "GetInputAudioMonitorType": response = new JsonObject { ["monitorType"] = FindInput(RequiredS(data, "inputName")).MonitorType }; break;
            case "SetInputAudioMonitorType": FindInput(RequiredS(data, "inputName")).MonitorType = RequiredS(data, "monitorType"); break;
            case "GetSourceScreenshot":
                if (ScreenshotFails) return (false, 500, "screenshot failed", null);
                response = new JsonObject { ["imageData"] = "data:image/jpg;base64,/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////2wBDAf//////////////////////////////////////////////////////////////////////////////////////wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAX/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIQAxAAAAH/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAEFAqf/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAEDAQE/ASP/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAECAQE/ASP/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAY/Ar//xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAE/IR//2gAMAwEAAgADAAAAEP/EFBQRAQAAAAAAAAAAAAAAAAAAARD/2gAIAQMBAT8QH//EFBQRAQAAAAAAAAAAAAAAAAAAARD/2gAIAQIBAT8QH//EFBQQAQAAAAAAAAAAAAAAAAAAABD/2gAIAQEAAT8QH//Z" };
                break;
            case "GetSpecialInputs": response = new JsonObject { ["desktop1"] = "Desktop Audio", ["mic1"] = Inputs.Values.FirstOrDefault(i => ObsSources.KindOf(i.Kind, i.Name, OverlayName) == ObsSourceKind.Microphone)?.Name }; break;
            case "OpenInputPropertiesDialog": break;
        }

        return (true, 100, null, response);
    }

    private static string TransitionKind(string name) => name == "Cut"
        ? "cut_transition"
        : name == "Fade" ? "fade_transition" : name + "_transition";

    private string? ProfileValueNoLock(string category, string name) =>
        category == "Output" && name == "Mode" ? (_advancedOutput ? "Advanced" : "Simple") : _profileValues.GetValueOrDefault((category, name));

    private void SetProfileValueNoLock(string category, string name, string? value)
    {
        if (category == "Output" && name == "Mode") _advancedOutput = string.Equals(value, "Advanced", StringComparison.OrdinalIgnoreCase);
        else if (value is null) _profileValues.Remove((category, name));
        else _profileValues[(category, name)] = value;
    }

    private JsonObject SceneList() => new()
    {
        ["currentProgramSceneName"] = _programScene,
        ["currentPreviewSceneName"] = _previewScene,
        ["scenes"] = new JsonArray(Scenes.OrderBy(s => s.Index).Select(s => new JsonObject { ["sceneName"] = s.Name, ["sceneIndex"] = s.Index }).ToArray<JsonNode>())
    };

    private FakeScene CreateSceneCore(string name)
    {
        if (Scenes.Any(s => s.Name == name)) throw new ObsRequestException("CreateScene", 601, "exists");
        var scene = new FakeScene(name, Scenes.Count);
        Scenes.Add(scene);
        Raise("SceneCreated", new JsonObject { ["sceneName"] = name, ["isGroup"] = false }, ObsEventSubscriptions.Scenes);
        return scene;
    }

    private JsonObject CreateInput(JsonElement data)
    {
        var name = RequiredS(data, "inputName");
        if (Inputs.ContainsKey(name)) throw new ObsRequestException("CreateInput", 601, "exists");
        var settings = data.TryGetProperty("inputSettings", out var st) ? JsonNode.Parse(st.GetRawText())!.AsObject() : new JsonObject();
        Inputs[name] = new FakeInput(name, RequiredS(data, "inputKind"), settings);
        var item = AddSceneItemNoLock(RequiredS(data, "sceneName"), name, B(data, "sceneItemEnabled") ?? true);
        return new JsonObject { ["sceneItemId"] = item.Id };
    }

    private FakeSceneItem AddSceneItemNoLock(string sceneName, string sourceName, bool enabled)
    {
        if (!Inputs.ContainsKey(sourceName) && Scenes.All(s => s.Name != sourceName)) throw new ObsRequestException("CreateSceneItem", 600, "source not found");
        var scene = FindScene(sceneName);
        // Both real engines number a scene's items from 1, and never reuse a number in that scene.
        var item = new FakeSceneItem(++scene.LastItemId, sourceName, scene.Items.Count, enabled) { Transform = DefaultTransform(sourceName) };
        scene.Items.Add(item);
        Raise("SceneItemCreated", new JsonObject { ["sceneName"] = sceneName, ["sourceName"] = sourceName, ["sceneItemId"] = item.Id, ["sceneItemIndex"] = item.Index }, ObsEventSubscriptions.SceneItems);
        return item;
    }

    private JsonObject DuplicateSceneItem(JsonElement data)
    {
        var srcScene = FindScene(RequiredS(data, "sceneName"));
        var src = srcScene.Items.FirstOrDefault(i => i.Id == (I(data, "sceneItemId") ?? 0)) ?? throw new ObsRequestException("DuplicateSceneItem", 600, "not found");
        var copy = AddSceneItemNoLock(RequiredS(data, "destinationSceneName"), src.SourceName, src.Enabled);
        copy.Locked = src.Locked;
        copy.Transform = src.Transform.DeepClone().AsObject();
        return new JsonObject { ["sceneItemId"] = copy.Id };
    }

    private JsonObject ItemJson(FakeSceneItem item)
    {
        Inputs.TryGetValue(item.SourceName, out var input);
        var isScene = Scenes.Any(s => s.Name == item.SourceName);
        return new JsonObject { ["sceneItemId"] = item.Id, ["sourceName"] = item.SourceName, ["inputKind"] = input?.Kind, ["sourceType"] = isScene ? "OBS_SOURCE_TYPE_SCENE" : "OBS_SOURCE_TYPE_INPUT", ["isGroup"] = GroupMembers.ContainsKey(item.SourceName), ["sceneItemIndex"] = item.Index, ["sceneItemEnabled"] = item.Enabled, ["sceneItemLocked"] = item.Locked, ["sceneItemTransform"] = item.Transform.DeepClone() };
    }

    private void RemoveSceneItemCore(string sceneName, int id)
    {
        var scene = FindScene(sceneName);
        var item = scene.Items.FirstOrDefault(i => i.Id == id) ?? throw new ObsRequestException("RemoveSceneItem", 600, "not found");
        scene.Items.Remove(item);
        Reindex(scene);
        Raise("SceneItemRemoved", new JsonObject { ["sceneName"] = sceneName, ["sourceName"] = item.SourceName, ["sceneItemId"] = id }, ObsEventSubscriptions.SceneItems);
        DropUnusedInput(item.SourceName);
    }

    private void DropUnusedInput(string name)
    {
        if (!Inputs.ContainsKey(name) || Scenes.Sum(s => s.Items.Count(i => i.SourceName == name)) != 0) return;
        if (RemovedInputLingers <= TimeSpan.Zero)
        {
            Inputs.Remove(name);
            return;
        }

        _ = Task.Delay(RemovedInputLingers).ContinueWith(_ => Inputs.Remove(name), TaskScheduler.Default);
    }

    private void RemoveSceneCore(string name)
    {
        var scene = FindScene(name);
        Scenes.Remove(scene);
        Raise("SceneRemoved", new JsonObject { ["sceneName"] = name, ["isGroup"] = false }, ObsEventSubscriptions.Scenes);
        for (var i = 0; i < Scenes.Count; i++) Scenes[i].Index = i;
        // Like OBS: deleting the scene viewers see switches them to another one.
        if (_programScene == name && Scenes.Count > 0) _programScene = Scenes[0].Name;
        foreach (var input in scene.Items.Select(i => i.SourceName).Distinct().ToArray()) DropUnusedInput(input);
    }

    private void RemoveInputCore(string name)
    {
        FindInput(name);
        Inputs.Remove(name);
        foreach (var scene in Scenes) { scene.Items.RemoveAll(i => i.SourceName == name); Reindex(scene); }
    }

    private void RenameScene(string oldName, string newName)
    {
        var scene = FindScene(oldName);
        scene.Name = newName;
        if (_programScene == oldName) _programScene = newName;
        if (_previewScene == oldName) _previewScene = newName;
        foreach (var item in Scenes.SelectMany(s => s.Items).Where(i => i.SourceName == oldName)) item.SourceName = newName;
    }

    private void RenameInput(string oldName, string newName)
    {
        var input = FindInput(oldName);
        Inputs.Remove(oldName);
        input.Name = newName;
        Inputs[newName] = input;
        foreach (var item in Scenes.SelectMany(s => s.Items).Where(i => i.SourceName == oldName)) item.SourceName = newName;
    }

    private void SetItemIndex(string sceneName, int itemId, int index)
    {
        var scene = FindScene(sceneName);
        var item = scene.Items.FirstOrDefault(i => i.Id == itemId) ?? throw new ObsRequestException("SetSceneItemIndex", 600, "not found");
        scene.Items.Remove(item);
        scene.Items.Insert(Math.Clamp(index, 0, scene.Items.Count), item);
        Reindex(scene);
    }

    private static void Reindex(FakeScene scene) { for (var i = 0; i < scene.Items.Count; i++) scene.Items[i].Index = i; }
    private FakeScene FindScene(string name) => Scenes.FirstOrDefault(s => s.Name == name) ?? throw new ObsRequestException("Scene", 600, "scene not found");
    private FakeInput FindInput(string name) => Inputs.TryGetValue(name, out var input) ? input : throw new ObsRequestException("Input", 600, "input not found");
    private FakeSceneItem FindItem(JsonElement data) => FindScene(RequiredS(data, "sceneName")).Items.FirstOrDefault(i => i.Id == (I(data, "sceneItemId") ?? 0)) ?? throw new ObsRequestException("SceneItem", 600, "item not found");

    private static JsonObject DefaultTransform(string sourceName) => new()
    {
        ["positionX"] = 0, ["positionY"] = 0, ["rotation"] = 0, ["scaleX"] = 1, ["scaleY"] = 1, ["alignment"] = ObsAlignment.TopLeft,
        ["boundsType"] = ObsTransform.BoundsNone, ["boundsAlignment"] = ObsAlignment.Center, ["boundsWidth"] = 0, ["boundsHeight"] = 0,
        ["cropLeft"] = 0, ["cropTop"] = 0, ["cropRight"] = 0, ["cropBottom"] = 0,
        ["sourceWidth"] = sourceName.Contains("Camera", StringComparison.OrdinalIgnoreCase) ? 1280 : 1920,
        ["sourceHeight"] = sourceName.Contains("Camera", StringComparison.OrdinalIgnoreCase) ? 720 : 1080
    };

    private static IEnumerable<string> InputKinds() => ["dshow_input", "monitor_capture", "window_capture", "game_capture", "image_source", "slideshow", "ffmpeg_source", "text_gdiplus_v2", "text_gdiplus_v3", "browser_source", "wasapi_input_capture", "wasapi_output_capture", "wasapi_process_output_capture", "color_source_v3"];
    private static JsonObject PropertyItems(string? propertyName) => new() { ["propertyItems"] = new JsonArray(new JsonObject { ["itemName"] = propertyName?.Contains("window") == true ? "Window" : "Device", ["itemValue"] = propertyName?.Contains("device") == true ? "device-1" : "value-1", ["itemEnabled"] = true }) };
    private static JsonArray Array(IEnumerable<string> values) { var a = new JsonArray(); foreach (var value in values.Order(StringComparer.Ordinal)) a.Add(value); return a; }
    private static JsonObject Status(bool ok, int code, string? comment) { var o = new JsonObject { ["result"] = ok, ["code"] = code }; if (comment is not null) o["comment"] = comment; return o; }
    private static JsonObject EventMessage(string type, JsonObject data, int intent) => new() { ["op"] = 5, ["d"] = new JsonObject { ["eventType"] = type, ["eventIntent"] = intent, ["eventData"] = data } };
    private static string? S(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static string RequiredS(JsonElement e, string name) => S(e, name) ?? throw new ObsRequestException("Missing", 400, name);
    private static int? I(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : null;
    private static double? D(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : null;
    private static bool? B(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : null;

    private async Task SendAsync(WebSocket socket, JsonObject payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, StudioJson.Wire);
        await _send.WaitAsync();
        try { await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _send.Release(); }
    }

    private static async Task<JsonDocument> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[16384];
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, TestContext.Current.CancellationToken);
            if (result.MessageType == WebSocketMessageType.Close) throw new WebSocketException();
            ms.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        ms.Position = 0;
        return await JsonDocument.ParseAsync(ms, cancellationToken: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate) _batchHold?.Release();
        await _app.DisposeAsync();
    }

    /// <summary>An answer held back by <see cref="HoldNextBatch"/>. Disposing it releases the answer.</summary>
    internal sealed class BatchHold(string requestType, bool answerOthersMeanwhile = false) : IDisposable
    {
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _taken;

        public string RequestType { get; } = requestType;

        public bool AnswerOthersMeanwhile { get; } = answerOthersMeanwhile;

        /// <summary>Completes once a matching batch has been answered and the answer is being held back.</summary>
        public Task Held => _held.Task;

        public void Release() => _released.TrySetResult();

        public void Dispose() => Release();

        internal bool TryTake() => Interlocked.Exchange(ref _taken, 1) == 0;

        internal Task HoldAsync()
        {
            _held.TrySetResult();
            return _released.Task;
        }
    }

    internal sealed class FakeScene(string name, int index)
    {
        public string Name { get; set; } = name;
        public List<FakeFilter> Filters { get; } = [];
        public int Index { get; set; } = index;
        public List<FakeSceneItem> Items { get; } = [];
        public int LastItemId { get; set; }
    }

    internal sealed class FakeSceneItem(int id, string sourceName, int index, bool enabled)
    {
        public int Id { get; } = id;
        public string SourceName { get; set; } = sourceName;
        public int Index { get; set; } = index;
        public bool Enabled { get; set; } = enabled;
        public bool Locked { get; set; }
        public string BlendMode { get; set; } = "OBS_BLEND_NORMAL";
        public string ScaleFilter { get; set; } = "OBS_SCALE_BICUBIC";
        public JsonObject? TikTok { get; set; }
        public JsonObject Transform { get; set; } = DefaultTransform(sourceName);
    }

    internal sealed class FakeInput(string name, string kind, JsonObject settings)
    {
        public string Name { get; set; } = name;
        public string Kind { get; set; } = kind;
        public JsonObject Settings { get; set; } = settings;
        public bool Muted { get; set; }
        public double VolumeMul { get; set; } = 1;
        public double VolumeDb { get; set; }
        public void SetVolume(double db) { VolumeDb = db; VolumeMul = Math.Pow(10, db / 20); }
        public string MonitorType { get; set; } = "OBS_MONITORING_TYPE_NONE";
        public List<FakeFilter> Filters { get; } = [];
    }

    internal sealed class FakeFilter(string name, string kind, JsonObject settings)
    {
        public string Name { get; } = name;
        public string Kind { get; } = kind;
        public JsonObject Settings { get; } = settings;
        public bool Enabled { get; set; } = true;
    }
}
