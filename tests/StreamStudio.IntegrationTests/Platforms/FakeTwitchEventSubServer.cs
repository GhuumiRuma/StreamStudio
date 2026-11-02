using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace StreamStudio.IntegrationTests.Platforms;

/// <summary>
/// A stand-in for Twitch's EventSub WebSocket server (eventsub.wss.twitch.tv) on 127.0.0.1, in the Twitch stand-ins'
/// 19700-19799, for the end-to-end checks of 0.12.0's alerts. It speaks the messages in Twitch's docs: a welcome with the
/// session's id as soon as Stream Studio connects, a keepalive every few seconds, and the notifications a test sends.
/// Twitch's docs allow a client to send nothing but Pong frames, so it counts anything else. The app is pointed at it
/// with STREAMSTUDIO_TEST_TWITCH_EVENTSUB_URL, so nothing ever reaches Twitch.
/// </summary>
internal sealed class FakeTwitchEventSubServer : IAsyncDisposable
{
    /// <summary>How long it tells Stream Studio a quiet connection may last (Twitch's default).</summary>
    public const int KeepaliveSeconds = 10;

    private static readonly TimeSpan KeepaliveEvery = TimeSpan.FromSeconds(4);

    private readonly List<FakeEventSubSession> _sessions = [];
    private WebApplication? _app;
    private int _count;

    private FakeTwitchEventSubServer(int port)
    {
        Port = port;
        Uri = new Uri(string.Create(CultureInfo.InvariantCulture, $"ws://127.0.0.1:{port}/ws"));
    }

    public int Port { get; }

    /// <summary>The address to give the app in STREAMSTUDIO_TEST_TWITCH_EVENTSUB_URL.</summary>
    public Uri Uri { get; }

    /// <summary>Every connection Stream Studio made, in order.</summary>
    public IReadOnlyList<FakeEventSubSession> Sessions
    {
        get { lock (_sessions) return [.. _sessions]; }
    }

    /// <summary>Starts it on the first free port from <see cref="FakeTwitchApiServer.FirstPort"/> to <see cref="FakeTwitchApiServer.LastPort"/>.</summary>
    public static async Task<FakeTwitchEventSubServer> StartAsync()
    {
        for (var port = FakeTwitchApiServer.FirstPort; port <= FakeTwitchApiServer.LastPort; port++)
        {
            var listenPort = port;
            var server = new FakeTwitchEventSubServer(listenPort);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, listenPort));
            builder.Logging.ClearProviders();
            var app = builder.Build();
            app.UseWebSockets();
            app.Map("/ws", server.HandleAsync);
            try
            {
                await app.StartAsync().ConfigureAwait(false);
                server._app = app;
                return server;
            }
            catch (IOException)
            {
                // That port is taken (the stand-in API may have it): try the next one.
                await app.DisposeAsync().ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException(string.Create(
            CultureInfo.InvariantCulture,
            $"No free port for the stand-in EventSub server between {FakeTwitchApiServer.FirstPort} and {FakeTwitchApiServer.LastPort}."));
    }

    /// <summary>Whether the session with this id is still open: Twitch takes subscriptions only for an open session.</summary>
    public bool IsOpen(string sessionId)
    {
        lock (_sessions) return _sessions.Any(session => session.IsOpen && string.Equals(session.Id, sessionId, StringComparison.Ordinal));
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not { } app) return;
        _app = null;
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await app.StopAsync(stop.Token).ConfigureAwait(false);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var session = new FakeEventSubSession(socket, Interlocked.Increment(ref _count), context.Request.QueryString.Value ?? string.Empty);
        lock (_sessions) _sessions.Add(session);
        await session.RunAsync(KeepaliveSeconds, KeepaliveEvery, context.RequestAborted).ConfigureAwait(false);
    }
}

/// <summary>One connection Stream Studio made to the stand-in EventSub server.</summary>
internal sealed class FakeEventSubSession
{
    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _clientMessages;
    private int _messages;
    private volatile bool _open = true;

    public FakeEventSubSession(WebSocket socket, int number, string query)
    {
        _socket = socket;
        Number = number;
        Query = query;
    }

    /// <summary>1 for the first connection, 2 for the next, and so on.</summary>
    public int Number { get; }

