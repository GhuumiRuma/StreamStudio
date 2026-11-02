using System.Net;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace StreamStudio.IntegrationTests.Chat;

/// <summary>
/// A stand-in for Twitch's chat server, on 127.0.0.1:19800-19899 only, so chat tests never reach Twitch or anyone's
/// real channel. It accepts Stream Studio's anonymous read-only sign-in, answers PING, records what it's sent, and
/// sends whatever chat lines a test gives it.
/// </summary>
internal sealed class FakeTwitchChatServer : IAsyncDisposable
{
    public const int FirstPort = 19800;
    public const int LastPort = 19899;

    private readonly WebApplication _app;
    private readonly List<string> _received = [];
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private WebSocket? _socket;
    private int _connections;
    private int _open;

    private FakeTwitchChatServer(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    public int Port { get; }

    public Uri Uri => new($"ws://127.0.0.1:{Port}/");

    /// <summary>How many times Stream Studio has connected.</summary>
    public int Connections => Volatile.Read(ref _connections);

    /// <summary>How many connections are open right now.</summary>
    public int OpenConnections => Volatile.Read(ref _open);

    public IReadOnlyList<string> Received
    {
        get { lock (_received) return _received.ToArray(); }
    }

    public static async Task<FakeTwitchChatServer> StartAsync()
    {
        for (var port = FirstPort; port <= LastPort; port++)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, port));
            var app = builder.Build();
            app.UseWebSockets();
            var server = new FakeTwitchChatServer(app, port);
            app.Map("/", server.HandleAsync);
            try
            {
                await app.StartAsync();
                return server;
            }
            catch (IOException)
            {
                // That port is taken: try the next one in the range.
                await app.DisposeAsync();
            }
        }

        throw new InvalidOperationException($"No free 127.0.0.1 port between {FirstPort} and {LastPort}.");
    }

    /// <summary>Waits for Stream Studio to join a channel and returns the channel's name.</summary>
    public async Task<string> WaitForJoinAsync(TimeSpan timeout)
    {
        var stop = DateTime.UtcNow + timeout;
        while (true)
        {
            var join = Received.LastOrDefault(l => l.StartsWith("JOIN #", StringComparison.Ordinal));
            if (join is not null) return join[6..];
            if (DateTime.UtcNow > stop) throw new TimeoutException("Stream Studio didn't join a chat channel.");
            await Task.Delay(20);
        }
    }

    /// <summary>Sends one chat line (without its line ending) to the open connection.</summary>
    public async Task SendAsync(string line)
    {
        var socket = Volatile.Read(ref _socket) ?? throw new InvalidOperationException("Stream Studio isn't connected.");
        await _sendLock.WaitAsync();
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(line + "\r\n"), WebSocketMessageType.Text, true, CancellationToken.None);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        Interlocked.Increment(ref _connections);
        Interlocked.Increment(ref _open);
        Volatile.Write(ref _socket, socket);
        try
        {
            var pending = new StringBuilder();
            var bytes = new byte[4096];
            while (socket.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result;
                try
                {
                    result = await socket.ReceiveAsync(bytes, context.RequestAborted);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
                {
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                    break;
                }

                pending.Append(Encoding.UTF8.GetString(bytes, 0, result.Count));
                foreach (var line in TakeLines(pending))
                {
                    lock (_received) _received.Add(line);
                    if (line.StartsWith("PING", StringComparison.Ordinal)) await SendAsync("PONG :tmi.twitch.tv");
                }
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _socket, null, socket);
            Interlocked.Decrement(ref _open);
        }
    }

    private static List<string> TakeLines(StringBuilder pending)
    {
        var text = pending.ToString();
        var lines = new List<string>();
        var start = 0;
        int end;
        while ((end = text.IndexOf("\r\n", start, StringComparison.Ordinal)) >= 0)
        {
            lines.Add(text[start..end]);
            start = end + 2;
        }

        pending.Clear().Append(text[start..]);
        return lines;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _sendLock.Dispose();
    }
}
