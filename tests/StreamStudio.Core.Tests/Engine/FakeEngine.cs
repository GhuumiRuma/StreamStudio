#pragma warning disable CS0067
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Core.Tools;
using StreamStudio.Engine.Contracts;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Tests.Engine;

/// <summary>How one fake engine process behaves.</summary>
internal sealed record FakeEnginePlan
{
    /// <summary>Exits with this code before opening the pipe (libobs missing, bad arguments, ...).</summary>
    public int? ExitBeforeConnect { get; init; }

    /// <summary>Never opens the pipe (and never exits by itself).</summary>
    public bool NeverConnect { get; init; }

    /// <summary>Answers EngineInitialize with this error.</summary>
    public (int Code, string Comment)? FailInitialize { get; init; }

    /// <summary>Exits with this code instead of answering EngineInitialize.</summary>
    public int? CrashDuringInitialize { get; init; }

    /// <summary>Never answers EngineInitialize.</summary>
    public bool NeverAnswerInitialize { get; init; }

    public bool CreatedDefaultCollection { get; init; }

    public string? FromBackup { get; init; }

    public IReadOnlyList<string> Notices { get; init; } = [];

    public string VideoEncoder { get; init; } = "obs_x264";

    /// <summary>A hung engine: doesn't answer EngineShutdown and doesn't exit when the pipe closes.</summary>
    public bool Hang { get; init; }

    /// <summary>StartStream fails with this comment.</summary>
    public string? StartStreamFailure { get; init; }

    /// <summary>EngineAttachPreview fails with this comment.</summary>
    public string? AttachPreviewFailure { get; init; }

    /// <summary>EngineStartFrameFeed fails with this comment.</summary>
    public string? StartFrameFeedFailure { get; init; }

    /// <summary>Whether the camera window's input is one of its sources (asked each time); null finds every one.</summary>
    public Func<string, bool>? FindsFrameFeedSource { get; init; }

    /// <summary>The headphones EngineGetDevices lists for listening in, after "Default".</summary>
    public IReadOnlyList<(string Id, string Name)> MonitoringDevices { get; init; } = [];

    /// <summary>Sources and filters the engine reports as needing a plugin it doesn't load.</summary>
    public IReadOnlyList<(string Source, string Kind, string? Filter)> Unsupported { get; init; } = [];

    /// <summary>What EngineGetDevices lists for cameras, microphones and speakers (by kind); other kinds fail.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<(string Id, string Name)>> Devices { get; init; } =
        new Dictionary<string, IReadOnlyList<(string Id, string Name)>>();

    /// <summary>Answers a request before anything else does; null leaves it to the rest of the fake.</summary>
    public Func<string, JsonElement, (bool Ok, int Code, string? Comment, JsonNode? Response)?>? Extra { get; init; }
}

/// <summary>Starts in-process fake engines that speak the real pipe protocol (no libobs, no child process).</summary>
internal sealed class FakeEngineLauncher : IEngineProcessLauncher
{
    private readonly object _gate = new();
    private readonly Queue<FakeEnginePlan> _plans = new();
    private readonly List<FakeEngineProcess> _started = [];

    /// <summary>Used once the queued plans run out.</summary>
    public FakeEnginePlan DefaultPlan { get; set; } = new();

    /// <summary>Answers obs-websocket requests like OBS would; without it only stream requests are answered.</summary>
    public FakeObsServer? Obs { get; set; }

    public IReadOnlyList<FakeEngineProcess> Started { get { lock (_gate) return [.. _started]; } }

    public FakeEngineProcess? Latest { get { lock (_gate) return _started.Count == 0 ? null : _started[^1]; } }

    public void Enqueue(params FakeEnginePlan[] plans)
    {
        lock (_gate)
        {
            foreach (var plan in plans)
            {
                _plans.Enqueue(plan);
            }
        }
    }

    public IEngineProcess Start(EngineLaunch launch)
    {
        FakeEngineProcess process;
        lock (_gate)
        {
            var plan = _plans.Count > 0 ? _plans.Dequeue() : DefaultPlan;
            process = new FakeEngineProcess(launch, plan, Obs);
            _started.Add(process);
        }

        process.Run();
        return process;
    }
}

