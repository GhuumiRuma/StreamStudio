using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Chat;

/// <summary>
/// The chat window over a game, apart from drawing it: opening (only when she pops it out), locking and unlocking
/// (Ctrl+Alt+C), remembering it for next time, and holding one lease on the shared chat feed while it's open.
/// The window itself is a fake; chat comes from a fake Twitch source.
/// </summary>
public sealed class ChatWindowControllerTests : IDisposable
{
    private readonly ChatFeedTests.FakeStudio _studio = new();
    private readonly ChatFeedTests.FakeChatSource _twitch = new(ChatPlatform.Twitch);
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-10-18T22:00:00Z", CultureInfo.InvariantCulture));
    private readonly FakeHost _host = new();
    private readonly CountingSettings _settings = new();
    private readonly ChatFeed _feed;

    public ChatWindowControllerTests()
    {
        _feed = new ChatFeed(_studio, new IChatSource[] { _twitch }, _time, new ChatFeedOptions());
        _feed.Start();
    }

    public void Dispose() => _feed.Dispose();

    [Fact]
    public void It_starts_closed_and_doesnt_read_chat()
    {
        using var window = NewWindow();

        Assert.False(window.IsOpen);
        Assert.True(window.IsLocked);
        Assert.False(window.Watching);
        Assert.False(_twitch.Wanted);
        Assert.Empty(_host.Applied);
    }

    [Fact]
    public void While_it_is_open_it_holds_one_lease_on_the_shared_chat_and_closing_lets_it_go()
    {
        using var window = NewWindow();

        window.Open();
        Assert.True(window.Watching);
        Assert.Equal(1, _feed.Watchers);
        Assert.True(_twitch.Wanted);

        window.Close();
        Assert.False(window.Watching);
        Assert.Equal(0, _feed.Watchers);

        // Like the chat panel: chat stays connected for a minute in case she opens it again, then stops.
        Assert.True(_twitch.Wanted);
        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.False(_twitch.Wanted);
    }

    [Fact]
    public void Chat_keeps_coming_with_the_studio_panel_folded_over_the_same_connection()
    {
        using var window = NewWindow();
        var panel = _feed.Watch();

        window.Open();
        panel.Dispose();
        _time.Advance(TimeSpan.FromMinutes(10));
        _twitch.Say("m1", "viewer", "hello from the raid");

        Assert.True(_twitch.Wanted);
        Assert.Equal(1, _twitch.WantedChanges);
        Assert.Equal(1, _feed.Watchers);
        Assert.Equal("hello from the raid", Assert.Single(_feed.Recent).PlainText);
    }

    [Fact]
    public void Popping_it_out_opens_it_unlocked_and_doing_it_again_changes_nothing()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.Open();
        window.Open();

