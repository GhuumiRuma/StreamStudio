using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.Twitch;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// Connecting Twitch (0.11.0), against a strict fake Twitch API that checks every request against Twitch's docs: her own
/// app's Client ID, the device code sign-in, checking the sign-in when Stream Studio starts and every hour, renewing it
/// with one-time refresh tokens, losing it, and disconnecting. Nothing here reaches Twitch.
/// </summary>
public sealed class TwitchAccountTests
{
    private static readonly TwitchAccountStatus ConnectedAsHer = new(ChannelConnection.Connected, FakeTwitchApi.Login, HasClientId: true);

    private static readonly TwitchAccountStatus ReadyToConnect = new(ChannelConnection.NotConnected, HasClientId: true);

    // Stream Studio's own Client ID, as the fake Twitch knows it: she connects with it unless she saved one of her own.
    private const string BuiltIn = FakeTwitchApi.ClientId;

    private static readonly TwitchAccountStatus ConnectedWithBuiltIn = ConnectedAsHer with { UsesBuiltInClientId = true };

    private static readonly TwitchAccountStatus ReadyWithBuiltIn = ReadyToConnect with { UsesBuiltInClientId = true };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nothing_is_sent_to_Twitch_until_she_connects(bool clientIdSaved)
    {
        using var rig = new TwitchRig(clientIdSaved: clientIdSaved);
        rig.Start();

        Assert.Equal(TitleResult.Failed(TitleProblem.NotConnected), await rig.Channel.ReadTitleAsync());
        Assert.Equal(TitleResult.Failed(TitleProblem.NotConnected), await rig.Channel.UpdateTitleAsync("Raid night"));
        rig.Keys.GoLive();
        rig.Time.AdvanceTo(7200);

        await Checks.StaysAsync(() => rig.Fake.Requests.Count == 0, "nothing should reach Twitch before she connects");
        Assert.Equal(0L, rig.Api.Sent);
        Assert.Equal(0, rig.Time.Waiting);
        var resting = new TwitchAccountStatus(clientIdSaved ? ChannelConnection.NotConnected : ChannelConnection.NotSetUp, HasClientId: clientIdSaved);
        Assert.Equal(resting, rig.Account.Status);
        Assert.Equal(new ChannelStatus(resting.Connection, null, ViewerCount.None), rig.Channel.Status);
        rig.AssertClean();
    }

    [Fact]
    public async Task Connecting_shows_her_code_asks_at_Twitchs_pace_and_keeps_the_sign_in()
    {
        using var rig = new TwitchRig();
        rig.Start();
        rig.Fake.Script("token", FakeReply.Pending, FakeReply.Pending, FakeReply.Approved);

        rig.Account.StartConnect("  " + FakeTwitchApi.ClientId + " ");
        await StepAsync(rig, 5, 10, 15);
        await rig.ExpectDueAsync(3615);

        Assert.Equal([0], rig.Fake.Times("device"));
        Assert.Equal([5, 10, 15], rig.Fake.Times("token"));
        Assert.Equal([15], rig.Fake.Times("validate"));
        TwitchAccountStatus[] seen =
        [
            new(ChannelConnection.Connecting),
            new(
                ChannelConnection.Connecting,
                HasClientId: true,
                UserCode: FakeTwitchApi.UserCode,
                ActivateUri: FakeTwitchApi.VerificationUri,
                CodeExpiresAt: rig.Time.At(1800)),
            ConnectedAsHer,
        ];
        Assert.Equal(seen, rig.AccountSeen);

        var grant = Assert.Single(rig.Fake.Issued);
        Assert.Equal(grant.Access, rig.Secrets.Get(TwitchSecretNames.AccessToken));
        Assert.Equal(grant.Refresh, rig.Secrets.Get(TwitchSecretNames.RefreshToken));
        Assert.Equal(grant.Access, rig.Account.Session?.AccessToken);
        Assert.Equal(FakeTwitchApi.ClientId, rig.Settings.Current.Twitch.ClientId);
        Assert.Equal(FakeTwitchApi.UserId, rig.Settings.Current.Twitch.UserId);
        Assert.Equal(FakeTwitchApi.Login, rig.Settings.Current.Twitch.Login);
        Assert.Equal("****", rig.Masker.Mask(grant.Access));
        Assert.Equal("****", rig.Masker.Mask(grant.Refresh));
        Assert.Equal("OAuth " + grant.Access, rig.Fake.Requests.Last().Authorization);
        Assert.True(rig.Log.Has("Twitch connected."));

        // Twitch requires checking the sign-in every hour while it's used.
        rig.Time.AdvanceTo(3615);
        await rig.ExpectDueAsync(7215);
        Assert.Equal([15, 3615], rig.Fake.Times("validate"));
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        rig.AssertClean();
    }

    [Fact]
    public Task Slow_down_makes_it_ask_five_seconds_less_often_each_time() =>
        ConnectsAfterAsync([FakeReply.SlowDown, FakeReply.Pending, FakeReply.SlowDown, FakeReply.Approved], 5, 15, 25, 40);

