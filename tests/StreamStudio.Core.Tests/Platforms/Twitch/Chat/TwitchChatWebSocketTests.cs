#pragma warning disable CS0067
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Platforms.Twitch.Chat;
using StreamStudio.Core.Tests.Storage;

namespace StreamStudio.Core.Tests.Platforms.Twitch.Chat;

public sealed class TwitchChatWebSocketTests
{
    [Fact]
    public async Task FakeServerHandshakePingSplitMessagesAndReconnect()
    {
        await using var server = await FakeIrcServer.StartAsync(async (s, socket) =>
        {
            await s.WaitForJoinAsync("alexexample");
            await s.SendAsync(socket, "PING :tmi.twitch.tv\r\n");
            await s.SendRawAsync(socket, ":tmi.twitch.tv ROOMSTATE #alexex");
            await s.SendRawAsync(socket, "ample\r\n@id=1;display-name=Viewer :viewer!u@h PRIVMSG #alexexample :hello\r\n@id=2 :viewer!u@h PRIVMSG #alexexample :second\r\nRECONNECT\r\n");
        });
        var studio = new FakeStudio("alexexample");
        await using var feed = CreateSource(studio, server.Uri, TimeSpan.FromMilliseconds(500));
        var messages = new List<ChatMessage>();
        var states = new List<ChatConnectionState>();
        feed.MessageReceived += (_, m) => { lock (messages) messages.Add(m); };
        feed.StatusChanged += (_, _) => { lock (states) states.Add(feed.Status.State); };
        feed.SetWanted(true);
        await EventuallyAsync(() => messages.Count >= 2 && server.Lines.Any(l => l.StartsWith("PONG :tmi.twitch.tv", StringComparison.Ordinal)));
        var received = server.Lines;
        Assert.Contains("CAP REQ :twitch.tv/tags twitch.tv/commands", received);
        Assert.Contains("PASS SCHMOOPIIE", received);
        Assert.Contains(received, l => l.StartsWith("NICK justinfan", StringComparison.Ordinal));
        Assert.Contains("JOIN #alexexample", received);

        // RECONNECT drops the connection; with a 20 ms wait it may already be back, so check it went through Reconnecting.
        await EventuallyAsync(() => { lock (states) return states.Contains(ChatConnectionState.Reconnecting); });
        lock (messages) Assert.All(messages, m => Assert.Equal(ChatPlatform.Twitch, m.Platform));
    }