/// <summary>
/// One fake engine. Like the real one it reports its exit before its end of the pipe breaks, exits 0 when the pipe
/// closes, and sends StreamStateChanged after answering StartStream/StopStream (filtered by its event subscriptions).
/// </summary>
internal sealed class FakeEngineProcess : IEngineProcess
{
    private readonly FakeEnginePlan _plan;
    private readonly FakeObsServer? _obs;
    private readonly object _gate = new();
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<(string Type, JsonElement Data)> _requests = [];
    private readonly List<(string Type, JsonElement Data)> _handled = [];
    private readonly List<int> _subscriptionChanges = [];
    private readonly List<(string Type, JsonObject Data)> _queuedEvents = [];
    private readonly List<long> _closedHandles = [];
    private EngineChannel? _channel;
    private int _exitCode;
    private int _subscriptions;
    private int _previewAttaches;
    private int _previewActive = -1;
    private int _frameFeedStarts;
    private int _frameFeedChanges;
    private int _frameFeedStops;
    private int _handleCopies;
    private volatile bool _streaming;
    private volatile bool _killed;
    private volatile bool _disposed;
    private volatile bool _shutdownRequested;
    private JsonElement? _initializeData;
    private (string Id, string Name) _monitoring = ("default", "Default");

    public FakeEngineProcess(EngineLaunch launch, FakeEnginePlan plan, FakeObsServer? obs)
    {
        Launch = launch;
        _plan = plan;
        _obs = obs;
    }

    public EngineLaunch Launch { get; }

    public string ErrorTail { get; set; } = "";

    public FakeEnginePlan Plan => _plan;

    // The pipe checks the process at each end; both ends are this test process.
    public int Id => Environment.ProcessId;

    public bool HasExited => _exited.Task.IsCompleted;

    public int? ExitCode { get { lock (_gate) return HasExited ? _exitCode : null; } }

    public bool Killed => _killed;

    public bool Disposed => _disposed;

    public bool ShutdownRequested => _shutdownRequested;

    public bool Streaming => _streaming;

    /// <summary>How many times the app shared the preview's memory with it.</summary>
    public int PreviewAttaches => Volatile.Read(ref _previewAttaches);

    /// <summary>What the last EngineSetPreviewActive said: true, false, or null if it never came.</summary>
    public bool? PreviewActive => Volatile.Read(ref _previewActive) switch { 1 => true, 0 => false, _ => null };

    /// <summary>How many times the app shared the camera window's memory with it (refused ones don't count).</summary>
    public int FrameFeedStarts => Volatile.Read(ref _frameFeedStarts);

    /// <summary>How many EngineSetFrameFeed it received.</summary>
    public int FrameFeedChanges => Volatile.Read(ref _frameFeedChanges);

    /// <summary>How many EngineStopFrameFeed it received.</summary>
    public int FrameFeedStops => Volatile.Read(ref _frameFeedStops);

    /// <summary>Called as each handle is copied into it, with how many have been (1 for the first); throwing fails that copy.</summary>
    public Action<int>? CopyingHandle { get; set; }

    /// <summary>Copies of handles the app closed in it again, because it couldn't hand them over.</summary>
    public IReadOnlyList<long> ClosedHandles { get { lock (_gate) return [.. _closedHandles]; } }

    /// <summary>Where "listen in" plays now (EngineSetMonitoringDevice changes it).</summary>
    public (string Id, string Name) Monitoring { get { lock (_gate) return _monitoring; } }

    /// <summary>Completes once it has opened its end of the pipe.</summary>
    public Task Connected => _connected.Task;

    public Task Exited => _exited.Task;

    public JsonElement? InitializeData { get { lock (_gate) return _initializeData; } }

    /// <summary>The event categories it sends now.</summary>
    public int Subscriptions => Volatile.Read(ref _subscriptions);

    /// <summary>Each EngineSetEventSubscriptions it received.</summary>
    public IReadOnlyList<int> SubscriptionChanges { get { lock (_gate) return [.. _subscriptionChanges]; } }

    /// <summary>Every request it received, in order (a batch counts once, as RequestBatch).</summary>
    public IReadOnlyList<string> RequestTypes { get { lock (_gate) return _requests.Select(r => r.Type).ToArray(); } }

