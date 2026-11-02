using System.Collections.Concurrent;
using System.Text.Json;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// Twitch's EventSub WebSocket protocol (0.12.0), against a stand-in server on this PC: the welcome, subscribing after it,
/// keepalives, Twitch moving the connection, close codes, pings, and messages sent twice. Nothing here reaches Twitch.
/// </summary>
public sealed class TwitchEventSubTests
{
    private const string Follow = """{"user_id":"1234","user_login":"cool_user","user_name":"Cool_User","broadcaster_user_id":"1337","followed_at":"2026-11-01T17:00:00Z"}""";
    private const string Raid = """{"from_broadcaster_user_name":"Cool_User","from_broadcaster_user_login":"cool_user","to_broadcaster_user_id":"1337","viewers":9}""";

    [Fact]
    public async Task After_the_welcome_it_subscribes_hears_each_event_once_and_sends_Twitch_nothing()
    {
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            await connection.WelcomeAsync();
            await connection.NotifyAsync("channel.follow", Follow, "same-message");
            await connection.NotifyAsync("channel.follow", Follow, "same-message");
            await connection.NotifyAsync("channel.raid", Raid);
            await connection.KeepaliveAsync();
        });
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint);

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Notifications.Count == 2, "both events to arrive");
        await Checks.StaysAsync(() => listener.Notifications.Count == 2, "a message Twitch sends twice is heard once");

        Assert.Equal(["fake-session-1"], listener.Sessions);
        Assert.Equal([EventSubConnection.Connecting, EventSubConnection.Connected], listener.Connections);
        Assert.Equal(["channel.follow", "channel.raid"], listener.Notifications.Select(static n => n.Type));
        Assert.Equal("Cool_User", listener.Notifications.First().Event.GetProperty("user_name").GetString());
        Assert.True(client.Running);

        await client.StopAsync();
        var only = Assert.Single(server.Connections);
        await only.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(0, only.ClientMessages);
        Assert.False(client.Running);
        Assert.DoesNotContain(EventSubConnection.Reconnecting, listener.Connections);
    }

    [Fact]
    public async Task A_connection_that_goes_quiet_counts_as_lost_and_a_new_session_is_subscribed()
    {
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            // The first one stops sending keepalives after its welcome; the next one is fine.
            await connection.WelcomeAsync(keepaliveSeconds: connection.Number == 1 ? 1 : 10);
        });
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint);

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Sessions.Count == 2, "a second session after the first went quiet");

        Assert.Equal(["fake-session-1", "fake-session-2"], listener.Sessions);
        Assert.Contains(EventSubConnection.Reconnecting, listener.Connections);
        Assert.Equal(EventSubConnection.Connected, listener.Connections.Last());
        await server.Connections[0].Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task When_Twitch_moves_the_connection_its_subscriptions_come_along_and_nothing_is_missed()
    {
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            if (connection.Number == 1)
            {
                await connection.WelcomeAsync();
                await connection.ReconnectAsync(connection.Endpoint + "?moved=1");

                // Until the new connection says hello, events still come here.
                await connection.NotifyAsync("channel.follow", Follow, "on-the-old-one");
                await connection.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return;
            }

            await Task.Delay(150);
            await connection.WelcomeAsync();
            await connection.NotifyAsync("channel.raid", Raid, "on-the-new-one");
        });
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint);

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Notifications.Count == 2, "events from both connections");
        await server.Connections[0].Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(["fake-session-1"], listener.Sessions);
        Assert.Equal(["fake-session-2"], listener.Moves);
        Assert.Equal("?moved=1", server.Connections[1].Query);
        Assert.Equal(["channel.follow", "channel.raid"], listener.Notifications.Select(static n => n.Type));
        Assert.DoesNotContain(EventSubConnection.Reconnecting, listener.Connections);
        Assert.Equal(2, client.Opened);
        Assert.Equal(0, server.Connections[1].ClientMessages);
    }

    [Fact]
    public async Task A_move_to_an_address_that_isnt_Twitchs_starts_again_from_the_start()
    {
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            await connection.WelcomeAsync();
            if (connection.Number == 1) await connection.ReconnectAsync("wss://eventsub.evil.example/ws");
        });
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint);

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Sessions.Count == 2, "a fresh session at Twitch's own address");

        Assert.Equal(string.Empty, server.Connections[1].Query);
        Assert.Empty(listener.Moves);
        Assert.Equal(2, client.Opened);
    }

    [Theory]
    [InlineData(4003)]
    [InlineData(4007)]
    public async Task When_Twitch_closes_the_connection_it_connects_again(int code)
    {
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            await connection.WelcomeAsync();
            if (connection.Number == 1) await connection.CloseAsync(code);
        });
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint);

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Sessions.Count == 2, "a new session after Twitch closed the first");

        Assert.Equal(["fake-session-1", "fake-session-2"], listener.Sessions);
    }

    [Fact]
    public async Task Twitch_has_ten_seconds_to_say_hello()
    {
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            if (connection.Number > 1) await connection.WelcomeAsync();
        });
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint, welcome: TimeSpan.FromMilliseconds(300));

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Sessions.Count == 1, "a session once a connection said hello");

        Assert.Equal(["fake-session-2"], listener.Sessions);
        await server.Connections[0].Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Twitchs_pings_are_answered_so_the_connection_stays()
    {
        await using var server = await FakeEventSubServer.StartAsync(
            async connection =>
            {
                await connection.WelcomeAsync();
                for (var i = 0; i < 12; i++)
                {
                    await Task.Delay(150);
                    await connection.KeepaliveAsync();
                }
            },
            pingEvery: TimeSpan.FromMilliseconds(150),
            pongWithin: TimeSpan.FromMilliseconds(600));
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint);

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Sessions.Count == 1, "connected");
        await Checks.StaysAsync(() => client.Opened == 1 && !server.Connections[0].Closed.Task.IsCompleted, "every ping gets its pong", forMs: 1500);

        Assert.DoesNotContain(EventSubConnection.Reconnecting, listener.Connections);
        Assert.Equal(0, server.Connections[0].ClientMessages);
    }

    [Fact]
    public async Task A_revocation_is_heard_once()
    {
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            await connection.WelcomeAsync();
            await connection.RevokeAsync("channel.cheer", "authorization_revoked");
        });
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint);

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Revocations.Count == 1, "the revocation");

        Assert.Equal(("channel.cheer", "authorization_revoked"), listener.Revocations.Single());
    }

    [Fact]
    public async Task A_message_it_cant_read_is_skipped_and_the_connection_carries_on()
    {
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            await connection.WelcomeAsync();
            await connection.SendAsync("""{"metadata":{"message_id":"no-payload","message_type":"notification","subscription_type":"channel.follow"}}""");
            await connection.SendAsync("""{"metadata":{"message_id":"odd-payload","message_type":"notification","subscription_type":"channel.follow"},"payload":[]}""");
            await connection.NotifyAsync("channel.follow", Follow, "readable");
        });
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint);

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Notifications.Count == 1, "the readable event after the two it couldn't read");
        await Checks.StaysAsync(() => client.Opened == 1 && listener.Notifications.Count == 1, "no new connection for a message it can't read");

        Assert.Equal(["fake-session-1"], listener.Sessions);
        Assert.DoesNotContain(EventSubConnection.Reconnecting, listener.Connections);
    }

    [Fact]
    public async Task Once_stopped_it_says_nothing_more()
    {
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            await connection.WelcomeAsync();
            await Task.Delay(300);
            await connection.NotifyAsync("channel.follow", Follow);
        });
        var listener = new RecordingListener();
        await using var client = Client(server.Endpoint);

        client.Start(listener);
        await Checks.UntilAsync(() => listener.Sessions.Count == 1, "connected");
        await client.StopAsync();
        await Checks.StaysAsync(() => listener.Notifications.IsEmpty, "nothing after it stopped", forMs: 600);

        Assert.Equal([EventSubConnection.Connecting, EventSubConnection.Connected], listener.Connections);
    }

    [Fact]
    public void Only_a_test_copy_of_the_app_can_point_it_at_a_stand_in_and_only_on_this_PC()
    {
        static TwitchEventSubOptions With(string? root, string? url) => TwitchEventSubOptions.ForEnvironment(name =>
            name == AppPaths.DataRootVariable ? root : name == TwitchEventSubOptions.TestEndpointVariable ? url : null);

        var twitch = new Uri("wss://eventsub.wss.twitch.tv/ws");
        Assert.Equal(twitch, With(null, null).Endpoint);
        Assert.Equal(twitch, With(null, "ws://127.0.0.1:9000/ws").Endpoint);
        Assert.Equal(new Uri("ws://127.0.0.1:9000/ws"), With(@"C:\test", "ws://127.0.0.1:9000/ws").Endpoint);
        Assert.Equal(twitch, With(@"C:\test", "ws://192.168.1.5:9000/ws").Endpoint);
        Assert.Equal(twitch, With(@"C:\test", "wss://127.0.0.1:9000/ws").Endpoint);
        Assert.Equal(twitch, With(@"C:\test", "ws://user:pass@127.0.0.1:9000/ws").Endpoint);
        Assert.Equal(twitch, With(@"C:\test", "not an address").Endpoint);
    }

    [Theory]
    [InlineData("wss://eventsub.wss.twitch.tv/ws?reconnect=abc", true)]
    [InlineData("wss://twitch.tv/ws", true)]
    [InlineData("ws://eventsub.wss.twitch.tv/ws", false)]
    [InlineData("wss://eventsub.wss.twitch.tv:8443/ws", false)]
    [InlineData("wss://eventsub.wss.twitch.tv.evil.example/ws", false)]
    [InlineData("wss://eviltwitch.tv/ws", false)]
    [InlineData("wss://user@eventsub.wss.twitch.tv/ws", false)]
    [InlineData("ws://127.0.0.1:9000/ws", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Twitch_can_move_the_connection_only_to_its_own_address(string? address, bool allowed)
    {
        var options = new TwitchEventSubOptions();
        Assert.Equal(allowed, options.SafeReconnect(address) is not null);
    }

    [Fact]
    public void A_stand_in_can_move_the_connection_only_on_its_own_address()
    {
        var options = new TwitchEventSubOptions { Endpoint = new Uri("ws://127.0.0.1:9000/ws") };

        Assert.NotNull(options.SafeReconnect("ws://127.0.0.1:9000/ws?moved=1"));
        Assert.Null(options.SafeReconnect("ws://127.0.0.1:9001/ws"));
        Assert.Null(options.SafeReconnect("ws://localhost:9000/ws"));
        Assert.NotNull(options.SafeReconnect("wss://eventsub.wss.twitch.tv/ws"));
    }

    private static TwitchEventSub Client(Uri endpoint, TimeSpan? welcome = null) =>
        new(
            new TwitchEventSubOptions
            {
                Endpoint = endpoint,
                WelcomeTimeout = welcome ?? TimeSpan.FromSeconds(5),
                KeepaliveGrace = TimeSpan.FromMilliseconds(200),
                InitialBackoff = TimeSpan.FromMilliseconds(50),
                MaxBackoff = TimeSpan.FromMilliseconds(200),
                ReconnectGrace = TimeSpan.FromSeconds(5),
                ConnectTimeout = TimeSpan.FromSeconds(5),
            },
            TimeProvider.System,
            new Recorder<TwitchEventSub>(new SharedLog()));

    /// <summary>What the connection told whoever runs it.</summary>
    internal sealed class RecordingListener : IEventSubListener
    {
        private readonly ConcurrentQueue<string> _sessions = new();
        private readonly ConcurrentQueue<string> _moves = new();
        private readonly ConcurrentQueue<EventSubConnection> _connections = new();

        public IReadOnlyList<string> Sessions => [.. _sessions];

        public IReadOnlyList<string> Moves => [.. _moves];

        public IReadOnlyList<EventSubConnection> Connections => [.. _connections];

        public ConcurrentQueue<(string Type, JsonElement Event)> Notifications { get; } = new();

        public ConcurrentQueue<(string Type, string? Because)> Revocations { get; } = new();

        public Task SubscribeAsync(string sessionId, CancellationToken cancellationToken)
        {
            _sessions.Enqueue(sessionId);
            return Task.CompletedTask;
        }

        public void Moved(string sessionId) => _moves.Enqueue(sessionId);

        public void Notification(string subscriptionType, JsonElement evt) => Notifications.Enqueue((subscriptionType, evt));

        public void Revoked(string subscriptionType, string? because) => Revocations.Enqueue((subscriptionType, because));

        public void ConnectionChanged(EventSubConnection connection) => _connections.Enqueue(connection);
    }
}