    [Fact]
    public async Task NothingConnectsUntilChatIsWanted()
    {
        await using var server = await FakeIrcServer.StartAsync(async (s, socket) =>
        {
            var channel = await s.WaitForAnyJoinAsync();
            await s.SendAsync(socket, $":tmi.twitch.tv ROOMSTATE #{channel}\r\n");
        });
        var studio = new FakeStudio("sample_channel");
        await using var source = CreateSource(studio, server.Uri, TimeSpan.FromMilliseconds(500));
        studio.SetChannel("sample_channel");
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Equal(ChatConnectionState.Off, source.Status.State);
        Assert.Equal(0, server.Connections);
        source.SetWanted(true);
        await EventuallyAsync(() => source.Status.State == ChatConnectionState.Connected);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task NoRoomstateAndSuspendedNoticeFailFriendly()
    {
        await using var noRoomstate = await FakeIrcServer.StartAsync(async (s, _) => await s.WaitForJoinAsync("missing"));
        var missingStudio = new FakeStudio("missing");
        await using var missingFeed = CreateSource(missingStudio, noRoomstate.Uri, TimeSpan.FromMilliseconds(80));
        missingFeed.SetWanted(true);
        await EventuallyAsync(() => missingFeed.Status.State == ChatConnectionState.Failed);
        Assert.Equal("Couldn't join missing's chat — check the channel name.", missingFeed.Status.Problem);

        await using var suspended = await FakeIrcServer.StartAsync(async (s, socket) =>
        {
            await s.WaitForJoinAsync("gone");
            await s.SendAsync(socket, "@msg-id=msg_channel_suspended :tmi.twitch.tv NOTICE #gone :bad\r\n");
        });
        var goneStudio = new FakeStudio("gone");
        await using var goneFeed = CreateSource(goneStudio, suspended.Uri, TimeSpan.FromMilliseconds(500));
        goneFeed.SetWanted(true);
        await EventuallyAsync(() => goneFeed.Status.State == ChatConnectionState.Failed);
        Assert.Equal("That channel doesn't exist or is suspended.", goneFeed.Status.Problem);
    }

    [Fact]
    public async Task ChannelSwitchAndNotWantedChangeState()
    {
        await using var server = await FakeIrcServer.StartAsync(async (s, socket) =>
        {
            var channel = await s.WaitForAnyJoinAsync();
            await s.SendAsync(socket, $":tmi.twitch.tv ROOMSTATE #{channel}\r\n");
        });
        var studio = new FakeStudio("first");
        await using var feed = CreateSource(studio, server.Uri, TimeSpan.FromMilliseconds(500));
        var removals = new List<ChatDeletion>();
        feed.MessageDeleted += (_, d) => { lock (removals) removals.Add(d); };
        feed.SetWanted(true);
        await EventuallyAsync(() => feed.Status.State == ChatConnectionState.Connected);
        studio.SetChannel("second");
        await EventuallyAsync(() => server.Lines.Contains("JOIN #second"));
        feed.SetWanted(false);
        await EventuallyAsync(() => feed.Status.State == ChatConnectionState.Off);
        Assert.Null(feed.Status.Channel);
        lock (removals)
        {
            // Switching channels and closing both clear that channel's messages, and only Twitch's.
            Assert.Equal(2, removals.Count);
            Assert.All(removals, d => Assert.True(d.All && d.Platform == ChatPlatform.Twitch));
        }
    }

    private static TwitchChatSource CreateSource(FakeStudio studio, Uri uri, TimeSpan joinTimeout) =>
        new(studio, TimeProvider.System, new TwitchChatOptions { Endpoint = uri, JoinTimeout = joinTimeout, InitialBackoff = TimeSpan.FromMilliseconds(20) }, NullLogger<TwitchChatSource>.Instance);

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var stop = DateTimeOffset.UtcNow.AddSeconds(3);
        while (DateTimeOffset.UtcNow < stop)
        {
            if (condition()) return;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        Assert.True(condition());
    }

    /// <summary>The studio in memory with chat on for <paramref name="channel"/>.</summary>
    private sealed class FakeStudio(string channel) : InMemoryStudio(ChatOn(channel))
    {
        public void SetChannel(string channel) => Update(StudioAreas.Chat, state => state.Chat.Channel = channel);

        private static StudioState ChatOn(string channel)
        {
            var state = StudioState.CreateDefault();
            state.Chat.Enabled = true;
            state.Chat.Channel = channel;
            return state;
        }
    }

    private sealed class FakeIrcServer : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly Func<FakeIrcServer, WebSocket, Task> _script;
        private readonly TaskCompletionSource<string> _join = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private FakeIrcServer(WebApplication app, Func<FakeIrcServer, WebSocket, Task> script) { _app = app; _script = script; }
        public Uri Uri { get; private set; } = null!;
        private readonly List<string> _received = [];

        /// <summary>What the client has sent so far; the client may still be sending (after a reconnect), so it's a copy.</summary>
        public string[] Lines { get { lock (_received) return [.. _received]; } }
        private int _connections;
        public int Connections => Volatile.Read(ref _connections);

        public static async Task<FakeIrcServer> StartAsync(Func<FakeIrcServer, WebSocket, Task> script)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.UseWebSockets();
            var server = new FakeIrcServer(app, script);
            app.Map("/", server.HandleAsync);
            await app.StartAsync(TestContext.Current.CancellationToken);
            server.Uri = new Uri("ws://127.0.0.1:" + new Uri(app.Urls.Single()).Port + "/");
            return server;
        }

        private async Task HandleAsync(HttpContext context)
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            Interlocked.Increment(ref _connections);
            var scriptTask = _script(this, socket);
            var buffer = new StringBuilder();
            var bytes = new byte[4096];
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(bytes, TestContext.Current.CancellationToken);
                if (result.MessageType == WebSocketMessageType.Close) break;
                buffer.Append(Encoding.UTF8.GetString(bytes, 0, result.Count));
                foreach (var line in Drain(buffer))
                {
                    lock (_received) _received.Add(line);
                    if (line.StartsWith("JOIN #", StringComparison.Ordinal)) _join.TrySetResult(line[6..]);
                }
                if (scriptTask.IsCompleted) await scriptTask;
            }
        }

        public async Task<string> WaitForAnyJoinAsync() => await _join.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        public async Task WaitForJoinAsync(string channel) => Assert.Equal(channel, await WaitForAnyJoinAsync());
        public async Task SendAsync(WebSocket socket, string line) => await SendRawAsync(socket, line);
        public async Task SendRawAsync(WebSocket socket, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);
        }

        private static IEnumerable<string> Drain(StringBuilder buffer)
        {
            var text = buffer.ToString();
            var consumed = 0;
            while (true)
            {
                var index = text.IndexOf("\r\n", consumed, StringComparison.Ordinal);
                if (index < 0) break;
                yield return text[consumed..index];
                consumed = index + 2;
            }
            buffer.Clear();
            if (consumed < text.Length) buffer.Append(text[consumed..]);
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }
}
