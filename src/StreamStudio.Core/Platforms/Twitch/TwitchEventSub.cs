using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>Where Twitch's EventSub WebSocket is, and the limits on talking to it.</summary>
internal sealed class TwitchEventSubOptions
{
    /// <summary>Points a test copy of the app at a stand-in EventSub server on this PC (see <see cref="ForEnvironment"/>).</summary>
    internal const string TestEndpointVariable = "STREAMSTUDIO_TEST_TWITCH_EVENTSUB_URL";

    public Uri Endpoint { get; set; } = new("wss://eventsub.wss.twitch.tv/ws");

    /// <summary>How long Twitch has to say hello on a new connection.</summary>
    public TimeSpan WelcomeTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Extra time on top of Twitch's keepalive before a quiet connection counts as lost.</summary>
    public TimeSpan KeepaliveGrace { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a connection Twitch moved her to has to say hello before the old one is kept instead.</summary>
    public TimeSpan ReconnectGrace { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);

    public TimeSpan InitialBackoff { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>A connection that lasted this long was a good one: the next retry waits only <see cref="InitialBackoff"/>.</summary>
    public TimeSpan StableAfter { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The biggest message read. Twitch's are a few kilobytes; a bigger one is skipped.</summary>
    public int MaxMessageBytes { get; set; } = 256 * 1024;

    /// <summary>
    /// Twitch's EventSub server, except in a test copy of the app (one with its own data root), where
    /// <see cref="TestEndpointVariable"/> can name a ws:// stand-in at a loopback address, so end-to-end tests never reach
    /// Twitch. Anything else in it is ignored.
    /// </summary>
    internal static TwitchEventSubOptions ForEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var options = new TwitchEventSubOptions();
        if (!string.IsNullOrWhiteSpace(environment(AppPaths.DataRootVariable))
            && Uri.TryCreate(environment(TestEndpointVariable), UriKind.Absolute, out var endpoint)
            && endpoint.Scheme == "ws"
            && string.IsNullOrEmpty(endpoint.UserInfo)
            && IPAddress.TryParse(endpoint.Host, out var address)
            && IPAddress.IsLoopback(address))
        {
            options.Endpoint = endpoint;
        }

        return options;
    }

    /// <summary>
    /// The address Twitch moved the connection to, only when it's wss:// on twitch.tv (or, for a test copy, the stand-in's
    /// own loopback address), or null.
    /// </summary>
    internal Uri? SafeReconnect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        if (uri.Scheme == "wss" && uri.IsDefaultPort)
        {
            var host = uri.IdnHost;
            if (string.Equals(host, "twitch.tv", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".twitch.tv", StringComparison.OrdinalIgnoreCase)) return uri;
        }

        return Endpoint.Scheme == "ws" && uri.Scheme == "ws"
            && string.Equals(uri.Host, Endpoint.Host, StringComparison.OrdinalIgnoreCase) && uri.Port == Endpoint.Port
            ? uri
            : null;
    }
}

public enum EventSubConnection
{
    Off,
    Connecting,

    /// <summary>Twitch said hello: subscriptions can be made and events arrive.</summary>
    Connected,

    /// <summary>The connection was lost; it tries again after a short wait.</summary>
    Reconnecting,
}

/// <summary>
/// What runs the EventSub connection hears from it, on the connection's own threads. Once the connection is stopped it
/// hears nothing more from that run.
/// </summary>
internal interface IEventSubListener
{
    /// <summary>
    /// A new session (not one Twitch moved): subscribe within 10 seconds, or Twitch closes it. This runs on its own task, so
    /// the connection keeps reading meanwhile. The token stops when this session ends.
    /// </summary>
    Task SubscribeAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>Twitch moved the session to a new connection: its subscriptions came along, under this new id.</summary>
    void Moved(string sessionId);

    /// <summary>An event, sent once even when Twitch sends it twice.</summary>
    void Notification(string subscriptionType, JsonElement evt);

    /// <summary>Twitch stopped sending an event type (she took the permission back, or her account changed).</summary>
    void Revoked(string subscriptionType, string? because);

