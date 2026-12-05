using System.Globalization;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Presentation.Platforms;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// The words she sees for her viewer count, connecting Twitch and her stream title (0.11.0): plain and short, the same
/// on every page, and never a status code, a token or a word like "error".
/// </summary>
public sealed class ChannelWordsTests
{
    [Theory]
    [InlineData(0, "0 viewers")]
    [InlineData(1, "1 viewer")]
    [InlineData(2, "2 viewers")]
    [InlineData(1234, "1,234 viewers")]
    [InlineData(-5, "0 viewers")]
    public void Viewers_are_counted_in_plain_words(int count, string words) => Assert.Equal(words, ChannelWords.Viewers(count));

    [Theory]
    [InlineData(ViewerCountKind.Count, 12, "12 viewers on Twitch")]
    [InlineData(ViewerCountKind.Count, 1, "1 viewer on Twitch")]
    [InlineData(ViewerCountKind.Starting, 0, "Twitch viewers: Starting\u2026")]
    [InlineData(ViewerCountKind.NotListed, 0, "Twitch doesn't show you live yet")]
    [InlineData(ViewerCountKind.Unavailable, 0, "Can't get Twitch viewers right now")]
    [InlineData(ViewerCountKind.None, 0, null)]
    public void Her_viewer_count_in_the_app_says_what_Twitch_said(ViewerCountKind kind, int viewers, string? line) =>
        Assert.Equal(line, ChannelWords.ViewerLine("Twitch", new ViewerCount(kind, viewers)));

    [Theory]
    [InlineData(ViewerCountKind.Count, "People watching you on Twitch right now. Twitch updates the number about once a minute.")]
    [InlineData(ViewerCountKind.Starting, "Twitch takes a minute or so to list a new stream. Your viewer count shows here when it does.")]
    [InlineData(ViewerCountKind.NotListed, "You're live, but Twitch doesn't list your stream. Check Twitch is turned on in Platforms, and that your stream key is right.")]
    [InlineData(ViewerCountKind.Unavailable, "Stream Studio couldn't ask Twitch for a while. It keeps trying.")]
    [InlineData(ViewerCountKind.None, null)]
    public void Pointing_at_her_viewer_count_explains_it(ViewerCountKind kind, string? hint) =>
        Assert.Equal(hint, ChannelWords.ViewerHint("Twitch", new ViewerCount(kind, 12)));

    [Theory]
    [InlineData(ChannelConnection.Connected, ViewerCountKind.Count, 12, "12 viewers")]
    [InlineData(ChannelConnection.Connected, ViewerCountKind.Count, 1, "1 viewer")]
    [InlineData(ChannelConnection.Connected, ViewerCountKind.Count, 1234, "1,234 viewers")]
    [InlineData(ChannelConnection.Connected, ViewerCountKind.Starting, 0, "Starting\u2026")]
    [InlineData(ChannelConnection.Connected, ViewerCountKind.NotListed, 0, null)]
    [InlineData(ChannelConnection.Connected, ViewerCountKind.Unavailable, 0, null)]
    [InlineData(ChannelConnection.Connected, ViewerCountKind.None, 0, null)]
    [InlineData(ChannelConnection.NeedsReconnect, ViewerCountKind.Count, 12, null)]
    [InlineData(ChannelConnection.Connecting, ViewerCountKind.Count, 12, null)]
    [InlineData(ChannelConnection.NotConnected, ViewerCountKind.Starting, 0, null)]
    [InlineData(ChannelConnection.NotSetUp, ViewerCountKind.None, 0, null)]
    public void The_chat_window_over_her_game_shows_only_a_number_or_starting(ChannelConnection connection, ViewerCountKind kind, int viewers, string? text) =>
        Assert.Equal(text, ChannelWords.ChatWindowText([Twitch(connection, new ViewerCount(kind, viewers))]));

    [Fact]
    public void With_more_than_one_platform_the_chat_window_names_each_one()
    {
        IChannelPlatform[] platforms =
        [
            new Platform("Twitch", new ChannelStatus(ChannelConnection.Connected, "cozyfakestreamer", ViewerCount.Of(1234))),
            new Platform("YouTube", new ChannelStatus(ChannelConnection.Connected, "Cozy", ViewerCount.Starting)),
            new Platform("Kick", new ChannelStatus(ChannelConnection.NotConnected, null, ViewerCount.Of(9))),
            new Platform("Other", new ChannelStatus(ChannelConnection.Connected, "Cozy", ViewerCount.Unavailable)),
        ];

        Assert.Equal("Twitch 1,234 \u00B7 YouTube Starting\u2026", ChannelWords.ChatWindowText(platforms));
        Assert.Equal("1,234 viewers", ChannelWords.ChatWindowText(platforms.Where(static platform => platform.Name != "YouTube")));
        Assert.Null(ChannelWords.ChatWindowText([]));
    }

