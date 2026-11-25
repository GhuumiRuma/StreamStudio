using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Logging;

namespace StreamStudio.Overlay;

/// <summary>One connected overlay page: reads what it says and sends what it is given, in order.</summary>
internal sealed class SocketClient(WebSocket socket, long order, Func<SocketClient, Task> remove, ILogger logger) : IAsyncDisposable
{
    private readonly Channel<byte[]> _sendQueue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly WebSocket _socket = socket;
    private readonly Func<SocketClient, Task> _remove = remove;
    private readonly ILogger _logger = logger;
    private readonly ScriptProblemLog _scriptProblems = new(logger);
    private Task? _sendLoop;

    public Guid Id { get; } = Guid.NewGuid();

    public long Order { get; } = order;

    public bool? Obs { get; private set; }

    public event EventHandler? KindChanged;
    public event Action<SocketClient, string, bool>? SoundFinished;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        _sendLoop = Task.Run(() => SendLoopAsync(linked.Token), CancellationToken.None);
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            while (_socket.State == WebSocketState.Open && !linked.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer, linked.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseAsync(null).ConfigureAwait(false);
                        return;
                    }

                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    HandleClientText(Encoding.UTF8.GetString(ms.ToArray()));
                }
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        catch (WebSocketException) { }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            _sendQueue.Writer.TryComplete();
            await _remove(this).ConfigureAwait(false);
        }
    }

    public async Task SendAsync(string message, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(message);
        await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
    }

    public bool TrySend(string message) => TrySend(Encoding.UTF8.GetBytes(message));

    /// <summary>Queues a message already encoded as UTF-8; the bytes may be shared with other overlays and are never changed. False when the queue was full.</summary>
    public bool TrySend(byte[] message)
    {
        if (_sendQueue.Writer.TryWrite(message)) return true;
        _ = CloseAsync("The overlay fell behind, so Stream Studio reconnected it.");
        return false;
    }

    public async Task CloseAsync(string? reason)
    {
        try
        {
            _cts.Cancel();
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, reason, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (WebSocketException) { }
        catch (ObjectDisposedException) { }
    }

    public void Abort()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        _sendQueue.Writer.TryComplete();
        try { _socket.Abort(); } catch (ObjectDisposedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _sendQueue.Writer.TryComplete();
        if (_sendLoop is not null)
        {
            try { await _sendLoop.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch { }
        }

        _socket.Dispose();
        _cts.Dispose();
    }

    private async Task SendLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in _sendQueue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await _socket.SendAsync(message, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Overlay browser disconnected.");
            await CloseAsync(null).ConfigureAwait(false);
        }
    }

    private void HandleClientText(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("type", out var type) && string.Equals(type.GetString(), "hello", StringComparison.OrdinalIgnoreCase))
            {
                var obs = doc.RootElement.TryGetProperty("obs", out var obsElement) && obsElement.ValueKind == JsonValueKind.True;
                if (Obs != obs)
                {
                    Obs = obs;
                    KindChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            else if (type.ValueKind == JsonValueKind.String && type.GetString() == "scriptProblem")
            {
                _scriptProblems.TryLog(text);
            }
            else if (type.ValueKind == JsonValueKind.String && type.GetString() == "soundFinished"
                && doc.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                && id.GetString() is { Length: > 0 and <= 100 } soundId
                && doc.RootElement.TryGetProperty("success", out var success)
                && success.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                SoundFinished?.Invoke(this, soundId, success.GetBoolean());
            }
        }
        catch (JsonException) { }
        catch (InvalidOperationException) { }
    }
}
