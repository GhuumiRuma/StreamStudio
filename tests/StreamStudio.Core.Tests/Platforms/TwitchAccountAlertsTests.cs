using StreamStudio.Core.Alerts;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.Twitch;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// Twitch's permissions for alerts (0.12.0): connecting asks for what her alerts need, Twitch says what she approved,
/// and connecting again while connected keeps her sign-in working until the new one is approved.
/// </summary>
public sealed class TwitchAccountAlertsTests
{
    private static readonly string AlertsAsked = TwitchScopes.Join([TwitchScopes.Broadcast, TwitchScopes.Bits, TwitchScopes.Followers]);

    private static readonly TwitchAccountStatus ConnectedAsHer = new(ChannelConnection.Connected, FakeTwitchApi.Login, HasClientId: true);

    [Fact]
    public async Task Connecting_asks_for_what_her_alerts_need_as_well_as_the_stream_title()
    {
        using var rig = new TwitchRig(needs: new FixedNeeds(TwitchScopes.Followers, TwitchScopes.Bits));
        rig.Fake.AskedScopes = AlertsAsked;
        rig.Start();
        rig.Fake.Script("token", FakeReply.Approved);

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await rig.ExpectDueAsync(5);
        rig.Time.AdvanceTo(5);
        await rig.UntilAsync(() => rig.Account.Status.Connection == ChannelConnection.Connected, "connected");

        Assert.Equal(AlertsAsked, rig.Fake.Requests.First(static request => request.Endpoint == "device").Form!["scopes"]);
        Assert.Equal(AlertsAsked.Split(' ').Order(), rig.Account.Scopes!.Order());
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        rig.AssertClean();
    }

    [Fact]
    public async Task Without_alerts_only_the_stream_titles_permission_is_asked_for()
    {
        using var rig = new TwitchRig(needs: new FixedNeeds());
        rig.Start();
        rig.Fake.Script("token", FakeReply.Approved);

        rig.Account.StartConnect(FakeTwitchApi.ClientId);
        await rig.ExpectDueAsync(5);
        rig.Time.AdvanceTo(5);
        await rig.UntilAsync(() => rig.Account.Status.Connection == ChannelConnection.Connected, "connected");

        Assert.Equal([TwitchScopes.Broadcast], rig.Account.Scopes!);
        rig.AssertClean();
    }

    [Fact]
    public async Task Twitch_says_what_she_approved_once_Stream_Studio_has_checked_her_sign_in()
    {
        using var rig = new TwitchRig(connected: true, savedScopes: [TwitchScopes.Broadcast, TwitchScopes.Followers]);
        Assert.Null(rig.Account.Scopes);

        rig.Start();
        await rig.UntilAsync(() => rig.Account.Scopes is not null, "Twitch to say what she approved");

        Assert.Equal([TwitchScopes.Broadcast, TwitchScopes.Followers], rig.Account.Scopes!.Order());
        Assert.Equal(ConnectedAsHer, rig.Account.Status);

        await rig.Account.DisconnectAsync();
        Assert.Null(rig.Account.Scopes);
        rig.AssertClean();
    }

    [Fact]
    public async Task Starting_with_a_sign_in_that_ran_out_still_learns_what_she_approved()
    {
        using var rig = new TwitchRig(connected: true, savedScopes: [TwitchScopes.Broadcast, TwitchScopes.Followers]);
        rig.Fake.ExpireAccessTokens();

        rig.Start();
        await rig.UntilAsync(() => rig.Account.Scopes is not null, "Twitch to say what she approved");

        Assert.Equal([TwitchScopes.Broadcast, TwitchScopes.Followers], rig.Account.Scopes!.Order());
        Assert.Equal(1, rig.Fake.Count("refresh"));
        Assert.Equal(1, rig.Fake.Count("validate"));
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        rig.AssertClean();
    }

