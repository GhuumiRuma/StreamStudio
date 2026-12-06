using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// Her viewer count and stream title on Twitch (0.11.0), against the strict fake Twitch API and the test clock. The count
/// is asked for about once a minute, only while she's live (layer 10's test: streaming, or the minute after a stop, never a
/// key test) with Twitch turned on and connected. It says "Starting…" until Twitch lists a new stream, and backs off when
/// Twitch can't answer or asks to wait. The title is read, changed and read back. Nothing here reaches Twitch.
/// </summary>
public sealed class TwitchChannelTests
{
    [Fact]
    public async Task While_she_is_live_her_viewer_count_is_asked_for_once_a_minute()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.StreamListed = true;

        rig.Keys.GoLive();
        await rig.ExpectDueAsync(60, 3600);
        Assert.Equal(ViewerCount.Of(12), rig.Channel.Status.Viewers);

        rig.Fake.Viewers = 15;
        await StepAsync(rig, 60, 120, 180);
        await rig.ExpectDueAsync(240, 3600);

        Assert.Equal([0, 60, 120, 180], rig.Fake.Times("streams"));
        var asked = rig.Fake.Requests.Last(static request => request.Endpoint == "streams");
        Assert.Equal("GET", asked.Method);
        Assert.Equal("?user_id=" + FakeTwitchApi.UserId, asked.Query);
        Assert.Equal(FakeTwitchApi.ClientId, asked.ClientIdHeader);
        Assert.Equal("Bearer " + rig.Saved!.Access, asked.Authorization);
        Assert.Null(asked.Body);
        Assert.Equal(new ChannelStatus(ChannelConnection.Connected, FakeTwitchApi.Login, ViewerCount.Of(15)), rig.Channel.Status);

