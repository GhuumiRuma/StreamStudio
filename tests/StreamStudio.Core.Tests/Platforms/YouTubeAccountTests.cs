using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.YouTube;
using StreamStudio.Core.Security;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class YouTubeAccountTests
{
    private static readonly Uri Callback = new("http://127.0.0.1:17645/auth/youtube/callback");

    [Fact]
    public async Task Sign_in_saves_and_refreshes_session_and_disconnect_revokes_it()
    {
        var clock = new FakeTimeProvider();
        var handler = new Handler();
        var secrets = new TestSecrets();
        var masker = new SecretMasker(null);
        using var api = new YouTubeApi(masker, clock, handler);
        using var account = new YouTubeAccount(api, secrets, masker, clock);
        var address = account.BeginConnect("client-id", "client-secret", Callback)!;
        var state = State(address);
        Assert.False(await account.CompleteConnectAsync("wrong", "code"));
        Assert.Empty(handler.Requests);
        Assert.True(await account.CompleteConnectAsync(state, "auth-code"));
        Assert.False(await account.CompleteConnectAsync(state, "auth-code"));
        Assert.Equal(new YouTubeAccountStatus(ChannelConnection.Connected, "My channel"), account.Status);
        Assert.True(secrets.Has("youtube.account"));
        Assert.True(secrets.Has("youtube.app"));
        Assert.Equal(new YouTubeAppCredentials("client-id", "client-secret"), account.SavedCredentials);
        Assert.DoesNotContain("client-secret", masker.Mask("client-secret"));
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal("access-two", await account.GetAccessTokenAsync(CancellationToken.None));
        Assert.Equal("access-two", await account.GetAccessTokenAsync(CancellationToken.None));
        Assert.Single(handler.Requests, r => r.Body.Contains("grant_type=refresh_token", StringComparison.Ordinal));
        Assert.DoesNotContain("access-two", masker.Mask("access-two"));
        using var reloaded = new YouTubeAccount(api, secrets, masker, clock);
        Assert.Equal("My channel", reloaded.Status.Name);
        Assert.True(await reloaded.DisconnectAsync());
        Assert.False(secrets.Has("youtube.account"));
        Assert.True(secrets.Has("youtube.app"));
        Assert.Equal(ChannelConnection.NotConnected, reloaded.Status.Connection);
        Assert.Equal(new YouTubeAppCredentials("client-id", "client-secret"), reloaded.SavedCredentials);
        Assert.Contains(handler.Requests, r => r.Path == "/revoke" && r.Body.Contains("refresh-one", StringComparison.Ordinal));
        using var afterDisconnect = new YouTubeAccount(api, secrets, masker, clock);
        Assert.Equal(new YouTubeAppCredentials("client-id", "client-secret"), afterDisconnect.SavedCredentials);
    }

    [Fact]
    public void Existing_sign_ins_migrate_their_app_credentials()
    {
        var secrets = new TestSecrets();
        var session = new YouTubeSession(
            "old-client",
            "old-secret",
            "Old channel",
            new YouTubeTokens("access", "refresh", DateTimeOffset.UtcNow.AddHours(1)));
        secrets.Set("youtube.account", JsonSerializer.Serialize(session));

        using var api = new YouTubeApi(new SecretMasker(null), TimeProvider.System, new Handler());
        using var account = new YouTubeAccount(
            api,
            secrets,
            new SecretMasker(null),
            TimeProvider.System);

        Assert.Equal(new YouTubeAppCredentials("old-client", "old-secret"), account.SavedCredentials);
        Assert.True(secrets.Has("youtube.app"));
        Assert.Equal(ChannelConnection.Connected, account.Status.Connection);
    }

    [Fact]
    public void Invalid_connection_attempt_only_changes_the_problem()
    {
        var saved = new YouTubeAppCredentials("saved-client", "saved-secret");
        var secrets = new TestSecrets();
        secrets.Set("youtube.app", JsonSerializer.Serialize(saved));
        using var api = new YouTubeApi(new SecretMasker(null), TimeProvider.System, new Handler());
        using var account = new YouTubeAccount(api, secrets, new SecretMasker(null), TimeProvider.System);
        var changes = 0;
        account.Changed += (_, _) => changes++;

        Assert.Null(account.BeginConnect("edited-client", "invalid\nsecret", Callback));

        Assert.Equal(ChannelConnection.NotConnected, account.Status.Connection);
        Assert.NotNull(account.Status.Problem);
        Assert.Equal(saved, account.SavedCredentials);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Cancelled_callback_cannot_restore_account()
    {
        var handler = new Handler { PauseExchange = true };
        var secrets = new TestSecrets();
        using var api = new YouTubeApi(new SecretMasker(null), TimeProvider.System, handler);
        using var account = new YouTubeAccount(api, secrets, new SecretMasker(null), TimeProvider.System);
        var address = account.BeginConnect("client", "secret", Callback)!;
        var completing = account.CompleteConnectAsync(State(address), "code");
        await handler.ExchangeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        account.CancelConnect();
        handler.ContinueExchange.TrySetResult();
        Assert.False(await completing);
        Assert.Equal(ChannelConnection.NotConnected, account.Status.Connection);
        Assert.False(secrets.Has("youtube.account"));
        Assert.Equal(new YouTubeAppCredentials("client", "secret"), account.SavedCredentials);
    }

    [Fact]
    public async Task Invalid_refresh_requires_sign_in_again()
    {
        var clock = new FakeTimeProvider();
        var handler = new Handler { RejectRefresh = true };
        var secrets = new TestSecrets();
        using var api = new YouTubeApi(new SecretMasker(null), clock, handler);
        using var account = new YouTubeAccount(api, secrets, new SecretMasker(null), clock);
        var address = account.BeginConnect("client", "secret", Callback)!;
        Assert.True(await account.CompleteConnectAsync(State(address), "code"));
        clock.Advance(TimeSpan.FromHours(1));
        await Assert.ThrowsAsync<YouTubeApiException>(() => account.GetAccessTokenAsync(CancellationToken.None));
        Assert.Equal(ChannelConnection.NeedsReconnect, account.Status.Connection);
        Assert.False(secrets.Has("youtube.account"));
        Assert.Equal(new YouTubeAppCredentials("client", "secret"), account.SavedCredentials);
        Assert.True(secrets.Has("youtube.app"));
    }

    [Fact]
    public async Task Only_a_listed_broadcast_can_be_selected_and_selection_survives_restart()
    {
        var handler = new Handler();
        var secrets = new TestSecrets();
        using var api = new YouTubeApi(new SecretMasker(null), TimeProvider.System, handler);
        using var account = new YouTubeAccount(api, secrets, new SecretMasker(null), TimeProvider.System);
        var address = account.BeginConnect("client", "secret", Callback)!;
        Assert.True(await account.CompleteConnectAsync(State(address), "code"));
        await Assert.ThrowsAsync<YouTubeApiException>(() => account.SelectBroadcastAsync("not-owned"));
        Assert.Null(account.SelectedBroadcastId);
        await account.SelectBroadcastAsync("upcoming");
        using var reloaded = new YouTubeAccount(api, secrets, new SecretMasker(null), TimeProvider.System);
        Assert.Equal("upcoming", reloaded.SelectedBroadcastId);
    }

    [Fact]
    public async Task Channel_requires_a_selection_and_polls_only_when_live_and_enabled()
    {
        var handler = new Handler();
        using var api = new YouTubeApi(new SecretMasker(null), TimeProvider.System, handler);
        using var account = new YouTubeAccount(api, new LockedSecrets(), new SecretMasker(null), TimeProvider.System);
        var address = account.BeginConnect("client", "secret", Callback)!;
        Assert.True(await account.CompleteConnectAsync(State(address), "code"));
        var initial = new AppSettings();
        initial.Destinations.First(d => d.Id == DestinationSettings.YouTubeId).Enabled = true;
        var settings = new TwitchTestSettings(initial);
        var live = new FakeSoundKeys();
        using var channel = new YouTubeChannel(account, live, settings, NullLogger<YouTubeChannel>.Instance);
        channel.Start();
        Assert.Equal(TitleProblem.NoBroadcast, (await channel.ReadTitleAsync()).Problem);
        Assert.Null(channel.Status.Target);
        var changed = 0;
        channel.Changed += (_, _) => changed++;
        await account.SelectBroadcastAsync("upcoming");
        // The title box reloads when the broadcast it writes to changes.
        Assert.Equal("upcoming", channel.Status.Target);
        Assert.True(changed > 0);
        Assert.Equal("Title", (await channel.ReadTitleAsync()).Title);
        Assert.Equal(ViewerCount.None, channel.Status.Viewers);
        live.GoLive();
        await Checks.UntilAsync(() => channel.Status.Viewers == ViewerCount.Of(12), "YouTube viewers");
        settings.Update(s => s.Destinations.First(d => d.Id == DestinationSettings.YouTubeId).Enabled = false);
        Assert.Equal(ViewerCount.None, channel.Status.Viewers);
    }

    private static string State(Uri uri) => Uri.UnescapeDataString(uri.Query.TrimStart('?').Split('&')
        .Single(s => s.StartsWith("state=", StringComparison.Ordinal))[6..]);

    private sealed class Handler : HttpMessageHandler
    {
        public readonly List<(string Path, string Body)> Requests = [];
        public bool RejectRefresh { get; init; }
        public bool PauseExchange { get; init; }
        public TaskCompletionSource ExchangeStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ContinueExchange { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((path, body));
            if (path == "/token")
            {
                if (body.Contains("grant_type=refresh_token", StringComparison.Ordinal))
                    return Reply(RejectRefresh ? HttpStatusCode.BadRequest : HttpStatusCode.OK, """{"access_token":"access-two","expires_in":3600}""");
                if (PauseExchange)
                {
                    ExchangeStarted.TrySetResult();
                    await ContinueExchange.Task.WaitAsync(cancellationToken);
                }
                return Reply(HttpStatusCode.OK, """{"access_token":"access-one","refresh_token":"refresh-one","expires_in":3600}""");
            }
            if (path == "/youtube/v3/channels")
                return Reply(HttpStatusCode.OK, """{"items":[{"snippet":{"title":"My channel"}}]}""");
            if (path == "/youtube/v3/liveBroadcasts")
                return Reply(HttpStatusCode.OK, """{"items":[{"id":"upcoming","snippet":{"title":"Soon"}}]}""");
            if (path == "/youtube/v3/videos")
                return Reply(HttpStatusCode.OK, """{"items":[{"snippet":{"title":"Title","categoryId":"20"},"liveStreamingDetails":{"concurrentViewers":"12"}}]}""");
            if (path == "/revoke") return Reply(HttpStatusCode.OK, "");
            return Reply(HttpStatusCode.NotFound, "");
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
    }
}