    [Theory]
    [InlineData(ChannelConnection.NotSetUp, "Connect Twitch to see viewers")]
    [InlineData(ChannelConnection.NotConnected, "Connect Twitch to see viewers")]
    [InlineData(ChannelConnection.NeedsReconnect, "Connect Twitch again to see viewers")]
    [InlineData(ChannelConnection.Connecting, "Finish connecting Twitch")]
    [InlineData(ChannelConnection.Connected, null)]
    public void When_Twitch_isnt_connected_the_app_shows_a_small_link(ChannelConnection connection, string? link) =>
        Assert.Equal(link, ChannelWords.ConnectLink("Twitch", connection));

    [Theory]
    [InlineData(ChannelConnection.NotSetUp, "Connect Twitch", "Connect Twitch to see and change your title here.")]
    [InlineData(ChannelConnection.NotConnected, "Connect Twitch", "Connect Twitch to see and change your title here.")]
    [InlineData(ChannelConnection.NeedsReconnect, "Connect Twitch again", "Your Twitch sign-in ran out. Connect Twitch again to see and change your title here.")]
    [InlineData(ChannelConnection.Connecting, "Finish connecting Twitch", "Finish connecting Twitch to see and change your title here.")]
    public void The_title_box_says_how_to_connect_Twitch(ChannelConnection connection, string action, string line)
    {
        Assert.Equal(action, ChannelWords.ConnectAction("Twitch", connection));
        Assert.Equal(line, ChannelWords.TitleConnectLine("Twitch", connection));
    }

    [Theory]
    [InlineData(ChannelConnection.Connected, "cozyfakestreamer", null, "Connected as cozyfakestreamer")]
    [InlineData(ChannelConnection.Connected, null, null, "Connected to Twitch")]
    [InlineData(ChannelConnection.Connected, "", null, "Connected to Twitch")]
    [InlineData(ChannelConnection.NeedsReconnect, "cozyfakestreamer", null, ChannelWords.ConnectTwitchAgain)]
    [InlineData(ChannelConnection.Connecting, null, null, "Asking Twitch for a code\u2026")]
    [InlineData(ChannelConnection.Connecting, null, "QJKT7RMX", "Waiting for you to approve the code on Twitch\u2026")]
    [InlineData(ChannelConnection.NotConnected, null, null, ChannelWords.NotConnectedYet)]
    [InlineData(ChannelConnection.NotSetUp, null, null, ChannelWords.NotConnectedYet)]
    public void The_Connect_Twitch_page_says_where_she_is(ChannelConnection connection, string? login, string? userCode, string line) =>
        Assert.Equal(line, ChannelWords.ConnectionLine(new TwitchAccountStatus(connection, login, UserCode: userCode)));

    [Theory]
    [InlineData(TwitchConnectProblem.ClientIdFormat, "That doesn't look like a Client ID.")]
    [InlineData(TwitchConnectProblem.ClientIdRefused, "Twitch doesn't know that Client ID.")]
    [InlineData(TwitchConnectProblem.ConfidentialApp, "this needs \u201CPublic\u201D")]
    [InlineData(TwitchConnectProblem.BuiltInRefused, "Twitch isn't accepting Stream Studio's app right now.")]
    [InlineData(TwitchConnectProblem.BuiltInRefused, "use your own app")]
    [InlineData(TwitchConnectProblem.Denied, "Press Connect Twitch to get a new code.")]
    [InlineData(TwitchConnectProblem.DifferentAccount, "approved on a different Twitch account")]
    [InlineData(TwitchConnectProblem.DifferentAccount, "kept the account it was already connected to")]
    [InlineData(TwitchConnectProblem.DifferentAccount, "press Disconnect Twitch first")]
    [InlineData(TwitchConnectProblem.Expired, "The code ran out before it was approved.")]
    [InlineData(TwitchConnectProblem.NoInternet, "Stream Studio couldn't reach Twitch. Check your internet, then try again.")]
    [InlineData(TwitchConnectProblem.TwitchBusy, "Twitch is busy right now. Try again in a minute.")]
    [InlineData(TwitchConnectProblem.TwitchSaidNo, "Twitch didn't accept the sign-in.")]
    public void When_connecting_doesnt_work_it_says_what_to_do(TwitchConnectProblem problem, string words)
    {
        var text = ChannelWords.ConnectProblemText(problem);

        Assert.NotNull(text);
        Assert.Contains(words, text, StringComparison.Ordinal);
    }

