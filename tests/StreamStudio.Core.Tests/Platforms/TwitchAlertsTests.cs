using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tests.Alerts;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// When alerts listen to Twitch, and for what (0.12.0): only while alerts are on, Twitch is connected and she's live (or
/// whenever Stream Studio is open, if she chose that), only for the kinds that are on and that she approved, and never
/// again and again when Twitch refuses. Uses the strict fake Twitch API and a stand-in EventSub server on this PC.
/// </summary>
public sealed class TwitchAlertsTests
{
    private const string Follow = """{"user_id":"1234","user_login":"cool_user","user_name":"Cool_User","broadcaster_user_id":"424242","followed_at":"2026-11-01T17:00:00Z"}""";

    private const string Refusal = "subscription missing proper authorization";

    private static readonly string[] Everything =
    [
        TwitchScopes.Broadcast, TwitchScopes.Followers, TwitchScopes.Subscriptions, TwitchScopes.Bits,
        TwitchScopes.Redemptions, TwitchScopes.HypeTrain, TwitchScopes.Charity,
    ];

    private static readonly string[] FollowsAndCheers = [TwitchScopes.Broadcast, TwitchScopes.Followers, TwitchScopes.Bits];

    [Fact]
    public async Task Nothing_listens_while_alerts_are_off()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => state.Alerts.Enabled = false);
        rig.Start();
        rig.Twitch.Keys.GoLive();

        await rig.Twitch.UntilAsync(() => rig.Twitch.Account.Scopes is not null, "the sign-in check");
        await Checks.StaysAsync(() => server.Connections.Count == 0, "alerts are off", forMs: 400);

        Assert.Equal(AlertsStatus.Off, rig.Alerts.Status);
        Assert.Equal(0, rig.Twitch.Fake.Count("eventsub"));
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task A_listener_that_throws_is_logged_and_skips_the_listeners_after_it()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything);
        var later = 0;
        rig.Alerts.Changed += (sender, _) =>
        {
            Assert.Same(rig.Alerts, sender);
            throw new InvalidOperationException("The page broke.");
        };
        rig.Alerts.Changed += (_, _) => Interlocked.Increment(ref later);

        rig.Start();

        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.WaitingForLive, "waiting for her to go live");
        await rig.UntilAsync(() => rig.Twitch.Log.Lines.Any(line => line.StartsWith("Debug: Something that shows the alerts' state couldn't update.", StringComparison.Ordinal) && line.Contains("The page broke.", StringComparison.Ordinal)), "the failed listener in the log");
        Assert.Equal(0, Volatile.Read(ref later));
    }

    [Fact]
    public async Task Alerts_wait_for_her_OK_on_what_they_need()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, [TwitchScopes.Broadcast]);
        rig.Start();

        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.WaitingForLive, "waiting for her to go live");
        Assert.Equal(
            [TwitchScopes.Bits, TwitchScopes.HypeTrain, TwitchScopes.Subscriptions, TwitchScopes.Followers],
            rig.Alerts.Status.Missing);

        rig.Studio.Change(static state =>
        {
            foreach (var rule in state.Alerts.Rules) rule.Enabled = rule.Kind == AlertKind.Follow;
        });
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.NeedsApproval, "her OK for follows");
        Assert.Equal([TwitchScopes.Followers], rig.Alerts.Status.Missing);

        rig.Twitch.Keys.GoLive();
        await Checks.StaysAsync(() => server.Connections.Count == 0, "nothing to listen for without her OK", forMs: 400);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task Live_with_everything_approved_it_subscribes_each_kind_thats_on_and_plays_what_comes_in()
    {
        FakeTwitchApi? fake = null;
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            await connection.WelcomeAsync();
            await Checks.UntilAsync(() => fake!.Subscriptions.Count >= 8, "her subscriptions");
            await connection.NotifyAsync("channel.follow", Follow);
            await connection.NotifyAsync("channel.subscribe", """{"user_name":"Gift_Recipient","tier":"1000","is_gift":true}""");
        });
        await using var rig = new AlertsRig(server, Everything);
        fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.WaitingForLive, "waiting for her to go live");
        Assert.Empty(server.Connections);

        rig.Twitch.Keys.GoLive();
        await rig.UntilAsync(() => rig.Queue.Added.Count == 1, "the follow to reach the queue");

        Assert.Equal(AlertsListening.Listening, rig.Alerts.Status.Listening);
        Assert.Empty(rig.Alerts.Status.Missing);
        Assert.Equal(new AlertEvent(AlertKind.Follow, "Cool_User"), rig.Queue.Added.Single());
        var subscriptions = rig.Twitch.Fake.Subscriptions;
        Assert.Equal(
            ["channel.cheer", "channel.follow", "channel.hype_train.begin", "channel.hype_train.end", "channel.raid", "channel.subscribe", "channel.subscription.gift", "channel.subscription.message"],
            subscriptions.Select(static s => s.Type).Order(StringComparer.Ordinal));
        Assert.All(subscriptions, static s => Assert.Equal("fake-session-1", s.SessionId));
        var follow = subscriptions.Single(static s => s.Type == "channel.follow");
        Assert.Equal("2", follow.Version);
        Assert.Equal(FakeTwitchApi.UserId, follow.Condition["moderator_user_id"]);
        Assert.Equal(FakeTwitchApi.UserId, subscriptions.Single(static s => s.Type == "channel.raid").Condition["to_broadcaster_user_id"]);

        rig.Twitch.Keys.Off();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.WaitingForLive, "waiting again once she stopped");
        await server.Connections[0].Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(0, server.Connections[0].ClientMessages);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task Whenever_Stream_Studio_is_open_means_it_listens_without_going_live()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => state.Alerts.ListenWhenNotLive = true);
        rig.Start();

        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening");
        Assert.Single(server.Connections);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task Sound_rewards_listen_and_route_by_id_even_with_the_generic_reward_alert_off()
    {
        FakeTwitchApi? fake = null;
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            await connection.WelcomeAsync();
            await Checks.UntilAsync(() => fake!.Subscriptions.Any(s => s.Type == "channel.channel_points_custom_reward_redemption.add"), "reward subscription");
            await connection.NotifyAsync("channel.channel_points_custom_reward_redemption.add",
                """{"id":"redemption","user_name":"Viewer","reward":{"id":"reward-1","title":"Bell"}}""");
            await connection.NotifyAsync("channel.channel_points_custom_reward_redemption.add",
                """{"id":"other-redemption","user_name":"Viewer","reward":{"id":"other","title":"Bell"}}""");
        });
        await using var rig = new AlertsRig(server, Everything, state =>
        {
            state.Alerts.ListenWhenNotLive = true;
            state.Alerts.SoundRewardsEnabled = true;
            foreach (var rule in state.Alerts.Rules) rule.Enabled = false;
            state.Alerts.SoundRewards.Add(new SoundReward
            {
                BroadcasterId = FakeTwitchApi.UserId,
                ClientIdFingerprint = TwitchSoundRewards.Fingerprint(FakeTwitchApi.ClientId),
                RewardId = "reward-1",
                SoundMediaId = MediaIds.New(".wav"),
            });
        });
        fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Queue.Rewards.Count == 1 && rig.Queue.Added.Count == 1, "both redemptions to be routed");
        Assert.Equal("reward-1", rig.Queue.Rewards.Single().RewardId);
        Assert.Equal("other", rig.Queue.Added.Single().RewardId);
    }

    [Fact]
    public async Task Only_confirmed_playback_attempts_fulfillment_and_disconnect_prevents_it()
    {
        FakeTwitchApi? fake = null;
        await using var server = await FakeEventSubServer.StartAsync(async connection =>
        {
            await connection.WelcomeAsync();
            await Checks.UntilAsync(() => fake!.Subscriptions.Any(s => s.Type == "channel.channel_points_custom_reward_redemption.add"), "reward subscription");
            for (var i = 0; i < 3; i++)
                await connection.NotifyAsync("channel.channel_points_custom_reward_redemption.add",
                    JsonSerializer.Serialize(new { id = "redemption-" + i, user_name = "Viewer", reward = new { id = "reward-1", title = "Bell" } }));
        });
        await using var rig = new AlertsRig(server, Everything, state =>
        {
            state.Alerts.ListenWhenNotLive = true;
            state.Alerts.SoundRewardsEnabled = true;
            state.Alerts.SoundRewards.Add(new SoundReward
            {
                BroadcasterId = FakeTwitchApi.UserId,
                ClientIdFingerprint = TwitchSoundRewards.Fingerprint(FakeTwitchApi.ClientId),
                RewardId = "reward-1",
                SoundMediaId = MediaIds.New(".wav"),
            });
        });
        fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Queue.Completions.Count == 3, "three queued redemptions");
        var completions = rig.Queue.Completions.ToArray();
        completions[0](false);
        Assert.Equal(0, fake.Count("unknown"));
        Assert.NotNull(rig.Alerts.SoundRewardProblem);

        completions[1](true);
        await rig.UntilAsync(() => fake.Count("unknown") == 1, "fulfillment attempt");
        await rig.UntilAsync(() => rig.Alerts.SoundRewardProblem?.Contains("didn't confirm", StringComparison.Ordinal) == true, "failed fulfillment warning");
        var request = fake.Requests.Single(r => r.Endpoint == "unknown");
        Assert.Equal("PATCH", request.Method);
        Assert.Contains("redemption-1", request.Query);

        await rig.Twitch.Account.DisconnectAsync();
        completions[2](true);
        await rig.UntilAsync(() => rig.Alerts.SoundRewardProblem?.Contains("didn't confirm", StringComparison.Ordinal) == true, "disconnected fulfillment warning");
        Assert.Equal(1, fake.Count("unknown"));
    }

    [Fact]
    public async Task Turning_on_another_kind_while_listening_subscribes_it_on_the_same_connection()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state =>
        {
            state.Alerts.ListenWhenNotLive = true;
            foreach (var rule in state.Alerts.Rules) rule.Enabled = rule.Kind == AlertKind.Follow;
        });
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening for follows");
        Assert.Equal(["channel.follow"], rig.Twitch.Fake.Subscriptions.Select(static s => s.Type));

        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => rig.Twitch.Fake.Subscriptions.Count == 2, "cheers too");

        Assert.Equal("channel.cheer", rig.Twitch.Fake.Subscriptions[1].Type);
        Assert.Equal("fake-session-1", rig.Twitch.Fake.Subscriptions[1].SessionId);
        Assert.Single(server.Connections);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task When_Twitch_refuses_every_kind_it_stops_instead_of_connecting_again_and_again()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state =>
        {
            state.Alerts.ListenWhenNotLive = true;
            foreach (var rule in state.Alerts.Rules) rule.Enabled = rule.Kind == AlertKind.Follow;
        });
        rig.Twitch.Fake.Script("eventsub", FakeReply.Message(403, "subscription missing proper authorization"));
        rig.Start();

        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Refused, "Twitch to refuse");
        Assert.Equal([AlertKind.Follow], rig.Alerts.Status.Refused);
        await server.Connections[0].Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Checks.StaysAsync(() => server.Connections.Count == 1, "it doesn't connect again by itself", forMs: 500);

        // Something changed: it tries again, and this time Twitch says yes.
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening for cheers");
        Assert.Equal(2, server.Connections.Count);
        Assert.Empty(rig.Alerts.Status.Refused);
        await rig.UntilAsync(() => rig.Twitch.Fake.Subscriptions.Count == 2, "follows and cheers");
        Assert.True(rig.Twitch.Log.Has("Twitch didn't allow Follow alerts"));
    }

    [Fact]
    public async Task When_Twitch_cant_be_reached_for_a_kind_it_waits_half_a_minute_before_asking_again()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state =>
        {
            state.Alerts.ListenWhenNotLive = true;
            foreach (var rule in state.Alerts.Rules) rule.Enabled = rule.Kind == AlertKind.Follow;
        });
        rig.Twitch.Fake.Script("eventsub", FakeReply.Busy, FakeReply.Busy, FakeReply.Busy);
        rig.Start();

        await rig.UntilAsync(() => rig.Twitch.Fake.Count("eventsub") == 1, "the first try");
        await rig.Twitch.ExpectDueAsync(2, 3600);
        rig.Twitch.Time.AdvanceTo(2);
        await rig.UntilAsync(() => rig.Twitch.Fake.Count("eventsub") == 2, "the second try");
        await rig.Twitch.ExpectDueAsync(6, 3600);
        rig.Twitch.Time.AdvanceTo(6);
        await rig.UntilAsync(() => rig.Twitch.Fake.Count("eventsub") == 3, "the third try");

        await rig.Twitch.ExpectDueAsync(36, 3600);
        await Checks.StaysAsync(() => rig.Twitch.Fake.Count("eventsub") == 3, "it waits before asking again", forMs: 500);
        Assert.NotEqual(AlertsListening.Listening, rig.Alerts.Status.Listening);

        rig.Twitch.Time.AdvanceTo(36);
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "subscribed on the retry");
        Assert.Equal(4, rig.Twitch.Fake.Count("eventsub"));
        Assert.Single(server.Connections);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task Connecting_Twitch_again_after_it_refused_every_kind_listens_again()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state =>
        {
            state.Alerts.ListenWhenNotLive = true;
            foreach (var rule in state.Alerts.Rules) rule.Enabled = rule.Kind == AlertKind.Follow;
        });
        rig.Twitch.Fake.Script("eventsub", FakeReply.Message(403, "subscription missing proper authorization"));
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Refused, "Twitch to refuse");

        // She approves the same permissions again, as the Alerts page asks.
        rig.Twitch.Fake.AskedScopes = TwitchScopes.Join([TwitchScopes.Broadcast, TwitchScopes.Followers]);
        rig.Twitch.Fake.Script("token", FakeReply.Approved);
        rig.Twitch.Account.StartConnect();
        await rig.UntilAsync(() => rig.Twitch.Account.Status.UserCode is not null, "the code to approve");
        await rig.Twitch.ExpectDueAsync(5, 3600);
        rig.Twitch.Time.AdvanceTo(5);

        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening after she approved again");
        Assert.Equal(2, server.Connections.Count);
        Assert.Empty(rig.Alerts.Status.Refused);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task A_kind_Twitch_refused_is_asked_again_on_the_same_connection_after_she_connects_Twitch_again()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, FollowsAndCheers, static state => OnlyKinds(state, AlertKind.Follow));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening for follows");

        // Twitch refuses cheers but not follows: the page says which, and follows keep coming.
        fake.Script("eventsub", FakeReply.Message(403, Refusal));
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => rig.Alerts.Status.Refused.Count == 1, "Twitch to refuse cheers");
        var status = rig.Alerts.Status;
        Assert.Equal(AlertsListening.Listening, status.Listening);
        Assert.Equal([AlertKind.Cheer], status.Refused);
        Assert.Empty(status.Missing);

        // She connects Twitch again, as the page asks: cheers are asked for again on the connection that's already open.
        await SignInAgainAsync(rig, FollowsAndCheers);
        await rig.UntilAsync(() => rig.Alerts.Status.Refused.Count == 0 && fake.ActiveSubscriptions.Count == 2, "cheers to be asked for again");

        Assert.Equal(AlertsListening.Listening, rig.Alerts.Status.Listening);
        Assert.Equal(["channel.cheer", "channel.follow"], fake.ActiveSubscriptions.Select(static s => s.Type).Order(StringComparer.Ordinal));
        Assert.Equal(3, fake.Count("eventsub"));
        Assert.Single(server.Connections);
        Assert.Equal(0, fake.Count("unsubscribe"));
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task A_kind_Twitch_keeps_refusing_is_asked_again_only_when_she_connects_Twitch_again()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, FollowsAndCheers, static state => OnlyKinds(state, AlertKind.Follow));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening for follows");

        fake.Script("eventsub", FakeReply.Message(403, Refusal), FakeReply.Message(403, Refusal));
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => rig.Alerts.Status.Refused.Count == 1, "Twitch to refuse cheers");

        // A change that isn't about cheers doesn't ask for them again.
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Follow)!.Seconds = 9);
        await Checks.StaysAsync(() => fake.Count("eventsub") == 2, "cheers aren't asked for again by a change that isn't about them", forMs: 400);

        // She connects Twitch again: it's asked once more, refuses again, and that's the end of it.
        await SignInAgainAsync(rig, FollowsAndCheers);
        await rig.UntilAsync(() => fake.Count("eventsub") == 3 && rig.Alerts.Status.Refused.Count == 1, "Twitch to refuse cheers again");
        await Checks.StaysAsync(() => fake.Count("eventsub") == 3, "Twitch isn't asked again and again", forMs: 500);
        Assert.Equal(AlertsListening.Listening, rig.Alerts.Status.Listening);
        Assert.Equal([AlertKind.Cheer], rig.Alerts.Status.Refused);

        // The next time she connects Twitch, it's asked once more, and now Twitch agrees.
        await SignInAgainAsync(rig, FollowsAndCheers);
        await rig.UntilAsync(() => rig.Alerts.Status.Refused.Count == 0 && fake.ActiveSubscriptions.Count == 2, "cheers to be asked for again");
        Assert.Equal(4, fake.Count("eventsub"));
        Assert.Single(server.Connections);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task A_refusal_that_reaches_it_after_she_connected_Twitch_again_isnt_kept()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, FollowsAndCheers, static state => OnlyKinds(state, AlertKind.Follow));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening for follows");

        // Twitch's refusal of cheers is still on its way when she connects Twitch again.
        fake.Script("eventsub", FakeReply.Message(403, Refusal));
        var hold = fake.Hold("eventsub");
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => fake.Count("eventsub") == 2, "the request for cheers to reach Twitch");
        await SignInAgainAsync(rig, FollowsAndCheers);
        hold.Release();

        // It was a refusal for the permissions she had before, so cheers are asked for again, and this time Twitch agrees.
        await rig.UntilAsync(() => fake.ActiveSubscriptions.Count == 2, "cheers to be asked for again");
        Assert.Equal(3, fake.Count("eventsub"));
        Assert.Empty(rig.Alerts.Status.Refused);
        Assert.Equal(AlertsListening.Listening, rig.Alerts.Status.Listening);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task Turning_a_refused_kind_off_and_on_again_asks_Twitch_for_it_once_more()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, FollowsAndCheers, static state => OnlyKinds(state, AlertKind.Follow));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening for follows");

        fake.Script("eventsub", FakeReply.Message(403, Refusal));
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => rig.Alerts.Status.Refused.Count == 1, "Twitch to refuse cheers");

        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => fake.ActiveSubscriptions.Count == 2, "cheers to be asked for again");

        Assert.Equal(3, fake.Count("eventsub"));
        Assert.Equal(0, fake.Count("unsubscribe"));
        Assert.Single(server.Connections);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task Turning_a_kind_off_while_others_stay_on_takes_its_subscription_back_from_Twitch_and_turning_it_on_again_subscribes_it_again()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow, AlertKind.Cheer));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening && fake.ActiveSubscriptions.Count == 2, "follows and cheers");
        var first = fake.Subscriptions.Single(static s => s.Type == "channel.cheer");
        var seen = new ConcurrentQueue<AlertsStatus>();
        rig.Alerts.Changed += (_, _) => seen.Enqueue(rig.Alerts.Status);

        // Cheers are turned off while follows stay on: Twitch is asked to stop sending cheers now, not when the connection closes.
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);
        await rig.UntilAsync(() => fake.Count("unsubscribe") == 1 && fake.ActiveSubscriptions.Count == 1, "cheers to be taken back");

        Assert.Equal(["channel.follow"], fake.ActiveSubscriptions.Select(static s => s.Type));
        Assert.Equal(["?id=" + first.Id], fake.Requests.Where(static r => r.Endpoint == "unsubscribe").Select(static r => r.Query));
        Assert.Single(server.Connections);
        Assert.Equal(AlertsListening.Listening, rig.Alerts.Status.Listening);
        Assert.All(seen, static status => Assert.Equal(AlertsListening.Listening, status.Listening));

        // Turned on again, cheers are subscribed again, and the new subscription is the one taken back next time.
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => fake.ActiveSubscriptions.Count == 2, "cheers to be subscribed again");
        var second = fake.ActiveSubscriptions.Single(static s => s.Type == "channel.cheer");
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("fake-session-1", second.SessionId);

        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);
        await rig.UntilAsync(() => fake.Count("unsubscribe") == 2 && fake.ActiveSubscriptions.Count == 1, "cheers to be taken back again");
        Assert.Equal(["?id=" + first.Id, "?id=" + second.Id], fake.Requests.Where(static r => r.Endpoint == "unsubscribe").Select(static r => r.Query));
        Assert.Single(server.Connections);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task A_kind_turned_off_while_Twitch_is_still_subscribing_it_is_taken_back_as_soon_as_it_lands()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening for follows");

        // Cheers are asked for and, before Twitch answers, turned off again.
        var hold = fake.Hold("eventsub");
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => fake.Count("eventsub") == 2, "the request for cheers to reach Twitch");
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);
        hold.Release();

        await rig.UntilAsync(() => fake.Count("unsubscribe") == 1 && fake.ActiveSubscriptions.Count == 1, "cheers to be taken back");
        var cheer = fake.Subscriptions.Single(static s => s.Type == "channel.cheer");
        Assert.Equal(["?id=" + cheer.Id], fake.Requests.Where(static r => r.Endpoint == "unsubscribe").Select(static r => r.Query));
        Assert.Equal(["channel.follow"], fake.ActiveSubscriptions.Select(static s => s.Type));
        Assert.Single(server.Connections);
        Assert.Equal(AlertsListening.Listening, rig.Alerts.Status.Listening);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task A_kind_turned_back_on_while_Twitch_is_still_taking_it_back_is_subscribed_once_that_is_done()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow, AlertKind.Cheer));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening && fake.ActiveSubscriptions.Count == 2, "follows and cheers");

        var hold = fake.Hold("unsubscribe");
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);
        await rig.UntilAsync(() => fake.Count("unsubscribe") == 1, "the request to take cheers back to reach Twitch");
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await Checks.StaysAsync(() => fake.Count("eventsub") == 2, "cheers are asked for only once Twitch has taken them back", forMs: 400);

        hold.Release();
        await rig.UntilAsync(() => fake.Count("eventsub") == 3 && fake.ActiveSubscriptions.Count == 2, "cheers to be subscribed again");
        Assert.Equal(["channel.cheer", "channel.follow"], fake.ActiveSubscriptions.Select(static s => s.Type).Order(StringComparer.Ordinal));
        Assert.Equal(1, fake.Count("unsubscribe"));
        Assert.Single(server.Connections);
        Assert.Equal(AlertsListening.Listening, rig.Alerts.Status.Listening);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task A_subscription_Twitch_says_is_already_gone_counts_as_taken_back()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow, AlertKind.Cheer));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening && fake.ActiveSubscriptions.Count == 2, "follows and cheers");

        // Twitch no longer has the cheers subscription (it can drop one by itself).
        var cheer = fake.Subscriptions.Single(static s => s.Type == "channel.cheer");
        var gone = await rig.Twitch.Account.CallAsync((session, ct) => rig.Twitch.Api.DeleteEventSubscriptionAsync(session, cheer.Id, ct), CancellationToken.None);
        Assert.True(gone.Ok);

        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);
        await rig.UntilAsync(() => fake.Count("unsubscribe") == 2, "Stream Studio to ask Twitch to take cheers back");
        await Checks.StaysAsync(() => server.Connections.Count == 1, "the connection doesn't start over for a subscription that's gone", forMs: 400);
        Assert.Equal(AlertsListening.Listening, rig.Alerts.Status.Listening);

        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => fake.ActiveSubscriptions.Count == 2, "cheers to be subscribed again");
        Assert.Single(server.Connections);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task When_Twitch_wont_take_a_kind_back_the_connection_starts_over_with_only_the_kinds_that_are_on()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow, AlertKind.Cheer));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening && fake.ActiveSubscriptions.Count == 2, "follows and cheers");

        fake.Script("unsubscribe", FakeReply.Busy, FakeReply.Busy, FakeReply.Busy);
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);

        // It asks three times, waiting a little longer each time.
        await rig.UntilAsync(() => fake.Count("unsubscribe") == 1, "the first try");
        await rig.Twitch.ExpectDueAsync(2, 3600);
        rig.Twitch.Time.AdvanceTo(2);
        await rig.UntilAsync(() => fake.Count("unsubscribe") == 2, "the second try");
        await rig.Twitch.ExpectDueAsync(6, 3600);
        rig.Twitch.Time.AdvanceTo(6);
        await rig.UntilAsync(() => fake.Count("unsubscribe") == 3, "the third try");
        await rig.Twitch.ExpectTimesAsync("unsubscribe", 0, 2, 6);

        // Twitch can't be made to stop sending cheers, so the connection starts over without them.
        await rig.UntilAsync(
            () => server.Connections.Count == 2 && fake.Subscriptions.Count == 3 && rig.Alerts.Status.Listening == AlertsListening.Listening,
            "listening again on a new connection");
        await server.Connections[0].Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["channel.follow"], fake.Subscriptions.Where(static s => s.SessionId == "fake-session-2").Select(static s => s.Type));
        Assert.Equal(3, fake.Count("unsubscribe"));
        Assert.True(rig.Twitch.Log.Has("couldn't reach Twitch to take Cheer alerts back"));
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task When_Twitch_asks_it_to_wait_before_subscribing_it_waits_until_the_rate_limit_resets_then_tries_again_later()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow));
        rig.Twitch.Fake.Script("eventsub", FakeReply.RateLimited(10), FakeReply.Busy, FakeReply.Busy);
        rig.Start();

        await rig.UntilAsync(() => rig.Twitch.Fake.Count("eventsub") == 1, "the first try");
        await rig.Twitch.ExpectDueAsync(10, 3600);
        rig.Twitch.Time.AdvanceTo(10);
        await rig.UntilAsync(() => rig.Twitch.Fake.Count("eventsub") == 2, "the second try");
        await rig.Twitch.ExpectDueAsync(14, 3600);
        rig.Twitch.Time.AdvanceTo(14);
        await rig.UntilAsync(() => rig.Twitch.Fake.Count("eventsub") == 3, "the third try");
        await rig.Twitch.ExpectDueAsync(44, 3600);

        Assert.Equal([0, 10, 14], rig.Twitch.Fake.Times("eventsub"));
        Assert.True(rig.Twitch.Log.Has("Twitch alerts: couldn't reach Twitch for Follow alerts (ServerError); trying again soon."));
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task When_Twitch_asks_it_to_wait_before_taking_a_kind_back_it_waits_until_the_rate_limit_resets()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow, AlertKind.Cheer));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening && fake.ActiveSubscriptions.Count == 2, "follows and cheers");

        fake.Script("unsubscribe", FakeReply.RateLimited(12), FakeReply.Busy, FakeReply.Busy);
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);
        await rig.UntilAsync(() => fake.Count("unsubscribe") == 1, "the first try");
        await rig.Twitch.ExpectDueAsync(12, 3600);
        rig.Twitch.Time.AdvanceTo(12);
        await rig.UntilAsync(() => fake.Count("unsubscribe") == 2, "the second try");
        await rig.Twitch.ExpectDueAsync(16, 3600);
        rig.Twitch.Time.AdvanceTo(16);

        await rig.UntilAsync(() => server.Connections.Count == 2 && rig.Alerts.Status.Listening == AlertsListening.Listening, "listening again on a new connection");
        Assert.Equal([0, 12, 16], fake.Times("unsubscribe"));
        Assert.True(rig.Twitch.Log.Has("Twitch alerts: couldn't reach Twitch to take Cheer alerts back (ServerError)."));
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task When_Twitch_refuses_to_take_a_kind_back_it_says_so_and_starts_the_connection_over()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow, AlertKind.Cheer));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening && fake.ActiveSubscriptions.Count == 2, "follows and cheers");

        fake.Script("unsubscribe", FakeReply.Message(403, Refusal));
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);

        await rig.UntilAsync(() => server.Connections.Count == 2 && rig.Alerts.Status.Listening == AlertsListening.Listening, "listening again on a new connection");
        Assert.Equal(1, fake.Count("unsubscribe"));
        Assert.True(rig.Twitch.Log.Has("Twitch alerts: Twitch didn't take Cheer alerts back (it answered 403)."));
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task A_kind_Stream_Studio_has_no_subscription_id_for_is_taken_back_by_starting_the_connection_over()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening for follows");

        // Cheers already exist on this connection, so Twitch says "already there" and gives no id to take them back with.
        var cheers = AlertCatalog.Of(AlertKind.Cheer);
        var already = await rig.Twitch.Account.CallAsync(
            (session, ct) => rig.Twitch.Api.SubscribeEventAsync(session, "fake-session-1", cheers.EventType, cheers.EventVersion, TwitchAlerts.Condition(AlertKind.Cheer, session.UserId), ct),
            CancellationToken.None);
        Assert.True(already.Ok);
        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = true);
        await rig.UntilAsync(() => fake.Count("eventsub") == 3, "Twitch to say cheers are already there");

        rig.Studio.Change(static state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);
        await rig.UntilAsync(
            () => server.Connections.Count == 2 && fake.Subscriptions.Count == 3 && rig.Alerts.Status.Listening == AlertsListening.Listening,
            "listening again on a new connection");
        await server.Connections[0].Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["channel.follow"], fake.Subscriptions.Where(static s => s.SessionId == "fake-session-2").Select(static s => s.Type));
        Assert.Equal(0, fake.Count("unsubscribe"));
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task Turning_every_kind_off_closes_the_connection_without_asking_Twitch_to_take_anything_back()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => OnlyKinds(state, AlertKind.Follow, AlertKind.Cheer));
        var fake = rig.Twitch.Fake;
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening && fake.ActiveSubscriptions.Count == 2, "follows and cheers");

        rig.Studio.Change(static state =>
        {
            foreach (var rule in state.Alerts.Rules) rule.Enabled = false;
        });

        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Off, "alerts to stop listening");
        await server.Connections[0].Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Checks.StaysAsync(() => fake.Count("unsubscribe") == 0, "nothing is sent to Twitch once alerts stop listening", forMs: 300);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task Disconnecting_Twitch_stops_listening()
    {
        await using var server = await FakeEventSubServer.StartAsync(static connection => connection.WelcomeAsync());
        await using var rig = new AlertsRig(server, Everything, static state => state.Alerts.ListenWhenNotLive = true);
        rig.Start();
        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.Listening, "listening");

        await rig.Twitch.Account.DisconnectAsync();

        await rig.UntilAsync(() => rig.Alerts.Status.Listening == AlertsListening.NotConnected, "not connected");
        await server.Connections[0].Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        rig.Twitch.AssertClean();
    }

    [Fact]
    public async Task Registered_the_way_the_app_does_nothing_reaches_Twitch_before_she_connects_and_connecting_asks_for_alerts()
    {
        var time = new WatchedTime();
        var fake = new FakeTwitchApi(time);
        var keys = new FakeSoundKeys();
        var state = StudioService.Normalize(StudioState.CreateDefault());
        state.Alerts.Enabled = true;
        var studio = new AlertStudio(state);
        fake.AskedScopes = TwitchScopes.Join([TwitchScopes.Broadcast, .. AlertCatalog.ScopesNeeded(state.Alerts)]);
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ISoundKeys>(keys)
            .AddSingleton<ISettingsService>(new TwitchTestSettings(new AppSettings()))
            .AddSingleton<ISecretStore>(new LockedSecrets())
            .AddStreamStudioMasking()
            .AddSingleton<TimeProvider>(time)
            .AddSingleton(new TwitchApiOptions())
            .AddSingleton(sp => new TwitchApi(sp.GetRequiredService<TwitchApiOptions>(), sp.GetRequiredService<ILogger<TwitchApi>>(), fake))
            .AddSingleton<IStudioStateProvider>(studio)
            .AddSingleton<IStudioService>(studio)
            .AddSingleton<StreamStudio.Core.Storage.IMediaLibrary>(new TwitchSoundRewardsTests.FakeRewardMedia())
            .AddSingleton<IStudioEvents>(new RecordingEvents())
            .AddStreamStudioPlatforms()
            .AddStreamStudioAlerts();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.Same(provider.GetRequiredService<TwitchAlerts>(), provider.GetRequiredService<ITwitchAlerts>());
        Assert.Same(provider.GetRequiredService<AlertQueue>(), provider.GetRequiredService<IAlertQueue>());
        Assert.IsType<AlertScopeNeeds>(provider.GetRequiredService<ITwitchScopeNeeds>());
        var hosted = provider.GetServices<IHostedService>().ToArray();
        Assert.Collection(hosted,
            static h => Assert.IsType<PlatformsHostedService>(h),
            static h => Assert.IsType<AlertsHostedService>(h),
            static h => Assert.IsType<SoundRewardLifecycle>(h));
        Assert.Collection(hosted.Reverse(),
            static h => Assert.IsType<SoundRewardLifecycle>(h),
            static h => Assert.IsType<AlertsHostedService>(h),
            static h => Assert.IsType<PlatformsHostedService>(h));
        foreach (var service in hosted) await service.StartAsync(CancellationToken.None);

        keys.GoLive();
        time.AdvanceTo(7200);
        await Checks.StaysAsync(() => fake.Requests.Count == 0, "nothing reaches Twitch before she connects");
        Assert.Equal(AlertsListening.NotConnected, provider.GetRequiredService<ITwitchAlerts>().Status.Listening);

        provider.GetRequiredService<ITwitchAccount>().StartConnect(FakeTwitchApi.ClientId);
        await Checks.UntilAsync(() => fake.Count("device") == 1, "the sign-in to start");
        Assert.Equal(fake.AskedScopes, fake.Requests.Single().Form!["scopes"]);
        Assert.Empty(fake.Violations);

        foreach (var service in Enumerable.Reverse(hosted)) await service.StopAsync(CancellationToken.None);
    }

    /// <summary>Alerts listen whenever Stream Studio is open, for these kinds only.</summary>
    private static void OnlyKinds(StudioState state, params AlertKind[] kinds)
    {
        state.Alerts.ListenWhenNotLive = true;
        foreach (var rule in state.Alerts.Rules) rule.Enabled = Array.IndexOf(kinds, rule.Kind) >= 0;
    }

    /// <summary>She connects Twitch again, as the Alerts page asks, and approves what's asked (the clock moves to the moment Twitch hears she did).</summary>
    private static async Task SignInAgainAsync(AlertsRig rig, params string[] asked)
    {
        var twitch = rig.Twitch;
        var before = twitch.Account.SignIns;
        twitch.Fake.AskedScopes = TwitchScopes.Join(asked);
        twitch.Fake.Script("token", FakeReply.Approved);
        var due = twitch.Time.Seconds + twitch.Fake.DeviceInterval;
        twitch.Account.StartConnect();
        await rig.UntilAsync(() => Array.IndexOf(twitch.Time.DueTimes, due) >= 0, "the code to approve");
        twitch.Time.AdvanceTo(due);
        await rig.UntilAsync(() => twitch.Account.SignIns == before + 1, "the new sign-in");
    }

    /// <summary>Her alerts wired the way the app wires them, to the fake Twitch API and a stand-in EventSub server.</summary>
    private sealed class AlertsRig : IAsyncDisposable
    {
        public AlertsRig(FakeEventSubServer server, string[] scopes, Action<StudioState>? setup = null)
        {
            var state = StudioService.Normalize(StudioState.CreateDefault());
            state.Alerts.Enabled = true;
            setup?.Invoke(state);
            Studio = new AlertStudio(StudioService.Normalize(state));
            Twitch = new TwitchRig(connected: true, savedScopes: scopes, needs: new AlertScopeNeeds(Studio));
            EventSub = new TwitchEventSub(
                new TwitchEventSubOptions { Endpoint = server.Endpoint, InitialBackoff = TimeSpan.FromMilliseconds(50), MaxBackoff = TimeSpan.FromMilliseconds(200) },
                TimeProvider.System,
                new Recorder<TwitchEventSub>(Twitch.Log));
            Alerts = new TwitchAlerts(Twitch.Account, Twitch.Api, EventSub, Twitch.Keys, Twitch.Settings, Studio, Queue, Twitch.Time, new Recorder<TwitchAlerts>(Twitch.Log));
        }

        public AlertStudio Studio { get; }

        public TwitchRig Twitch { get; }

        public TwitchEventSub EventSub { get; }

        public RecordingQueue Queue { get; } = new();

        public TwitchAlerts Alerts { get; }

        public void Start()
        {
            Twitch.Start();
            Alerts.Start();
        }

        public Task UntilAsync(Func<bool> condition, string because) =>
            Checks.UntilAsync(condition, because, detail: () => $"Alerts {Alerts.Status.Listening}; " + Twitch.Describe());

        public async ValueTask DisposeAsync()
        {
            await Alerts.StopAsync();
            await EventSub.DisposeAsync();
            Twitch.Dispose();
        }
    }

    /// <summary>The alert queue, recording what Twitch's events became.</summary>
    private sealed class RecordingQueue : IAlertQueue
    {
        private readonly ConcurrentQueue<AlertEvent> _added = new();
        private readonly ConcurrentQueue<SoundReward> _rewards = new();
        private readonly ConcurrentQueue<Action<bool>> _completions = new();

        public IReadOnlyList<AlertEvent> Added => [.. _added];
        public IReadOnlyList<SoundReward> Rewards => [.. _rewards];
        public IReadOnlyList<Action<bool>> Completions => [.. _completions];

        public AlertQueueStatus Status => AlertQueueStatus.Idle;

        public IReadOnlyList<AlertHistoryItem> Recent => [];

        public event EventHandler? Changed;

        public AlertAddResult Add(AlertEvent alert)
        {
            _added.Enqueue(alert);
            Changed?.Invoke(this, EventArgs.Empty);
            return AlertAddResult.Queued;
        }

        public AlertAddResult Test(AlertKind kind) => AlertAddResult.Queued;

        public AlertAddResult AddSoundReward(AlertEvent alert, SoundReward reward, Action<bool>? completed = null)
        {
            if (completed is not null) _completions.Enqueue(completed);
            _rewards.Enqueue(reward);
            return AlertAddResult.Queued;
        }

        public bool Replay(string historyId) => false;

        public void Skip()
        {
        }

        public void ClearWaiting()
        {
        }

        public void SetPaused(bool paused)
        {
        }
    }
}
