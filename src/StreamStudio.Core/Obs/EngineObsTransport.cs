using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Engine;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Obs;

/// <summary>
/// Talks to Stream Studio's built-in engine over its private pipe. The engine answers obs-websocket's requests and raises
/// its events, so everything built on <see cref="IObsConnection"/> works the same as with the owner's own OBS. The
/// supervisor owns the pipe: disposing this only stops listening.
/// </summary>
internal sealed class EngineObsTransport : IObsTransport
{
    private readonly EngineConnection _connection;
    private readonly TimeSpan _requestTimeout;
    private readonly SemaphoreSlim _reidentifyLock = new(1, 1);
    private volatile int _eventSubscriptions = EngineEventSubscription.None;
    private int _disposed;
    private int _disconnectRaised;

    public EngineObsTransport(EngineConnection connection, TimeSpan requestTimeout)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
        _requestTimeout = requestTimeout;
        connection.Channel.EventReceived += OnEvent;
        _ = connection.Closed.ContinueWith(_ => OnClosed(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    public event EventHandler<ObsEvent>? EventReceived;

    public event EventHandler? Disconnected;

    /// <summary>What was last asked for with <see cref="ReidentifyAsync"/>; nothing until then.</summary>
    public int EventSubscriptions => _eventSubscriptions;

    public bool IsClosed => !_connection.IsOpen;

    public bool IsBuiltInEngine => true;

    /// <summary>The built-in engine always runs on this PC.</summary>
    public bool IsOnAnotherComputer => false;

    public EngineConnection Connection => _connection;

    public async Task<JsonElement> RequestAsync(string requestType, JsonObject? requestData = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(requestType);
        try
        {
            return await _connection.Channel.RequestAsync(requestType, requestData, _requestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (EngineRequestException ex)
        {
            throw new ObsRequestException(requestType, ex.Code, ex.Comment);
        }
    }

    public Task<IReadOnlyList<ObsBatchResult>> RequestBatchAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default) =>
        BatchAsync(requests, haltOnFailure, 0, cancellationToken);

    public Task<IReadOnlyList<ObsBatchResult>> RequestBatchInOneFrameAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default) =>
        BatchAsync(requests, haltOnFailure, 1, cancellationToken);

    private async Task<IReadOnlyList<ObsBatchResult>> BatchAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure, int executionType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            return [];
        }

        var data = new JsonObject
        {
            ["haltOnFailure"] = haltOnFailure,
            ["executionType"] = executionType,
            ["requests"] = ObsBatch.BuildRequests(requests),
        };
        JsonElement response;
        try
        {
            response = await _connection.Channel.RequestAsync("RequestBatch", data, _requestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (EngineRequestException ex)
        {
            throw new ObsRequestException("RequestBatch", ex.Code, ex.Comment);
        }

        return ObsBatch.ParseResults(requests, response, "The video engine skipped this request.");
    }

    /// <summary>
    /// Changes which events the engine sends. Stream state changes are always kept on (the supervisor needs them to put
    /// her back on air after a crash), but only what was asked for reaches <see cref="EventReceived"/>.
    /// </summary>
    public async Task ReidentifyAsync(int eventSubscriptions, CancellationToken cancellationToken = default)
    {
        await _reidentifyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var data = new JsonObject { ["eventSubscriptions"] = eventSubscriptions | EngineEventSubscription.Outputs };
            await _connection.Channel.RequestAsync(EngineProtocol.SetEventSubscriptions, data, _requestTimeout, cancellationToken).ConfigureAwait(false);
            _eventSubscriptions = eventSubscriptions;
        }
        catch (EngineRequestException ex)
        {
            throw new ObsRequestException(EngineProtocol.SetEventSubscriptions, ex.Code, ex.Comment);
        }
        finally
        {
            _reidentifyLock.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _connection.Channel.EventReceived -= OnEvent;
        }

        return ValueTask.CompletedTask;
    }

    private void OnEvent(string type, JsonElement data)
    {
        // Engine* events (notices) are the supervisor's; the rest are obs-websocket events.
        if (Volatile.Read(ref _disposed) != 0
            || type.StartsWith("Engine", StringComparison.Ordinal)
            || !EngineEventSubscription.Wants(_eventSubscriptions, type))
        {
            return;
        }

        EventReceived?.Invoke(this, new ObsEvent(type, data));
    }

    private void OnClosed()
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _disconnectRaised, 1) != 0)
        {
            return;
        }

        Disconnected?.Invoke(this, EventArgs.Empty);
    }
}
