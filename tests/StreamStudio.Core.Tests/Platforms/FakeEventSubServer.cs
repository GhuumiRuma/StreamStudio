using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// A stand-in for Twitch's EventSub WebSocket server on this PC (ws://127.0.0.1), scripted per connection, for the
/// protocol tests. It speaks the messages in Twitch's docs and records anything the client sends (Twitch closes a
/// connection whose client sends anything but a Pong). Nothing here reaches Twitch.
/// </summary>
internal sealed class FakeEventSubServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Func<FakeEventSubConnection, Task> _script;
    private readonly List<FakeEventSubConnection> _connections = [];
    private int _count;

    private FakeEventSubServer(WebApplication app, Func<FakeEventSubConnection, Task> script)
    {
        _app = app;
        _script = script;
    }

    /// <summary>ws://127.0.0.1:port/ws</summary>
    public Uri Endpoint { get; private set; } = null!;

    public IReadOnlyList<FakeEventSubConnection> Connections
    {
        get
        {
            lock (_connections) return [.. _connections];
        }
    }

    /// <param name="pingEvery">When set, the server pings this often and drops a client that doesn't answer in time.</param>
    public static async Task<FakeEventSubServer> StartAsync(Func<FakeEventSubConnection, Task> script, TimeSpan? pingEvery = null, TimeSpan? pongWithin = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var options = new WebSocketOptions();
        if (pingEvery is { } every)
        {
            options.KeepAliveInterval = every;
            options.KeepAliveTimeout = pongWithin ?? TimeSpan.FromSeconds(1);
        }

        app.UseWebSockets(options);
        var server = new FakeEventSubServer(app, script);
        app.Map("/ws", server.HandleAsync);
        await app.StartAsync(TestContext.Current.CancellationToken);
        server.Endpoint = new Uri("ws://127.0.0.1:" + new Uri(app.Urls.Single()).Port + "/ws");
        return server;
    }

    private async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var connection = new FakeEventSubConnection(socket, context.Request.QueryString.Value ?? string.Empty, Interlocked.Increment(ref _count), Endpoint);
        lock (_connections) _connections.Add(connection);
        var script = Task.Run(async () =>
        {
            try
            {
                await _script(connection);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
            }
        });
        await connection.ReadUntilClosedAsync();
        await script.WaitAsync(TimeSpan.FromSeconds(5));
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

/// <summary>One client connection to the fake EventSub server.</summary>
internal sealed class FakeEventSubConnection(WebSocket socket, string query, int number, Uri endpoint)
{
    private readonly SemaphoreSlim _send = new(1, 1);
    private int _clientMessages;
    private int _messageIds;

    /// <summary>The server's own address (ws://127.0.0.1:port/ws), for telling the client to move.</summary>
    public Uri Endpoint { get; } = endpoint;

    /// <summary>The address's query, for telling a connection Twitch moved her to ("?moved=1") from a new one.</summary>
    public string Query { get; } = query;

    /// <summary>1 for the first connection, 2 for the next, and so on.</summary>
    public int Number { get; } = number;

    public string SessionId => "fake-session-" + Number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Text or binary messages the client sent. Twitch's docs allow none.</summary>
    public int ClientMessages => Volatile.Read(ref _clientMessages);

    /// <summary>Done once the connection is closed, by either side.</summary>
    public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task WelcomeAsync(int keepaliveSeconds = 10) => SendAsync(Message("session_welcome", null, new JsonObject
    {
        ["session"] = new JsonObject
        {
            ["id"] = SessionId,
            ["status"] = "connected",
            ["connected_at"] = "2026-11-01T17:00:00.000000000Z",
            ["keepalive_timeout_seconds"] = keepaliveSeconds,
            ["reconnect_url"] = null,
        },
    }));

    public Task KeepaliveAsync() => SendAsync(Message("session_keepalive", null, new JsonObject()));

    public Task NotifyAsync(string type, string evt, string? messageId = null) => SendAsync(Message("notification", type, new JsonObject
    {
        ["subscription"] = Subscription(type, "enabled"),
        ["event"] = JsonNode.Parse(evt),
    }, messageId));

    public Task ReconnectAsync(string url) => SendAsync(Message("session_reconnect", null, new JsonObject
    {
        ["session"] = new JsonObject
        {
            ["id"] = SessionId,
            ["status"] = "reconnecting",
            ["keepalive_timeout_seconds"] = null,
            ["reconnect_url"] = url,
            ["connected_at"] = "2026-11-01T17:00:00.000000000Z",
        },
    }));

    public Task RevokeAsync(string type, string because) => SendAsync(Message("revocation", type, new JsonObject { ["subscription"] = Subscription(type, because) }));

    /// <summary>Closes the connection the way Twitch does, with one of its close codes (4000 to 4007).</summary>
    public async Task CloseAsync(int code)
    {
        await _send.WaitAsync();
        try
        {
            await socket.CloseOutputAsync((WebSocketCloseStatus)code, "fake close", CancellationToken.None);
        }
        finally
        {
            _send.Release();
        }
    }

    public async Task SendAsync(string json)
    {
        await _send.WaitAsync();
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
        }
        finally
        {
            _send.Release();
        }
    }

    internal async Task ReadUntilClosedAsync()
    {
        var buffer = new byte[4096];
        try
        {
            while (socket.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (socket.State == WebSocketState.CloseReceived)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                    }

                    break;
                }

                if (result.EndOfMessage) Interlocked.Increment(ref _clientMessages);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            Closed.TrySetResult();
        }
    }

    private string NextId() => "fake-message-" + Number.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + Interlocked.Increment(ref _messageIds).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private string Message(string type, string? subscriptionType, JsonObject payload, string? messageId = null)
    {
        var metadata = new JsonObject
        {
            ["message_id"] = messageId ?? NextId(),
            ["message_type"] = type,
            ["message_timestamp"] = "2026-11-01T17:00:01.000000000Z",
        };
        if (subscriptionType is not null)
        {
            metadata["subscription_type"] = subscriptionType;
            metadata["subscription_version"] = "1";
        }

        return new JsonObject { ["metadata"] = metadata, ["payload"] = payload }.ToJsonString();
    }

    private JsonObject Subscription(string type, string status) => new()
    {
        ["id"] = "fake-subscription",
        ["status"] = status,
        ["type"] = type,
        ["version"] = "1",
        ["cost"] = 0,
        ["condition"] = new JsonObject(),
        ["transport"] = new JsonObject { ["method"] = "websocket", ["session_id"] = SessionId },
        ["created_at"] = "2026-11-01T17:00:00.000000000Z",
    };
}