        // It says so only when the number changes. (Twitch's first answer can come before or after "Starting…" is said.)
        ViewerCount[] possible = [ViewerCount.Starting, ViewerCount.Of(12), ViewerCount.Of(15)];
        Assert.All(ViewersSeen(rig), viewers => Assert.Contains(viewers, possible));
        Assert.Single(ViewersSeen(rig), static viewers => viewers == ViewerCount.Of(15));
        Assert.True(rig.Log.Has("about once a minute"));
        rig.AssertClean();
    }

    [Fact]
    public async Task A_listener_that_throws_is_logged_and_skips_the_listeners_after_it()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.StreamListed = true;
        var later = 0;
        rig.Channel.Changed += (sender, _) =>
        {
            Assert.Same(rig.Channel, sender);
            throw new InvalidOperationException("The page broke.");
        };
        rig.Channel.Changed += (_, _) => Interlocked.Increment(ref later);

        rig.Keys.GoLive();
        await rig.ExpectDueAsync(60, 3600);

        Assert.Equal(ViewerCount.Of(12), rig.Channel.Status.Viewers);
        Assert.Equal(0, Volatile.Read(ref later));
        Assert.Contains(rig.Log.Lines, line => line.StartsWith("Debug: Something that shows the Twitch viewer count couldn't update.", StringComparison.Ordinal) && line.Contains("The page broke.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Until_Twitch_lists_her_new_stream_it_says_starting_and_asks_every_30_seconds()
    {
        using var rig = await ConnectedAsync();

        rig.Keys.GoLive();
        await rig.ExpectDueAsync(30, 3600);
        Assert.Equal(ViewerCount.Starting, rig.Channel.Status.Viewers);

        await StepAsync(rig, 30, 60, 90);
        await rig.ExpectDueAsync(120, 3600);
        Assert.Equal(ViewerCount.Starting, rig.Channel.Status.Viewers);

        rig.Fake.StreamListed = true;
        rig.Time.AdvanceTo(120);
        await rig.ExpectDueAsync(180, 3600);

        Assert.Equal([0, 30, 60, 90, 120], rig.Fake.Times("streams"));
        ViewerCount[] seen = [ViewerCount.Starting, ViewerCount.Of(12)];
        Assert.Equal(seen, ViewersSeen(rig));
        rig.AssertClean();
    }

    [Fact]
    public async Task A_stream_Twitch_still_doesnt_list_after_five_minutes_says_so_and_is_asked_once_a_minute()
    {
        using var rig = await ConnectedAsync();

        rig.Keys.GoLive();
        await StepAsync(rig, 30, 60, 90, 120, 150, 180, 210, 240, 270);
        await rig.ExpectDueAsync(300, 3600);
        Assert.Equal(ViewerCount.Starting, rig.Channel.Status.Viewers);

        rig.Time.AdvanceTo(300);
        await rig.ExpectDueAsync(360, 3600);

        Assert.Equal([0, 30, 60, 90, 120, 150, 180, 210, 240, 270, 300], rig.Fake.Times("streams"));
        Assert.Equal(ViewerCount.NotListed, rig.Channel.Status.Viewers);
        ViewerCount[] seen = [ViewerCount.Starting, ViewerCount.NotListed];
        Assert.Equal(seen, ViewersSeen(rig));
        rig.AssertClean();
    }

    [Fact]
    public async Task When_Twitch_cant_answer_it_backs_off_says_unavailable_after_three_tries_and_recovers()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.StreamListed = true;
        rig.Fake.Script("streams", FakeReply.Busy, FakeReply.Busy, FakeReply.Busy, FakeReply.Unreachable);

        rig.Keys.GoLive();
        await StepAsync(rig, 60, 180);
        await rig.ExpectDueAsync(420, 3600);
        Assert.Equal(ViewerCount.Unavailable, rig.Channel.Status.Viewers);

        await StepAsync(rig, 420, 720);
        await rig.ExpectDueAsync(780, 3600);

        // 1, 2 and 4 minutes, then at most 5.
        Assert.Equal([0, 60, 180, 420, 720], rig.Fake.Times("streams"));
        Assert.Equal(ViewerCount.Of(12), rig.Channel.Status.Viewers);
        ViewerCount[] seen = [ViewerCount.Starting, ViewerCount.Unavailable, ViewerCount.Of(12)];
        Assert.Equal(seen, ViewersSeen(rig));
        Assert.True(rig.Log.Has("asking again in 300 s"));
        rig.AssertClean();
    }

    [Fact]
    public async Task When_Twitch_asks_it_to_wait_it_waits_until_the_rate_limit_resets()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.StreamListed = true;

        // A 429 that resets in 200 s, then an answer that uses the last request this minute (it resets in 150 s).
        rig.Fake.Script("streams", FakeReply.RateLimited(200), FakeReply.Headers(remaining: 0, resetIn: 150));

        rig.Keys.GoLive();
        await StepAsync(rig, 200, 350);
        await rig.ExpectDueAsync(410, 3600);

        Assert.Equal([0, 200, 350], rig.Fake.Times("streams"));
        Assert.Equal(ViewerCount.Of(12), rig.Channel.Status.Viewers);
        ViewerCount[] seen = [ViewerCount.Starting, ViewerCount.Of(12)];
        Assert.Equal(seen, ViewersSeen(rig));
        rig.AssertClean();
    }

    [Fact]
    public async Task In_the_minute_after_a_stop_it_keeps_asking_then_stops_when_she_is_off()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.StreamListed = true;

        rig.Keys.GoLive();
        await rig.ExpectDueAsync(60, 3600);

        // Her stream stopped; it might be reconnecting, so the count keeps being asked for in the minute's grace.
        rig.Keys.StopWithGrace(rig.Time.At(120));
        await rig.ExpectDueAsync(60, 3600);
        rig.Time.AdvanceTo(60);
        await rig.ExpectDueAsync(120, 3600);
        Assert.Equal(ViewerCount.Of(12), rig.Channel.Status.Viewers);

        // Twitch stopped listing it: not live, so nothing is shown (not "Starting…").
        rig.Fake.StreamListed = false;
        rig.Time.AdvanceTo(120);
        await rig.ExpectDueAsync(180, 3600);
        Assert.Equal(ViewerCount.None, rig.Channel.Status.Viewers);

        rig.Keys.Off();
        await rig.ExpectDueAsync(3600);
        rig.Time.AdvanceTo(600);
        await Checks.StaysAsync(() => rig.Fake.Count("streams") == 3, "the count isn't asked for once she's off");

        Assert.Equal([0, 60, 120], rig.Fake.Times("streams"));
        Assert.Equal(new ChannelStatus(ChannelConnection.Connected, FakeTwitchApi.Login, ViewerCount.None), rig.Channel.Status);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_sound_key_test_isnt_a_stream_so_nothing_is_asked()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.StreamListed = true;

        rig.Keys.Testing(rig.Time.At(600));
        rig.Time.AdvanceTo(600);
        await Checks.StaysAsync(() => rig.Fake.Count("streams") == 0, "a key test isn't a stream");

        Assert.Equal([3600], rig.Time.DueTimes);
        Assert.Equal(ViewerCount.None, rig.Channel.Status.Viewers);
        Assert.Empty(rig.ChannelSeen);
        rig.AssertClean();
    }

    [Fact]
    public async Task Only_while_Twitch_is_turned_on_in_her_destinations()
    {
        using var rig = await ConnectedAsync(twitchOn: false);
        rig.Fake.StreamListed = true;

        rig.Keys.GoLive();
        rig.Time.AdvanceTo(120);
        await Checks.StaysAsync(() => rig.Fake.Count("streams") == 0, "she isn't streaming to Twitch");
        Assert.Equal(ViewerCount.None, rig.Channel.Status.Viewers);

        rig.Settings.TurnOnTwitch(true);
        await rig.ExpectDueAsync(180, 3600);
        Assert.Equal([120], rig.Fake.Times("streams"));
        Assert.Equal(ViewerCount.Of(12), rig.Channel.Status.Viewers);

        rig.Settings.TurnOnTwitch(false);
        await rig.ExpectDueAsync(3600);
        Assert.Equal(ViewerCount.None, rig.Channel.Status.Viewers);
        rig.AssertClean();
    }

    [Fact]
    public async Task A_sign_in_that_ran_out_while_live_is_renewed_once_and_the_count_asked_again()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.StreamListed = true;
        rig.Keys.GoLive();
        await rig.ExpectDueAsync(60, 3600);

        rig.Fake.ExpireAccessTokens();
        rig.Fake.Viewers = 30;
        rig.Time.AdvanceTo(60);
        await rig.ExpectDueAsync(120, 3600);

        Assert.Equal([0, 60, 60], rig.Fake.Times("streams"));
        Assert.Equal([60], rig.Fake.Times("refresh"));
        Assert.Equal([0], rig.Fake.Times("validate"));
        Assert.Equal(ViewerCount.Of(30), rig.Channel.Status.Viewers);
        var renewed = rig.Fake.Issued.Last();
        Assert.Equal(renewed.Access, rig.Secrets.Get(TwitchSecretNames.AccessToken));
        Assert.Equal(renewed.Refresh, rig.Secrets.Get(TwitchSecretNames.RefreshToken));
        Assert.Equal("Bearer " + renewed.Access, rig.Fake.Requests.Last(static request => request.Endpoint == "streams").Authorization);
        Assert.True(rig.Log.Has("Twitch: the sign-in was renewed."));
        rig.AssertClean();
    }

    [Fact]
    public async Task A_sign_in_Twitch_took_back_while_live_stops_the_count_and_asks_her_to_connect_again()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.StreamListed = true;
        rig.Keys.GoLive();
        await rig.ExpectDueAsync(60, 3600);

        rig.Fake.RevokeEverything();
        rig.Time.AdvanceTo(60);
        await rig.UntilAsync(() => rig.Channel.Status.Connection == ChannelConnection.NeedsReconnect, "the count hears the sign-in is gone");
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "nothing waits on the clock once the sign-in is gone");

        Assert.Equal([0, 60], rig.Fake.Times("streams"));
        Assert.Equal([60], rig.Fake.Times("refresh"));
        Assert.Equal(new ChannelStatus(ChannelConnection.NeedsReconnect, FakeTwitchApi.Login, ViewerCount.None), rig.Channel.Status);
        Assert.Equal(0, rig.Secrets.Count);

        var sent = rig.Fake.Requests.Count;
        rig.Time.AdvanceTo(600);
        Assert.Equal(TitleResult.Failed(TitleProblem.SignInExpired), await rig.Channel.ReadTitleAsync());
        await Checks.StaysAsync(() => rig.Fake.Requests.Count == sent, "nothing more is sent until she connects again");
        rig.AssertClean();
    }

    [Fact]
    public async Task Disconnecting_while_live_stops_the_count_and_nothing_more_is_sent()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.StreamListed = true;
        rig.Keys.GoLive();
        await rig.ExpectDueAsync(60, 3600);

        Assert.True(await rig.Account.DisconnectAsync());
        await rig.UntilAsync(() => rig.Time.Waiting == 0, "nothing waits on the clock once she disconnects");
        rig.Time.AdvanceTo(7200);
        await Checks.StaysAsync(() => rig.Fake.Requests.Count == 3, "nothing more is sent after she disconnects");

        Assert.Equal(new ChannelStatus(ChannelConnection.NotConnected, null, ViewerCount.None), rig.Channel.Status);
        Assert.Equal(TitleResult.Failed(TitleProblem.NotConnected), await rig.Channel.UpdateTitleAsync("Raid night"));
        Assert.Equal(["validate", "streams", "revoke"], rig.Fake.Requests.Select(static request => request.Endpoint));
        rig.AssertClean();
    }

    [Fact]
    public async Task Her_title_is_read_from_Twitch_with_her_sign_in()
    {
        using var rig = await ConnectedAsync();

        Assert.Equal(new TitleResult(FakeTwitchApi.FirstTitle), await rig.Channel.ReadTitleAsync());

        var asked = Assert.Single(rig.Fake.Requests, static request => request.Endpoint == "channels");
        Assert.Equal("GET", asked.Method);
        Assert.Equal("?broadcaster_id=" + FakeTwitchApi.UserId, asked.Query);
        Assert.Equal(FakeTwitchApi.ClientId, asked.ClientIdHeader);
        Assert.Equal("Bearer " + rig.Saved!.Access, asked.Authorization);
        Assert.Null(asked.Body);
        Assert.Equal(0, rig.Fake.Count("streams"));
        rig.AssertClean();
    }

    [Fact]
    public async Task Stream_recordings_read_the_title_when_Twitch_is_turned_on()
    {
        using var rig = await ConnectedAsync();
        var source = new TwitchStreamRecordingTitle(rig.Account, rig.Api, rig.Settings,
            new Recorder<TwitchStreamRecordingTitle>(rig.Log));

        Assert.Equal(FakeTwitchApi.FirstTitle, await source.ReadAsync());
        Assert.Equal(1, rig.Fake.Count("channels"));
        rig.AssertClean();
    }

    [Fact]
    public async Task Stream_recordings_do_not_ask_Twitch_for_a_title_when_it_is_turned_off()
    {
        using var rig = await ConnectedAsync(twitchOn: false);
        var source = new TwitchStreamRecordingTitle(rig.Account, rig.Api, rig.Settings,
            new Recorder<TwitchStreamRecordingTitle>(rig.Log));

        Assert.Null(await source.ReadAsync());
        Assert.Equal(0, rig.Fake.Count("channels"));
        rig.AssertClean();
    }

    [Fact]
    public async Task Changing_her_title_sends_only_the_title_as_plain_text_and_reads_it_back()
    {
        using var rig = await ConnectedAsync();
        const string Typed = "  Raid night\r\nwith friends\t\U0001F409 ";
        const string Sent = "Raid night with friends \U0001F409";

        Assert.Equal(new TitleResult(Sent), await rig.Channel.UpdateTitleAsync(Typed));

        Assert.Equal([Sent], rig.Fake.TitleUpdates);
        Assert.Equal(Sent, rig.Fake.Title);
        Assert.Equal(["validate", "update", "channels"], rig.Fake.Requests.Select(static request => request.Endpoint));
        var update = rig.Fake.Requests.Single(static request => request.Endpoint == "update");
        Assert.Equal("PATCH", update.Method);
        Assert.Equal("?broadcaster_id=" + FakeTwitchApi.UserId, update.Query);
        Assert.True(rig.Log.Has("Stream title changed on Twitch (26 characters)."));
        rig.AssertClean();
    }

    [Fact]
    public async Task A_title_is_at_most_140_characters_and_never_empty_and_nothing_else_is_sent()
    {
        using var rig = await ConnectedAsync();
        var longest = new string('a', 140);

        Assert.Equal(new TitleResult(longest), await rig.Channel.UpdateTitleAsync(longest));
        Assert.Equal(TitleResult.Failed(TitleProblem.TooLong), await rig.Channel.UpdateTitleAsync(new string('a', 141)));
        Assert.Equal(TitleResult.Failed(TitleProblem.TooLong), await rig.Channel.UpdateTitleAsync(new string('a', 139) + "\U0001F409"));
        Assert.Equal(TitleResult.Failed(TitleProblem.Empty), await rig.Channel.UpdateTitleAsync("  \r\n\t "));
        Assert.Equal(TitleResult.Failed(TitleProblem.Empty), await rig.Channel.UpdateTitleAsync("\u0007\u0000"));

        Assert.Equal([longest], rig.Fake.TitleUpdates);
        Assert.Equal(["validate", "update", "channels"], rig.Fake.Requests.Select(static request => request.Endpoint));
        Assert.Equal(140, rig.Channel.TitleMaxLength);
        rig.AssertClean();
    }

    [Fact]
    public async Task When_Twitch_says_no_its_words_are_shown_short_with_anything_secret_masked()
    {
        using var rig = await ConnectedAsync();
        rig.Fake.Script("update", FakeReply.Message(400, "Bad title for token " + rig.Saved!.Access + "\n" + new string('x', 200)));

        var result = await rig.Channel.UpdateTitleAsync("Raid night");

        Assert.Equal(TitleResult.Failed(TitleProblem.Refused, "Bad title for token **** " + new string('x', 125) + "\u2026"), result);
        Assert.Equal(FakeTwitchApi.FirstTitle, rig.Fake.Title);
        Assert.Empty(rig.Fake.TitleUpdates);
        Assert.Equal(["validate", "update"], rig.Fake.Requests.Select(static request => request.Endpoint));
        Assert.True(rig.Log.Has("Twitch didn't change the stream title (BadRequest)."));
        rig.AssertClean();
    }

    [Theory]
    [InlineData("busy", TitleProblem.Busy, null)]
    [InlineData("server error", TitleProblem.Busy, null)]
    [InlineData("rate limited", TitleProblem.Busy, null)]
    [InlineData("unreachable", TitleProblem.NoInternet, null)]
    [InlineData("weird", TitleProblem.Refused, "something new")]
    public async Task When_the_title_cant_be_changed_she_is_told_why_in_plain_words(string trouble, TitleProblem expected, string? detail)
    {
        using var rig = await ConnectedAsync();
        rig.Fake.Script("update", Answer(trouble));

        Assert.Equal(TitleResult.Failed(expected, detail), await rig.Channel.UpdateTitleAsync("Raid night"));

        Assert.Equal(FakeTwitchApi.FirstTitle, rig.Fake.Title);
        Assert.Empty(rig.Fake.TitleUpdates);
        Assert.Equal(["validate", "update"], rig.Fake.Requests.Select(static request => request.Endpoint));
        rig.AssertClean();
    }

    [Theory]
    [InlineData("other title")]
    [InlineData("server error")]
    public async Task When_reading_it_back_doesnt_show_the_new_title_yet_the_title_Twitch_accepted_is_shown(string readBack)
    {
        using var rig = await ConnectedAsync();
        rig.Fake.Script("channels", readBack == "other title" ? new FakeReply(200, """{"data":[{"title":"Something else"}]}""") : FakeReply.ServerError);

        Assert.Equal(new TitleResult("Raid night"), await rig.Channel.UpdateTitleAsync("Raid night"));

        Assert.Equal(["Raid night"], rig.Fake.TitleUpdates);
        Assert.Equal(["validate", "update", "channels"], rig.Fake.Requests.Select(static request => request.Endpoint));
        rig.AssertClean();
    }

    [Fact]
    public async Task Stream_Studio_registers_Twitch_as_a_channel_and_sends_nothing_until_she_connects()
    {
        var time = new WatchedTime();
        var fake = new FakeTwitchApi(time);
        var keys = new FakeSoundKeys();
        var initial = new AppSettings();
        initial.Destinations.First(static destination => destination.Id == DestinationSettings.TwitchId).Enabled = true;
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ISoundKeys>(keys)
            .AddSingleton<ISettingsService>(new TwitchTestSettings(initial))
            .AddSingleton<ISecretStore>(new LockedSecrets())
            .AddStreamStudioMasking()
            .AddSingleton<TimeProvider>(time)
            .AddSingleton(new TwitchApiOptions())
            .AddSingleton(sp => new TwitchApi(sp.GetRequiredService<TwitchApiOptions>(), sp.GetRequiredService<ILogger<TwitchApi>>(), fake))
            .AddStreamStudioPlatforms();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        var channels = provider.GetServices<IChannelPlatform>().ToArray();
        Assert.Equal(3, channels.Length);
        var platform = Assert.Single(channels, p => p.DestinationId == DestinationSettings.TwitchId);
        Assert.Single(channels, p => p.DestinationId == DestinationSettings.KickId);
        Assert.Single(channels, p => p.DestinationId == DestinationSettings.YouTubeId);
        Assert.Same(provider.GetRequiredService<TwitchChannel>(), platform);
        Assert.Same(provider.GetRequiredService<TwitchAccount>(), provider.GetRequiredService<ITwitchAccount>());
        Assert.Equal("twitch", platform.DestinationId);
        Assert.Equal("Twitch", platform.Name);
        Assert.Equal("/twitch", platform.ConnectRoute);
        Assert.Equal(140, platform.TitleMaxLength);

        var hosted = Assert.IsType<PlatformsHostedService>(Assert.Single(provider.GetServices<IHostedService>()));
        await hosted.StartAsync(CancellationToken.None);
        keys.GoLive();
        time.AdvanceTo(7200);
        await Checks.StaysAsync(() => fake.Requests.Count == 0, "nothing reaches Twitch before she connects");

        // Wired the way the app wires it, the account connects with Stream Studio's own Client ID: nothing to set up first.
        Assert.Equal(new ChannelStatus(ChannelConnection.NotConnected, null, ViewerCount.None), platform.Status);
        var account = provider.GetRequiredService<ITwitchAccount>().Status;
        Assert.True(account.HasClientId);
        Assert.True(account.UsesBuiltInClientId);
        Assert.Equal(0, time.Waiting);
        await hosted.StopAsync(CancellationToken.None);
    }

    /// <summary>She connected before: Stream Studio starts, checks her sign-in with Twitch, and waits an hour to check again.</summary>
    private static async Task<TwitchRig> ConnectedAsync(bool twitchOn = true)
    {
        var rig = new TwitchRig(connected: true, twitchOn: twitchOn);
        try
        {
            rig.Start();
            await rig.ExpectDueAsync(3600);
            Assert.Equal([0], rig.Fake.Times("validate"));
            return rig;
        }
        catch
        {
            rig.Dispose();
            throw;
        }
    }

    /// <summary>Moves the clock to each time in turn, once a timer waits for that time (the hourly check waits too).</summary>
    private static async Task StepAsync(TwitchRig rig, params int[] times)
    {
        foreach (var time in times)
        {
            await rig.UntilAsync(() => rig.Time.DueTimes.Contains(time), $"a timer due at {time} s");
            rig.Time.AdvanceTo(time);
        }
    }

    /// <summary>Her viewer count each time the channel said it changed, in order.</summary>
    private static ViewerCount[] ViewersSeen(TwitchRig rig) => [.. rig.ChannelSeen.Select(static status => status.Viewers)];

    private static FakeReply Answer(string name) => name switch
    {
        "busy" => FakeReply.Busy,
        "server error" => FakeReply.ServerError,
        "rate limited" => FakeReply.RateLimited(30),
        "unreachable" => FakeReply.Unreachable,
        "weird" => FakeReply.Weird,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "The test asked for an answer the fake doesn't have."),
    };
}