    /// <summary>Every obs-websocket request it handled, including each one inside a batch.</summary>
    public IReadOnlyList<string> HandledTypes { get { lock (_gate) return _handled.Select(r => r.Type).ToArray(); } }

    public JsonElement? LastHandled(string type)
    {
        lock (_gate)
        {
            for (var i = _handled.Count - 1; i >= 0; i--)
            {
                if (_handled[i].Type == type)
                {
                    return _handled[i].Data;
                }
            }

            return null;
        }
    }

    public Task WaitForExitAsync(CancellationToken cancellationToken) => _exited.Task.WaitAsync(cancellationToken);

    public void Kill()
    {
        _killed = true;
        Exit(-1);
    }

    public long DuplicateHandleInto(IntPtr handle)
    {
        var copies = Interlocked.Increment(ref _handleCopies);
        CopyingHandle?.Invoke(copies);
        return handle.ToInt64();
    }

    public void CloseHandleIn(long handle)
    {
        lock (_gate) _closedHandles.Add(handle);
    }

    public void Dispose() => _disposed = true;

    public void Crash(int exitCode = EngineExitCodes.Crashed) => Exit(exitCode);

    /// <summary>Ends it: the exit code first, then its end of the pipe (Windows reports an exit before the pipe breaks).</summary>
    public void Exit(int exitCode)
    {
        EngineChannel? channel;
        lock (_gate)
        {
            if (!_exited.Task.IsCompleted)
            {
                _exitCode = exitCode;
                _exited.TrySetResult();
            }

            channel = _channel;
        }

        channel?.Close();
    }

    /// <summary>Sends an event the way the engine would (dropped unless subscribed; Engine* events always go).</summary>
    public bool SendEvent(string type, JsonObject? data = null)
    {
        EngineChannel? channel;
        lock (_gate) channel = _channel;
        return channel is not null && EngineEventSubscription.Wants(Subscriptions, type) && channel.SendEvent(type, data ?? new JsonObject());
    }

    internal void Run() => _ = Task.Run(RunAsync);

    private async Task RunAsync()
    {
        if (_plan.ExitBeforeConnect is { } code)
        {
            Exit(code);
            return;
        }

        if (_plan.NeverConnect)
        {
            return;
        }

        const string PipeArgument = "--ss-pipe=";
        var pipeName = Launch.Arguments.FirstOrDefault(a => a.StartsWith(PipeArgument, StringComparison.Ordinal))?[PipeArgument.Length..];
        if (string.IsNullOrEmpty(pipeName))
        {
            Exit(EngineExitCodes.BadArguments);
            return;
        }

        Stream stream;
        try
        {
            stream = await EnginePipe.ConnectAsync(pipeName, Environment.ProcessId, TimeSpan.FromSeconds(10), CancellationToken.None);
        }
        catch (Exception)
        {
            Exit(EngineExitCodes.IpcFailed);
            return;
        }

        var channel = new EngineChannel(stream) { RequestReceived = OnRequest };
        channel.Closed += _ =>
        {
            if (!_plan.Hang)
            {
                Exit(EngineExitCodes.Ok);
            }
        };
        bool exitedAlready;
        lock (_gate)
        {
            _channel = channel;
            exitedAlready = HasExited;
        }

        if (exitedAlready)
        {
            channel.Close();
            return;
        }

        channel.Start();
        _connected.TrySetResult();
    }

    private void OnRequest(EngineIncomingRequest request)
    {
        lock (_gate) _requests.Add((request.Type, request.Data));
        switch (request.Type)
        {
            case EngineProtocol.Initialize:
                OnInitialize(request);
                return;
            case EngineProtocol.Shutdown:
                OnShutdown(request);
                return;
            case EngineProtocol.SetEventSubscriptions:
                {
                    var bits = request.Data.TryGetProperty("eventSubscriptions", out var s) && s.TryGetInt32(out var value) ? value : EngineEventSubscription.None;
                    lock (_gate)
                    {
                        Volatile.Write(ref _subscriptions, bits);
                        _subscriptionChanges.Add(bits);
                    }

                    request.Reply();
                    return;
                }

            case "RequestBatch":
                OnBatch(request);
                FlushEvents();
                return;
            default:
                {
                    var (ok, code, comment, response) = Handle(request.Type, request.Data);
                    if (ok)
                    {
                        request.Reply(response);
                    }
                    else
                    {
                        request.Fail(code, comment);
                    }

                    FlushEvents();
                    return;
                }
        }
    }