    void ConnectionChanged(EventSubConnection connection);
}

/// <summary>
/// Twitch's EventSub over a WebSocket (0.12.0), as Twitch's docs describe it: connect, wait for the welcome, let the
/// listener subscribe within 10 seconds, treat a quiet connection (no keepalive in time) as lost, follow Twitch's
/// reconnect message (keeping the old connection until the new one says hello, so nothing is missed), and connect again
/// after a short wait when the connection is lost. It sends nothing on the socket: .NET answers Twitch's pings by itself,
/// and its own keep-alive frames are turned off. Never logs what's in a message.
/// </summary>
internal sealed class TwitchEventSub : IAsyncDisposable
{
    private const int RememberedIds = 500;

    private readonly TwitchEventSubOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<TwitchEventSub> _logger;
    private readonly object _gate = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenOrder = new();
    private CancellationTokenSource? _stop;
    private Task? _run;

    public TwitchEventSub(TwitchEventSubOptions options, TimeProvider time, ILogger<TwitchEventSub> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <summary>Connections opened so far (for checks).</summary>
    internal int Opened => Volatile.Read(ref _opened);

    private int _opened;

    public bool Running
    {
        get
        {
            lock (_gate) return _run is { IsCompleted: false };
        }
    }

    /// <summary>Starts listening, unless it already is.</summary>
    public void Start(IEventSubListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_gate)
        {
            if (_run is { IsCompleted: false }) return;
            var stop = _stop = new CancellationTokenSource();
            _run = Task.Run(() => RunAsync(listener, stop.Token));
        }
    }