    [Fact]
    public async Task Approving_more_keeps_her_sign_in_working_until_the_new_one_takes_over()
    {
        using var rig = await ConnectedAsync();
        var before = rig.Account.Session!;
        rig.Fake.Script("token", FakeReply.Pending, FakeReply.Approved);

        rig.Account.StartConnect();
        await rig.UntilAsync(() => rig.Account.Status.UserCode is not null, "the code to approve");

        var approving = rig.Account.Status;
        Assert.Equal(ChannelConnection.Connected, approving.Connection);
        Assert.True(approving.Approving);
        Assert.Equal(FakeTwitchApi.Login, approving.Login);
        Assert.Equal(FakeTwitchApi.UserCode, approving.UserCode);
        Assert.Equal(FakeTwitchApi.VerificationUri, approving.ActivateUri);
        Assert.Equal(FakeTwitchApi.FirstTitle, (await rig.Channel.ReadTitleAsync()).Title);

        await rig.ExpectDueAsync(5, 3600);
        rig.Time.AdvanceTo(5);
        await rig.ExpectDueAsync(10, 3600);
        rig.Time.AdvanceTo(10);
        await rig.UntilAsync(() => !rig.Account.Status.Approving, "the new sign-in");

        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        Assert.Equal(AlertsAsked.Split(' ').Order(), rig.Account.Scopes!.Order());
        var after = rig.Account.Session!;
        Assert.NotEqual(before.AccessToken, after.AccessToken);
        Assert.Equal(after.AccessToken, rig.Secrets.Get(TwitchSecretNames.AccessToken));
        Assert.Equal(after.RefreshToken, rig.Secrets.Get(TwitchSecretNames.RefreshToken));
        Assert.Equal(FakeTwitchApi.UserId, rig.Settings.Current.Twitch.UserId);
        Assert.Equal(0, rig.Fake.Count("revoke"));

        // The old sign-in's hourly check stopped; the new one is checked an hour after it was made.
        await rig.ExpectDueAsync(3610);
        Assert.True(rig.Log.Has("Twitch connected again, with the permissions she approved."));
        rig.AssertClean();
    }

    [Fact]
    public async Task Cancelling_or_declining_leaves_her_connected_with_the_sign_in_she_had()
    {
        using var rig = await ConnectedAsync();
        var before = rig.Account.Session!;

        rig.Account.StartConnect();
        await rig.UntilAsync(() => rig.Account.Status.UserCode is not null, "the code");
        rig.Account.CancelConnect();
        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        Assert.Same(before, rig.Account.Session);

        rig.Fake.Script("token", FakeReply.Denied);
        rig.Account.StartConnect();
        await rig.UntilAsync(() => rig.Account.Status.UserCode is not null, "the second code");
        await rig.ExpectDueAsync(5, 3600);
        rig.Time.AdvanceTo(5);
        await rig.UntilAsync(() => rig.Account.Status.Problem != TwitchConnectProblem.None, "the decline");

        Assert.Equal(ConnectedAsHer with { Problem = TwitchConnectProblem.Denied }, rig.Account.Status);
        Assert.Same(before, rig.Account.Session);
        Assert.Equal(before.AccessToken, rig.Secrets.Get(TwitchSecretNames.AccessToken));
        Assert.Equal([TwitchScopes.Broadcast], rig.Account.Scopes!);
        Assert.Equal(FakeTwitchApi.FirstTitle, (await rig.Channel.ReadTitleAsync()).Title);
        Assert.Empty(rig.Fake.Issued.Skip(1));
        rig.AssertClean();
    }