    private void OnInitialize(EngineIncomingRequest request)
    {
        lock (_gate)
        {
            _initializeData = request.Data;
            Volatile.Write(ref _subscriptions, request.Data.TryGetProperty("eventSubscriptions", out var s) && s.TryGetInt32(out var bits) ? bits : EngineEventSubscription.None);
        }

        if (_plan.CrashDuringInitialize is { } code)
        {
            Exit(code);
            return;
        }

        if (_plan.NeverAnswerInitialize)
        {
            return;
        }

        if (_plan.FailInitialize is { } failure)
        {
            request.Fail(failure.Code, failure.Comment);
            return;
        }

        var collection = new JsonObject { ["createdDefault"] = _plan.CreatedDefaultCollection, ["scenes"] = 1, ["inputs"] = 0 };
        if (_plan.FromBackup is { } backup)
        {
            collection["fromBackup"] = backup;
        }

        if (_plan.Unsupported.Count > 0)
        {
            var unsupported = new JsonArray();
            foreach (var (source, kind, filter) in _plan.Unsupported)
            {
                unsupported.Add((JsonNode)new JsonObject { ["source"] = source, ["kind"] = kind, ["filter"] = filter });
            }

            collection["unsupported"] = unsupported;
        }

        var notices = new JsonArray();
        foreach (var notice in _plan.Notices)
        {
            notices.Add((JsonNode?)notice);
        }

        request.Reply(new JsonObject
        {
            ["obsVersion"] = "32.2.2",
            ["videoEncoder"] = _plan.VideoEncoder,
            ["nvencAvailable"] = false,
            ["collection"] = collection,
            ["notices"] = notices,
            ["modules"] = new JsonArray(),
        });
    }

    private void OnShutdown(EngineIncomingRequest request)
    {
        _shutdownRequested = true;
        if (_plan.Hang)
        {
            return;
        }

        request.Reply(new JsonObject { ["leaks"] = 0 });
        EngineChannel? channel;
        lock (_gate) channel = _channel;
        _ = Task.Run(async () =>
        {
            if (channel is not null)
            {
                await channel.DrainAsync(TimeSpan.FromSeconds(2));
            }

            Exit(EngineExitCodes.Ok);
        });
    }

    private void OnBatch(EngineIncomingRequest request)
    {
        var halt = request.Data.TryGetProperty("haltOnFailure", out var h) && h.ValueKind == JsonValueKind.True;
        var results = new JsonArray();
        if (request.Data.TryGetProperty("requests", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                var type = item.GetProperty("requestType").GetString()!;
                var id = item.TryGetProperty("requestId", out var rid) && rid.ValueKind == JsonValueKind.String ? rid.GetString() : null;
                var data = item.TryGetProperty("requestData", out var rd) && rd.ValueKind == JsonValueKind.Object ? rd : EngineMessages.EmptyObject;
                var (ok, code, comment, response) = Handle(type, data);
                var status = new JsonObject { ["result"] = ok, ["code"] = ok ? EngineStatus.Success : code };
                if (comment is not null)
                {
                    status["comment"] = comment;
                }

                var result = new JsonObject { ["requestType"] = type, ["requestId"] = id, ["requestStatus"] = status };
                if (ok && response is not null)
                {
                    result["responseData"] = response;
                }

                results.Add((JsonNode)result);
                if (!ok && halt)
                {
                    break;
                }
            }
        }

        request.Reply(new JsonObject { ["results"] = results });
    }

