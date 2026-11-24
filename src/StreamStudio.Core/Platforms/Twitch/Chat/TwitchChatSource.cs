using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Platforms.Twitch.Chat;

internal sealed class TwitchChatOptions
{
    /// <summary>Points a test copy of the app at a stand-in chat server on this PC (see <see cref="ForEnvironment"/>).</summary>
    internal const string TestEndpointVariable = "STREAMSTUDIO_TEST_TWITCH_CHAT_URL";

    public Uri Endpoint { get; set; } = new("wss://irc-ws.chat.twitch.tv:443");
    public TimeSpan JoinTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan InitialBackoff { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Twitch's chat server, except in a test copy of the app (one with its own data root), where
    /// <see cref="TestEndpointVariable"/> can name a ws:// stand-in at a loopback address, so end-to-end tests never
    /// reach Twitch. Anything else in it is ignored.
    /// </summary>
    internal static TwitchChatOptions ForEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var options = new TwitchChatOptions();
        if (!string.IsNullOrWhiteSpace(environment(AppPaths.DataRootVariable))
            && Uri.TryCreate(environment(TestEndpointVariable), UriKind.Absolute, out var endpoint)
            && endpoint.Scheme == "ws"
            && IPAddress.TryParse(endpoint.Host, out var address)
            && IPAddress.IsLoopback(address))
        {
            options.Endpoint = endpoint;
        }

        return options;
    }
}

/// <summary>
/// Twitch chat, read-only: an anonymous connection (no sign-in, nothing is ever sent to chat) that joins the channel
/// in the chat settings while the chat feed wants it. It raises every message and removal as it arrives; the feed
/// filters them and keeps the history.
/// </summary>
internal sealed class TwitchChatSource : IChatSource, IAsyncDisposable
{
    private readonly IStudioStateProvider _studio;
    private readonly TimeProvider _timeProvider;
    private readonly TwitchChatOptions _options;
    private readonly ILogger<TwitchChatSource> _logger;
    private readonly object _gate = new();
    private readonly object _connectGate = new();
    private CancellationTokenSource? _connectionCts;
    private Task? _connectionTask;
    private ChatConnectionState _state = ChatConnectionState.Off;
    private string? _channel;
    private string? _error;
    private bool _wanted;
    private bool _disposed;

    public TwitchChatSource(IStudioStateProvider studio, TimeProvider timeProvider, TwitchChatOptions options, ILogger<TwitchChatSource> logger)
    {
        _studio = studio;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
        _studio.Changed += OnStudioChanged;
    }

    public ChatPlatform Platform => ChatPlatform.Twitch;

    public ChatSourceStatus Status { get { lock (_gate) return new(ChatPlatform.Twitch, _state, _channel, _error); } }

    public event EventHandler<ChatMessage>? MessageReceived;
    public event EventHandler<ChatDeletion>? MessageDeleted;
    public event EventHandler? StatusChanged;

    public void SetWanted(bool wanted)
    {
        lock (_gate)
        {
            if (_wanted == wanted) return;
            _wanted = wanted;
        }
        EnsureDesiredConnection();
    }

    private void OnStudioChanged(object? sender, StudioChangedEventArgs e)
    {
        if (e.Area is StudioAreas.Chat or StudioAreas.All)
        {
            EnsureDesiredConnection();
        }
    }