    [Fact]
    public Task A_rate_limit_waits_until_Twitch_says_it_can_ask_again() =>
        ConnectsAfterAsync([FakeReply.RateLimited(20), FakeReply.Approved], 5, 25);

    [Fact]
    public Task Trouble_at_Twitch_or_no_internet_asks_half_as_often_and_keeps_going() =>
        ConnectsAfterAsync([FakeReply.Busy, FakeReply.Unreachable, FakeReply.Approved], 5, 15, 25);

    [Fact]
    public async Task A_new_sign_in_Twitch_cant_check_right_away_is_checked_again_five_seconds_later()
    {
        using var rig = new TwitchRig();
        rig.Start();
        rig.Fake.Script("token", FakeReply.Approved);
        rig.Fake.Script("validate", FakeReply.Busy);

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await StepAsync(rig, 5, 10);
        await rig.ExpectDueAsync(3610);

        Assert.Equal([5, 10], rig.Fake.Times("validate"));
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        rig.AssertClean();
    }

    [Theory]
    [InlineData("busy", TwitchConnectProblem.TwitchBusy)]
    [InlineData("unreachable", TwitchConnectProblem.NoInternet)]
    [InlineData("garbage", TwitchConnectProblem.TwitchSaidNo)]
    public async Task A_new_sign_in_Twitch_still_cant_check_after_three_tries_isnt_kept(string answer, TwitchConnectProblem problem)
    {
        using var rig = new TwitchRig();
        rig.Start();
        rig.Fake.Script("token", FakeReply.Approved);
        rig.Fake.Script("validate", Answer(answer), Answer(answer), Answer(answer));

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await StepAsync(rig, 5, 10, 15);
        await rig.UntilAsync(() => rig.Account.Status.Problem != TwitchConnectProblem.None, "connecting to stop");

        Assert.Equal([5, 10, 15], rig.Fake.Times("validate"));
        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NotConnected, HasClientId: true, Problem: problem), rig.Account.Status);
        Assert.Null(rig.Account.Session);
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "no more asking");
        rig.AssertClean();
    }

    [Fact]
    public async Task A_new_sign_in_Twitch_refuses_to_check_isnt_asked_about_again()
    {
        using var rig = new TwitchRig();
        rig.Start();
        rig.Fake.Script("token", FakeReply.Approved);
        rig.Fake.Script("validate", FakeReply.Unauthorized);

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await StepAsync(rig, 5);
        await rig.UntilAsync(() => rig.Account.Status.Problem != TwitchConnectProblem.None, "connecting to stop");

        Assert.Equal([5], rig.Fake.Times("validate"));
        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NotConnected, HasClientId: true, Problem: TwitchConnectProblem.TwitchSaidNo), rig.Account.Status);
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "no more asking");
        rig.AssertClean();
    }

    [Fact]
    public async Task The_code_running_out_stops_asking_and_says_so()
    {
        using var rig = new TwitchRig();
        rig.Fake.DeviceExpiresIn = 60;
        rig.Start();

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await StepAsync(rig, 5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60);
        await rig.UntilAsync(() => rig.Account.Status.Problem != TwitchConnectProblem.None, "connecting to stop");

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NotConnected, HasClientId: true, Problem: TwitchConnectProblem.Expired), rig.Account.Status);
        Assert.Equal([5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55], rig.Fake.Times("token"));
        Assert.Equal(0, rig.Time.Waiting);
        Assert.Empty(rig.Fake.Issued);
        Assert.True(rig.Log.Has("Twitch: connecting stopped (Expired)."));
        rig.AssertClean();
    }

    [Theory]
    [InlineData("denied", TwitchConnectProblem.Denied)]
    [InlineData("declined", TwitchConnectProblem.Denied)]
    [InlineData("expired", TwitchConnectProblem.Expired)]
    [InlineData("used code", TwitchConnectProblem.Expired)]
    [InlineData("secret", TwitchConnectProblem.ConfidentialApp)]
    public async Task Her_answer_on_Twitch_stops_asking_and_says_what_happened(string answer, TwitchConnectProblem problem)
    {
        using var rig = new TwitchRig();
        rig.Start();
        rig.Fake.Script("token", FakeReply.Pending, Answer(answer));

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await StepAsync(rig, 5, 10);
        await rig.UntilAsync(() => rig.Account.Status.Problem != TwitchConnectProblem.None, "connecting to stop");

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NotConnected, HasClientId: true, Problem: problem), rig.Account.Status);
        Assert.Equal([5, 10], rig.Fake.Times("token"));
        Assert.Equal(0, rig.Fake.Count("validate"));
        Assert.Empty(rig.Fake.Issued);
        Assert.Equal(0, rig.Secrets.Count);
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "no more asking");
        rig.AssertClean();
    }

    [Fact]
    public async Task Answers_Twitchs_docs_dont_describe_stop_asking_after_three()
    {
        using var rig = new TwitchRig();
        rig.Start();
        rig.Fake.Script("token", FakeReply.Weird, FakeReply.Garbage, FakeReply.Weird);

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await StepAsync(rig, 5, 10, 15);
        await rig.UntilAsync(() => rig.Account.Status.Problem != TwitchConnectProblem.None, "connecting to stop");

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NotConnected, HasClientId: true, Problem: TwitchConnectProblem.TwitchSaidNo), rig.Account.Status);
        Assert.Equal([5, 10, 15], rig.Fake.Times("token"));
        Assert.True(rig.Log.Has("wasn't what its docs describe"));
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "no more asking");
        rig.AssertClean();
    }

    [Theory]
    [InlineData("unreachable", TwitchConnectProblem.NoInternet)]
    [InlineData("secret", TwitchConnectProblem.ConfidentialApp)]
    [InlineData("busy", TwitchConnectProblem.TwitchBusy)]
    [InlineData("rate limited", TwitchConnectProblem.TwitchBusy)]
    [InlineData("garbage", TwitchConnectProblem.TwitchSaidNo)]
    [InlineData("unknown client", TwitchConnectProblem.ClientIdRefused)]
    public async Task A_Client_ID_Twitch_wont_start_a_sign_in_with_isnt_saved(string answer, TwitchConnectProblem problem)
    {
        const string Unknown = "abcdefghijklmnopqrstuvwxyz0123";
        using var rig = new TwitchRig();
        rig.Start();
        var unknown = answer == "unknown client";
        if (!unknown) rig.Fake.Script("device", Answer(answer));

        rig.Account.StartConnect(unknown ? Unknown : FakeTwitchApi.ClientId);
        await rig.UntilAsync(() => rig.Account.Status.Connection != ChannelConnection.Connecting, "connecting to stop");

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NotSetUp, Problem: problem), rig.Account.Status);
        Assert.Null(rig.Settings.Current.Twitch.ClientId);
        Assert.Equal(1, rig.Fake.Count("device"));
        Assert.Equal(0, rig.Fake.Count("token"));
        Assert.Equal(0, rig.Time.Waiting);
        rig.AssertClean(Unknown);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a client id")]
    [InlineData("FAKECLIENTID0123456789ABCD")]
    [InlineData("short1")]
    [InlineData("https://dev.twitch.tv/console/apps")]
    public async Task Something_that_cant_be_a_Client_ID_is_caught_before_anything_is_sent(string pasted)
    {
        using var rig = new TwitchRig();
        rig.Start();

        rig.Account.StartConnect(pasted);

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NotSetUp, Problem: TwitchConnectProblem.ClientIdFormat), rig.Account.Status);
        await Checks.StaysAsync(() => rig.Fake.Requests.Count == 0, "nothing should be sent with something that can't be a Client ID");
        Assert.Null(rig.Settings.Current.Twitch.ClientId);
        Assert.Equal(0, rig.Time.Waiting);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_listener_that_throws_is_logged_and_skips_the_listeners_after_it()
    {
        using var rig = new TwitchRig();
        rig.Start();
        var later = 0;
        rig.Account.Changed += (sender, _) =>
        {
            Assert.Same(rig.Account, sender);
            throw new InvalidOperationException("The page broke.");
        };
        rig.Account.Changed += (_, _) => Interlocked.Increment(ref later);

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        rig.Account.CancelConnect();

        await rig.UntilAsync(() => rig.Time.Waiting == 0, "the wait to be cancelled");
        Assert.Equal(0, Volatile.Read(ref later));
        Assert.Contains(rig.Log.Lines, line => line.StartsWith("Debug: Something that shows the Twitch connection couldn't update.", StringComparison.Ordinal) && line.Contains("The page broke.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancel_stops_asking_right_away()
    {
        using var rig = new TwitchRig();
        rig.Start();

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await StepAsync(rig, 5);
        await rig.ExpectDueAsync(10);
        rig.Account.CancelConnect();

        Assert.Equal(ReadyToConnect, rig.Account.Status);
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "the wait to be cancelled");
        Assert.True(rig.Log.Has("Twitch: connecting cancelled."));
        rig.Time.AdvanceTo(1800);
        await Checks.StaysAsync(() => rig.Fake.Count("token") == 1, "nothing more should be asked once she cancels");
        Assert.Equal([5], rig.Fake.Times("token"));
        Assert.Equal(1, rig.Fake.Count("device"));
        Assert.Equal(FakeTwitchApi.ClientId, rig.Settings.Current.Twitch.ClientId);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_sign_in_approved_just_as_she_cancels_isnt_kept_and_is_taken_back()
    {
        using var rig = new TwitchRig(clientIdSaved: true);
        var cancelled = 0;

        // She presses Cancel just as the approved sign-in is being saved.
        rig.Settings.OnUpdate = settings =>
        {
            if (settings.Twitch.UserId is not null && Interlocked.Exchange(ref cancelled, 1) == 0) rig.Account.CancelConnect();
        };
        rig.Start();
        rig.Fake.Script("token", FakeReply.Approved);

        rig.Account.StartConnect();
        await StepAsync(rig, 5);
        await rig.UntilAsync(() => rig.Fake.Issued.Count == 1 && !rig.Fake.Issued[0].AccessValid, "Twitch to take the sign-in back");

        var grant = rig.Fake.Issued[0];
        Assert.Equal(ReadyToConnect, rig.Account.Status);
        Assert.Null(rig.Account.Session);
        Assert.Equal(0, rig.Secrets.Count);
        Assert.Null(rig.Settings.Current.Twitch.UserId);
        Assert.Null(rig.Settings.Current.Twitch.Login);
        Assert.Equal(FakeTwitchApi.ClientId, rig.Settings.Current.Twitch.ClientId);
        var revoke = Assert.Single(rig.Fake.Requests, static request => request.Endpoint == "revoke");
        Assert.Equal(grant.Access, revoke.Form!["token"]);
        Assert.Equal(FakeTwitchApi.ClientId, revoke.Form["client_id"]);
        Assert.True(rig.Log.Has("approved just as connecting stopped"));
        Assert.Equal(0, rig.Time.Waiting);
        rig.AssertClean();
    }

    [Fact]
    public async Task Closing_Stream_Studio_as_a_sign_in_is_saved_keeps_it_for_next_time()
    {
        using var rig = new TwitchRig();
        rig.Settings.OnUpdate = settings =>
        {
            if (settings.Twitch.UserId is not null) rig.Account.Stop();
        };
        rig.Start();
        rig.Fake.Script("token", FakeReply.Approved);

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await StepAsync(rig, 5);
        await rig.UntilAsync(
            () => rig.Fake.Issued.Count == 1 && rig.Secrets.Get(TwitchSecretNames.AccessToken) == rig.Fake.Issued[0].Access,
            "the sign-in to be saved");
        await Checks.StaysAsync(() => rig.Fake.Count("revoke") == 0, "a sign-in saved as Stream Studio closes is kept, not taken back");
        Assert.Equal(rig.Fake.Issued[0].Refresh, rig.Secrets.Get(TwitchSecretNames.RefreshToken));
        Assert.Equal(FakeTwitchApi.UserId, rig.Settings.Current.Twitch.UserId);
        rig.Settings.OnUpdate = null;

        // Next time Stream Studio starts, it's connected, and checks the sign-in with Twitch first.
        using var again = new TwitchAccount(rig.Api, rig.Settings, rig.Secrets, rig.Masker, rig.Time, new Recorder<TwitchAccount>(rig.Log));
        Assert.Equal(ConnectedAsHer, again.Status);
        again.Start();
        await rig.ExpectDueAsync(3605);
        Assert.Equal([5, 5], rig.Fake.Times("validate"));
        Assert.Equal(ConnectedAsHer, again.Status);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_saved_sign_in_is_checked_when_Stream_Studio_starts_and_every_hour()
    {
        using var rig = new TwitchRig(connected: true);
        var saved = rig.Saved!;
        Assert.Equal(ConnectedAsHer, rig.Account.Status);

        rig.Start();
        await rig.ExpectDueAsync(3600);

        var check = Assert.Single(rig.Fake.Requests);
        Assert.Equal("validate", check.Endpoint);
        Assert.Equal(0, check.At);
        Assert.Equal("OAuth " + saved.Access, check.Authorization);
        Assert.Null(check.ClientIdHeader);

        rig.Time.AdvanceTo(3600);
        await rig.ExpectDueAsync(7200);

        // No internet at the hourly check: it tries again in 5 minutes, and stays connected.
        rig.Fake.Unreachable = true;
        rig.Time.AdvanceTo(7200);
        await rig.ExpectDueAsync(7500);
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        rig.Fake.Unreachable = false;
        rig.Time.AdvanceTo(7500);
        await rig.ExpectDueAsync(11100);

        Assert.Equal([0, 3600, 7200, 7500], rig.Fake.Times("validate"));
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        Assert.Equal(saved.Access, rig.Secrets.Get(TwitchSecretNames.AccessToken));
        rig.AssertClean();
    }

    [Fact]
    public async Task An_hourly_check_that_finds_the_sign_in_ran_out_renews_it_with_the_one_time_refresh_token()
    {
        using var rig = new TwitchRig(connected: true);
        var saved = rig.Saved!;
        rig.Start();
        await rig.ExpectDueAsync(3600);
        rig.Fake.ExpireAccessTokens();

        rig.Time.AdvanceTo(3600);
        await rig.ExpectDueAsync(7200);

        Assert.Equal([0, 3600], rig.Fake.Times("validate"));
        Assert.Equal([3600], rig.Fake.Times("refresh"));
        var refresh = Assert.Single(rig.Fake.Requests, static request => request.Endpoint == "refresh");
        Assert.Equal(saved.Refresh, refresh.Form!["refresh_token"]);
        Assert.Equal(2, rig.Fake.Issued.Count);
        var renewed = rig.Fake.Issued[1];
        Assert.False(saved.RefreshValid);
        Assert.Equal(renewed.Access, rig.Secrets.Get(TwitchSecretNames.AccessToken));
        Assert.Equal(renewed.Refresh, rig.Secrets.Get(TwitchSecretNames.RefreshToken));
        Assert.Equal(renewed.Access, rig.Account.Session?.AccessToken);
        Assert.Equal(renewed.Refresh, rig.Account.Session?.RefreshToken);
        Assert.Equal("****", rig.Masker.Mask(renewed.Access));
        Assert.Equal("****", rig.Masker.Mask(renewed.Refresh));
        Assert.True(rig.Log.Has("Twitch: the sign-in was renewed."));
        Assert.Equal(ConnectedAsHer, rig.Account.Status);

        rig.Time.AdvanceTo(7200);
        await rig.ExpectDueAsync(10800);
        Assert.Equal("OAuth " + renewed.Access, rig.Fake.Requests.Last(static request => request.Endpoint == "validate").Authorization);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_request_Twitch_calls_unauthorized_renews_the_sign_in_and_is_sent_once_more()
    {
        using var rig = new TwitchRig(connected: true);
        rig.Start();
        await rig.ExpectDueAsync(3600);
        rig.Fake.ExpireAccessTokens();

        Assert.Equal(new TitleResult(FakeTwitchApi.FirstTitle), await rig.Channel.ReadTitleAsync());

        Assert.Equal(["validate", "channels", "refresh", "channels"], rig.Fake.Requests.Select(static request => request.Endpoint));
        var renewed = rig.Fake.Issued[1];
        Assert.Equal("Bearer " + renewed.Access, rig.Fake.Requests.Last().Authorization);
        Assert.Equal(renewed.Access, rig.Secrets.Get(TwitchSecretNames.AccessToken));

        // A refresh token works once: the next renewal uses the new one.
        rig.Fake.ExpireAccessTokens();
        Assert.Equal(new TitleResult(FakeTwitchApi.FirstTitle), await rig.Channel.ReadTitleAsync());
        Assert.Equal(3, rig.Fake.Issued.Count);
        Assert.Equal(renewed.Refresh, rig.Fake.Requests.Last(static request => request.Endpoint == "refresh").Form!["refresh_token"]);
        Assert.Equal(rig.Fake.Issued[2].Refresh, rig.Secrets.Get(TwitchSecretNames.RefreshToken));

        Assert.True(await rig.Account.DisconnectAsync());
        Assert.False(rig.Fake.Issued[2].AccessValid);
        rig.AssertClean();
    }

    [Fact]
    public async Task Two_requests_that_find_the_sign_in_ran_out_renew_it_only_once()
    {
        using var rig = new TwitchRig(connected: true);
        rig.Start();
        await rig.ExpectDueAsync(3600);
        rig.Fake.ExpireAccessTokens();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Fake.RefreshHold = hold;

        var first = rig.Channel.ReadTitleAsync();
        var second = rig.Channel.ReadTitleAsync();
        await rig.UntilAsync(() => rig.Fake.Count("channels") == 2 && rig.Fake.Count("refresh") == 1, "both reads to wait for one renewal");
        hold.SetResult();
        var titles = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.All(titles, static title => Assert.Equal(new TitleResult(FakeTwitchApi.FirstTitle), title));
        Assert.Equal(1, rig.Fake.Count("refresh"));
        Assert.Equal(4, rig.Fake.Count("channels"));
        Assert.Equal(rig.Fake.Issued[1].Access, rig.Account.Session?.AccessToken);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_renewal_is_saved_even_when_whatever_asked_stops_waiting()
    {
        using var rig = new TwitchRig(connected: true);
        rig.Start();
        await rig.ExpectDueAsync(3600);
        rig.Fake.ExpireAccessTokens();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Fake.RefreshHold = hold;
        using var leaving = new CancellationTokenSource();

        var read = rig.Channel.ReadTitleAsync(leaving.Token);
        await rig.UntilAsync(() => rig.Fake.Count("refresh") == 1, "the renewal to be sent");
        leaving.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(10)));
        hold.SetResult();
        await rig.UntilAsync(
            () => rig.Fake.Issued.Count >= 2 && rig.Account.Session?.AccessToken == rig.Fake.Issued[1].Access,
            "the renewal to be saved");

        Assert.Equal(rig.Fake.Issued[1].Refresh, rig.Secrets.Get(TwitchSecretNames.RefreshToken));
        Assert.Equal(new TitleResult(FakeTwitchApi.FirstTitle), await rig.Channel.ReadTitleAsync());
        Assert.Equal(1, rig.Fake.Count("refresh"));
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_sign_in_Twitch_wont_renew_asks_her_to_connect_again_and_nothing_more_is_sent()
    {
        using var rig = new TwitchRig(connected: true);
        rig.Start();
        await rig.ExpectDueAsync(3600);
        rig.Fake.RevokeEverything();

        Assert.Equal(TitleResult.Failed(TitleProblem.SignInExpired), await rig.Channel.ReadTitleAsync());

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NeedsReconnect, FakeTwitchApi.Login, HasClientId: true), rig.Account.Status);
        Assert.Null(rig.Account.Session);
        Assert.Equal(0, rig.Secrets.Count);
        Assert.Equal(FakeTwitchApi.UserId, rig.Settings.Current.Twitch.UserId);
        Assert.Equal(FakeTwitchApi.ClientId, rig.Settings.Current.Twitch.ClientId);
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "the hourly check to stop");
        Assert.True(rig.Log.Has("so Twitch needs connecting again"));
        Assert.Equal(["validate", "channels", "refresh"], rig.Fake.Requests.Select(static request => request.Endpoint));

        Assert.Equal(TitleResult.Failed(TitleProblem.SignInExpired), await rig.Channel.UpdateTitleAsync("Raid night"));
        rig.Keys.GoLive();
        rig.Time.AdvanceTo(7200);
        await Checks.StaysAsync(() => rig.Fake.Requests.Count == 3, "nothing more should be sent once the sign-in is lost");
        Assert.Equal(new ChannelStatus(ChannelConnection.NeedsReconnect, FakeTwitchApi.Login, ViewerCount.None), rig.Channel.Status);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_saved_sign_in_for_another_account_is_deleted()
    {
        using var rig = new TwitchRig(connected: true, savedUserId: FakeTwitchApi.OtherUserId);
        rig.Start();
        await rig.UntilAsync(() => rig.Account.Status.Connection == ChannelConnection.NeedsReconnect, "the sign-in to be deleted");

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NeedsReconnect, FakeTwitchApi.Login, HasClientId: true), rig.Account.Status);
        Assert.Null(rig.Account.Session);
        Assert.Equal(0, rig.Secrets.Count);
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "the hourly check to stop");
        Assert.True(rig.Log.Has("Twitch: the saved sign-in is for another account, so it was deleted."));
        Assert.Equal(["validate"], rig.Fake.Requests.Select(static request => request.Endpoint));
        rig.AssertClean();
    }

    [Fact]
    public async Task A_new_Twitch_name_is_picked_up_when_the_sign_in_is_checked()
    {
        const string Renamed = "cozyrenamed";
        using var rig = new TwitchRig(connected: true);
        rig.Fake.Rename(Renamed);

        rig.Start();
        await rig.ExpectDueAsync(3600);

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.Connected, Renamed, HasClientId: true), rig.Account.Status);
        Assert.Equal(Renamed, rig.Channel.Status.AccountName);
        Assert.Equal(Renamed, rig.Settings.Current.Twitch.Login);
        Assert.Equal(Renamed, rig.Account.Session?.Login);
        Assert.Equal(FakeTwitchApi.UserId, rig.Settings.Current.Twitch.UserId);
        rig.AssertClean();
    }

    [Fact]
    public async Task Disconnecting_deletes_the_sign_in_takes_it_back_on_Twitch_and_nothing_is_sent_after()
    {
        using var rig = new TwitchRig(connected: true);
        var saved = rig.Saved!;
        rig.Start();
        await rig.ExpectDueAsync(3600);

        Assert.True(await rig.Account.DisconnectAsync());

        Assert.Equal(ReadyToConnect, rig.Account.Status);
        Assert.Null(rig.Account.Session);
        Assert.Equal(0, rig.Secrets.Count);
        Assert.Null(rig.Settings.Current.Twitch.UserId);
        Assert.Null(rig.Settings.Current.Twitch.Login);
        Assert.Equal(FakeTwitchApi.ClientId, rig.Settings.Current.Twitch.ClientId);
        var revoke = Assert.Single(rig.Fake.Requests, static request => request.Endpoint == "revoke");
        Assert.Equal(saved.Access, revoke.Form!["token"]);
        Assert.Equal(FakeTwitchApi.ClientId, revoke.Form["client_id"]);
        Assert.False(saved.AccessValid);
        Assert.False(saved.RefreshValid);
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "the hourly check to stop");
        Assert.True(rig.Log.Has("Twitch disconnected: the sign-in was deleted from this PC."));

        rig.Keys.GoLive();
        rig.Time.AdvanceTo(7200);
        Assert.Equal(TitleResult.Failed(TitleProblem.NotConnected), await rig.Channel.ReadTitleAsync());
        Assert.Equal(TitleResult.Failed(TitleProblem.NotConnected), await rig.Channel.UpdateTitleAsync("Raid night"));
        await Checks.StaysAsync(() => rig.Fake.Requests.Count == 2, "nothing should be sent after she disconnects");
        Assert.Equal(new ChannelStatus(ChannelConnection.NotConnected, null, ViewerCount.None), rig.Channel.Status);
        rig.AssertClean();
    }

    [Fact]
    public async Task Disconnecting_with_no_internet_still_deletes_the_sign_in_here()
    {
        using var rig = new TwitchRig(connected: true);
        rig.Start();
        await rig.ExpectDueAsync(3600);
        rig.Fake.Unreachable = true;

        Assert.False(await rig.Account.DisconnectAsync());

        Assert.Equal(ReadyToConnect, rig.Account.Status);
        Assert.Equal(0, rig.Secrets.Count);
        Assert.Null(rig.Settings.Current.Twitch.UserId);
        Assert.Equal(1, rig.Fake.Count("revoke"));
        Assert.True(rig.Log.Has("couldn't take the sign-in back on Twitch's side"));
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "the hourly check to stop");
        rig.AssertClean();
    }

    [Fact]
    public async Task Tokens_left_without_a_sign_in_are_deleted_when_Stream_Studio_starts()
    {
        using var rig = new TwitchRig(clientIdSaved: true, leftoverTokens: true);
        Assert.Equal(2, rig.Secrets.Count);

        rig.Start();

        Assert.Equal(0, rig.Secrets.Count);
        Assert.Equal(ReadyToConnect, rig.Account.Status);
        await Checks.StaysAsync(() => rig.Fake.Requests.Count == 0, "leftover tokens are deleted, not used");
        rig.AssertClean();
    }

    [Fact]
    public void Stream_Studio_ships_with_a_Client_ID_of_its_own() =>
        Assert.Equal(TwitchClientId.BuiltIn, TwitchClientId.Normalize(TwitchClientId.BuiltIn));

    [Fact]
    public async Task With_Stream_Studios_own_Client_ID_she_can_connect_without_setting_anything_up()
    {
        using var rig = new TwitchRig(builtInClientId: BuiltIn);
        rig.Start();

        Assert.Equal(ReadyWithBuiltIn, rig.Account.Status);
        Assert.Equal(new ChannelStatus(ChannelConnection.NotConnected, null, ViewerCount.None), rig.Channel.Status);
        Assert.Null(rig.Settings.Current.Twitch.ClientId);
        await Checks.StaysAsync(() => rig.Fake.Requests.Count == 0, "nothing should reach Twitch before she connects");
        Assert.Equal(0, rig.Time.Waiting);
        rig.AssertClean();
    }

    [Fact]
    public async Task Connecting_with_Stream_Studios_own_Client_ID_needs_nothing_pasted_and_remembers_it()
    {
        using var rig = new TwitchRig(builtInClientId: BuiltIn);
        rig.Start();
        rig.Fake.Script("token", FakeReply.Pending, FakeReply.Approved);

        rig.Account.StartConnect();
        await StepAsync(rig, 5, 10);
        await rig.ExpectDueAsync(3610);

        TwitchAccountStatus[] seen =
        [
            new(ChannelConnection.Connecting, HasClientId: true, UsesBuiltInClientId: true),
            new(
                ChannelConnection.Connecting,
                HasClientId: true,
                UserCode: FakeTwitchApi.UserCode,
                ActivateUri: FakeTwitchApi.VerificationUri,
                CodeExpiresAt: rig.Time.At(1800),
                UsesBuiltInClientId: true),
            ConnectedWithBuiltIn,
        ];
        Assert.Equal(seen, rig.AccountSeen);
        Assert.Equal(BuiltIn, Assert.Single(rig.Fake.Requests, static request => request.Endpoint == "device").Form!["client_id"]);
        Assert.Equal(BuiltIn, rig.Account.Session?.ClientId);

        // It's saved with the sign-in, so renewing it, alerts and taking it back all use the one it was made for.
        Assert.Equal(BuiltIn, rig.Settings.Current.Twitch.ClientId);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_Client_ID_she_saved_is_used_before_Stream_Studios_own()
    {
        using var rig = new TwitchRig(clientIdSaved: true, builtInClientId: FakeTwitchApi.OtherClientId);
        rig.Start();
        rig.Fake.Script("token", FakeReply.Approved);

        Assert.Equal(ReadyToConnect, rig.Account.Status);
        rig.Account.StartConnect();
        await StepAsync(rig, 5);
        await rig.ExpectDueAsync(3605);

        Assert.Equal(FakeTwitchApi.ClientId, Assert.Single(rig.Fake.Requests, static request => request.Endpoint == "device").Form!["client_id"]);
        Assert.Equal(FakeTwitchApi.ClientId, rig.Settings.Current.Twitch.ClientId);
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        rig.AssertClean();
    }

    [Fact]
    public async Task She_can_go_back_to_Stream_Studios_own_Client_ID_from_one_she_saved()
    {
        using var rig = new TwitchRig(clientIdSaved: true, builtInClientId: FakeTwitchApi.OtherClientId);
        rig.Start();
        rig.Fake.Script("token", FakeReply.Approved);

        rig.Account.StartConnect(FakeTwitchApi.OtherClientId);
        await StepAsync(rig, 5);
        await rig.ExpectDueAsync(3605);

        Assert.Equal(FakeTwitchApi.OtherClientId, Assert.Single(rig.Fake.Requests, static request => request.Endpoint == "device").Form!["client_id"]);
        Assert.Equal(FakeTwitchApi.OtherClientId, rig.Settings.Current.Twitch.ClientId);
        Assert.Equal(ConnectedWithBuiltIn, rig.Account.Status);
        rig.AssertClean();
    }

    [Theory]
    [InlineData(FakeTwitchApi.ClientId, true)]
    [InlineData(FakeTwitchApi.OtherClientId, false)]
    public void A_saved_sign_in_is_Stream_Studios_own_only_when_it_was_made_with_its_Client_ID(string builtIn, bool madeWithIt)
    {
        using var rig = new TwitchRig(connected: true, builtInClientId: builtIn);

        Assert.Equal(madeWithIt ? ConnectedWithBuiltIn : ConnectedAsHer, rig.Account.Status);
    }

    [Fact]
    public async Task Disconnecting_a_sign_in_made_with_Stream_Studios_own_Client_ID_leaves_her_ready_to_connect_again()
    {
        using var rig = new TwitchRig(connected: true, builtInClientId: BuiltIn);
        rig.Start();
        await rig.ExpectDueAsync(3600);

        Assert.True(await rig.Account.DisconnectAsync());

        Assert.Equal(ReadyWithBuiltIn, rig.Account.Status);
        Assert.Equal(BuiltIn, Assert.Single(rig.Fake.Requests, static request => request.Endpoint == "revoke").Form!["client_id"]);
        Assert.Equal(0, rig.Secrets.Count);
        rig.AssertClean();
    }

    [Theory]
    [InlineData("unknown client")]
    [InlineData("secret")]
    public async Task Twitch_refusing_Stream_Studios_own_Client_ID_says_so_and_it_isnt_saved(string answer)
    {
        const string Unknown = "unknownbuiltin0123456789abc";
        using var rig = new TwitchRig(builtInClientId: answer == "unknown client" ? Unknown : BuiltIn);
        rig.Start();
        if (answer != "unknown client") rig.Fake.Script("device", Answer(answer));

        rig.Account.StartConnect();
        await rig.UntilAsync(() => rig.Account.Status.Connection != ChannelConnection.Connecting, "connecting to stop");

        Assert.Equal(ReadyWithBuiltIn with { Problem = TwitchConnectProblem.BuiltInRefused }, rig.Account.Status);
        Assert.Null(rig.Settings.Current.Twitch.ClientId);
        Assert.Equal(1, rig.Fake.Count("device"));
        Assert.Equal(0, rig.Fake.Count("token"));
        Assert.Equal(0, rig.Time.Waiting);
        rig.AssertClean(Unknown);
    }

    [Fact]
    public async Task Twitch_asking_for_a_secret_while_she_approves_with_Stream_Studios_own_Client_ID_says_so()
    {
        using var rig = new TwitchRig(builtInClientId: BuiltIn);
        rig.Start();
        rig.Fake.Script("token", FakeReply.Pending, FakeReply.Secret);

        rig.Account.StartConnect();
        await StepAsync(rig, 5, 10);
        await rig.UntilAsync(() => rig.Account.Status.Problem != TwitchConnectProblem.None, "connecting to stop");

        Assert.Equal(ReadyWithBuiltIn with { Problem = TwitchConnectProblem.BuiltInRefused }, rig.Account.Status);
        Assert.Empty(rig.Fake.Issued);
        Assert.Equal(0, rig.Secrets.Count);
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "no more asking");
        rig.AssertClean();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Not A Client ID")]
    public async Task Without_a_Client_ID_of_its_own_Stream_Studio_asks_her_to_register_an_app_first(string? builtIn)
    {
        using var rig = new TwitchRig(builtInClientId: builtIn);
        rig.Start();

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NotSetUp), rig.Account.Status);
        rig.Account.StartConnect();
        Assert.Equal(new TwitchAccountStatus(ChannelConnection.NotSetUp, Problem: TwitchConnectProblem.ClientIdFormat), rig.Account.Status);
        await Checks.StaysAsync(() => rig.Fake.Requests.Count == 0, "nothing should be sent without a Client ID");
        rig.AssertClean();
    }

    /// <summary>Moves the clock to each time in turn, once a timer waits for exactly that time.</summary>
    private static async Task StepAsync(TwitchRig rig, params int[] times)
    {
        foreach (var time in times)
        {
            await rig.ExpectDueAsync(time);
            rig.Time.AdvanceTo(time);
        }
    }

    /// <summary>She connects; Twitch gives these answers first, and the app asks at exactly these times.</summary>
    private static async Task ConnectsAfterAsync(FakeReply[] answers, params int[] polls)
    {
        using var rig = new TwitchRig();
        rig.Start();
        rig.Fake.Script("token", answers);

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await StepAsync(rig, polls);
        var last = polls[^1];
        await rig.ExpectDueAsync(last + 3600);

        Assert.Equal(polls, rig.Fake.Times("token"));
        Assert.Equal([last], rig.Fake.Times("validate"));
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        Assert.Equal(rig.Fake.Issued[0].Access, rig.Secrets.Get(TwitchSecretNames.AccessToken));
        rig.AssertClean();
    }

    private static FakeReply Answer(string name) => name switch
    {
        "denied" => FakeReply.Denied,
        "declined" => FakeReply.Declined,
        "expired" => FakeReply.Expired,
        "used code" => FakeReply.InvalidCode,
        "secret" => FakeReply.Secret,
        "unreachable" => FakeReply.Unreachable,
        "busy" => FakeReply.Busy,
        "rate limited" => FakeReply.RateLimited(30),
        "garbage" => FakeReply.Garbage,
        "weird" => FakeReply.Weird,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "The test asked for an answer the fake doesn't have."),
    };
}
