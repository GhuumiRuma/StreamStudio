using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.Kick;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class KickAccountTests
{
    private static readonly Uri Callback = new("http://localhost:17645/auth/kick/callback");
    private const string Token = """{"access_token":"access-one","refresh_token":"refresh-one","expires_in":3600}""";
    private const string Refreshed = """{"access_token":"access-two","refresh_token":"refresh-two","expires_in":3600}""";
    private const string User = """{"data":[{"user_id":42,"name":"Streamer"}]}""";
    private const string Channel = """{"data":[{"stream_title":"Hello","category":{"id":9,"name":"Games"},"stream":{"is_live":true,"viewer_count":12}}]}""";
    private const string Categories = """{"data":[{"id":9,"name":"Games"}]}""";

    [Fact]
    public async Task Sign_in_checks_state_stores_credentials_and_renews_rotated_tokens()
    {
        var clock = new FakeTimeProvider();
        var secrets = new TestSecrets();
        var masker = new SecretMasker(null);
        var handler = new Handler();
        using var api = new KickApi(masker, clock, handler);
        using var account = new KickAccount(api, secrets, masker, clock);
        var address = account.BeginConnect("client-id", "client-secret", Callback)!;
        var state = State(address);
        Assert.False(await account.CompleteConnectAsync("wrong", "code"));
        Assert.Empty(handler.Requests);
        Assert.True(await account.CompleteConnectAsync(state, "auth-code"));
        Assert.False(await account.CompleteConnectAsync(state, "auth-code"));
        Assert.Equal(ChannelConnection.Connected, account.Status.Connection);
        Assert.Equal("Streamer", account.Status.Name);
        Assert.Equal("Hello", (await account.GetChannelAsync()).Title);
        Assert.Equal("Games", Assert.Single(await account.SearchCategoriesAsync("Game")).Name);
        await account.UpdateCategoryAsync(9);
        await account.UpdateTitleAsync("New title", CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(60));
        Assert.Equal(12, (await account.GetChannelAsync()).Viewers);
        Assert.Contains(handler.Requests, r => r.Body.Contains("grant_type=refresh_token") && r.Body.Contains("refresh-one"));
        Assert.Contains(handler.Requests, r => r.Body.Contains("\"category_id\":9"));
        Assert.Contains(handler.Requests, r => r.Body.Contains("\"stream_title\":\"New title\""));
        Assert.DoesNotContain("client-secret", masker.Mask("client-secret"));
        Assert.DoesNotContain("access-two", masker.Mask("access-two"));
        using var reloaded = new KickAccount(api, secrets, masker, clock);
        Assert.Equal(ChannelConnection.Connected, reloaded.Status.Connection);
        Assert.True(await reloaded.DisconnectAsync());
        Assert.False(secrets.Has("kick.account"));
        Assert.Contains(handler.Requests, r => r.Path.Contains("refresh-two"));
        Assert.Contains(handler.Requests, r => r.Path.Contains("access-two"));
    }

    [Fact]
    public async Task Cancelled_callback_cannot_restore_an_account()
    {
        var handler = new Handler { PauseExchange = true };
        using var api = new KickApi(new SecretMasker(null), TimeProvider.System, handler);
        var secrets = new TestSecrets();
        using var account = new KickAccount(api, secrets, new SecretMasker(null), TimeProvider.System);
        var address = account.BeginConnect("client", "secret", Callback)!;
        var completing = account.CompleteConnectAsync(State(address), "code");
        await handler.ExchangeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        account.CancelConnect();
        handler.ContinueExchange.TrySetResult();
        Assert.False(await completing);
        Assert.Equal(ChannelConnection.NotSetUp, account.Status.Connection);
        Assert.False(secrets.Has("kick.account"));
    }

    [Fact]
    public async Task Failed_refresh_requires_a_new_sign_in_and_does_not_send_the_old_token()
    {
        var clock = new FakeTimeProvider();
        var handler = new Handler { RejectRefresh = true };
        using var api = new KickApi(new SecretMasker(null), clock, handler);
        var secrets = new TestSecrets();
        using var account = new KickAccount(api, secrets, new SecretMasker(null), clock);
        var address = account.BeginConnect("client", "secret", Callback)!;
        Assert.True(await account.CompleteConnectAsync(State(address), "code"));
        clock.Advance(TimeSpan.FromHours(1));
        var failure = await Assert.ThrowsAsync<KickOperationException>(() => account.GetChannelAsync());
        Assert.Equal(KickOperationProblem.SignInExpired, failure.Problem);
        Assert.Equal(ChannelConnection.NeedsReconnect, account.Status.Connection);
        Assert.False(secrets.Has("kick.account"));
        Assert.DoesNotContain(handler.Requests, r => r.Path.Contains("/public/v1/channels"));
    }

    [Fact]
    public async Task Disconnect_reports_failed_revocation_but_forgets_local_credentials()
    {
        var handler = new Handler { RejectRevoke = true };
        using var api = new KickApi(new SecretMasker(null), TimeProvider.System, handler);
        var secrets = new TestSecrets();
        using var account = new KickAccount(api, secrets, new SecretMasker(null), TimeProvider.System);
        var address = account.BeginConnect("client", "secret", Callback)!;
        Assert.True(await account.CompleteConnectAsync(State(address), "code"));
        Assert.False(await account.DisconnectAsync());
        Assert.False(secrets.Has("kick.account"));
        Assert.Equal(ChannelConnection.NotSetUp, account.Status.Connection);
    }

    [Fact]
    public async Task Concurrent_requests_share_one_refresh_and_use_the_new_token()
    {
        var clock = new FakeTimeProvider();
        var handler = new Handler();
        using var api = new KickApi(new SecretMasker(null), clock, handler);
        using var account = new KickAccount(api, new TestSecrets(), new SecretMasker(null), clock);
        var address = account.BeginConnect("client", "secret", Callback)!;
        Assert.True(await account.CompleteConnectAsync(State(address), "code"));
        clock.Advance(TimeSpan.FromHours(1));
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => account.GetChannelAsync()));
        Assert.Single(handler.Requests, r => r.Body.Contains("grant_type=refresh_token"));
    }

    [Fact]
    public async Task Malformed_channel_response_is_reported_as_unavailable()
    {
        var handler = new Handler { ChannelBody = """{"data":[{"stream_title":"Hello","stream":{"is_live":true,"viewer_count":"wrong"}}]}""" };
        using var api = new KickApi(new SecretMasker(null), TimeProvider.System, handler);
        using var account = new KickAccount(api, new TestSecrets(), new SecretMasker(null), TimeProvider.System);
        var address = account.BeginConnect("client", "secret", Callback)!;
        Assert.True(await account.CompleteConnectAsync(State(address), "code"));
        var failure = await Assert.ThrowsAsync<KickOperationException>(() => account.GetChannelAsync());
        Assert.Equal(KickOperationProblem.Unavailable, failure.Problem);
    }

    [Fact]
    public async Task Channel_polls_only_while_live_and_kick_is_enabled()
    {
        var handler = new Handler();
        using var api = new KickApi(new SecretMasker(null), TimeProvider.System, handler);
        using var account = new KickAccount(api, new LockedSecrets(), new SecretMasker(null), TimeProvider.System);
        var address = account.BeginConnect("client", "secret", Callback)!;
        Assert.True(await account.CompleteConnectAsync(State(address), "code"));
        var initial = new AppSettings();
        initial.Destinations.First(d => d.Id == DestinationSettings.KickId).Enabled = true;
        var settings = new TwitchTestSettings(initial);
        var live = new FakeSoundKeys();
        using var channel = new KickChannel(account, live, settings, NullLogger<KickChannel>.Instance);
        channel.Start();
        Assert.Equal(ViewerCount.None, channel.Status.Viewers);
        live.GoLive();
        await Checks.UntilAsync(() => channel.Status.Viewers == ViewerCount.Of(12), "Kick viewers");
        settings.Update(s => s.Destinations.First(d => d.Id == DestinationSettings.KickId).Enabled = false);
        Assert.Equal(ViewerCount.None, channel.Status.Viewers);
    }

    private static string State(Uri uri) => Uri.UnescapeDataString(uri.Query.TrimStart('?').Split('&')
        .Single(s => s.StartsWith("state=", StringComparison.Ordinal))[6..]);

    private sealed class Handler : HttpMessageHandler
    {
        public readonly List<(string Path, string Body)> Requests = [];
        public bool RejectRefresh { get; init; }
        public bool RejectRevoke { get; init; }
        public bool PauseExchange { get; init; }
        public string ChannelBody { get; init; } = Channel;
        public TaskCompletionSource ExchangeStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ContinueExchange { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((path, body));
            if (path == "/oauth/token")
            {
                if (body.Contains("grant_type=refresh_token"))
                    return Reply(RejectRefresh ? HttpStatusCode.BadRequest : HttpStatusCode.OK, Refreshed);
                if (PauseExchange)
                {
                    ExchangeStarted.TrySetResult();
                    await ContinueExchange.Task.WaitAsync(cancellationToken);
                }
                return Reply(HttpStatusCode.OK, Token);
            }
            if (path == "/public/v1/users") return Reply(HttpStatusCode.OK, User);
            if (path == "/public/v1/channels" && request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, ChannelBody);
            if (path == "/public/v1/channels" && request.Method == HttpMethod.Patch) return Reply(HttpStatusCode.NoContent, "");
            if (path.StartsWith("/public/v2/categories?", StringComparison.Ordinal)) return Reply(HttpStatusCode.OK, Categories);
            if (path.StartsWith("/oauth/revoke?", StringComparison.Ordinal)) return Reply(RejectRevoke ? HttpStatusCode.BadRequest : HttpStatusCode.OK, "OK");
            return Reply(HttpStatusCode.NotFound, "");
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
    }
}
