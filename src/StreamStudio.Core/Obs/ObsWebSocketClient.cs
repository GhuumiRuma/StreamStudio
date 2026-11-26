using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Obs.Requests;

namespace StreamStudio.Core.Obs;

internal sealed class ObsWebSocketOptions
{
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan AutoConnectRetryDelay { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan ConnectedRefreshInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Whether a host is this PC (tests treat a fake OBS on 127.0.0.1 as one on another computer).</summary>
    public Func<string?, bool> IsLocalHost { get; set; } = ObsProcessManager.IsLocalHost;
}

internal enum ObsConnectFailureKind { Unreachable, WrongPassword, PasswordRequired, RpcMismatch, Other, EngineUnavailable }

internal sealed class ObsConnectException(ObsConnectFailureKind kind, Exception? inner = null) : Exception(kind.ToString(), inner)
{
    public ObsConnectFailureKind Kind { get; } = kind;
}

internal sealed class ObsWebSocketClient : IObsTransport
{
    private const int ReceiveBufferBytes = 8192;
    private const int MaxKeptReceiveBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement s_emptyObject = ParseEmptyObject();
    private readonly ClientWebSocket _socket;
    private readonly ILogger _logger;
    private readonly ObsWebSocketOptions _options;
    private readonly ConcurrentDictionary<string, PendingRequest> _pending = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    // ClientWebSocket allows only one SendAsync at a time; requests come from several threads (refresh, UI, preview).
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _reidentifyLock = new(1, 1);
    private TaskCompletionSource? _reidentified;
    private Task? _receiveTask;
    private int _requestId;
    private volatile bool _closed;
    private volatile int _eventSubscriptions = ObsEventSubscriptions.Legacy;

    // Each whole message is read into this and parsed in place (see ReceiveDocumentAsync).
    private byte[] _receiveBuffer = new byte[ReceiveBufferBytes];

    public ObsWebSocketClient(ILogger logger, ObsWebSocketOptions? options = null)
    {
        _logger = logger;
        _options = options ?? new ObsWebSocketOptions();
        _socket = new ClientWebSocket();
    }

    public event EventHandler<ObsEvent>? EventReceived;
    public event EventHandler? Disconnected;

    /// <summary>True once the receive loop has ended; set before pending requests fail and <see cref="Disconnected"/> is raised.</summary>
    public bool IsClosed => _closed;

    public bool IsBuiltInEngine => false;

    /// <summary>Set by <see cref="ConnectAsync"/> from the host: true unless OBS runs on this PC.</summary>
    public bool IsOnAnotherComputer { get; private set; }

    /// <summary>Why a request wasn't sent to OBS on another computer.</summary>
    internal const string StaysOnThatComputerComment = "Stream Studio doesn't read OBS's stream settings from another computer, because they include your stream key.";

    /// <summary>Requests never sent to OBS on another computer: OBS's answer includes her real stream key.</summary>
    internal static bool StaysOnThatComputer(string requestType) => string.Equals(requestType, "GetStreamServiceSettings", StringComparison.Ordinal);

    /// <summary>The event categories sent in Identify (set before <see cref="ConnectAsync"/>) or the last successful Reidentify.</summary>
    public int EventSubscriptions
    {
        get => _eventSubscriptions;
        set => _eventSubscriptions = value;
    }