    private (bool Ok, int Code, string? Comment, JsonNode? Response) Handle(string type, JsonElement data)
    {
        lock (_gate) _handled.Add((type, data));
        if (_plan.Extra?.Invoke(type, data) is { } extra)
        {
            return extra;
        }

        if (type == "StartStream" && _plan.StartStreamFailure is { } failure)
        {
            return (false, EngineStatus.ResourceActionFailed, failure, null);
        }

        if (type == EngineProtocol.AttachPreview)
        {
            if (_plan.AttachPreviewFailure is { } attachFailure) return (false, EngineStatus.InvalidRequestField, attachFailure, null);
            Interlocked.Increment(ref _previewAttaches);
            return (true, EngineStatus.Success, null, new JsonObject { ["width"] = 960, ["height"] = 540 });
        }

        if (type == EngineProtocol.SetPreviewActive)
        {
            Volatile.Write(ref _previewActive, data.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.True ? 1 : 0);
            return (true, EngineStatus.Success, null, null);
        }

        if (type is EngineProtocol.StartFrameFeed or EngineProtocol.SetFrameFeed)
        {
            if (type == EngineProtocol.StartFrameFeed)
            {
                if (_plan.StartFrameFeedFailure is { } feedFailure) return (false, EngineStatus.InvalidRequestField, feedFailure, null);
                Interlocked.Increment(ref _frameFeedStarts);
            }
            else
            {
                Interlocked.Increment(ref _frameFeedChanges);
            }

            var found = !data.TryGetProperty("sourceName", out var source)
                || source.ValueKind != JsonValueKind.String
                || _plan.FindsFrameFeedSource?.Invoke(source.GetString()!) != false;
            return (true, EngineStatus.Success, null, new JsonObject { ["found"] = found });
        }

        if (type == EngineProtocol.StopFrameFeed)
        {
            Interlocked.Increment(ref _frameFeedStops);
            return (true, EngineStatus.Success, null, null);
        }

        if (type is EngineProtocol.GetDevices or EngineProtocol.GetMonitoringDevice or EngineProtocol.SetMonitoringDevice)
        {
            return HandleHeadphones(type, data);
        }

        (bool Ok, int Code, string? Comment, JsonNode? Response) result = _obs is not null
            ? _obs.HandleFromEngine(type, data)
            : type switch
            {
                "StartStream" or "StopStream" => (true, EngineStatus.Success, null, null),
                "GetStreamStatus" => (true, EngineStatus.Success, null, new JsonObject { ["outputActive"] = _streaming }),
                _ => (false, EngineStatus.UnknownRequestType, $"The fake engine doesn't handle {type}.", null),
            };

        if (result.Ok && type is "StartStream" or "StopStream")
        {
            var active = type == "StartStream";
            _streaming = active;
            lock (_gate)
            {
                _queuedEvents.Add(("StreamStateChanged", new JsonObject
                {
                    ["outputActive"] = active,
                    ["outputState"] = active ? "OBS_WEBSOCKET_OUTPUT_STARTED" : "OBS_WEBSOCKET_OUTPUT_STOPPED",
                }));
            }
        }

        return result;
    }

    // Like the real engine: "Default" first; switching to a device it can't see fails.
    private (bool Ok, int Code, string? Comment, JsonNode? Response) HandleHeadphones(string type, JsonElement data)
    {
        if (type == EngineProtocol.GetDevices)
        {
            var kind = data.TryGetProperty("kind", out var k) ? k.GetString() : null;
            if (kind is not null && _plan.Devices.TryGetValue(kind, out var listed))
            {
                var found = new JsonArray();
                foreach (var (id, name) in listed)
                {
                    found.Add((JsonNode)new JsonObject { ["name"] = name, ["id"] = id });
                }

                return (true, EngineStatus.Success, null, new JsonObject { ["kind"] = kind, ["devices"] = found });
            }

            if (kind != EngineProtocol.DeviceKinds.Monitoring)
            {
                return (false, EngineStatus.InvalidRequestField, "The fake engine lists only headphones.", null);
            }

            var devices = new JsonArray { new JsonObject { ["name"] = "Default", ["id"] = "default" } };
            foreach (var (id, name) in _plan.MonitoringDevices)
            {
                devices.Add((JsonNode)new JsonObject { ["name"] = name, ["id"] = id });
            }

            return (true, EngineStatus.Success, null, new JsonObject { ["kind"] = kind, ["devices"] = devices });
        }

        if (type == EngineProtocol.GetMonitoringDevice)
        {
            var (id, name) = Monitoring;
            return (true, EngineStatus.Success, null, new JsonObject { ["deviceName"] = name, ["deviceId"] = id });
        }

        var wanted = data.TryGetProperty("deviceId", out var d) ? d.GetString() ?? "" : "";
        var known = wanted == "default" ? ("default", "Default") : _plan.MonitoringDevices.FirstOrDefault(m => m.Id == wanted);
        if (known.Item1 is null)
        {
            return (false, EngineStatus.ResourceActionFailed, "Stream Studio couldn't switch listening in to those headphones.", null);
        }

        lock (_gate) _monitoring = (known.Item1, data.TryGetProperty("deviceName", out var n) ? n.GetString() ?? known.Item2 : known.Item2);
        return (true, EngineStatus.Success, null, null);
    }