    [Fact]
    public void When_connecting_works_there_is_no_problem_line() => Assert.Null(ChannelWords.ConnectProblemText(TwitchConnectProblem.None));

    [Fact]
    public void A_title_Twitch_took_says_so() =>
        Assert.Equal("Updated on Twitch \u2713", ChannelWords.TitleResultText("Twitch", new TitleResult("Raid night"), TitleText.TwitchMaxLength));

    [Theory]
    [InlineData(TitleProblem.NotConnected, null, "Connect Twitch first, then you can change your title here.")]
    [InlineData(TitleProblem.SignInExpired, null, "Your Twitch sign-in ran out. Connect Twitch again, then try again.")]
    [InlineData(TitleProblem.Empty, null, "Type a title first.")]
    [InlineData(TitleProblem.TooLong, null, "That's too long: Twitch takes up to 140 characters.")]
    [InlineData(TitleProblem.Refused, null, "Twitch said no to that title.")]
    [InlineData(TitleProblem.Refused, "   ", "Twitch said no to that title.")]
    [InlineData(TitleProblem.Refused, "The title has words Twitch doesn't allow", "Twitch said no to that title: \u201CThe title has words Twitch doesn't allow\u201D")]
    [InlineData(TitleProblem.Busy, null, "Twitch is busy right now. Try again in a minute.")]
    [InlineData(TitleProblem.NoInternet, null, "Stream Studio couldn't reach Twitch. Check your internet, then try again.")]
    public void A_title_that_didnt_change_says_why_in_plain_words(TitleProblem problem, string? detail, string text) =>
        Assert.Equal(text, ChannelWords.TitleResultText("Twitch", TitleResult.Failed(problem, detail), TitleText.TwitchMaxLength));

    [Fact]
    public void No_problem_has_no_words() => Assert.Equal(string.Empty, ChannelWords.TitleProblemText("Twitch", TitleProblem.None, null, TitleText.TwitchMaxLength));

    [Theory]
    [InlineData(TitleProblem.None, "")]
    [InlineData(TitleProblem.NotConnected, "Connect Twitch to see and change your title here.")]
    [InlineData(TitleProblem.SignInExpired, "Your Twitch sign-in ran out. Connect Twitch again to see and change your title here.")]
    [InlineData(TitleProblem.NoInternet, "Stream Studio couldn't reach Twitch to get your title. Check your internet, then press Reload.")]
    [InlineData(TitleProblem.Busy, "Twitch is busy right now. Press Reload in a minute.")]
    [InlineData(TitleProblem.Refused, "Twitch didn't send your title this time. Press Reload in a minute.")]
    [InlineData(TitleProblem.Empty, "Twitch didn't send your title this time. Press Reload in a minute.")]
    [InlineData(TitleProblem.TooLong, "Twitch didn't send your title this time. Press Reload in a minute.")]
    public void A_title_that_couldnt_be_read_never_says_Twitch_said_no(TitleProblem problem, string text) =>
        Assert.Equal(text, ChannelWords.TitleReadProblemText("Twitch", problem));

    [Theory]
    [InlineData(null, "0 / 140")]
    [InlineData("", "0 / 140")]
    [InlineData("Chill game night", "16 / 140")]
    [InlineData("  Raid night  ", "10 / 140")]
    [InlineData("Raid night \U0001F409", "13 / 140")]
    public void The_counter_counts_what_Twitch_will_get(string? title, string counter) =>
        Assert.Equal(counter, ChannelWords.TitleCounter(title, TitleText.TwitchMaxLength));

    [Fact]
    public void Changing_the_title_says_it_shows_right_away() =>
        Assert.Equal("Changes show on Twitch right away, whether you're live or not.", ChannelWords.RightAwayNote("Twitch"));

    [Fact]
    public void A_title_is_plain_text_on_one_line()
    {
        Assert.Equal("Raid night with friends", TitleText.Clean("  Raid night\r\nwith\tfriends  "));
        Assert.Equal("Raid night with friends", TitleText.Clean("Raid night\u2028with\u2029friends"));
        Assert.Equal("Raid night", TitleText.Clean("Raid\0 night\u0007"));
        Assert.Equal("Raid night \U0001F409", TitleText.Clean("Raid night \U0001F409"));
        Assert.Equal(string.Empty, TitleText.Clean(null));
        Assert.Equal(string.Empty, TitleText.Clean(" \r\n\t "));
        Assert.Equal(TitleText.TwitchMaxLength, TitleText.Length(new string('a', TitleText.TwitchMaxLength) + "\n"));
    }