    [Fact]
    public async Task Approving_on_another_Twitch_account_keeps_the_account_she_was_connected_with()
    {
        using var rig = await ConnectedAsync();
        var before = rig.Account.Session!;
        var updates = rig.Settings.Updates;
        rig.Fake.ApproveAs(FakeTwitchApi.OtherUserId, FakeTwitchApi.OtherLogin);
        rig.Fake.Script("token", FakeReply.Approved);

        rig.Account.StartConnect();
        await rig.UntilAsync(() => rig.Account.Status.UserCode is not null, "the code to approve");
        await rig.ExpectDueAsync(5, 3600);
        rig.Time.AdvanceTo(5);
        await rig.UntilAsync(() => rig.Account.Status.Problem != TwitchConnectProblem.None, "the other account to be refused");
        await rig.UntilAsync(() => rig.Fake.Issued.Count == 2 && !rig.Fake.Issued[1].AccessValid, "the other account's sign-in to be taken back");

        // No approving state or code is left, and nothing about her sign-in changed.
        Assert.Equal(ConnectedAsHer with { Problem = TwitchConnectProblem.DifferentAccount }, rig.Account.Status);
        Assert.Same(before, rig.Account.Session);
        Assert.Equal(0, rig.Account.SignIns);
        Assert.Equal([TwitchScopes.Broadcast], rig.Account.Scopes!);
        Assert.Equal(before.AccessToken, rig.Secrets.Get(TwitchSecretNames.AccessToken));
        Assert.Equal(before.RefreshToken, rig.Secrets.Get(TwitchSecretNames.RefreshToken));
        Assert.Equal(FakeTwitchApi.UserId, rig.Settings.Current.Twitch.UserId);
        Assert.Equal(FakeTwitchApi.Login, rig.Settings.Current.Twitch.Login);
        Assert.Equal(updates, rig.Settings.Updates);

        // Hers keeps working and keeps being checked; the other account's sign-in was taken back on Twitch's side.
        Assert.True(rig.Fake.Issued[0].AccessValid);
        Assert.Equal(1, rig.Fake.Count("revoke"));
        Assert.Equal(FakeTwitchApi.FirstTitle, (await rig.Channel.ReadTitleAsync()).Title);
        await rig.ExpectDueAsync(3600);
        Assert.True(rig.Log.Has("approved on another Twitch account"));
        Assert.DoesNotContain(FakeTwitchApi.OtherLogin, rig.Log.Text, StringComparison.OrdinalIgnoreCase);
        rig.AssertClean();
    }

    [Fact]
    public async Task She_can_approve_again_on_her_own_account_after_approving_on_another()
    {
        using var rig = await ConnectedAsync();
        var before = rig.Account.Session!;
        rig.Fake.ApproveAs(FakeTwitchApi.OtherUserId, FakeTwitchApi.OtherLogin);
        rig.Fake.Script("token", FakeReply.Approved);
        rig.Account.StartConnect();
        await rig.UntilAsync(() => rig.Account.Status.UserCode is not null, "the first code");
        await rig.ExpectDueAsync(5, 3600);
        rig.Time.AdvanceTo(5);
        await rig.UntilAsync(() => rig.Account.Status.Problem == TwitchConnectProblem.DifferentAccount, "the other account to be refused");

        rig.Fake.ApproveAs(FakeTwitchApi.UserId, FakeTwitchApi.Login);
        rig.Fake.Script("token", FakeReply.Approved);
        rig.Account.StartConnect();
        await rig.UntilAsync(() => rig.Account.Status.UserCode is not null, "the second code");
        Assert.True(rig.Account.Status.Approving);
        Assert.Equal(TwitchConnectProblem.None, rig.Account.Status.Problem);
        await rig.ExpectDueAsync(10, 3600);
        rig.Time.AdvanceTo(10);
        await rig.UntilAsync(() => !rig.Account.Status.Approving, "the new sign-in");

        Assert.Equal(ConnectedAsHer, rig.Account.Status);
        Assert.Equal(1, rig.Account.SignIns);
        Assert.NotEqual(before.AccessToken, rig.Account.Session!.AccessToken);
        Assert.Equal(FakeTwitchApi.UserId, rig.Account.Session.UserId);
        Assert.Equal(AlertsAsked.Split(' ').Order(), rig.Account.Scopes!.Order());
        rig.AssertClean();
    }

    [Fact]
    public async Task Connecting_again_when_nothing_is_connected_takes_whichever_account_she_signs_in_with()
    {
        using var rig = new TwitchRig(connected: true);
        rig.Start();
        await rig.ExpectDueAsync(3600);
        rig.Fake.RevokeEverything();
        Assert.Equal(TitleResult.Failed(TitleProblem.SignInExpired), await rig.Channel.ReadTitleAsync());
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "the hourly check to stop");
        Assert.Equal(ChannelConnection.NeedsReconnect, rig.Account.Status.Connection);
        rig.Fake.ApproveAs(FakeTwitchApi.OtherUserId, FakeTwitchApi.OtherLogin);
        rig.Fake.Script("token", FakeReply.Approved);