    /// <summary>The session's id, as the welcome gives it.</summary>
    public string Id => "fake-eventsub-session-" + Number.ToString(CultureInfo.InvariantCulture);

    /// <summary>The query Stream Studio connected with (Twitch's address has none).</summary>
    public string Query { get; }

    public bool IsOpen => _open;

    /// <summary>Text or binary messages Stream Studio sent. Twitch's docs allow none.</summary>
    public int ClientMessages => Volatile.Read(ref _clientMessages);

    /// <summary>Done once the connection is closed, by either side.</summary>
    public Task Closed => _closed.Task;

    /// <summary>Sends a notification for one of the session's subscriptions, the way Twitch does, and returns its message id.</summary>
    /// <param name="messageId">The id of a notification sent before, to send it again (Twitch can).</param>
    public async Task<string> NotifyAsync(string type, string version, JsonObject evt, string? messageId = null)
    {
        ArgumentNullException.ThrowIfNull(evt);
        var id = messageId ?? NextId();
        var subscription = new JsonObject
        {
            ["id"] = "fake-subscription-" + type,
            ["status"] = "enabled",
            ["type"] = type,
            ["version"] = version,
            ["cost"] = 0,
            ["condition"] = new JsonObject { ["broadcaster_user_id"] = FakeTwitchApiServer.UserId },
            ["transport"] = new JsonObject { ["method"] = "websocket", ["session_id"] = Id },
            ["created_at"] = "2026-11-01T17:00:00.000000000Z",
        };
        await SendAsync(Message(id, "notification", type, version, new JsonObject { ["subscription"] = subscription, ["event"] = evt.DeepClone() })).ConfigureAwait(false);
        return id;
    }

    internal async Task RunAsync(int keepaliveSeconds, TimeSpan keepaliveEvery, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task? keepalive = null;
        try
        {
            await SendAsync(Message(NextId(), "session_welcome", null, null, new JsonObject
            {
                ["session"] = new JsonObject
                {
                    ["id"] = Id,
                    ["status"] = "connected",
                    ["connected_at"] = "2026-11-01T17:00:00.000000000Z",
                    ["keepalive_timeout_seconds"] = keepaliveSeconds,
                    ["reconnect_url"] = null,
                },
            })).ConfigureAwait(false);
            keepalive = KeepAliveAsync(keepaliveEvery, stop.Token);
            await ReadUntilClosedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            _open = false;
            await stop.CancelAsync().ConfigureAwait(false);
            if (keepalive is not null)
            {
                try
                {
                    await keepalive.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }

            _closed.TrySetResult();
        }
    }

    private async Task KeepAliveAsync(TimeSpan every, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(every, cancellationToken).ConfigureAwait(false);
            await SendAsync(Message(NextId(), "session_keepalive", null, null, new JsonObject())).ConfigureAwait(false);
        }
    }

    private async Task ReadUntilClosedAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        while (_socket.State is WebSocketState.Open or WebSocketState.CloseSent)
        {
            var result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (_socket.State == WebSocketState.CloseReceived)
                {
                    await _send.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                    try
                    {
                        await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).ConfigureAwait(false);
                    }
                    finally
                    {
                        _send.Release();
                    }
                }

                return;
            }

            if (result.EndOfMessage) Interlocked.Increment(ref _clientMessages);
        }
    }

    private async Task SendAsync(string json)
    {
        await _send.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_socket.State != WebSocketState.Open) throw new WebSocketException("The connection to Stream Studio is closed.");
            await _socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _send.Release();
        }
    }

    private string NextId() => string.Create(CultureInfo.InvariantCulture, $"fake-message-{Number}-{Interlocked.Increment(ref _messages)}");

    private static string Message(string id, string type, string? subscriptionType, string? subscriptionVersion, JsonObject payload)
    {
        var metadata = new JsonObject
        {
            ["message_id"] = id,
            ["message_type"] = type,
            ["message_timestamp"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture),
        };
        if (subscriptionType is not null)
        {
            metadata["subscription_type"] = subscriptionType;
            metadata["subscription_version"] = subscriptionVersion;
        }

        return new JsonObject { ["metadata"] = metadata, ["payload"] = payload }.ToJsonString();
    }
}