    private void EnsureDesiredConnection()
    {
        lock (_connectGate)
        {
            bool wanted;
            lock (_gate)
            {
                if (_disposed) return;
                wanted = _wanted;
            }

            var setting = _studio.Current.Chat.Channel;
            if (!wanted)
            {
                StopConnection(ChatConnectionState.Off, null);
                return;
            }

            if (string.IsNullOrWhiteSpace(setting))
            {
                StopConnection(ChatConnectionState.NotSetUp, null);
                return;
            }

            var parsed = TwitchChatParser.ParseChannel(setting);
            if (parsed is null)
            {
                StopConnection(ChatConnectionState.Failed, "That doesn't look like a Twitch channel name.");
                return;
            }

            lock (_gate)
            {
                if (_state is ChatConnectionState.Connecting or ChatConnectionState.Connected or ChatConnectionState.Reconnecting
                    && string.Equals(_channel, parsed, StringComparison.Ordinal))
                {
                    return;
                }
            }

            StopConnection(ChatConnectionState.Off, null, raise: false);
            var cts = new CancellationTokenSource();
            lock (_gate)
            {
                _connectionCts = cts;
                _channel = parsed;
                _state = ChatConnectionState.Connecting;
                _error = null;
            }
            RaiseStatusChanged();
            _connectionTask = Task.Run(() => RunConnectionLoopAsync(parsed, cts.Token));
        }
    }

    /// <summary>Closes any connection and sets the new state. When a channel was open, all of its messages are removed.</summary>
    private void StopConnection(ChatConnectionState state, string? error, bool raise = true)
    {
        CancellationTokenSource? cts;
        bool changed;
        lock (_gate)
        {
            cts = _connectionCts;
            _connectionCts = null;
            changed = _state != state || _channel is not null || !string.Equals(_error, error, StringComparison.Ordinal);
            _state = state;
            _channel = null;
            _error = error;
        }

        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
            MessageDeleted?.Invoke(this, new ChatDeletion(null, null, true, ChatPlatform.Twitch));
        }