    [Fact]
    public void The_code_says_until_when_it_works_on_her_clock()
    {
        var at = new DateTimeOffset(2026, 10, 24, 3, 30, 0, TimeSpan.Zero);
        var pacific = TimeZoneInfo.CreateCustomTimeZone("Stream Studio test -7", TimeSpan.FromHours(-7), "Test -7", "Test -7");

        Assert.Equal("The code works until 03:30.", ChannelWords.CodeExpiryText(at, TimeZoneInfo.Utc, CultureInfo.InvariantCulture));
        Assert.Equal("The code works until 20:30.", ChannelWords.CodeExpiryText(at, pacific, CultureInfo.InvariantCulture));
        Assert.Null(ChannelWords.CodeExpiryText(null, pacific, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(null, "cozyfakestreamer")]
    [InlineData("  ", "cozyfakestreamer")]
    [InlineData("cozyfakestreamer", null)]
    [InlineData("cozyfakestreamer", "not a channel!")]
    [InlineData("cozyfakestreamer", "cozyfakestreamer")]
    [InlineData("CozyFakeStreamer", "#cozyfakestreamer")]
    [InlineData("cozyfakestreamer", "https://www.twitch.tv/CozyFakeStreamer")]
    public void When_she_connected_the_channel_chat_reads_there_is_no_note(string? login, string? chat) =>
        Assert.Null(ChannelWords.ChatChannelNote(login, chat));

    [Fact]
    public void When_she_connected_another_account_it_says_so_in_plain_words() =>
        Assert.Equal(
            "You connected cozyfakestreamer, but chat reads someoneelse_fake's chat. If you meant to connect someoneelse_fake, press Disconnect Twitch and connect again signed in as someoneelse_fake on Twitch. To read your own chat instead, change \u201CTwitch channel\u201D on the Chat overlay page.",
            ChannelWords.ChatChannelNote(" cozyfakestreamer ", "https://www.twitch.tv/someoneelse_fake"));

    [Theory]
    [InlineData(null, null, "My Stream Studio")]
    [InlineData("cozyfakestreamer", null, "cozyfakestreamer Stream Studio")]
    [InlineData("someoneelse_fake", "cozyfakestreamer", "cozyfakestreamer Stream Studio")]
    [InlineData(null, "https://www.twitch.tv/Cozy_Fake_Streamer", "cozy fake streamer Stream Studio")]
    [InlineData("TwitchQueen", null, "queen Stream Studio")]
    [InlineData("twitch", null, "My Stream Studio")]
    [InlineData("Not A Login!", "not a channel!", "My Stream Studio")]
    public void The_app_name_she_registers_is_suggested_from_her_channel(string? login, string? chat, string name) =>
        Assert.Equal(name, ChannelWords.SuggestedAppName(login, chat));

    [Fact]
    public void Platforms_she_turned_on_that_cant_do_this_get_one_short_line_each()
    {
        var destinations = DestinationSettings.CreateDefaults();
        foreach (var destination in destinations) destination.Enabled = true;
        destinations[4].DisplayName = "My\tRelay";
        destinations[5].DisplayName = "   ";
        destinations.Add(new DestinationSettings { Id = "custom3", Kind = DestinationKind.Custom, DisplayName = new string('x', 50), Enabled = true });
        string[] built = [DestinationSettings.TwitchId];

        Assert.Equal(
            [
                "TikTok doesn't let apps change your title or see viewers: set your TikTok title in TikTok LIVE Producer when you get today's key.",
                "YouTube: viewers and title aren't built into Stream Studio yet. Change your title in YouTube Studio.",
                "Kick: viewers and title aren't built into Stream Studio yet. Change your title on Kick.",
                "My Relay: viewers and title aren't built into Stream Studio for this one.",
                "Custom: viewers and title aren't built into Stream Studio for this one.",
                new string('x', 39) + "\u2026: viewers and title aren't built into Stream Studio for this one.",
            ],
            ChannelWords.OtherPlatformLines(destinations, built));
    }

    [Fact]
    public void With_only_Twitch_turned_on_there_are_no_other_lines()
    {
        var destinations = DestinationSettings.CreateDefaults();
        destinations[0].Enabled = true;

        Assert.Empty(ChannelWords.OtherPlatformLines(destinations, [DestinationSettings.TwitchId]));
        Assert.Empty(ChannelWords.OtherPlatformLines(destinations, []));
        Assert.Empty(ChannelWords.OtherPlatformLines(null, [DestinationSettings.TwitchId]));
    }

    [Fact]
    public void Disconnecting_says_what_happened()
    {
        Assert.Equal(
            "Twitch is disconnected. Stream Studio deleted your sign-in from this PC, and Twitch took it back.",
            ChannelWords.DisconnectedText(takenBack: true));
        Assert.StartsWith(
            "Twitch is disconnected. Stream Studio deleted your sign-in from this PC, but couldn't reach Twitch",
            ChannelWords.DisconnectedText(takenBack: false),
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_words_never_show_a_code_a_token_or_a_technical_word()
    {
        var words = new List<string?>
        {
            ChannelWords.ConnectTwitchAgain,
            ChannelWords.NotConnectedYet,
            ChannelWords.ClientIdNote,
            ChannelWords.Starting,
            ChannelWords.SetUpIntro,
            ChannelWords.ConnectNote,
            ChannelWords.OwnAppSummary,
            ChannelWords.OwnAppNote,
            ChannelWords.OwnAppSaved,
            ChannelWords.UseStreamStudioApp,
            ChannelWords.WhereItShows,
            ChannelWords.WhatItCanDo,
            ChannelWords.PrivacyNote,
            ChannelWords.PrivacyLink,
            ChannelWords.DisconnectProblem,
            ChannelWords.DisconnectedText(true),
            ChannelWords.DisconnectedText(false),
            ChannelWords.RightAwayNote("Twitch"),
            ChannelWords.ChatChannelNote("cozyfakestreamer", "someoneelse_fake"),
        };
        foreach (var kind in Enum.GetValues<ViewerCountKind>())
        {
            words.Add(ChannelWords.ViewerLine("Twitch", new ViewerCount(kind, 12)));
            words.Add(ChannelWords.ViewerHint("Twitch", new ViewerCount(kind, 12)));
        }

        foreach (var connection in Enum.GetValues<ChannelConnection>())
        {
            words.Add(ChannelWords.ConnectLink("Twitch", connection));
            words.Add(ChannelWords.ConnectAction("Twitch", connection));
            words.Add(ChannelWords.TitleConnectLine("Twitch", connection));
            words.Add(ChannelWords.ConnectionLine(new TwitchAccountStatus(connection, "cozyfakestreamer", UserCode: "QJKT7RMX")));
        }

        foreach (var problem in Enum.GetValues<TwitchConnectProblem>()) words.Add(ChannelWords.ConnectProblemText(problem));
        foreach (var problem in Enum.GetValues<TitleProblem>())
        {
            words.Add(ChannelWords.TitleProblemText("Twitch", problem, null, TitleText.TwitchMaxLength));
            words.Add(ChannelWords.TitleReadProblemText("Twitch", problem));
        }

        var everything = DestinationSettings.CreateDefaults();
        foreach (var destination in everything) destination.Enabled = true;
        words.AddRange(ChannelWords.OtherPlatformLines(everything, [DestinationSettings.TwitchId]));

        string[] jargon = ["error", "exception", "http", "oauth", "token", "scope", "invalid", "null", "401", "403", "429", "500"];
        Assert.All(words.OfType<string>(), line => Assert.All(jargon, word => Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase)));
        Assert.All(
            Enum.GetValues<TwitchConnectProblem>().Where(static problem => problem != TwitchConnectProblem.None),
            static problem => Assert.NotNull(ChannelWords.ConnectProblemText(problem)));
    }

    private static IChannelPlatform Twitch(ChannelConnection connection, ViewerCount viewers) =>
        new Platform("Twitch", new ChannelStatus(connection, connection == ChannelConnection.Connected ? "cozyfakestreamer" : null, viewers));

    /// <summary>A platform as the pages see it, with a status that doesn't change.</summary>
    private sealed class Platform(string name, ChannelStatus status) : IChannelPlatform
    {
        public string DestinationId => name;

        public string Name => name;

        public string ConnectRoute => "/platforms";

        public int TitleMaxLength => TitleText.TwitchMaxLength;

        public ChannelStatus Status => status;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<TitleResult> ReadTitleAsync(CancellationToken cancellationToken = default) => Task.FromResult(new TitleResult("Raid night"));

        public Task<TitleResult> UpdateTitleAsync(string title, CancellationToken cancellationToken = default) => Task.FromResult(new TitleResult(title));
    }
}