    /// <summary>Stops listening and closes the connection. The listener hears nothing more from this run.</summary>
    public Task StopAsync()
    {
        Task? run;
        lock (_gate)
        {
            _stop?.Cancel();
            _stop = null;
            run = _run;
            _run = null;
        }

        return run ?? Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "The Twitch alerts connection didn't stop cleanly.");
        }
    }

    private async Task RunAsync(IEventSubListener listener, CancellationToken cancellationToken)
    {
        var backoff = _options.InitialBackoff;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                Tell(listener, EventSubConnection.Connecting, cancellationToken);
                var started = _time.GetUtcNow();
                try
                {
                    await RunSessionAsync(listener, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (ex is WebSocketException or IOException or HttpRequestException or OperationCanceledException)
                {
                    _logger.LogInformation("Twitch alerts: the connection was lost ({Reason}).", ex.GetType().Name);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Twitch alerts: the connection stopped because of an error.");
                }

                if (cancellationToken.IsCancellationRequested) break;
                if (_time.GetUtcNow() - started >= _options.StableAfter) backoff = _options.InitialBackoff;
                Tell(listener, EventSubConnection.Reconnecting, cancellationToken);
                _logger.LogInformation("Twitch alerts: connecting again in {Seconds} s.", Math.Round(backoff.TotalSeconds, 1));
                await Task.Delay(backoff, _time, cancellationToken).ConfigureAwait(false);
                var doubled = TimeSpan.FromTicks(backoff.Ticks * 2);
                backoff = doubled > _options.MaxBackoff ? _options.MaxBackoff : doubled;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Twitch alerts stopped listening because of an error.");
        }
    }

    /// <summary>One session, from connecting until the connection is lost (or it's stopped).</summary>
    private async Task RunSessionAsync(IEventSubListener listener, CancellationToken cancellationToken)
    {
        var frames = Channel.CreateUnbounded<(Link Link, EventSubFrame? Frame)>(new UnboundedChannelOptions { SingleReader = true });
        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var current = await OpenAsync(_options.Endpoint, frames.Writer, cancellationToken).ConfigureAwait(false);
        Link? next = null;
        var welcomed = false;
        var keepalive = _options.WelcomeTimeout;
        var quietUntil = _time.GetUtcNow() + _options.WelcomeTimeout;
        DateTimeOffset? nextUntil = null;
        try
        {
            while (true)
            {
                var now = _time.GetUtcNow();
                if (nextUntil is { } moveBy && now >= moveBy)
                {
                    _logger.LogInformation("Twitch alerts: the new connection Twitch asked for didn't answer in time, so the old one is kept.");
                    await CloseAsync(next).ConfigureAwait(false);
                    next = null;
                    nextUntil = null;
                    continue;
                }

                if (now >= quietUntil)
                {
                    _logger.LogInformation(welcomed
                        ? "Twitch alerts: Twitch went quiet for too long, so the connection counts as lost."
                        : "Twitch alerts: Twitch didn't say hello in time.");
                    return;
                }

                var until = nextUntil is { } by && by < quietUntil ? by : quietUntil;
                (Link Link, EventSubFrame? Frame) item;
                using (var wait = new CancellationTokenSource(until - now, _time))
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, wait.Token))
                {
                    try
                    {
                        item = await frames.Reader.ReadAsync(linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        continue;
                    }
                }

                var (link, frame) = item;
                if (frame is null)
                {
                    // A connection closed.
                    if (ReferenceEquals(link, next))
                    {
                        _logger.LogInformation("Twitch alerts: the new connection Twitch asked for closed{Code}; the old one is kept.", CodeText(link.CloseCode));
                        next = null;
                        nextUntil = null;
                        await CloseAsync(link).ConfigureAwait(false);
                    }
                    else if (ReferenceEquals(link, current))
                    {
                        _logger.LogInformation("Twitch alerts: Twitch closed the connection{Code}.", CodeText(link.CloseCode));
                        if (next is null) return;

                        // Twitch moved it: the new connection takes over once it says hello.
                        current = next;
                        next = null;
                        nextUntil = null;
                        quietUntil = _time.GetUtcNow() + _options.WelcomeTimeout;
                        await CloseAsync(link).ConfigureAwait(false);
                    }

                    continue;
                }

                var fromCurrent = ReferenceEquals(link, current);
                var fromNext = ReferenceEquals(link, next);
                if (!fromCurrent && !fromNext) continue;
                switch (frame.Kind)
                {
                    case EventSubFrameKind.Welcome:
                        keepalive = TimeSpan.FromSeconds(frame.KeepaliveSeconds ?? 10);
                        if (fromNext)
                        {
                            _logger.LogInformation("Twitch alerts: moved to the new connection Twitch asked for.");
                            await CloseAsync(current).ConfigureAwait(false);
                            current = link;
                            next = null;
                            nextUntil = null;
                            var moved = frame.SessionId!;
                            Hear(() => listener.Moved(moved), cancellationToken);
                        }
                        else if (!welcomed)
                        {
                            welcomed = true;
                            _logger.LogInformation("Twitch alerts: connected.");
                            Tell(listener, EventSubConnection.Connected, cancellationToken);
                            var sessionId = frame.SessionId!;
                            var token = session.Token;
                            Task.Run(() => SubscribeAsync(listener, sessionId, token), CancellationToken.None).FireAndLog(_logger, "SubscribeAsync");
                        }
                        else
                        {
                            // The old connection closed before the new one said hello: this is the new one.
                            var moved = frame.SessionId!;
                            Hear(() => listener.Moved(moved), cancellationToken);
                        }

                        quietUntil = _time.GetUtcNow() + keepalive + _options.KeepaliveGrace;
                        break;
                    case EventSubFrameKind.Keepalive:
                        if (fromCurrent) quietUntil = _time.GetUtcNow() + keepalive + _options.KeepaliveGrace;
                        break;
                    case EventSubFrameKind.Notification:
                        if (fromCurrent) quietUntil = _time.GetUtcNow() + keepalive + _options.KeepaliveGrace;
                        if (frame.SubscriptionType is { Length: > 0 } type && FirstTime(frame.MessageId))
                        {
                            Hear(() => listener.Notification(type, frame.Event), cancellationToken);
                        }

                        break;
                    case EventSubFrameKind.Revocation:
                        if (fromCurrent) quietUntil = _time.GetUtcNow() + keepalive + _options.KeepaliveGrace;
                        if (frame.SubscriptionType is { Length: > 0 } revoked && FirstTime(frame.MessageId))
                        {
                            _logger.LogInformation("Twitch alerts: Twitch stopped sending {Type} ({Because}).", revoked, frame.RevokedBecause ?? "no reason given");
                            Hear(() => listener.Revoked(revoked, frame.RevokedBecause), cancellationToken);
                        }

                        break;
                    case EventSubFrameKind.Reconnect:
                        if (!fromCurrent || next is not null) break;
                        if (_options.SafeReconnect(frame.ReconnectUrl) is not { } address)
                        {
                            _logger.LogWarning("Twitch alerts: Twitch asked to move the connection to an address that isn't Twitch's, so it connects again from the start.");
                            return;
                        }

                        _logger.LogInformation("Twitch alerts: Twitch asked to move the connection.");
                        try
                        {
                            next = await OpenAsync(address, frames.Writer, cancellationToken).ConfigureAwait(false);
                            nextUntil = _time.GetUtcNow() + _options.ReconnectGrace;
                        }
                        catch (Exception ex) when (ex is WebSocketException or IOException or HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
                        {
                            _logger.LogInformation("Twitch alerts: couldn't open the new connection ({Reason}); the old one is kept until it closes.", ex.GetType().Name);
                        }

                        break;
                }
            }
        }
        finally
        {
            await session.CancelAsync().ConfigureAwait(false);
            await CloseAsync(next).ConfigureAwait(false);
            await CloseAsync(current).ConfigureAwait(false);
        }
    }

    private async Task SubscribeAsync(IEventSubListener listener, string sessionId, CancellationToken cancellationToken)
    {
        try
        {
            await listener.SubscribeAsync(sessionId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Twitch alerts: subscribing stopped because of an error.");
        }
    }

    private async Task<Link> OpenAsync(Uri address, ChannelWriter<(Link, EventSubFrame?)> frames, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _opened);
        var socket = new ClientWebSocket();

        // Twitch closes the connection when the client sends anything but a Pong (4001). .NET answers Twitch's pings by
        // itself; its own keep-alive frames are turned off, and KeepAliveTimeout is left alone so it never sends a ping.
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        using var deadline = new CancellationTokenSource(_options.ConnectTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            await socket.ConnectAsync(address, linked.Token).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        var link = new Link(socket);
        link.Reader = Task.Run(() => ReadAsync(link, frames), CancellationToken.None);
        return link;
    }

    /// <summary>Reads one connection's messages into the session's line, then says it closed (a null message).</summary>
    private async Task ReadAsync(Link link, ChannelWriter<(Link, EventSubFrame?)> frames)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            using var message = new MemoryStream();
            while (!link.Stop.IsCancellationRequested && link.Socket.State == WebSocketState.Open)
            {
                message.SetLength(0);
                var tooBig = false;
                WebSocketReceiveResult result;
                do
                {
                    result = await link.Socket.ReceiveAsync(buffer, link.Stop.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        link.CloseCode = (int?)link.Socket.CloseStatus;
                        return;
                    }

                    if (message.Length + result.Count > _options.MaxMessageBytes) tooBig = true;
                    else message.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (tooBig)
                {
                    _logger.LogInformation("Twitch alerts: a message from Twitch was too big, so it was skipped.");
                    continue;
                }

                if (result.MessageType != WebSocketMessageType.Text) continue;
                var frame = TwitchEventSubParser.Parse(new ReadOnlyMemory<byte>(message.GetBuffer(), 0, (int)message.Length));
                if (frame is null)
                {
                    _logger.LogInformation("Twitch alerts: a message from Twitch wasn't what its docs describe, so it was skipped.");
                    continue;
                }

                frames.TryWrite((link, frame));
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            frames.TryWrite((link, null));
        }
    }

    private async Task CloseAsync(Link? link)
    {
        if (link is null || link.Closed) return;
        link.Closed = true;
        try
        {
            if (link.Socket.State == WebSocketState.Open)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2), _time);
                await link.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            link.Stop.Cancel();
            link.Socket.Abort();
            if (link.Reader is { } reader)
            {
                try
                {
                    await reader.WaitAsync(TimeSpan.FromSeconds(2), _time).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                }
            }

            link.Socket.Dispose();
            link.Stop.Dispose();
        }
    }

    /// <summary>True the first time a message id is seen (Twitch can send the same message twice).</summary>
    private bool FirstTime(string messageId)
    {
        lock (_gate)
        {
            if (!_seen.Add(messageId)) return false;
            _seenOrder.Enqueue(messageId);
            if (_seenOrder.Count > RememberedIds) _seen.Remove(_seenOrder.Dequeue());
            return true;
        }
    }

    private void Tell(IEventSubListener listener, EventSubConnection connection, CancellationToken run) => Hear(() => listener.ConnectionChanged(connection), run);

    /// <summary>Tells the listener something, unless this run was stopped (then it hears nothing more).</summary>
    private void Hear(Action call, CancellationToken run)
    {
        if (run.IsCancellationRequested) return;
        try
        {
            call();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Twitch alerts: an event couldn't be handled.");
        }
    }

    private static string CodeText(int? code) => code is { } value ? $" (code {value})" : string.Empty;

    private sealed class Link(ClientWebSocket socket)
    {
        public ClientWebSocket Socket { get; } = socket;

        public CancellationTokenSource Stop { get; } = new();

        public Task? Reader { get; set; }

        public int? CloseCode { get; set; }

        /// <summary>Closed and disposed, so closing it again does nothing.</summary>
        public bool Closed { get; set; }
    }
}
