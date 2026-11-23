using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Preview;
using StreamStudio.Engine.Events;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Hosting;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Makeup;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Session;

/// <summary>
/// One connection from Stream Studio. It answers the obs-websocket requests the app uses (plus a few of its own,
/// named "Engine…") with libobs, and raises the matching events, so the app's Studio, mixer and Go Live screens work
/// the same on the built-in engine as on her own OBS. Everything runs on the dispatcher thread.
/// </summary>
internal sealed partial class EngineSession : IEngineEvents
{
    private const string Category = "session";
    private const string NoticeInfo = "info";
    private const string NoticeWarning = "warning";
    private const string NoticeError = "error";
    private static readonly TimeSpan InFlightWait = TimeSpan.FromSeconds(3);

    private readonly EngineChannel _channel;
    private readonly EngineDispatcher _dispatcher;
    private readonly EngineArguments _arguments;
    private readonly RequestRouter _router = new();
    private readonly MakeupNotices _makeupNotices = new();
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _initialized;
    private volatile bool _loading;
    private volatile bool _shuttingDown;
    private volatile int _subscriptions = EngineEventSubscription.All;
    private int _inFlight;
    private string? _dataDirectory;
    private ObsRuntime? _runtime;
    private EngineSettings? _settings;
    private SceneCollection? _collection;
    private CollectionStore? _store;
    private EventBridge? _bridge;
    private VolumeMeters? _meters;
    private PreviewMemory? _previewMemory;
    private PreviewBufferWriter? _previewWriter;
    private PreviewRenderer? _renderer;
    private bool _previewActive = true;
    private StreamOutput? _stream;
    private RecordOutput? _recording;
    private TaskCompletionSource? _recordingStopped;
    private string? _recordingPath;
    private string? _streamServer;
    private string? _streamKey;
    private Task<int>? _cleanUp;
    private long _cpuSampleTimestamp;
    private TimeSpan _cpuSampleTime;
    private int _testReactivateRequests;

    public EngineSession(EngineChannel channel, EngineDispatcher dispatcher, EngineArguments arguments)
    {
        _channel = channel;
        _dispatcher = dispatcher;
        _arguments = arguments;
        _router.IsReady = () => _initialized && !_shuttingDown;
        _router.Mutated = MarkDirty;
        _router.FrameInterval = FrameInterval;
        _router.AddAsync(RequestRouter.BatchRequestType, _router.ExecuteBatchAsync, RouteFlags.Hidden);
        RegisterEngine();
        RegisterGeneral();
        RegisterConfig();
        RegisterScenes();
        RegisterInputs();
        RegisterSceneItems();
        RegisterFilters();
        RegisterProperties();
        RegisterSources();
        RegisterOutputs();
        RegisterTikTok();
        RegisterFrameFeed();
        channel.RequestReceived = request => _dispatcher.Post(_ => _ = HandleAsync(request), null);
        EngineLog.Current.EntryWritten += OnEngineLogEntry;
    }

    /// <summary>Completes once the app has asked the engine to shut down and the answer is on its way.</summary>
    public Task Finished => _finished.Task;

    internal RequestRouter Router => _router;

    private SceneCollection Collection => _collection ?? throw NotReady();

    private EngineSettings Settings => _settings ?? throw NotReady();

    private ObsRuntime Runtime => _runtime ?? throw NotReady();

    // --- Requests ------------------------------------------------------------------------------------------

    private async Task HandleAsync(EngineIncomingRequest request)
    {
        try
        {
            if (!_dispatcher.IsDispatcherThread)
            {
                // The dispatcher has stopped: libobs is gone or going.
                request.Fail(EngineStatus.NotReady, "The video engine is shutting down.");
                return;
            }

            if (request.Type == EngineProtocol.Shutdown)
            {
                await ShutdownAsync(request);
                return;
            }

            if (_shuttingDown)
            {
                request.Fail(EngineStatus.NotReady, "The video engine is shutting down.");
                return;
            }

            _inFlight++;
            RequestOutcome outcome;
            try
            {
                outcome = await _router.ExecuteAsync(request.Type, new RequestArgs(request.Data));
            }
            finally
            {
                _inFlight--;
            }

            if (outcome.Succeeded)
            {
                request.Reply(outcome.Data);
            }
            else
            {
                request.Fail(outcome.Code, outcome.Comment);
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, $"The request {request.Type} failed.", ex);
            if (!request.IsAnswered)
            {
                request.Fail(EngineStatus.RequestProcessingFailed, "The video engine couldn't do that.");
            }
        }
    }

