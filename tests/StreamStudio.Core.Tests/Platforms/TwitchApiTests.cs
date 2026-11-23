using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// Twitch's API as Stream Studio talks to it (0.11.0), and the strict fake it's tested against. The fake refuses anything
/// Twitch's docs don't describe; the app sends exactly what they do, reads Twitch's answers and rate-limit headers, and
/// never follows a redirect, waits forever or reads an answer that's too big. Also the checks on the Client ID she
/// pastes and on the address the app opens for her. Nothing here reaches Twitch.
/// </summary>
public sealed class TwitchApiTests
{
    [Theory]
    [InlineData("scope instead of scopes")]
    [InlineData("a header on the device request")]
    [InlineData("another grant type")]
    [InlineData("Bearer on validate")]
    [InlineData("no Client-Id on Helix")]
    [InlineData("no Authorization on Helix")]
    [InlineData("more than the title")]
    [InlineData("an unofficial address")]
    [InlineData("no id on the delete")]
    [InlineData("a body on the delete")]
    public async Task The_fake_Twitch_refuses_what_Twitchs_docs_dont_describe(string mistake)
    {
        using var fake = new FakeTwitchApi(new WatchedTime());
        using var http = new HttpClient(fake, disposeHandler: false);
        var grant = fake.Grant();
        using var request = Mistake(mistake, grant);

        using var response = await http.SendAsync(request);

        Assert.False(response.IsSuccessStatusCode);
        Assert.NotEmpty(fake.Violations);
        Assert.Equal(FakeTwitchApi.FirstTitle, fake.Title);
    }

    [Fact]
    public async Task Every_request_is_exactly_what_Twitchs_docs_describe_and_nothing_secret_is_logged()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        var log = new SharedLog();
        using var api = new TwitchApi(new TwitchApiOptions(), new Recorder<TwitchApi>(log), fake);
        fake.Script("token", FakeReply.Approved);

        var device = (await api.StartDeviceAsync(FakeTwitchApi.ClientId, CancellationToken.None)).Value!;
        var tokens = (await api.PollDeviceTokenAsync(FakeTwitchApi.ClientId, device.DeviceCode, CancellationToken.None)).Value!;
        var info = (await api.ValidateAsync(tokens.AccessToken, CancellationToken.None)).Value!;
        var session = new TwitchSession(FakeTwitchApi.ClientId, info.UserId, info.Login, tokens.AccessToken, tokens.RefreshToken);
        Assert.True((await api.GetStreamAsync(session, CancellationToken.None)).Ok);
        Assert.True((await api.GetChannelAsync(session, CancellationToken.None)).Ok);
        Assert.True((await api.UpdateTitleAsync(session, "Raid night \U0001F409", CancellationToken.None)).Ok);
        var renewed = (await api.RefreshAsync(FakeTwitchApi.ClientId, tokens.RefreshToken, CancellationToken.None)).Value!;
        Assert.True((await api.RevokeAsync(FakeTwitchApi.ClientId, renewed.AccessToken, CancellationToken.None)).Ok);

        Assert.Equal(["device", "token", "validate", "streams", "channels", "update", "refresh", "revoke"], fake.Requests.Select(static request => request.Endpoint));
        Assert.Empty(fake.Violations);
        Assert.Equal(8L, api.Sent);
        Assert.Equal(new TwitchTokenInfo(FakeTwitchApi.ClientId, FakeTwitchApi.UserId, FakeTwitchApi.Login, info.Scopes, TimeSpan.FromHours(4)), info);
        Assert.Equal([FakeTwitchApi.Scopes], info.Scopes);
        Assert.Equal([FakeTwitchApi.Scopes], tokens.Scopes);
        Assert.Equal("Raid night \U0001F409", fake.Title);