        Assert.True(window.IsOpen);
        Assert.False(window.IsLocked);
        Assert.Equal([(true, false)], _host.Applied);
        Assert.Equal(1, changes);
        Assert.Equal(1, _feed.Watchers);
    }

    [Fact]
    public void The_shortcut_locks_and_unlocks_it_only_while_it_is_open()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        // Closed, the shortcut does nothing: the window only shows when she pops it out.
        window.ToggleLock();
        Assert.False(window.IsOpen);
        Assert.True(window.IsLocked);
        Assert.False(window.Watching);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _settings.Updates);
        Assert.Equal(0, changes);

        window.Open();
        window.ToggleLock();
        Assert.True(window.IsLocked);
        window.ToggleLock();
        Assert.False(window.IsLocked);
        window.Close();
        window.ToggleLock();

        Assert.False(window.IsOpen);
        Assert.Equal([(true, false), (true, true), (true, false), (false, false)], _host.Applied);
        Assert.Equal((false, false), Saved());
        Assert.Equal(0, _feed.Watchers);
        Assert.Equal(4, changes);
    }

    [Fact]
    public void Locking_and_unlocking_only_work_while_it_is_open()
    {
        using var window = NewWindow();

        window.SetLocked(false);
        window.SetLocked(true);
        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);

        window.Open();
        window.SetLocked(false);
        window.SetLocked(true);
        window.SetLocked(true);

        Assert.Equal([(true, false), (true, true)], _host.Applied);
    }

    [Fact]
    public void It_remembers_whether_it_is_open_and_locked_saving_only_real_changes()
    {
        using var window = NewWindow();

        window.Open();
        Assert.Equal((true, false), Saved());
        window.SetLocked(true);
        Assert.Equal((true, true), Saved());
        window.SetLocked(true);
        window.Open();
        Assert.Equal(2, _settings.Updates);

        window.Close();
        Assert.Equal((false, true), Saved());
        window.Close();
        Assert.Equal(3, _settings.Updates);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_it_was_open_as_stream_studio_closed_it_opens_again_as_she_left_it(bool locked)
    {
        _settings.Current.ChatWindow.Open = true;
        _settings.Current.ChatWindow.Locked = locked;
        using var window = NewWindow();

        window.RestoreAtStart();
        window.RestoreAtStart();

        Assert.True(window.IsOpen);
        Assert.Equal(locked, window.IsLocked);
        Assert.Equal([(true, locked)], _host.Applied);
        Assert.Equal(1, _feed.Watchers);
        Assert.Equal(0, _settings.Updates);
    }

    [Fact]
    public void When_she_closed_it_it_stays_closed_at_start()
    {
        _settings.Current.ChatWindow.Open = false;
        using var window = NewWindow();

        window.RestoreAtStart();

        Assert.False(window.IsOpen);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _feed.Watchers);
        Assert.False(_twitch.Wanted);
    }

    [Fact]
    public void Quitting_closes_it_but_remembers_it_was_open_and_nothing_reopens_it_afterwards()
    {
        using var window = NewWindow();
        window.Open();
        window.SetLocked(true);
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.CloseForQuit();

        Assert.False(window.IsOpen);
        Assert.Equal((false, true), _host.Applied[^1]);
        Assert.Equal(0, _feed.Watchers);
        Assert.Equal((true, true), Saved());
        Assert.Equal(2, _settings.Updates);
        Assert.Equal(1, changes);

        window.ToggleLock();
        window.Open();
        _host.PressLock();
        _host.PressClose();
        _host.WindowsClosedIt();
        window.CloseForQuit();

        Assert.False(window.IsOpen);
        Assert.Equal(3, _host.Applied.Count);
        Assert.Equal(2, _settings.Updates);
        Assert.Equal(1, changes);
        Assert.Equal(0, _feed.Watchers);
    }

    [Fact]
    public void Quitting_while_it_is_closed_changes_nothing()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.CloseForQuit();

        Assert.Empty(_host.Applied);
        Assert.Equal(0, changes);
        Assert.Equal((false, true), Saved());
        Assert.Equal(0, _settings.Updates);
    }

    [Fact]
    public void Its_own_lock_and_close_buttons_work_and_closing_is_remembered()
    {
        using var window = NewWindow();
        window.Open();

        _host.PressLock();
        Assert.True(window.IsLocked);
        _host.PressClose();

        Assert.False(window.IsOpen);
        Assert.Equal((false, true), Saved());
        Assert.Equal(0, _feed.Watchers);
        Assert.Equal([(true, false), (true, true), (false, true)], _host.Applied);
    }

    [Fact]
    public void When_windows_closes_it_it_comes_back_next_time_and_can_be_popped_out_again()
    {
        using var window = NewWindow();
        window.Open();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        _host.WindowsClosedIt();
        _host.WindowsClosedIt();

        Assert.False(window.IsOpen);
        Assert.Equal(0, _feed.Watchers);
        Assert.Equal((true, false), Saved());
        Assert.Equal(1, _settings.Updates);
        Assert.Equal(1, changes);
        Assert.Equal((false, false), _host.Applied[^1]);

        window.Open();
        Assert.True(window.IsOpen);
        Assert.Equal(1, _feed.Watchers);
        Assert.Equal(1, _settings.Updates);
    }

    [Fact]
    public void Changed_is_raised_once_for_each_real_change()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => changes++;

        window.Open();
        window.Open();
        window.SetLocked(false);
        window.SetLocked(true);
        window.ToggleLock();
        window.Close();
        window.Close();
        window.SetLocked(true);

        Assert.Equal(4, changes);
    }

    [Fact]
    public void It_starts_with_the_lock_she_left_it_with()
    {
        _settings.Current.ChatWindow.Locked = false;

        using var window = NewWindow();

        Assert.False(window.IsLocked);
        Assert.False(window.IsOpen);
    }

    [Fact]
    public void While_stream_studio_shuts_down_it_doesnt_open()
    {
        using var window = NewWindow();
        _feed.Dispose();

        window.Open();
        window.ToggleLock();

        Assert.False(window.IsOpen);
        Assert.False(window.Watching);
        Assert.Empty(_host.Applied);
        Assert.Equal(0, _settings.Updates);
    }

    [Fact]
    public void A_save_that_fails_doesnt_stop_the_window()
    {
        _settings.Fail = true;
        using var window = NewWindow();

        window.Open();
        window.SetLocked(true);

        Assert.True(window.IsOpen);
        Assert.True(window.IsLocked);
        Assert.Equal([(true, false), (true, true)], _host.Applied);
    }

    [Fact]
    public void After_dispose_the_lease_is_released_and_the_window_is_let_go()
    {
        var window = NewWindow();
        window.Open();

        window.Dispose();
        window.Dispose();
        window.ToggleLock();
        _host.PressClose();

        Assert.False(window.Watching);
        Assert.Equal(0, _feed.Watchers);
        Assert.False(_host.HasListeners);
        Assert.Single(_host.Applied);
    }

    [Fact]
    public void Shortcut_presses_from_many_threads_end_with_the_window_and_settings_agreeing()
    {
        using var window = NewWindow();
        window.Open();

        Parallel.For(0, 200, i =>
        {
            if (i % 3 == 0) window.SetLocked(i % 2 == 0);
            else window.ToggleLock();
        });

        Assert.True(window.IsOpen);
        Assert.Equal((true, window.IsLocked), _host.Applied[^1]);
        Assert.Equal((true, window.IsLocked), Saved());
        Assert.Equal(1, _feed.Watchers);
    }

    [Fact]
    public void It_needs_everything_it_uses()
    {
        var logger = NullLogger<ChatWindowController>.Instance;

        Assert.Throws<ArgumentNullException>(() => new ChatWindowController(null!, _settings, _host, logger));
        Assert.Throws<ArgumentNullException>(() => new ChatWindowController(_feed, null!, _host, logger));
        Assert.Throws<ArgumentNullException>(() => new ChatWindowController(_feed, _settings, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new ChatWindowController(_feed, _settings, _host, null!));
    }

    [Fact]
    public void It_says_which_screen_it_is_on_only_while_open_and_passes_on_moves()
    {
        using var window = NewWindow();
        var changes = 0;
        window.Changed += (_, _) => Interlocked.Increment(ref changes);
        var main = new ChatWindowScreen(false, [@"\\?\DISPLAY#AAA0001#5&1&0&UID1#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"\\.\DISPLAY1"]);

        // Closed: a stray report from the window isn't passed on.
        _host.MovedTo(main);
        Assert.Null(window.Screen);
        Assert.Equal(0, changes);

        window.Open();
        Assert.Equal(1, changes);
        Assert.Equal(main, window.Screen);

        // Dragged onto the second screen.
        _host.MovedTo(new ChatWindowScreen(false, [@"\\.\DISPLAY2"]));
        Assert.Equal(2, changes);
        Assert.Equal(@"\\.\DISPLAY2", Assert.Single(window.Screen!.ScreenIds));

        window.Close();
        Assert.Equal(3, changes);
        Assert.Null(window.Screen);
        _host.MovedTo(main);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Screens_match_by_their_names_whatever_the_case()
    {
        var screen = new ChatWindowScreen(false, [@"\\?\DISPLAY#AAA0001#1", @"\\.\DISPLAY1"]);
        var same = new ChatWindowScreen(false, [@"\\?\display#aaa0001#1", @"\\.\display1"]);

        Assert.Equal(screen, same);
        Assert.Equal(screen.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(screen, screen with { KeptOut = true });
        Assert.NotEqual(screen, new ChatWindowScreen(false, [@"\\.\DISPLAY1"]));
        Assert.NotEqual(screen, new ChatWindowScreen(false, [@"\\.\DISPLAY1", @"\\?\DISPLAY#AAA0001#1"]));
        Assert.False(screen.Equals(null));
    }

    private ChatWindowController NewWindow() => new(_feed, _settings, _host, NullLogger<ChatWindowController>.Instance);

    private (bool Open, bool Locked) Saved() => (_settings.Current.ChatWindow.Open, _settings.Current.ChatWindow.Locked);

    private sealed class FakeHost : IChatWindowHost
    {
        public List<(bool Open, bool Locked)> Applied { get; } = [];

        public bool HasListeners => CloseRequested is not null || LockRequested is not null || ClosedUnexpectedly is not null || ScreenChanged is not null;

        public ChatWindowScreen? Screen { get; private set; }

        public event EventHandler? CloseRequested;

        public event EventHandler? LockRequested;

        public event EventHandler? ClosedUnexpectedly;

        public event EventHandler? ScreenChanged;

        public void Apply(bool open, bool locked) => Applied.Add((open, locked));

        public void PressClose() => CloseRequested?.Invoke(this, EventArgs.Empty);

        public void PressLock() => LockRequested?.Invoke(this, EventArgs.Empty);

        public void WindowsClosedIt() => ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);

        public void MovedTo(ChatWindowScreen? screen)
        {
            Screen = screen;
            ScreenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Like the real settings: each change makes a new copy. Counts the saves.</summary>
    private sealed class CountingSettings : ISettingsService
    {
        public AppSettings Current { get; private set; } = new();

        public string? LoadWarning => null;

        public int Updates { get; private set; }

        public bool Fail { get; set; }

        public event EventHandler? Changed;

        public AppSettings Update(Action<AppSettings> mutate)
        {
            if (Fail) throw new IOException("The disk is full.");
            var next = StudioJson.DeepClone(Current);
            mutate(next);
            Current = next;
            Updates++;
            Changed?.Invoke(this, EventArgs.Empty);
            return next;
        }
    }
}
