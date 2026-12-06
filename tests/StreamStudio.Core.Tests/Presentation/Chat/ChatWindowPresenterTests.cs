using StreamStudio.Core.Chat;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Presentation.Chat;

/// <summary>The chat window's words, its toolbar choices, and each message drawn as plain text.</summary>
public sealed class ChatWindowPresenterTests
{
    private const string KappaStill = "https://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0";

    [Theory]
    [InlineData(ChatConnectionState.NotSetUp, false, ChatWindowPresenter.NotSetUp)]
    [InlineData(ChatConnectionState.NotSetUp, true, null)]
    [InlineData(ChatConnectionState.Failed, false, ChatWindowPresenter.CantRead)]
    [InlineData(ChatConnectionState.Failed, true, ChatWindowPresenter.CantRead)]
    [InlineData(ChatConnectionState.Reconnecting, false, ChatWindowPresenter.Reconnecting)]
    [InlineData(ChatConnectionState.Reconnecting, true, ChatWindowPresenter.Reconnecting)]
    [InlineData(ChatConnectionState.Connected, false, ChatWindowPresenter.NoMessages)]
    [InlineData(ChatConnectionState.Connected, true, null)]
    [InlineData(ChatConnectionState.Connecting, false, ChatWindowPresenter.GettingReady)]
    [InlineData(ChatConnectionState.Connecting, true, null)]
    [InlineData(ChatConnectionState.Off, false, ChatWindowPresenter.GettingReady)]
    public void One_short_line_says_how_chat_is_doing_instead_of_an_empty_box(ChatConnectionState state, bool hasMessages, string? expected)
    {
        var sources = new[] { new ChatSourceStatus(ChatPlatform.Twitch, state, "example_channel", null) };

        Assert.Equal(expected, ChatWindowPresenter.Status(sources, hasMessages));
    }

    [Fact]
    public void Any_connected_platform_can_supply_chat()
    {
        Assert.Equal(ChatWindowPresenter.NotSetUp, ChatWindowPresenter.Status([], hasMessages: false));
        Assert.Null(
            ChatWindowPresenter.Status([new ChatSourceStatus(ChatPlatform.YouTube, ChatConnectionState.Connected, "example_channel", null)], hasMessages: true));
        Assert.Equal(
            ChatWindowPresenter.NoMessages,
            ChatWindowPresenter.Status([new ChatSourceStatus(ChatPlatform.YouTube, ChatConnectionState.Connected, "example_channel", null)], hasMessages: false));
        Assert.Equal("Chat isn't set up yet. Add a Twitch channel on the Chat page, or connect YouTube or Kick.", ChatWindowPresenter.NotSetUp);
    }

    [Fact]
    public void A_problem_is_said_in_one_plain_line()
    {
        Assert.Equal(
            "Can't read chat right now. That channel doesn't exist or is suspended.",
            ChatWindowPresenter.Status([Failed("That channel doesn't exist or is suspended.")], hasMessages: false));
        Assert.Equal(
            "Can't read chat right now. First line second line",
            ChatWindowPresenter.Status([Failed("  First line\nsecond line \r\n")], hasMessages: true));
        Assert.Equal(ChatWindowPresenter.CantRead, ChatWindowPresenter.Status([Failed("   ")], hasMessages: false));
    }