        var printed = string.Join(" ", log.Text, device, tokens, info, session, renewed);
        NoSecretsIn(printed);
    }

    [Fact]
    public async Task Starting_a_sign_in_sends_her_Client_ID_and_the_one_permission_and_reads_the_code()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        using var api = new TwitchApi(new TwitchApiOptions(), new Recorder<TwitchApi>(new SharedLog()), fake);

        var reply = await api.StartDeviceAsync(FakeTwitchApi.ClientId, CancellationToken.None);

        Assert.True(reply.Ok);
        var code = reply.Value!;
        Assert.Equal(FakeTwitchApi.DeviceCodePrefix + "1", code.DeviceCode);
        Assert.Equal(FakeTwitchApi.UserCode, code.UserCode);
        Assert.Equal(FakeTwitchApi.VerificationUri, code.VerificationUri);
        Assert.Equal(TimeSpan.FromSeconds(1800), code.ExpiresIn);
        Assert.Equal(TimeSpan.FromSeconds(5), code.Interval);
        var sent = Assert.Single(fake.Requests);
        Assert.Equal("POST", sent.Method);
        Assert.Equal("/oauth2/device", sent.Path);
        Assert.NotNull(sent.Form);
        Assert.Equal(["client_id", "scopes"], sent.Form.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(FakeTwitchApi.ClientId, sent.Form["client_id"]);
        Assert.Equal("channel:manage:broadcast", sent.Form["scopes"]);
        Assert.Null(sent.Authorization);
        Assert.Null(sent.ClientIdHeader);
        Assert.Empty(fake.Violations);
    }

    [Fact]
    public async Task Taking_a_subscription_back_sends_one_delete_with_its_id_and_a_missing_one_is_not_found()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        var log = new SharedLog();
        using var api = Api(fake, log);
        var grant = fake.Grant(scopes: ["bits:read"]);
        var session = Session(grant);
        var made = await api.SubscribeEventAsync(
            session, "fake-session-1", "channel.cheer", "1", new Dictionary<string, string> { ["broadcaster_user_id"] = grant.UserId }, CancellationToken.None);
        Assert.True(made.Ok);
        var id = made.Value!.Id;

        var taken = await api.DeleteEventSubscriptionAsync(session, id, CancellationToken.None);
        var again = await api.DeleteEventSubscriptionAsync(session, id, CancellationToken.None);
        var unknown = await api.DeleteEventSubscriptionAsync(session, "no such/subscription", CancellationToken.None);

        Assert.True(taken.Ok);
        Assert.Equal(TwitchReplyKind.NotFound, again.Kind);
        Assert.Equal(404, again.Status);
        Assert.Equal(TwitchReplyKind.NotFound, unknown.Kind);
        Assert.Empty(fake.ActiveSubscriptions);
        Assert.Single(fake.Subscriptions);
        Assert.Empty(fake.Violations);
        var sent = fake.Requests.Where(static request => request.Endpoint == "unsubscribe").ToArray();
        Assert.Equal(3, sent.Length);
        Assert.All(sent, request =>
        {
            Assert.Equal("DELETE", request.Method);
            Assert.Equal("/helix/eventsub/subscriptions", request.Path);
            Assert.Null(request.Body);
            Assert.Equal(FakeTwitchApi.ClientId, request.ClientIdHeader);
            Assert.Equal("Bearer " + grant.Access, request.Authorization);
        });
        Assert.Equal(["?id=" + id, "?id=" + id, "?id=no%20such%2Fsubscription"], sent.Select(static request => request.Query));
        NoSecretsIn(log.Text);
    }

    [Fact]
    public async Task Taking_a_subscription_back_needs_a_subscription_id()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        using var api = Api(fake);
        var session = Session(fake.Grant());

        await Assert.ThrowsAsync<ArgumentException>(() => api.DeleteEventSubscriptionAsync(session, "", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => api.DeleteEventSubscriptionAsync(session, null!, CancellationToken.None));

        Assert.Empty(fake.Requests);
    }

    [Theory]
    [InlineData("""{"data":[]}""", false, 0)]
    [InlineData("""{"data":[{"type":"live","viewer_count":7}]}""", true, 7)]
    [InlineData("""{"data":[{"type":"rerun","viewer_count":7}]}""", false, 0)]
    [InlineData("""{"data":[{"viewer_count":-3}]}""", true, 0)]
    public async Task Her_stream_is_read_from_Twitchs_answer(string json, bool listed, int viewers)
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        using var api = new TwitchApi(new TwitchApiOptions(), new Recorder<TwitchApi>(new SharedLog()), fake);
        fake.Script("streams", new FakeReply(200, json));

        var reply = await api.GetStreamAsync(Session(fake.Grant()), CancellationToken.None);

        Assert.True(reply.Ok);
        Assert.Equal(new TwitchStream(listed, viewers), reply.Value);
    }

    [Theory]
    [InlineData("too big, and says so", "was too big")]
    [InlineData("too big, and doesn't say", "was too big")]
    [InlineData("not JSON", "wasn't what its docs describe")]
    [InlineData("not what the docs describe", "wasn't what its docs describe")]
    [InlineData("a redirect", "Twitch answered 302")]
    public async Task An_answer_that_isnt_what_Twitchs_docs_describe_is_ignored(string trouble, string logged)
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        var log = new SharedLog();
        using var api = new TwitchApi(new TwitchApiOptions(), new Recorder<TwitchApi>(log), fake);
        fake.Script("channels", trouble switch
        {
            "too big, and says so" => FakeReply.TooBigDeclared,
            "too big, and doesn't say" => FakeReply.TooBigStreamed,
            "not JSON" => FakeReply.Garbage,
            "not what the docs describe" => new FakeReply(200, """{"data":[{"name":"no title here"}]}"""),
            _ => FakeReply.Redirect,
        });

        var reply = await api.GetChannelAsync(Session(fake.Grant()), CancellationToken.None);

        Assert.Equal(TwitchReplyKind.Unexpected, reply.Kind);
        Assert.Null(reply.Value);
        Assert.Single(fake.Requests);
        Assert.True(log.Has(logged), log.Text);
    }

    [Fact]
    public async Task An_answer_that_never_comes_counts_as_no_internet_after_the_time_limit()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        var log = new SharedLog();
        using var api = new TwitchApi(new TwitchApiOptions { Timeout = TimeSpan.FromMilliseconds(200) }, new Recorder<TwitchApi>(log), fake);
        fake.Script("streams", FakeReply.Hang);

        var reply = await api.GetStreamAsync(Session(fake.Grant()), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(TwitchReplyKind.Offline, reply.Kind);
        Assert.True(log.Has("didn't answer streams in time"), log.Text);
    }

    [Fact]
    public async Task Stopping_Stream_Studio_stops_a_request_that_is_waiting_for_Twitch()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        using var api = new TwitchApi(new TwitchApiOptions(), new Recorder<TwitchApi>(new SharedLog()), fake);
        fake.Script("streams", FakeReply.Hang);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => api.GetStreamAsync(Session(fake.Grant()), stop.Token).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task When_Twitch_cant_be_reached_it_says_no_internet(bool noInternetAtAll)
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        var log = new SharedLog();
        using var api = new TwitchApi(new TwitchApiOptions(), new Recorder<TwitchApi>(log), fake);
        if (noInternetAtAll) fake.Unreachable = true;
        else fake.Script("channels", FakeReply.Unreachable);

        var reply = await api.GetChannelAsync(Session(fake.Grant()), CancellationToken.None);

        Assert.Equal(TwitchReplyKind.Offline, reply.Kind);
        Assert.True(log.Has("couldn't be reached for channels: HttpRequestException"), log.Text);
    }

    [Fact]
    public async Task Until_she_approves_Twitch_says_so_in_its_message_and_a_used_code_stops_working()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        using var api = Api(fake);
        var device = (await api.StartDeviceAsync(FakeTwitchApi.ClientId, CancellationToken.None)).Value!;

        var pending = await api.PollDeviceTokenAsync(FakeTwitchApi.ClientId, device.DeviceCode, CancellationToken.None);
        fake.Script("token", FakeReply.Approved);
        var approved = await api.PollDeviceTokenAsync(FakeTwitchApi.ClientId, device.DeviceCode, CancellationToken.None);
        var again = await api.PollDeviceTokenAsync(FakeTwitchApi.ClientId, device.DeviceCode, CancellationToken.None);

        Assert.Equal(TwitchReplyKind.BadRequest, pending.Kind);
        Assert.Equal("authorization_pending", pending.Message);
        Assert.Null(pending.Error);
        Assert.True(approved.Ok);
        Assert.Equal(TwitchReplyKind.BadRequest, again.Kind);
        Assert.True(again.Says("invalid device code"));
        Assert.Empty(fake.Violations);
    }

    [Fact]
    public async Task A_refresh_token_works_once_and_Twitch_says_so_the_second_time()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        using var api = Api(fake);
        var grant = fake.Grant();

        var first = await api.RefreshAsync(FakeTwitchApi.ClientId, grant.Refresh, CancellationToken.None);
        var second = await api.RefreshAsync(FakeTwitchApi.ClientId, grant.Refresh, CancellationToken.None);

        Assert.NotNull(first.Value);
        Assert.NotEqual(grant.Refresh, first.Value.RefreshToken);
        Assert.NotEqual(grant.Access, first.Value.AccessToken);
        Assert.Equal(TwitchReplyKind.BadRequest, second.Kind);
        Assert.True(second.Says("Invalid refresh token"));
        Assert.Empty(fake.Violations);
    }

    [Fact]
    public async Task A_new_sign_in_without_a_refresh_token_isnt_used()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        using var api = Api(fake);
        fake.Script("refresh", new FakeReply(200, """{"access_token":"fake-access-only","expires_in":14400,"token_type":"bearer"}"""));

        var reply = await api.RefreshAsync(FakeTwitchApi.ClientId, fake.Grant().Refresh, CancellationToken.None);

        Assert.Equal(TwitchReplyKind.Unexpected, reply.Kind);
        Assert.Null(reply.Value);
    }

    [Fact]
    public async Task A_code_without_an_address_or_interval_uses_Twitchs_activate_page_and_5_seconds()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        using var api = Api(fake);
        fake.Script("device", new FakeReply(200, """{"device_code":"fake-device-code-x","user_code":" ABCD-EFGH ","expires_in":600,"interval":0}"""));

        var reply = await api.StartDeviceAsync(FakeTwitchApi.ClientId, CancellationToken.None);

        Assert.NotNull(reply.Value);
        Assert.Equal("ABCD-EFGH", reply.Value.UserCode);
        Assert.Equal("https://www.twitch.tv/activate", reply.Value.VerificationUri);
        Assert.Equal(TimeSpan.FromMinutes(10), reply.Value.ExpiresIn);
        Assert.Equal(TimeSpan.FromSeconds(5), reply.Value.Interval);
    }

    [Theory]
    [InlineData("""{"device_code":"fake-device-code-x","user_code":"<b>HI</b>","expires_in":1800}""")]
    [InlineData("""{"device_code":"fake-device-code-x","user_code":"ABCDEFGH"}""")]
    [InlineData("""{"device_code":"","user_code":"ABCDEFGH","expires_in":1800}""")]
    [InlineData("""{"device_code":"fake-device-code-x","user_code":"ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789","expires_in":1800}""")]
    [InlineData("""["device_code","user_code"]""")]
    public async Task A_code_that_isnt_what_Twitchs_docs_describe_is_never_shown(string json)
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        using var api = Api(fake);
        fake.Script("device", new FakeReply(200, json));

        var reply = await api.StartDeviceAsync(FakeTwitchApi.ClientId, CancellationToken.None);

        Assert.Equal(TwitchReplyKind.Unexpected, reply.Kind);
        Assert.Null(reply.Value);
    }

    [Theory]
    [InlineData(400, "BadRequest")]
    [InlineData(401, "Unauthorized")]
    [InlineData(403, "Forbidden")]
    [InlineData(404, "NotFound")]
    [InlineData(429, "RateLimited")]
    [InlineData(500, "ServerError")]
    [InlineData(503, "ServerError")]
    [InlineData(418, "Unexpected")]
    public async Task Each_answer_is_sorted_and_Twitchs_words_are_kept_but_never_logged(int status, string kind)
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        var log = new SharedLog();
        using var api = Api(fake, log);
        fake.Script("channels", FakeReply.Message(status, "fake words from Twitch"));

        var reply = await api.GetChannelAsync(Session(fake.Grant()), CancellationToken.None);

        Assert.Equal(Enum.Parse<TwitchReplyKind>(kind), reply.Kind);
        Assert.Equal(status, reply.Status);
        Assert.Null(reply.Value);
        Assert.True(reply.Says("FAKE WORDS"));
        Assert.True(log.Has("Twitch answered " + status.ToString(CultureInfo.InvariantCulture) + " to channels."), log.Text);
        Assert.False(log.Has("fake words"), log.Text);
    }

    [Fact]
    public async Task Twitchs_rate_limit_headers_are_read_with_every_answer()
    {
        var time = new WatchedTime();
        var fake = new FakeTwitchApi(time);
        using var api = Api(fake);
        var session = Session(fake.Grant());
        fake.Script("channels", FakeReply.Headers(remaining: 5, resetIn: 30));
        fake.Script("streams", FakeReply.RateLimited(resetIn: 45));

        var channel = await api.GetChannelAsync(session, CancellationToken.None);
        var stream = await api.GetStreamAsync(session, CancellationToken.None);

        Assert.True(channel.Ok);
        Assert.Equal(new TwitchRateLimit(800, 5, time.At(30)), channel.RateLimit);
        Assert.Equal(TwitchReplyKind.RateLimited, stream.Kind);
        Assert.Equal(429, stream.Status);
        Assert.Equal(new TwitchRateLimit(800, 0, time.At(45)), stream.RateLimit);
        Assert.Empty(fake.Violations);
    }

    [Theory]
    [InlineData(45, 60)]
    [InlineData(200, 200)]
    [InlineData(900, 300)]
    [InlineData(-30, 60)]
    public void Waiting_for_Twitchs_rate_limit_is_kept_between_one_and_five_minutes(int resetIn, int waits)
    {
        var now = WatchedTime.StartsAt;
        var limit = new TwitchRateLimit(800, 0, now.AddSeconds(resetIn));

        Assert.Equal(TimeSpan.FromSeconds(waits), TwitchWaits.UntilReset(limit, now, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void Without_a_reset_time_the_shortest_wait_is_used() =>
        Assert.Equal(TimeSpan.FromMinutes(1), TwitchWaits.UntilReset(default, WatchedTime.StartsAt, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)));

    [Fact]
    public async Task Nothing_secret_is_logged_when_Twitch_says_no_or_cant_be_reached()
    {
        var fake = new FakeTwitchApi(new WatchedTime());
        var log = new SharedLog();
        using var api = Api(fake, log, new TwitchApiOptions { Timeout = TimeSpan.FromMilliseconds(200) });
        var grant = fake.Grant();
        var session = Session(grant);
        FakeReply[] troubles =
        [
            FakeReply.Unauthorized, FakeReply.ServerError, FakeReply.Garbage, FakeReply.Redirect,
            FakeReply.TooBigStreamed, FakeReply.Unreachable, FakeReply.Hang, FakeReply.RateLimited(30),
        ];
        string[] endpoints = ["device", "refresh", "validate", "revoke", "streams", "channels", "update"];
        foreach (var endpoint in endpoints) fake.Script(endpoint, troubles);

        for (var i = 0; i < troubles.Length; i++)
        {
            await api.StartDeviceAsync(FakeTwitchApi.ClientId, CancellationToken.None);
            await api.RefreshAsync(FakeTwitchApi.ClientId, grant.Refresh, CancellationToken.None);
            await api.ValidateAsync(grant.Access, CancellationToken.None);
            await api.RevokeAsync(FakeTwitchApi.ClientId, grant.Access, CancellationToken.None);
            await api.GetStreamAsync(session, CancellationToken.None);
            await api.GetChannelAsync(session, CancellationToken.None);
            await api.UpdateTitleAsync(session, "A title", CancellationToken.None);
        }

        Assert.Empty(fake.Violations);
        Assert.Equal(56L, api.Sent);
        Assert.Equal(FakeTwitchApi.FirstTitle, fake.Title);
        Assert.NotEmpty(log.Lines);
        NoSecretsIn(log.Text);
    }

    [Fact]
    public void The_app_never_follows_a_redirect_keeps_cookies_or_waits_forever()
    {
        using var handler = TwitchApi.CreateHandler(TimeSpan.FromSeconds(15));
        var options = new TwitchApiOptions();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.Equal(TimeSpan.FromSeconds(15), handler.ConnectTimeout);
        Assert.Equal(TimeSpan.FromMinutes(1), handler.PooledConnectionIdleTimeout);
        Assert.Equal(64, handler.MaxResponseHeadersLength);
        Assert.Equal(new Uri("https://id.twitch.tv/"), options.IdBase);
        Assert.Equal(new Uri("https://api.twitch.tv/"), options.ApiBase);
        Assert.Equal(TimeSpan.FromSeconds(15), options.Timeout);
        Assert.Equal(64 * 1024, options.MaxResponseBytes);
    }

    [Theory]
    [InlineData(@"C:\ss-test-data", "http://127.0.0.1:47111", true)]
    [InlineData(@"C:\ss-test-data", "http://127.0.0.1:47111/elsewhere?x=1", true)]
    [InlineData(null, "http://127.0.0.1:47111", false)]
    [InlineData("   ", "http://127.0.0.1:47111", false)]
    [InlineData(@"C:\ss-test-data", null, false)]
    [InlineData(@"C:\ss-test-data", "", false)]
    [InlineData(@"C:\ss-test-data", "https://127.0.0.1:47111", false)]
    [InlineData(@"C:\ss-test-data", "http://localhost:47111", false)]
    [InlineData(@"C:\ss-test-data", "http://someone@127.0.0.1:47111", false)]
    [InlineData(@"C:\ss-test-data", "http://192.168.1.5:47111", false)]
    [InlineData(@"C:\ss-test-data", "http://example.com:47111", false)]
    [InlineData(@"C:\ss-test-data", "not an address", false)]
    public void A_stand_in_Twitch_is_used_only_by_a_test_copy_of_the_app_and_only_on_this_PC(string? dataRoot, string? endpoint, bool standIn)
    {
        var options = TwitchApiOptions.ForEnvironment(name => name switch
        {
            AppPaths.DataRootVariable => dataRoot,
            TwitchApiOptions.TestEndpointVariable => endpoint,
            _ => null,
        });

        Assert.Equal(new Uri(standIn ? "http://127.0.0.1:47111/" : "https://id.twitch.tv/"), options.IdBase);
        Assert.Equal(new Uri(standIn ? "http://127.0.0.1:47111/" : "https://api.twitch.tv/"), options.ApiBase);
        Assert.Equal(TimeSpan.FromSeconds(15), options.Timeout);
        Assert.Equal(64 * 1024, options.MaxResponseBytes);
    }

    [Theory]
    [InlineData(FakeTwitchApi.VerificationUri, FakeTwitchApi.VerificationUri)]
    [InlineData("https://twitch.tv/activate", "https://twitch.tv/activate")]
    [InlineData("  https://www.twitch.tv/activate  ", "https://www.twitch.tv/activate")]
    [InlineData("https://www.twitch.tv:443/activate", "https://www.twitch.tv/activate")]
    [InlineData("HTTPS://WWW.TWITCH.TV/activate", "https://www.twitch.tv/activate")]
    [InlineData("http://www.twitch.tv/activate", null)]
    [InlineData("https://www.twitch.tv:8443/activate", null)]
    [InlineData("https://evil.example/activate", null)]
    [InlineData("https://www.twitch.tv.evil.example/activate", null)]
    [InlineData("https://eviltwitch.tv/activate", null)]
    [InlineData("https://someone@www.twitch.tv/activate", null)]
    [InlineData("https://www.twitch.tv@evil.example/activate", null)]
    [InlineData("https://id.twitch.tv/activate", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///C:/temp/activate.html", null)]
    [InlineData("activate", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_Twitchs_own_https_activate_page_is_opened_in_her_browser(string? address, string? opened) =>
        Assert.Equal(opened, TwitchLinks.SafeActivateUri(address));

    [Fact]
    public void The_privacy_notice_link_is_a_secure_address_the_shell_will_open()
    {
        var link = new Uri(TwitchLinks.PrivacyNotice, UriKind.Absolute);

        Assert.Equal(Uri.UriSchemeHttps, link.Scheme);
        Assert.EndsWith("/PRIVACY.md", link.AbsolutePath, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("abcdefghij0123456789", "abcdefghij0123456789")]
    [InlineData("  abcdefghij0123456789  ", "abcdefghij0123456789")]
    [InlineData(FakeTwitchApi.ClientId, FakeTwitchApi.ClientId)]
    [InlineData("ABCDEFGHIJ0123456789", null)]
    [InlineData("abcdefghij012345678", null)]
    [InlineData("abcdefghij 0123456789", null)]
    [InlineData("abcdefghij-0123456789", null)]
    [InlineData("abcdefghij0123456789\u00e9", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void A_pasted_Client_ID_is_used_only_when_it_looks_like_one(string? pasted, string? used) =>
        Assert.Equal(used, TwitchClientId.Normalize(pasted));

    [Fact]
    public void A_Client_ID_is_20_to_64_small_letters_and_digits()
    {
        Assert.Equal(new string('a', 64), TwitchClientId.Normalize(new string('a', 64)));
        Assert.Null(TwitchClientId.Normalize(new string('a', 65)));
    }

    [Theory]
    [InlineData("424242", "424242")]
    [InlineData(" 424242 ", "424242")]
    [InlineData("42a42", null)]
    [InlineData("123456789012345678901", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Her_user_ID_is_kept_only_as_Twitchs_digits(string? text, string? kept) =>
        Assert.Equal(kept, TwitchNames.UserId(text));

    [Theory]
    [InlineData("CozyFakeStreamer", "cozyfakestreamer")]
    [InlineData("cozy_fake_1", "cozy_fake_1")]
    [InlineData("cozy-fake", null)]
    [InlineData("abcdefghijklmnopqrstuvwxyz", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Her_login_name_is_kept_only_as_Twitch_writes_it(string? text, string? kept) =>
        Assert.Equal(kept, TwitchNames.Login(text));

    private static TwitchApi Api(FakeTwitchApi fake, SharedLog? log = null, TwitchApiOptions? options = null) =>
        new(options ?? new TwitchApiOptions(), new Recorder<TwitchApi>(log ?? new SharedLog()), fake);

    private static TwitchSession Session(FakeGrant grant) => new(grant.ClientId, grant.UserId, grant.Login, grant.Access, grant.Refresh);

    private static void NoSecretsIn(string text)
    {
        string[] secrets = [FakeTwitchApi.AccessPrefix, FakeTwitchApi.RefreshPrefix, FakeTwitchApi.DeviceCodePrefix, FakeTwitchApi.ClientId];
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A request with one mistake a careless client could make, sent straight to the fake.</summary>
    private static HttpRequestMessage Mistake(string mistake, FakeGrant grant)
    {
        var request = mistake switch
        {
            "scope instead of scopes" => Post("https://id.twitch.tv/oauth2/device", ("client_id", grant.ClientId), ("scope", FakeTwitchApi.Scopes)),
            "a header on the device request" => Post("https://id.twitch.tv/oauth2/device", ("client_id", grant.ClientId), ("scopes", FakeTwitchApi.Scopes)),
            "another grant type" => Post(
                "https://id.twitch.tv/oauth2/token",
                ("client_id", grant.ClientId),
                ("scopes", FakeTwitchApi.Scopes),
                ("device_code", FakeTwitchApi.DeviceCodePrefix + "1"),
                ("grant_type", "authorization_code")),
            "Bearer on validate" => new HttpRequestMessage(HttpMethod.Get, "https://id.twitch.tv/oauth2/validate"),
            "no Client-Id on Helix" => new HttpRequestMessage(HttpMethod.Get, "https://api.twitch.tv/helix/streams?user_id=" + grant.UserId),
            "no Authorization on Helix" => new HttpRequestMessage(HttpMethod.Get, "https://api.twitch.tv/helix/channels?broadcaster_id=" + grant.UserId),
            "more than the title" => new HttpRequestMessage(HttpMethod.Patch, "https://api.twitch.tv/helix/channels?broadcaster_id=" + grant.UserId)
            {
                Content = new StringContent("""{"title":"New title","game_id":"509658"}""", Encoding.UTF8, "application/json"),
            },
            "an unofficial address" => new HttpRequestMessage(HttpMethod.Post, "https://gql.twitch.tv/gql")
            {
                Content = new StringContent("""[{"operationName":"ChannelShell"}]""", Encoding.UTF8, "application/json"),
            },
            "no id on the delete" => new HttpRequestMessage(HttpMethod.Delete, "https://api.twitch.tv/helix/eventsub/subscriptions"),
            "a body on the delete" => new HttpRequestMessage(HttpMethod.Delete, "https://api.twitch.tv/helix/eventsub/subscriptions?id=fake-subscription-1")
            {
                Content = new StringContent("""{"id":"fake-subscription-1"}""", Encoding.UTF8, "application/json"),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(mistake), mistake, "Not a mistake this test knows."),
        };

        if (mistake is "a header on the device request" or "Bearer on validate" or "no Client-Id on Helix" or "more than the title")
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant.Access);
        }

        if (mistake is "no Authorization on Helix" or "more than the title")
        {
            request.Headers.TryAddWithoutValidation("Client-Id", grant.ClientId);
        }

        if (mistake is "no id on the delete" or "a body on the delete")
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant.Access);
            request.Headers.TryAddWithoutValidation("Client-Id", grant.ClientId);
        }

        return request;
    }

    private static HttpRequestMessage Post(string address, params (string Name, string Value)[] fields) => new(HttpMethod.Post, address)
    {
        Content = new FormUrlEncodedContent(fields.Select(static field => new KeyValuePair<string?, string?>(field.Name, field.Value))),
    };
}