    public static string ComputeAuthentication(string password, string salt, string challenge)
    {
        var secretBytes = SHA256.HashData(Encoding.UTF8.GetBytes(password + salt));
        var secret = Convert.ToBase64String(secretBytes);
        var authBytes = SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge));
        return Convert.ToBase64String(authBytes);
    }

    public async Task ConnectAsync(string host, int port, string? password, CancellationToken cancellationToken)
    {
        IsOnAnotherComputer = !_options.IsLocalHost(host);
        using var connectTimeout = new CancellationTokenSource(_options.ConnectTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connectTimeout.Token);
        try
        {
            await _socket.ConnectAsync(new Uri($"ws://{host}:{port}"), linked.Token).ConfigureAwait(false);
            var identify = new JsonObject
            {
                ["rpcVersion"] = 1,
                ["eventSubscriptions"] = _eventSubscriptions,
            };

            // Each message is parsed in the receive buffer, so it's finished with before the next one is read.
            using (var hello = await ReceiveDocumentAsync(linked.Token).ConfigureAwait(false))
            {
                if (!hello.RootElement.TryGetProperty("op", out var op) || op.GetInt32() != 0 || !hello.RootElement.TryGetProperty("d", out var data))
                {
                    throw new ObsConnectException(ObsConnectFailureKind.Other);
                }

                if (data.TryGetProperty("authentication", out var authentication))
                {
                    if (string.IsNullOrWhiteSpace(password))
                    {
                        throw new ObsConnectException(ObsConnectFailureKind.PasswordRequired);
                    }

                    identify["authentication"] = ComputeAuthentication(
                        password,
                        authentication.GetProperty("salt").GetString() ?? string.Empty,
                        authentication.GetProperty("challenge").GetString() ?? string.Empty);
                }
            }

            await SendAsync(new JsonObject { ["op"] = 1, ["d"] = identify }, linked.Token).ConfigureAwait(false);
            using var identified = await ReceiveDocumentAsync(linked.Token).ConfigureAwait(false);
            if (!identified.RootElement.TryGetProperty("op", out var identifiedOp) || identifiedOp.GetInt32() != 2)
            {
                throw new ObsConnectException(ObsConnectFailureKind.Other);
            }

            _receiveTask = Task.Run(ReceiveLoopAsync);
        }
        catch (ObsConnectException) { throw; }
        catch (AuthenticationException ex) { throw new ObsConnectException(ObsConnectFailureKind.WrongPassword, ex); }
        catch (NotSupportedException ex) { throw new ObsConnectException(ObsConnectFailureKind.RpcMismatch, ex); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new ObsConnectException(ObsConnectFailureKind.Unreachable); }
        catch (WebSocketException ex) { throw new ObsConnectException(ObsConnectFailureKind.Unreachable, ex); }
        catch (Exception ex) { throw new ObsConnectException(ObsConnectFailureKind.Other, ex); }
    }

    public async Task<JsonElement> RequestAsync(string requestType, JsonObject? requestData = null, CancellationToken cancellationToken = default)
    {
        if (IsOnAnotherComputer && StaysOnThatComputer(requestType))
        {
            throw new ObsRequestException(requestType, ObsRequestException.NotSentToAnotherComputer, StaysOnThatComputerComment);
        }

        var id = Interlocked.Increment(ref _requestId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var pending = new PendingRequest(requestType);
        if (!_pending.TryAdd(id, pending)) throw new InvalidOperationException("Duplicate OBS request id.");

        await SendAsync(new JsonObject
        {
            ["op"] = 6,
            ["d"] = new JsonObject
            {
                ["requestType"] = requestType,
                ["requestId"] = id,
                ["requestData"] = requestData ?? new JsonObject(),
            },
        }, cancellationToken).ConfigureAwait(false);

        var timeoutTask = Task.Delay(_options.RequestTimeout, cancellationToken);
        var completed = await Task.WhenAny(pending.Task, timeoutTask).ConfigureAwait(false);
        try
        {
            if (completed == timeoutTask)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"OBS did not answer {requestType} in time.");
            }

            return await pending.Task.ConfigureAwait(false);
        }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>
    /// Sends several requests in one message (op 8) and returns one result per request, in order. Failed requests
    /// don't throw; their <see cref="ObsBatchResult.Success"/> is false. With <paramref name="haltOnFailure"/>, OBS stops
    /// at the first failure and the remaining requests are missing from the answer (reported as failed here).
    /// </summary>
    public Task<IReadOnlyList<ObsBatchResult>> RequestBatchAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default) =>
        BatchAsync(requests, haltOnFailure, 0, cancellationToken);

    public Task<IReadOnlyList<ObsBatchResult>> RequestBatchInOneFrameAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default) =>
        BatchAsync(requests, haltOnFailure, 1, cancellationToken);

    private async Task<IReadOnlyList<ObsBatchResult>> BatchAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure, int executionType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0) return [];
        if (IsOnAnotherComputer && requests.Any(r => StaysOnThatComputer(r.RequestType)))
        {
            return await RequestBatchWithoutKeptAsync(requests, haltOnFailure, executionType, cancellationToken).ConfigureAwait(false);
        }

        var id = Interlocked.Increment(ref _requestId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var pending = new PendingRequest("RequestBatch");
        if (!_pending.TryAdd(id, pending)) throw new InvalidOperationException("Duplicate OBS request id.");
        var array = ObsBatch.BuildRequests(requests);

        try
        {
            await SendAsync(new JsonObject
            {
                ["op"] = 8,
                ["d"] = new JsonObject { ["requestId"] = id, ["haltOnFailure"] = haltOnFailure, ["executionType"] = executionType, ["requests"] = array },
            }, cancellationToken).ConfigureAwait(false);

            var timeoutTask = Task.Delay(_options.RequestTimeout, cancellationToken);
            var completed = await Task.WhenAny(pending.Task, timeoutTask).ConfigureAwait(false);
            if (completed == timeoutTask)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("OBS did not answer a batch of requests in time.");
            }

            var response = await pending.Task.ConfigureAwait(false);
            return ObsBatch.ParseResults(requests, response, "OBS skipped this request.");
        }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>
    /// A batch for OBS on another computer that includes requests that stay there: those fail without being sent, and
    /// the rest go out as before (with <paramref name="haltOnFailure"/>, only the ones before the first kept request).
    /// </summary>
    private async Task<IReadOnlyList<ObsBatchResult>> RequestBatchWithoutKeptAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure, int executionType, CancellationToken cancellationToken)
    {
        var firstKept = -1;
        var sent = new List<int>(requests.Count);
        for (var i = 0; i < requests.Count; i++)
        {
            if (StaysOnThatComputer(requests[i].RequestType))
            {
                if (firstKept < 0) firstKept = i;
            }
            else if (!haltOnFailure || firstKept < 0)
            {
                sent.Add(i);
            }
        }

        var results = new ObsBatchResult[requests.Count];
        if (sent.Count > 0)
        {
            var answered = await BatchAsync(sent.Select(i => requests[i]).ToArray(), haltOnFailure, executionType, cancellationToken).ConfigureAwait(false);
            for (var j = 0; j < sent.Count; j++) results[sent[j]] = answered[j];
        }

        for (var i = 0; i < results.Length; i++)
        {
            results[i] ??= StaysOnThatComputer(requests[i].RequestType)
                ? new ObsBatchResult(requests[i].RequestType, false, ObsRequestException.NotSentToAnotherComputer, StaysOnThatComputerComment, ObsBatch.EmptyObject())
                : new ObsBatchResult(requests[i].RequestType, false, 0, "OBS skipped this request.", ObsBatch.EmptyObject());
        }

        return results;
    }

    /// <summary>Changes which events OBS sends (op 3) and waits for OBS to confirm (op 2).</summary>
    public async Task ReidentifyAsync(int eventSubscriptions, CancellationToken cancellationToken = default)
    {
        await _reidentifyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _reidentified, confirmed);
            if (_closed) throw new WebSocketException("OBS connection closed.");
            await SendAsync(new JsonObject { ["op"] = 3, ["d"] = new JsonObject { ["eventSubscriptions"] = eventSubscriptions } }, cancellationToken).ConfigureAwait(false);
            var timeoutTask = Task.Delay(_options.RequestTimeout, cancellationToken);
            var completed = await Task.WhenAny(confirmed.Task, timeoutTask).ConfigureAwait(false);
            if (completed == timeoutTask)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("OBS did not confirm the event subscription change in time.");
            }

            await confirmed.Task.ConfigureAwait(false);
            _eventSubscriptions = eventSubscriptions;
        }
        finally
        {
            Volatile.Write(ref _reidentified, null);
            _reidentifyLock.Release();
        }
    }

    private static JsonElement EmptyObject() => s_emptyObject;

    private static JsonElement ParseEmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    public async Task CloseAsync()
    {
        _stop.Cancel();
        if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try { await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false); }
            catch (WebSocketException) { }
            catch (OperationCanceledException) { }
        }
    }

    private async Task ReceiveLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                using var document = await ReceiveDocumentAsync(_stop.Token).ConfigureAwait(false);
                try { Dispatch(document.RootElement); }
                catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or JsonException)
                {
                    _logger.LogDebug(ex, "Ignoring malformed OBS WebSocket message.");
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { _logger.LogDebug(ex, "OBS WebSocket receive loop stopped."); }
        finally
        {
            _closed = true;
            foreach (var item in _pending) item.Value.TryException(new WebSocketException("OBS connection closed."));
            Volatile.Read(ref _reidentified)?.TrySetException(new WebSocketException("OBS connection closed."));
            Disconnected?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Dispatch(JsonElement root)
    {
        if (!root.TryGetProperty("op", out var opElement) || !opElement.TryGetInt32(out var op) || !root.TryGetProperty("d", out var data)) return;
        if (op == 7)
        {
            if (!data.TryGetProperty("requestId", out var idElement)) return;
            var id = idElement.GetString() ?? string.Empty;
            if (!_pending.TryGetValue(id, out var pending) || !data.TryGetProperty("requestStatus", out var status)) return;
            if (status.TryGetProperty("result", out var result) && result.GetBoolean())
            {
                pending.TryResult(data.TryGetProperty("responseData", out var response) ? response.Clone() : EmptyObject());
            }
            else
            {
                var code = status.TryGetProperty("code", out var c) && c.TryGetInt32(out var parsed) ? parsed : 0;
                var comment = status.TryGetProperty("comment", out var cm) ? cm.GetString() : null;
                pending.TryException(new ObsRequestException(pending.RequestType, code, comment));
            }
        }
        else if (op == 9)
        {
            if (!data.TryGetProperty("requestId", out var idElement)) return;
            if (_pending.TryGetValue(idElement.GetString() ?? string.Empty, out var pending)) pending.TryResult(data.Clone());
        }
        else if (op == 2)
        {
            Volatile.Read(ref _reidentified)?.TrySetResult();
        }
        else if (op == 5)
        {
            if (!data.TryGetProperty("eventType", out var eventType)) return;
            var handler = EventReceived;
            if (handler is null) return;
            var obsEvent = new ObsEvent(eventType.GetString() ?? string.Empty, data.TryGetProperty("eventData", out var eventData) ? eventData.Clone() : EmptyObject());
            // A failing listener must never end the receive loop (that would look like OBS disconnecting).
            foreach (var listener in Delegate.EnumerateInvocationList(handler))
            {
                try { listener(this, obsEvent); }
                catch (Exception ex) { _logger.LogDebug(ex, "An OBS event listener failed for {EventType}.", obsEvent.EventType); }
            }
        }
    }

    private async Task SendAsync(JsonObject payload, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false); }
        finally { _sendLock.Release(); }
    }

    /// <summary>
    /// Reads one whole message into this client's buffer and parses it there, without copying. Only the receive loop
    /// calls this, and it disposes each document (keeping clones of what it needs) before reading the next message.
    /// </summary>
    private async Task<JsonDocument> ReceiveDocumentAsync(CancellationToken cancellationToken)
    {
        // Don't hold on to the room a big message (a screenshot) needed once it's been handled.
        if (_receiveBuffer.Length > MaxKeptReceiveBytes) _receiveBuffer = new byte[ReceiveBufferBytes];
        var length = 0;
        while (true)
        {
            if (length == _receiveBuffer.Length) Array.Resize(ref _receiveBuffer, _receiveBuffer.Length * 2);
            var result = await _socket.ReceiveAsync(_receiveBuffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                if ((int?)_socket.CloseStatus == 4009) throw new AuthenticationException("Wrong OBS WebSocket password.");
                if ((int?)_socket.CloseStatus == 4010) throw new NotSupportedException("Unsupported OBS WebSocket RPC version.");
                throw new WebSocketException($"OBS closed the connection ({(int?)_socket.CloseStatus}).");
            }

            length += result.Count;
            if (result.EndOfMessage)
            {
                return JsonDocument.Parse(_receiveBuffer.AsMemory(0, length));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        _stop.Dispose();
        _socket.Dispose();
    }

    private sealed class PendingRequest(string requestType)
    {
        private readonly TaskCompletionSource<JsonElement> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string RequestType { get; } = requestType;
        public Task<JsonElement> Task => _tcs.Task;
        public void TryResult(JsonElement result) => _tcs.TrySetResult(result);
        public void TryException(Exception exception) => _tcs.TrySetException(exception);
        public void TryCancel(CancellationToken cancellationToken) => _tcs.TrySetCanceled(cancellationToken);
    }
}

/// <summary>An obs-websocket event (op 5): its type (e.g. "CurrentProgramSceneChanged") and data.</summary>
public sealed record ObsEvent(string EventType, JsonElement EventData);

/// <summary>OBS answered a request with a failure status. <see cref="Code"/> is the obs-websocket RequestStatus (e.g. 600 = not found).</summary>
public sealed class ObsRequestException(string requestType, int code, string? comment) : Exception(comment ?? $"OBS request {requestType} failed ({code}).")
{
    public string RequestType { get; } = requestType;
    public int Code { get; } = code;
    public string? Comment { get; } = comment;

    public const int ResourceNotFound = 600;
    public const int ResourceAlreadyExists = 601;
    public const int UnknownRequestType = 204;
    public const int InvalidResourceState = 604;
    public const int OutputRunning = 500;

    /// <summary>Not an obs-websocket code: Stream Studio didn't send the request, because OBS is on another computer and the answer includes her stream key.</summary>
    public const int NotSentToAnotherComputer = -1;
}

public sealed record ObsBatchRequest(string RequestType, JsonObject? RequestData = null)
{
    internal ObsBatchRequest(IObsRequest request) : this(request.RequestType, request.RequestData()) { }
}

public sealed record ObsBatchResult(string RequestType, bool Success, int Code, string? Comment, JsonElement ResponseData);