        rig.Account.StartConnect();
        await rig.UntilAsync(() => rig.Account.Status.UserCode is not null, "the code to approve");
        await rig.ExpectDueAsync(5);
        rig.Time.AdvanceTo(5);
        await rig.UntilAsync(() => rig.Account.Status.Connection == ChannelConnection.Connected, "the new sign-in");

        Assert.Equal(new TwitchAccountStatus(ChannelConnection.Connected, FakeTwitchApi.OtherLogin, HasClientId: true), rig.Account.Status);
        Assert.Equal(FakeTwitchApi.OtherUserId, rig.Account.Session!.UserId);
        Assert.Equal(FakeTwitchApi.OtherUserId, rig.Settings.Current.Twitch.UserId);
        Assert.Equal(FakeTwitchApi.OtherLogin, rig.Settings.Current.Twitch.Login);
        Assert.Equal(rig.Account.Session.AccessToken, rig.Secrets.Get(TwitchSecretNames.AccessToken));
        Assert.Equal(0, rig.Fake.Count("revoke"));
        rig.AssertClean();
    }

    [Fact]
    public async Task A_check_of_the_sign_in_she_just_replaced_doesnt_undo_the_permissions_she_approved()
    {
        const string Renamed = "cozyrenamed";

        // The check when Stream Studio starts: her name changed, so once Twitch has answered for her old sign-in the page is
        // told, and the test holds the check right there, before its answer is applied, while she approves the new permissions.
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var rig = new TwitchRig(connected: true, needs: new FixedNeeds(TwitchScopes.Followers, TwitchScopes.Bits));
        rig.Fake.AskedScopes = AlertsAsked;
        rig.Fake.Rename(Renamed);
        var taken = 0;
        rig.Account.Changed += (_, _) =>
        {
            if (rig.Account.Status.Login != Renamed || Interlocked.Exchange(ref taken, 1) != 0) return;
            held.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };

        try
        {
            rig.Start();
            await rig.UntilAsync(() => held.IsSet, "the first check to wait with Twitch's answer");
            var old = rig.Account.Session!;
            Assert.Null(rig.Account.Scopes);

            rig.Fake.Script("token", FakeReply.Approved);
            rig.Account.StartConnect();
            await rig.UntilAsync(() => rig.Account.Status.UserCode is not null, "the code to approve");
            await rig.ExpectDueAsync(5);
            rig.Time.AdvanceTo(5);
            await rig.UntilAsync(() => rig.Account.SignIns == 1, "the new sign-in");
            Assert.NotEqual(old.AccessToken, rig.Account.Session!.AccessToken);
            Assert.Equal(AlertsAsked.Split(' ').Order(), rig.Account.Scopes!.Order());

            release.Set();
            await rig.UntilAsync(() => rig.Log.Has("the sign-in is still good"), "the first check to finish");

            Assert.Equal(AlertsAsked.Split(' ').Order(), rig.Account.Scopes!.Order());
            Assert.Equal(ConnectedAsHer with { Login = Renamed }, rig.Account.Status);
            rig.AssertClean();
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>Connected before, with only the stream title's permission; her alerts need followers and cheers too.</summary>
    private static async Task<TwitchRig> ConnectedAsync()
    {
        var rig = new TwitchRig(connected: true, needs: new FixedNeeds(TwitchScopes.Followers, TwitchScopes.Bits));
        rig.Fake.AskedScopes = AlertsAsked;
        rig.Start();
        await rig.UntilAsync(() => rig.Account.Scopes is not null, "the check when Stream Studio starts");
        await rig.ExpectDueAsync(3600);
        return rig;
    }
}

/// <summary>Alerts that need exactly these permissions.</summary>
internal sealed class FixedNeeds(params string[] scopes) : ITwitchScopeNeeds
{
    public IReadOnlyList<string> Needed => scopes;
}