    /// <summary>Sends the events a request caused, after its answer (like libobs signals arriving after the call returns).</summary>
    private void FlushEvents()
    {
        List<(string Type, JsonObject Data)> events;
        lock (_gate)
        {
            events = [.. _queuedEvents];
            _queuedEvents.Clear();
        }

        foreach (var (type, data) in events)
        {
            SendEvent(type, data);
        }
    }
}

/// <summary>The tools manager as the supervisor sees it: where the OBS runtime is, and the download state.</summary>
internal sealed class FakeEngineTools : IToolsManager
{
    public string? MediaMtxPath => null;
    public string? FfmpegPath => null;
    public string? FfprobePath => null;
    public bool IsReady => true;
    public string? EngineRuntimeDirectory { get; set; } = @"C:\fake\obs-runtime";
    public ToolsStatus Status { get; set; } = new(ToolsState.Ready, null, null, false, null) { EngineState = ToolsState.Ready, EngineVersion = "32.2.2" };
    public IReadOnlyList<ToolLicense> Licenses => [];
    public event EventHandler? Changed;
    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>What InstallEngineAsync does (by default nothing, as when it's already installed).</summary>
    public Func<IProgress<ToolInstallProgress>?, Task>? OnInstallEngine { get; set; }

    public int InstallEngineCalls { get; private set; }

    public Task InstallEngineAsync(IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        InstallEngineCalls++;
        return OnInstallEngine?.Invoke(progress) ?? Task.CompletedTask;
    }
    public Task InstallAsync(IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task ImportZipAsync(string zipPath, IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<CustomFfmpegCheck> SetCustomFfmpegAsync(string? ffmpegPath, CancellationToken cancellationToken = default) => Task.FromResult(new CustomFfmpegCheck(false, null, []));
    public IReadOnlyList<string> FindFfmpegCandidates() => [];

    /// <summary>What EnsureGameCaptureFilesAsync does (by default: the files are already there).</summary>
    public Func<bool, CancellationToken, Task<bool>>? OnEnsureGameCaptureFiles { get; set; }

    private int _ensureGameCaptureCalls;

    public int EnsureGameCaptureCalls => Volatile.Read(ref _ensureGameCaptureCalls);

    public Task<bool> EnsureGameCaptureFilesAsync(bool allowFullDownload = false, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _ensureGameCaptureCalls);
        return OnEnsureGameCaptureFiles?.Invoke(allowFullDownload, cancellationToken) ?? Task.FromResult(true);
    }
}

/// <summary>Skips copying the engine next to obs.dll; can fail the way the real one does.</summary>
internal sealed class FakeHostFiles : IEngineHostFiles
{
    private int _calls;

    public Exception? Failure { get; set; }

    public int Calls => Volatile.Read(ref _calls);

    public EngineLaunchTarget Prepare(string runtimeDirectory)
    {
        Interlocked.Increment(ref _calls);
        if (Failure is { } failure)
        {
            throw failure;
        }

        var bin = Path.Combine(runtimeDirectory, "bin", "64bit");
        return new EngineLaunchTarget(Path.Combine(bin, EngineHostFiles.ExecutableName), bin);
    }
}

/// <summary>Keeps every log line (with its exception) so tests can check nothing secret was written.</summary>
internal class CaptureLogger : ILogger
{
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages { get { lock (_messages) return [.. _messages]; } }

    public string AllText => string.Join(Environment.NewLine, Messages);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var line = $"{logLevel}: {formatter(state, exception)}";
        if (exception is not null)
        {
            line += Environment.NewLine + exception;
        }

        lock (_messages) _messages.Add(line);
    }
}

internal sealed class CaptureLogger<T> : CaptureLogger, ILogger<T>
{
}