        if (changed && raise) RaiseStatusChanged();
    }

    private async Task RunConnectionLoopAsync(string channel, CancellationToken cancellationToken)
    {
        var backoff = _options.InitialBackoff;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var joined = await RunSingleConnectionAsync(channel, cancellationToken).ConfigureAwait(false);
                if (joined) backoff = _options.InitialBackoff;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (ChatJoinException ex)
            {
                SetState(ChatConnectionState.Failed, ex.Message, cancellationToken);
                break;
            }
            catch (Exception ex)
            {
                _logger.LogInformation(ex, "Twitch chat connection lost.");
                SetState(ChatConnectionState.Reconnecting, null, cancellationToken);
            }

            try
            {
                await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            backoff = TimeSpan.FromSeconds(Math.Min(30, Math.Max(1, backoff.TotalSeconds * 2)));
        }
    }

    private async Task<bool> RunSingleConnectionAsync(string channel, CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(_options.Endpoint, cancellationToken).ConfigureAwait(false);
        await SendLineAsync(socket, "CAP REQ :twitch.tv/tags twitch.tv/commands", cancellationToken).ConfigureAwait(false);
        await SendLineAsync(socket, "PASS SCHMOOPIIE", cancellationToken).ConfigureAwait(false);
        await SendLineAsync(socket, "NICK justinfan" + RandomNumberGenerator.GetInt32(10000, 100000), cancellationToken).ConfigureAwait(false);
        await SendLineAsync(socket, "JOIN #" + channel, cancellationToken).ConfigureAwait(false);

        using var joinTimeout = new CancellationTokenSource(_options.JoinTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, joinTimeout.Token);
        var joined = false;
        string? partial = null;
        using var longMessage = new MemoryStream();
        var receiveBuffer = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                var received = await ReceiveTextAsync(socket, receiveBuffer, longMessage, joined ? cancellationToken : linked.Token).ConfigureAwait(false);
                foreach (var line in DrainLines(partial is null ? received : partial + received, out partial))
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    var message = TwitchChatParser.ParseLine(line);
                    if (string.Equals(message.Command, "PING", StringComparison.OrdinalIgnoreCase))
                    {
                        await SendLineAsync(socket, "PONG :" + (message.Trailing ?? string.Empty), cancellationToken).ConfigureAwait(false);
                    }
                    else if (string.Equals(message.Command, "ROOMSTATE", StringComparison.OrdinalIgnoreCase) && message.Parameters.Any(p => p.Equals("#" + channel, StringComparison.OrdinalIgnoreCase)))
                    {
                        joined = true;
                        SetState(ChatConnectionState.Connected, null, cancellationToken);
                    }
                    else if (string.Equals(message.Command, "NOTICE", StringComparison.OrdinalIgnoreCase) && message.Tags.TryGetValue("msg-id", out var msgId) && msgId == "msg_channel_suspended")
                    {
                        throw new ChatJoinException("That channel doesn't exist or is suspended.");
                    }
                    else if (string.Equals(message.Command, "RECONNECT", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new WebSocketException("Twitch asked Stream Studio to reconnect.");
                    }
                    else
                    {
                        HandleMessage(message);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!joined && !cancellationToken.IsCancellationRequested)
        {
            throw new ChatJoinException($"Couldn't join {channel}'s chat — check the channel name.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(receiveBuffer);
        }
        return joined;
    }

    /// <summary>
    /// One whole WebSocket message as text. Nearly all fit in one read and are decoded straight from
    /// <paramref name="buffer"/>; longer ones are gathered in <paramref name="longMessage"/> first.
    /// </summary>
    private static async Task<string> ReceiveTextAsync(ClientWebSocket socket, byte[] buffer, MemoryStream longMessage, CancellationToken cancellationToken)
    {
        var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
        if (result.MessageType == WebSocketMessageType.Close) throw new WebSocketException("Twitch chat closed.");
        if (result.EndOfMessage) return Encoding.UTF8.GetString(buffer, 0, result.Count);

        longMessage.SetLength(0);
        longMessage.Write(buffer, 0, result.Count);
        do
        {
            result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) throw new WebSocketException("Twitch chat closed.");
            longMessage.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        return Encoding.UTF8.GetString(longMessage.GetBuffer(), 0, (int)longMessage.Length);
    }

    private void HandleMessage(IrcMessage irc)
    {
        var deletion = TwitchChatParser.ToDeletion(irc);
        if (deletion is not null)
        {
            MessageDeleted?.Invoke(this, deletion);
            return;
        }

        var message = TwitchChatParser.ToMessage(irc, _timeProvider);
        if (message is null) return;
        _logger.LogTrace("Twitch chat message received.");
        MessageReceived?.Invoke(this, message);
    }

    /// <summary>Updates the state from the connection loop, unless that connection has been closed in the meantime.</summary>
    private void SetState(ChatConnectionState state, string? error, CancellationToken connection)
    {
        lock (_gate)
        {
            if (_connectionCts is null || _connectionCts.Token != connection) return;
            _state = state;
            _error = error;
        }
        RaiseStatusChanged();
    }

    private void RaiseStatusChanged() => StatusChanged?.Invoke(this, EventArgs.Empty);

    private static async Task SendLineAsync(ClientWebSocket socket, string line, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The complete lines in <paramref name="text"/> (ending in CRLF, or LF when there's no CRLF left), and in
    /// <paramref name="rest"/> the start of a line that hasn't finished yet.
    /// </summary>
    private static List<string> DrainLines(string text, out string? rest)
    {
        var lines = new List<string>();
        var consumed = 0;
        while (true)
        {
            var index = text.IndexOf("\r\n", consumed, StringComparison.Ordinal);
            var length = 2;
            if (index < 0)
            {
                index = text.IndexOf('\n', consumed);
                length = 1;
            }
            if (index < 0) break;
            var line = text.AsSpan(consumed, index - consumed).TrimEnd('\r');
            if (line.Length > 0) lines.Add(line.ToString());
            consumed = index + length;
        }
        rest = consumed < text.Length ? text[consumed..] : null;
        return lines;
    }

    public async ValueTask DisposeAsync()
    {
        _studio.Changed -= OnStudioChanged;
        lock (_connectGate)
        {
            StopConnection(ChatConnectionState.Off, null);
            lock (_gate) _disposed = true;
        }

        if (_connectionTask is not null)
        {
            try { await _connectionTask.ConfigureAwait(false); } catch { }
        }
    }

    private sealed class ChatJoinException(string message) : Exception(message);
}