    [Theory]
    [InlineData("#000000")]
    [InlineData("#0000FF")]
    [InlineData("#8A2BE2")]
    [InlineData("#FF0000")]
    [InlineData("#008000")]
    [InlineData("#1E90FF")]
    [InlineData("#2E8B57")]
    [InlineData("#9ACD32")]
    [InlineData("#ff69b4")]
    [InlineData("#FFFFFF")]
    public void Every_name_colour_is_light_enough_to_read_over_a_game(string twitchColor)
    {
        var color = ChatWindowPresenter.ReadableNameColor(twitchColor);

        Assert.Matches("^#[0-9A-F]{6}$", color);
        Assert.True(Luminance(color) >= 0.3, $"{twitchColor} became {color}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    [InlineData("#FF0000; background: url(https://example.com/x)")]
    [InlineData("expression(alert(1))")]
    public void A_missing_or_strange_colour_gets_the_apps_soft_purple(string? twitchColor)
    {
        Assert.Equal("#BDA8FB", ChatWindowPresenter.ReadableNameColor(twitchColor));
    }

    [Theory]
    [InlineData(16d, 1, 18d)]
    [InlineData(16d, -1, 14d)]
    [InlineData(16d, 5, 18d)]
    [InlineData(16d, 0, 16d)]
    [InlineData(31d, 1, 32d)]
    [InlineData(32d, 1, 32d)]
    [InlineData(13d, -1, 12d)]
    [InlineData(12d, -1, 12d)]
    [InlineData(15.2d, 1, 17d)]
    [InlineData(100d, -1, 32d)]
    [InlineData(double.NaN, 1, 18d)]
    [InlineData(double.PositiveInfinity, -1, 14d)]
    public void The_text_size_buttons_step_by_two_within_the_limits(double current, int direction, double expected)
    {
        Assert.Equal(expected, ChatWindowPresenter.TextSizeStep(current, direction));
    }

    [Theory]
    [InlineData(0.4d, 40)]
    [InlineData(0d, 0)]
    [InlineData(0.333d, 33)]
    [InlineData(0.9d, 90)]
    [InlineData(1d, 90)]
    [InlineData(-0.5d, 0)]
    [InlineData(double.NaN, 40)]
    [InlineData(double.NegativeInfinity, 40)]
    public void The_see_through_slider_shows_a_whole_percent(double background, int expected)
    {
        Assert.Equal(expected, ChatWindowPresenter.BackgroundPercent(background));
    }

    [Fact]
    public void The_toolbar_names_the_shortcut_that_locks_it()
    {
        Assert.Equal("Press Ctrl + Alt + C to lock", ChatWindowPresenter.LockHint("Ctrl+Alt+KeyC", [Shortcut(CtrlAltC, HotkeyStatusKind.Registered)]));
        Assert.Equal("Press Ctrl + Shift + L to lock", ChatWindowPresenter.LockHint("Ctrl+Shift+KeyL", [Shortcut(new HotkeyGesture(true, false, true, false, "KeyL"), HotkeyStatusKind.Registered)]));
    }

    [Fact]
    public void Until_its_shortcut_is_registered_the_toolbar_names_the_shortcut_she_set()
    {
        // The window has just opened: its shortcut is registered a moment later, since it's only registered while it's open.
        Assert.Equal("Press Ctrl + Alt + C to lock", ChatWindowPresenter.LockHint("Ctrl+Alt+KeyC", []));

        // She has just picked other keys: those are being registered.
        Assert.Equal("Press Ctrl + Shift + L to lock", ChatWindowPresenter.LockHint("Ctrl+Shift+KeyL", [Shortcut(CtrlAltC, HotkeyStatusKind.UsedByAnotherApp)]));
    }

    [Theory]
    [InlineData(HotkeyStatusKind.UsedByAnotherApp)]
    [InlineData(HotkeyStatusKind.DuplicateInApp)]
    [InlineData(HotkeyStatusKind.Invalid)]
    [InlineData(HotkeyStatusKind.NotSet)]
    public void When_the_shortcut_doesnt_work_the_toolbar_says_how_else_to_unlock_it(HotkeyStatusKind status)
    {
        var hint = ChatWindowPresenter.LockHint("Ctrl+Alt+KeyC", [Shortcut(CtrlAltC, status)]);

        Assert.Equal(ChatWindowPresenter.LockHintWithoutShortcut, hint);
        Assert.Equal("Lock it so clicks go through. Unlock it from the tray or the chat in Studio.", hint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ctrl+Alt")]
    public void Without_a_chat_window_shortcut_the_toolbar_says_how_else_to_unlock_it(string? shortcut)
    {
        var muteMic = new HotkeyBindingStatus(
            new HotkeyBinding("app:mute-mic", "Mute mic", new HotkeyGesture(true, false, false, false, "KeyM"), new HotkeyIntent(HotkeyIntentKind.ToggleMicMute)),
            new HotkeyCheckResult(HotkeyStatusKind.Registered, null));

        Assert.Equal(ChatWindowPresenter.LockHintWithoutShortcut, ChatWindowPresenter.LockHint(shortcut, [muteMic]));
        Assert.Equal(ChatWindowPresenter.LockHintWithoutShortcut, ChatWindowPresenter.LockHint(shortcut, []));
    }

    [Fact]
    public void When_another_app_has_its_keys_the_balloon_says_so_and_how_else_to_unlock_it()
    {
        var text = ChatWindowPresenter.ShortcutProblem(Shortcut(CtrlAltC, HotkeyStatusKind.UsedByAnotherApp, "Another app already uses that shortcut."));

        Assert.Equal(
            "Ctrl + Alt + C: Another app already uses that shortcut. To unlock the window, right-click the Stream Studio icon next to the clock and choose Unlock chat window, or use the chat in Studio. You can pick other keys on the Shortcuts page.",
            text);
        Assert.Contains(ChatWindowPresenter.UnlockLabel, text, StringComparison.Ordinal);
        Assert.True(text.Length <= 255, $"A balloon shows at most 255 characters; this is {text.Length}.");
        Assert.True(ChatWindowPresenter.ShortcutProblemTitle.Length <= 63);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_problem_without_words_still_says_how_else_to_unlock_it(string? message)
    {
        var text = ChatWindowPresenter.ShortcutProblem(Shortcut(CtrlAltC, HotkeyStatusKind.Invalid, message));

        Assert.Equal("Ctrl + Alt + C: It can't be used. " + ChatWindowPresenter.ShortcutProblemWayOut, text);
    }

    [Fact]
    public void A_long_problem_is_cut_short_but_the_way_out_never_is()
    {
        var text = ChatWindowPresenter.ShortcutProblem(Shortcut(CtrlAltC, HotkeyStatusKind.DuplicateInApp, "Already used by Switch to " + new string('x', 300) + "."));

        Assert.Equal(255, text.Length);
        Assert.StartsWith("Ctrl + Alt + C: Already used by Switch to xxx", text, StringComparison.Ordinal);
        Assert.EndsWith("… " + ChatWindowPresenter.ShortcutProblemWayOut, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CloseWindowAction.Quit, true)]
    [InlineData(CloseWindowAction.Ask, true)]
    [InlineData(CloseWindowAction.Tray, false)]
    public void The_quit_tip_shows_only_while_closing_stream_studio_would_close_the_window(CloseWindowAction action, bool shows)
    {
        var settings = new AppSettings { CloseWindow = action };

        Assert.Equal(shows, ChatWindowPresenter.ShowsQuitTip(settings, open: true));
        Assert.False(ChatWindowPresenter.ShowsQuitTip(settings, open: false));
    }

    [Fact]
    public void Once_dismissed_the_quit_tip_stays_away()
    {
        var settings = new AppSettings { CloseWindow = CloseWindowAction.Quit };
        settings.ChatPanel.DismissedNotes.Add(ChatWindowPresenter.QuitTipId);

        Assert.False(ChatWindowPresenter.ShowsQuitTip(settings, open: true));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void The_note_about_viewers_shows_only_while_the_open_window_is_on_a_screen_a_scene_shows(bool open, bool viewersCanSee, bool shows)
    {
        Assert.Equal(shows, ChatWindowPresenter.ShowsOnStreamNote(new AppSettings(), open, viewersCanSee));
    }

    [Fact]
    public void Once_dismissed_the_note_about_viewers_stays_away_without_hiding_the_quit_tip()
    {
        var settings = new AppSettings { CloseWindow = CloseWindowAction.Quit };
        settings.ChatPanel.DismissedNotes.Add(ChatWindowPresenter.OnStreamNoteId);

        Assert.False(ChatWindowPresenter.ShowsOnStreamNote(settings, open: true, viewersCanSee: true));
        Assert.True(ChatWindowPresenter.ShowsQuitTip(settings, open: true));
        Assert.NotEqual(ChatWindowPresenter.QuitTipId, ChatWindowPresenter.OnStreamNoteId);
    }

    [Fact]
    public void A_message_looks_like_it_does_in_the_chat_panel()
    {
        var message = new ChatMessage(
            "abc-123",
            "cool_viewer",
            "CoolViewer",
            "#FF4500",
            [new ChatFragment("hello "), new ChatFragment("Kappa", "25"), new ChatFragment(" there")],
            ["broadcaster", "subscriber", "glitchcon2020"],
            false,
            DateTimeOffset.UnixEpoch,
            ChatPlatform.Twitch);

        var line = ChatWindowPresenter.Line(message);

        Assert.Equal("0:abc-123", line.Key);
        Assert.Equal("CoolViewer", line.Name);
        Assert.Equal(ChatWindowPresenter.ReadableNameColor("#FF4500"), line.NameColor);
        Assert.Equal(["STREAMER", "SUB"], line.Badges.Select(b => b.Label));
        Assert.False(line.IsAction);
        Assert.Equal([new ChatWindowPart("hello "), new ChatWindowPart("Kappa", KappaStill), new ChatWindowPart(" there")], line.Parts);
    }

    [Fact]
    public void An_action_message_and_a_missing_display_name_show_like_the_panel()
    {
        var message = Message([new ChatFragment("dances")], name: "   ") with { IsAction = true, UserLogin = "plain_login" };

        var line = ChatWindowPresenter.Line(message);

        Assert.True(line.IsAction);
        Assert.Equal("plain_login", line.Name);
    }

    [Fact]
    public void Animated_emotes_show_their_first_frame_only()
    {
        var line = ChatWindowPresenter.Line(Message([new ChatFragment("catJAM", "emotesv2_0123456789abcdef")]));

        var part = Assert.Single(line.Parts);
        Assert.True(part.IsEmote);
        Assert.Equal("https://static-cdn.jtvnw.net/emoticons/v2/emotesv2_0123456789abcdef/static/dark/2.0", part.EmoteUrl);
        Assert.Equal("catJAM", part.Text);
    }

    [Theory]
    [InlineData("https://evil.example/emoticons/v2/25/static/dark/2.0")]
    [InlineData("http://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0?track=1")]
    [InlineData("file:///C:/Windows/emote.png")]
    public void An_emote_picture_from_anywhere_else_shows_as_its_words(string url)
    {
        var line = ChatWindowPresenter.Line(Message([new ChatFragment("Kappa", "25") { EmoteUrl = url }]));

        var part = Assert.Single(line.Parts);
        Assert.False(part.IsEmote);
        Assert.Equal("Kappa", part.Text);
    }

    [Theory]
    [InlineData("<Run Text=\"hi\" FontSize=\"200\"/>")]
    [InlineData("<Hyperlink NavigateUri=\"https://example.com\">free subs</Hyperlink>")]
    [InlineData("{Binding Path=Secret}")]
    [InlineData("{}{x:Static SystemColors.ControlBrush}")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("[click here](https://example.com)")]
    [InlineData("&lt;b&gt;bold&lt;/b&gt; &amp;")]
    [InlineData("https://example.com/free-subs")]
    public void Text_that_looks_like_markup_or_a_link_shows_exactly_as_typed(string text)
    {
        var line = ChatWindowPresenter.Line(Message([new ChatFragment(text)], name: text));

        var part = Assert.Single(line.Parts);
        Assert.Equal(text, part.Text);
        Assert.Null(part.EmoteUrl);
        Assert.Equal(text, line.Name);
    }

    [Fact]
    public void Line_breaks_and_other_control_characters_become_spaces_so_a_message_stays_one_paragraph()
    {
        var line = ChatWindowPresenter.Line(Message([new ChatFragment("line one\nline two\ttab\u0007bell\u2028line\u2029paragraph\u0085next")], name: "Two\r\nLines"));

        Assert.Equal("line one line two tab bell line paragraph next", Assert.Single(line.Parts).Text);
        Assert.Equal("Two  Lines", line.Name);
    }

    [Fact]
    public void Plain_text_is_kept_as_it_is()
    {
        const string text = "nothing to change here 💜 ✨";

        Assert.Same(text, ChatWindowPresenter.Plain(text));
        Assert.Equal(string.Empty, ChatWindowPresenter.Plain(null));
        Assert.Equal(string.Empty, ChatWindowPresenter.Plain(string.Empty));
        Assert.Equal(" ", ChatWindowPresenter.Plain("\0"));
    }

    [Fact]
    public void Empty_pieces_are_left_out()
    {
        var line = ChatWindowPresenter.Line(Message([new ChatFragment(string.Empty), new ChatFragment("hi"), new ChatFragment(string.Empty)]));

        Assert.Equal("hi", Assert.Single(line.Parts).Text);
    }

    [Fact]
    public void Message_ids_are_only_unique_within_a_platform()
    {
        var twitch = Message([new ChatFragment("hi")]);
        var youtube = twitch with { Platform = ChatPlatform.YouTube };

        Assert.Equal("0:id-1", ChatWindowPresenter.Key(twitch));
        Assert.Equal("2:id-1", ChatWindowPresenter.Key(youtube));
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => ChatWindowPresenter.Status(null!, false));
        Assert.Throws<ArgumentNullException>(() => ChatWindowPresenter.LockHint("Ctrl+Alt+KeyC", null!));
        Assert.Throws<ArgumentNullException>(() => ChatWindowPresenter.ShortcutProblem(null!));
        Assert.Throws<ArgumentNullException>(() => ChatWindowPresenter.ShowsQuitTip(null!, true));
        Assert.Throws<ArgumentNullException>(() => ChatWindowPresenter.ShowsOnStreamNote(null!, true, true));
        Assert.Throws<ArgumentNullException>(() => ChatWindowPresenter.Line(null!));
        Assert.Throws<ArgumentNullException>(() => ChatWindowPresenter.Key(null!));
    }

    private static readonly HotkeyGesture CtrlAltC = new(true, true, false, false, "KeyC");

    private static ChatSourceStatus Failed(string problem) => new(ChatPlatform.Twitch, ChatConnectionState.Failed, "example_channel", problem);

    private static HotkeyBindingStatus Shortcut(HotkeyGesture gesture, HotkeyStatusKind status) =>
        Shortcut(gesture, status, status == HotkeyStatusKind.Registered ? null : "That shortcut can't be used.");

    private static HotkeyBindingStatus Shortcut(HotkeyGesture gesture, HotkeyStatusKind status, string? message) =>
        new(
            new HotkeyBinding(HotkeyBindingMapper.ChatWindowId, HotkeyBindingMapper.ChatWindowName, gesture, new HotkeyIntent(HotkeyIntentKind.ToggleChatWindow)),
            new HotkeyCheckResult(status, message));

    private static ChatMessage Message(IReadOnlyList<ChatFragment> fragments, string name = "Viewer") =>
        new("id-1", "viewer", name, null, fragments, [], false, DateTimeOffset.UnixEpoch, ChatPlatform.Twitch);

    /// <summary>WCAG relative luminance, 0 (black) to 1 (white).</summary>
    private static double Luminance(string color)
    {
        return 0.2126 * Linear(color.Substring(1, 2)) + 0.7152 * Linear(color.Substring(3, 2)) + 0.0722 * Linear(color.Substring(5, 2));

        static double Linear(string hex)
        {
            var c = Convert.ToInt32(hex, 16) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }
}
