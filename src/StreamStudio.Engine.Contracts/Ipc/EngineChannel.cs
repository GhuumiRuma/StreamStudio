using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace StreamStudio.Engine.Contracts.Ipc;

/// <summary>
/// One end of the app ↔ engine connection, used the same way on both sides: send requests and await their answers,
/// answer the other side's requests, and send or receive events. Messages are written by one loop in the order they
/// were queued; high-volume events (audio levels, drag updates) go in a small separate lane that drops the oldest
/// when the other side falls behind, so they can never hold up answers or important events.
/// </summary>
public sealed class EngineChannel : IAsyncDisposable
{
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(15);

    private readonly Stream _stream;
    private readonly Channel<byte[]> _control = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<byte[]> _droppable;
    private readonly SemaphoreSlim _doorbell = new(0);
    private readonly ConcurrentDictionary<long, PendingRequest> _pending = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<Exception?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _nextId;
    private long _queued;
    private long _dropped;
    private int _started;
    private int _closed;

    public EngineChannel(Stream stream, int droppableCapacity = 64)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(droppableCapacity, 1);
        _stream = stream;
        _droppable = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(droppableCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest },
            _ =>
            {
                Interlocked.Decrement(ref _queued);
                Interlocked.Increment(ref _dropped);
            });
    }

    /// <summary>
    /// Called on the read loop for each request from the other side. Answer it (now or later, from any thread) with
    /// <see cref="EngineIncomingRequest.Reply"/> or <see cref="EngineIncomingRequest.Fail"/>. Without a handler,
    /// requests are answered with <see cref="EngineStatus.UnknownRequestType"/>. Set before <see cref="Start"/>.
    /// </summary>
    public Action<EngineIncomingRequest>? RequestReceived { get; set; }

    /// <summary>Called on the read loop for each event; keep it quick, it holds up the messages behind it.</summary>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>Raised once when the connection ends. The argument is why, or null when this side closed it.</summary>
    public event Action<Exception?>? Closed;

    /// <summary>Raised when a request or event handler throws; the channel keeps going.</summary>
    public event Action<Exception>? HandlerFailed;

    public bool IsOpen => Volatile.Read(ref _closed) == 0;

    /// <summary>Completes when the connection ends, with the same reason <see cref="Closed"/> reports.</summary>
    public Task<Exception?> Completion => _completion.Task;

    /// <summary>How many droppable events were thrown away because the other side wasn't keeping up.</summary>
    public long DroppedEvents => Interlocked.Read(ref _dropped);

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("The channel has already started.");
        }

        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(WriteLoopAsync);
    }

    /// <summary>Sends a request and waits for its answer.</summary>
    /// <returns>The answer's data: always a JSON object.</returns>
    /// <exception cref="EngineRequestException">The other side answered with an error.</exception>
    /// <exception cref="EngineDisconnectedException">The connection is gone or went away while waiting.</exception>
    /// <exception cref="TimeoutException">No answer in time.</exception>
    public async Task<JsonElement> RequestAsync(string type, JsonNode? data = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        ThrowIfClosed();
        var id = Interlocked.Increment(ref _nextId);
        var pending = new PendingRequest(type);
        _pending[id] = pending;
        try
        {
            Enqueue(EngineMessages.RequestFrame(id, type, data), droppable: false);

            // Close() may have run between the check above and registering; it fails everything it finds, so make
            // sure this one isn't left waiting for a timeout.
            if (!IsOpen)
            {
                pending.Completion.TrySetException(Disconnected(null));
            }

            return await pending.Completion.Task.WaitAsync(timeout ?? DefaultRequestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"The video engine didn't answer {type} in time.");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Queues an event. Droppable events may be thrown away if the other side falls behind.</summary>
    /// <returns>False when the connection is already closed.</returns>
    public bool SendEvent(string type, JsonNode? data = null, bool droppable = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        return IsOpen && Enqueue(EngineMessages.EventFrame(type, data), droppable);
    }

    /// <summary>
    /// Queues an event whose data <paramref name="writeData"/> writes straight to JSON (one value, normally an object),
    /// for events sent many times a second. It runs before this returns, and not at all once the connection is closed.
    /// </summary>
    /// <returns>False when the connection is already closed.</returns>
    public bool SendEvent<TState>(string type, TState state, Action<Utf8JsonWriter, TState> writeData, bool droppable = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        ArgumentNullException.ThrowIfNull(writeData);
        return IsOpen && Enqueue(EngineMessages.EventFrame(type, state, writeData), droppable);
    }

    /// <summary>Waits until everything queued so far has been written (or the connection ends).</summary>
    /// <returns>True when the queue emptied in time.</returns>
    public async Task<bool> DrainAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (Interlocked.Read(ref _queued) > 0 && IsOpen)
        {
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(10).ConfigureAwait(false);
        }

        return Interlocked.Read(ref _queued) <= 0;
    }

    /// <summary>Ends the connection now. Requests still waiting fail with <see cref="EngineDisconnectedException"/>.</summary>
    public void Close() => Close(null);

    public ValueTask DisposeAsync()
    {
        Close(null);
        return ValueTask.CompletedTask;
    }

    internal bool Answer(long id, byte[] frame) => IsOpen && Enqueue(frame, droppable: false);

    private bool Enqueue(byte[] frame, bool droppable)
    {
        Interlocked.Increment(ref _queued);
        var written = droppable ? _droppable.Writer.TryWrite(frame) : _control.Writer.TryWrite(frame);
        if (!written)
        {
            Interlocked.Decrement(ref _queued);
            return false;
        }

        _doorbell.Release();
        return true;
    }

    private async Task ReadLoopAsync()
    {
        Exception? reason;
        var header = new byte[EngineFrames.HeaderSize];
        try
        {
            while (true)
            {
                var message = await EngineFrames.ReadMessageAsync(_stream, header, _stop.Token).ConfigureAwait(false);
                if (message is null)
                {
                    reason = new EngineDisconnectedException("The other side closed the connection.");
                    break;
                }

                Dispatch(message.Value);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            reason = null;
        }
        catch (ObjectDisposedException) when (!IsOpen)
        {
            reason = null;
        }
        catch (Exception ex)
        {
            reason = ex;
        }

        Close(reason);
    }

    private void Dispatch(EngineMessage message)
    {
        switch (message.Kind)
        {
            case EngineMessageKind.Response:
                if (_pending.TryRemove(message.Id, out var pending))
                {
                    if (message.Ok)
                    {
                        pending.Completion.TrySetResult(message.Data);
                    }
                    else
                    {
                        pending.Completion.TrySetException(new EngineRequestException(pending.Type, message.Code, message.Error));
                    }
                }

                break;

            case EngineMessageKind.Request:
                {
                    var request = new EngineIncomingRequest(this, message.Id, message.Type!, message.Data);
                    var handler = RequestReceived;
                    if (handler is null)
                    {
                        request.Fail(EngineStatus.UnknownRequestType, $"Nothing here handles {message.Type}.");
                        break;
                    }

                    try
                    {
                        handler(request);
                    }
                    catch (Exception ex)
                    {
                        request.Fail(EngineStatus.RequestProcessingFailed, ex.Message);
                        HandlerFailed?.Invoke(ex);
                    }

                    break;
                }

            case EngineMessageKind.Event:
                try
                {
                    EventReceived?.Invoke(message.Type!, message.Data);
                }
                catch (Exception ex)
                {
                    HandlerFailed?.Invoke(ex);
                }

                break;
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            while (true)
            {
                await _doorbell.WaitAsync(_stop.Token).ConfigureAwait(false);
                var wrote = false;
                while (_control.Reader.TryRead(out var frame) || _droppable.Reader.TryRead(out frame))
                {
                    try
                    {
                        await EngineFrames.WriteFramedAsync(_stream, frame, _stop.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _queued);
                    }

                    wrote = true;
                }

                if (wrote)
                {
                    await _stream.FlushAsync(_stop.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (!IsOpen)
        {
        }
        catch (Exception ex)
        {
            Close(ex);
        }
    }

    private void Close(Exception? reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        _control.Writer.TryComplete();
        _droppable.Writer.TryComplete();
        try
        {
            _stop.Cancel();
        }
        catch (AggregateException ex)
        {
            HandlerFailed?.Invoke(ex);
        }

        try
        {
            _stream.Dispose();
        }
        catch (Exception ex)
        {
            // Closing a broken pipe can throw; it's closed either way.
            HandlerFailed?.Invoke(ex);
        }

        var error = Disconnected(reason);
        foreach (var id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out var pending))
            {
                pending.Completion.TrySetException(error);
            }
        }

        _completion.TrySetResult(reason);
        try
        {
            Closed?.Invoke(reason);
        }
        catch (Exception ex)
        {
            HandlerFailed?.Invoke(ex);
        }
    }

    private static EngineDisconnectedException Disconnected(Exception? reason) => reason switch
    {
        EngineDisconnectedException disconnected => disconnected,
        null => new EngineDisconnectedException("The video engine connection was closed."),
        _ => new EngineDisconnectedException($"The video engine connection was lost: {reason.Message}", reason),
    };

    private void ThrowIfClosed()
    {
        if (!IsOpen)
        {
            throw Disconnected(null);
        }
    }

    private sealed class PendingRequest(string type)
    {
        public string Type { get; } = type;

        public TaskCompletionSource<JsonElement> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

/// <summary>A request from the other side. Answer it exactly once; later answers are ignored.</summary>
public sealed class EngineIncomingRequest
{
    private readonly EngineChannel _channel;
    private int _answered;

    internal EngineIncomingRequest(EngineChannel channel, long id, string type, JsonElement data)
    {
        _channel = channel;
        Id = id;
        Type = type;
        Data = data;
    }

    public long Id { get; }

    public string Type { get; }

    /// <summary>The request's data: always a JSON object.</summary>
    public JsonElement Data { get; }

    public bool IsAnswered => Volatile.Read(ref _answered) != 0;

    public void Reply(JsonNode? data = null)
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            _channel.Answer(Id, EngineMessages.ResponseFrame(Id, data));
        }
    }

    public void Fail(int code, string? comment)
    {
        if (Interlocked.Exchange(ref _answered, 1) == 0)
        {
            _channel.Answer(Id, EngineMessages.ErrorFrame(Id, code, comment));
        }
    }
}