    private async Task ShutdownAsync(EngineIncomingRequest request)
    {
        EngineLog.Current.EntryWritten -= OnEngineLogEntry;
        var leaks = await CleanUpAsync();
        request.Reply(new JsonObject { ["leaks"] = leaks });
        await _channel.DrainAsync(TimeSpan.FromSeconds(2));
        _finished.TrySetResult();
    }

    private static RequestFailure NotReady() => new(EngineStatus.NotReady, "The video engine isn't ready yet.");

    private TimeSpan FrameInterval()
    {
        if (_initialized)
        {
            var nanoseconds = Obs.obs_get_frame_interval_ns();
            if (nanoseconds > 0)
            {
                return TimeSpan.FromTicks((long)(nanoseconds / 100));
            }
        }

        return TimeSpan.FromSeconds(1.0 / 30);
    }

    // --- Events --------------------------------------------------------------------------------------------

    public bool Wants(string eventType) =>
        _initialized && !_loading && !_shuttingDown && EngineEventSubscription.Wants(_subscriptions, eventType);

    public void Emit(string eventType, JsonNode? data, bool droppable = false)
    {
        if (Wants(eventType))
        {
            _channel.SendEvent(eventType, data, droppable);
        }
    }

    public void Emit<TState>(string eventType, TState state, Action<Utf8JsonWriter, TState> writeData, bool droppable = false)
    {
        if (Wants(eventType))
        {
            _channel.SendEvent(eventType, state, writeData, droppable);
        }
    }

    public void MarkDirty()
    {
        if (!_loading && !_shuttingDown)
        {
            _store?.MarkDirty();
            RequestTikTokSync();
        }
    }

    public void SceneRenamed() => _collection?.NotifySceneListChanged();

    public void InputCreated(nint source)
    {
        _meters?.Add(source);
        FrameFeedInputCreated(source);
    }

    public void InputRemoved(string name) => ForgetFrameFeedInput(name);

    /// <summary>Builds the event's data only when the app wants the event.</summary>
    private void Raise(string eventType, Func<JsonNode?> build)
    {
        if (Wants(eventType))
        {
            _channel.SendEvent(eventType, build());
        }
    }

    /// <summary>Tells the app something she should know, in plain words.</summary>
    private void Notice(string level, string message)
    {
        EngineLog.Current.Write(level == NoticeError ? EngineLogLevel.Error : level == NoticeWarning ? EngineLogLevel.Warning : EngineLogLevel.Info,
            Category, message);
        if (!_shuttingDown)
        {
            _channel.SendEvent(EngineProtocol.NoticeEvent, new JsonObject { ["level"] = level, ["message"] = message });
        }
    }

    /// <summary>Tells the app something she should know, from a thread that is writing the log (which has the line already).</summary>
    private void SendNoticeLater(string level, string message)
    {
        _dispatcher.Post(_ =>
        {
            if (!_shuttingDown)
            {
                _channel.SendEvent(EngineProtocol.NoticeEvent, new JsonObject { ["level"] = level, ["message"] = message });
            }
        }, null);
    }

    private void OnEngineLogEntry(EngineLogLevel level, string category, string message)
    {
        if (_makeupNotices.For(level, category, message) is { } makeup)
        {
            SendNoticeLater(NoticeWarning, makeup);
            return;
        }

        if (GameCaptureLog.Read(message) is { } game)
        {
            SendSourceIssue(game.Source, GameCaptureLog.BlockedKind, cleared: game.Capturing);
            return;
        }

        if (!DShowDeviceBusyLog.IsBusyLine(message)) return;
        var source = DShowDeviceBusyLog.SourceName(message);
        if (string.IsNullOrWhiteSpace(source)) return;
        SendSourceIssue(source, "camera-busy", cleared: false);
    }

    /// <summary>Tells the app a source can't show (or, with <paramref name="cleared"/>, that it's working again).</summary>
    private void SendSourceIssue(string source, string kind, bool cleared)
    {
        _dispatcher.Post(_ =>
        {
            if (!_shuttingDown)
            {
                var data = new JsonObject
                {
                    ["sourceName"] = source,
                    ["kind"] = kind,
                };
                if (cleared)
                {
                    data["cleared"] = true;
                }

                _channel.SendEvent("StreamStudioSourceIssue", data);
            }
        }, null);
    }

    private void OnProgramChanged(nint scene)
    {
        MarkDirty();
        ShowTikTokProgram(scene);
        Raise("CurrentProgramSceneChanged", () => new JsonObject
        {
            ["sceneName"] = ObsObjects.Name(scene),
            ["sceneUuid"] = ObsObjects.Uuid(scene),
        });
    }

    private void OnPreviewChanged(nint scene)
    {
        if (_collection is { StudioMode: true } && _tiktokPreviewUuid is null)
        {
            _renderer?.SetSource(scene);
        }

        MarkDirty();
        if (scene != 0)
        {
            Raise("CurrentPreviewSceneChanged", () => new JsonObject
            {
                ["sceneName"] = ObsObjects.Name(scene),
                ["sceneUuid"] = ObsObjects.Uuid(scene),
            });
        }
    }

    private void OnStudioModeChanged(bool enabled)
    {
        if (!enabled && _tiktokPreviewUuid is null)
        {
            _renderer?.SetSource(0);
        }

        _settings?.SetStudioMode(enabled);
        MarkDirty();
        Raise("StudioModeStateChanged", () => new JsonObject { ["studioModeEnabled"] = enabled });
    }

    private void OnSceneListChanged()
    {
        MarkDirty();
        Raise("SceneListChanged", () => new JsonObject { ["scenes"] = Collection.SceneListJson() });
    }

    private void UpdateMeters() =>
        _meters?.SetEnabled(_initialized && (_subscriptions & EngineEventSubscription.InputVolumeMeters) != 0);

    // --- Shutting down -------------------------------------------------------------------------------------

    /// <summary>Stops the stream, saves the scenes and shuts libobs down. Safe to call more than once.</summary>
    /// <returns>How many libobs allocations leaked, or -1 when libobs wasn't running.</returns>
    internal Task<int> CleanUpAsync() => _cleanUp ??= CleanUpCoreAsync();

    private async Task<int> CleanUpCoreAsync()
    {
        var wasInitialized = _initialized;
        _shuttingDown = true;
        _initialized = false;
        var started = Stopwatch.GetTimestamp();

        // Requests that are waiting on libobs (a screenshot, a batch's sleep) finish before libobs goes away.
        while (_inFlight > 0 && Stopwatch.GetElapsedTime(started) < InFlightWait)
        {
            await Task.Delay(20);
        }

        if (_recording is { } recording)
        {
            recording.Stop();
            if (_recordingStopped is { } stopped)
            {
                try { await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { recording.Stop(force: true); }
            }
            _recording = null;
            recording.Dispose();
        }

        Step("stream", () =>
        {
            StopVertical();
            if (_stream is { } stream)
            {
                _stream = null;
                stream.Stop(force: true);
                stream.Dispose();
            }
        });
        Step("scenes", () =>
        {
            if (_store is { } store)
            {
                if (wasInitialized && store.IsDirty)
                {
                    store.SaveNow();
                }

                store.WaitForWrites(TimeSpan.FromSeconds(5));
                store.Dispose();
                _store = null;
            }
        });
        Step("settings", () => _settings?.Save());
        Step("meters", () =>
        {
            _meters?.Dispose();
            _meters = null;
        });
        Step("events", () => _bridge?.Stop());

        // Lets callbacks the bridge already posted run before the sources they name are freed.
        await Task.Yield();
        Step("events", () =>
        {
            _bridge?.Dispose();
            _bridge = null;
        });
        Step("camera window", DetachFrameFeed);
        Step("preview", DetachPreview);
        Step("tiktok", () =>
        {
            _tiktokPreviewTwin = 0;
            _verticalPicture.ReleaseAll();
        });
        Step("collection", () =>
        {
            _collection?.Dispose();
            _collection = null;
        });

        var leaks = -1;
        Step("libobs", () => leaks = _runtime is { Started: true } runtime ? runtime.Shutdown() : -1);
        EngineLog.Current.Info(Category, string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"The video engine shut down in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms ({leaks} leaks)."));
        return leaks;
    }

    private static void Step(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, $"Shutting down ({name}) failed.", ex);
        }
    }
}
