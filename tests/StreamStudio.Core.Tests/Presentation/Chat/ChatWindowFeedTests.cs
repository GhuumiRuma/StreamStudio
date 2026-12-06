using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Tests.Chat;

namespace StreamStudio.Core.Tests.Presentation.Chat;

/// <summary>
/// What the chat window over a game shows, kept up to date from the shared chat feed (fake Twitch and YouTube sources
/// behind the real feed, so the panel's filters and removals apply). Redraws are batched so the window stays light.
/// </summary>
public sealed class ChatWindowFeedTests : IDisposable
{
    private static readonly TimeSpan Interval = ChatRedraw.DefaultInterval;
    private readonly ChatFeedTests.FakeStudio _studio = new();
    private readonly ChatFeedTests.FakeChatSource _twitch = new(ChatPlatform.Twitch);
    private readonly ChatFeedTests.FakeChatSource _youtube = new(ChatPlatform.YouTube);
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-10-18T22:00:00Z", CultureInfo.InvariantCulture));
    private readonly ChatFeed _feed;

    public ChatWindowFeedTests()
    {
        _feed = new ChatFeed(_studio, new IChatSource[] { _twitch, _youtube }, _time, new ChatFeedOptions());
        _feed.Start();
    }

    public void Dispose() => _feed.Dispose();

    [Fact]
    public void It_starts_with_the_chat_already_there_without_a_redraw()
    {
        _twitch.Say("1", "viewer", "first");
        _twitch.Say("2", "viewer", "second");

        using var window = NewWindowFeed();

        Assert.Equal(["1", "2"], window.Messages.Shown.Select(m => m.Id));
        Assert.Equal(0, window.Redraws);
    }

    [Fact]
    public void A_burst_of_chat_is_drawn_once()
    {
        using var window = NewWindowFeed();
        var changed = 0;
        window.Changed += (_, _) => changed++;

        for (var i = 0; i < 30; i++) _twitch.Say($"m{i}", "viewer", $"message {i}");
        _time.Advance(Interval - TimeSpan.FromMilliseconds(1));

        Assert.Equal(0, changed);
        Assert.Empty(window.Messages.Shown);

        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(1, changed);
        Assert.Equal(1, window.Redraws);
        Assert.Equal(30, window.Messages.Shown.Count);
    }

    [Fact]
    public void Five_messages_a_second_for_a_minute_redraws_well_under_four_times_a_second()
    {
        using var window = NewWindowFeed();

        for (var i = 0; i < 300; i++)
        {
            _twitch.Say($"m{i}", "viewer", $"message {i}");
            _time.Advance(TimeSpan.FromMilliseconds(200));
        }

        _time.Advance(Interval);

        // Two messages share each redraw: 150 in the minute, 2.5 a second.
        Assert.Equal(150, window.Redraws);
        Assert.Equal(100, window.Messages.Shown.Count);
        Assert.Equal("m200", window.Messages.Shown[0].Id);
        Assert.Equal("m299", window.Messages.Shown[^1].Id);
    }

    [Fact]
    public void Quiet_chat_isnt_redrawn_and_nothing_fades()
    {
        using var window = NewWindowFeed();
        _twitch.Say("1", "viewer", "still here");
        _time.Advance(Interval);
        Assert.Equal(1, window.Redraws);

        _time.Advance(TimeSpan.FromHours(3));

        Assert.Equal(1, window.Redraws);
        Assert.Equal("1", Assert.Single(window.Messages.Shown).Id);
    }

    [Fact]
    public void It_shows_the_same_chat_as_the_panel_after_the_filters()
    {
        _studio.Current.Chat.BlockedUsers.Add("blocked_person");
        using var window = NewWindowFeed();

        _twitch.Say("1", "nightbot", "Follow the stream!");
        _twitch.Say("2", "blocked_person", "hello");
        _twitch.Say("3", "viewer", "!discord");
        _twitch.Say("4", "viewer", "gg");
        _time.Advance(Interval);

        Assert.Equal(["4"], window.Messages.Shown.Select(m => m.Id));
        Assert.Equal(_feed.Recent, window.Messages.Shown);
    }

    [Fact]
    public void Chat_from_every_platform_shows_and_platform_removals_apply()
    {
        using var window = NewWindowFeed();

        _youtube.Say("1", "viewer", "hello from youtube");
        _time.Advance(Interval);
        Assert.Equal(1, window.Redraws);
        Assert.Equal(["1"], window.Messages.Shown.Select(m => m.Id));

        _youtube.Remove(new ChatDeletion(null, null, true, ChatPlatform.YouTube));
        Assert.Empty(window.Messages.Shown);
        _time.Advance(Interval);
        _youtube.Say("2", "viewer", "more from youtube");
        _twitch.Say("3", "viewer", "hello from twitch");
        _time.Advance(Interval);

        Assert.Equal(["2", "3"], window.Messages.Shown.Select(m => m.Id));
        Assert.Equal(3, window.Redraws);
    }

    [Fact]
    public void A_removal_goes_at_once_and_is_drawn_soon_after()
    {
        using var window = NewWindowFeed();
        _twitch.Say("1", "viewer", "keep");
        _twitch.Say("2", "rude_viewer", "remove me");
        _time.Advance(Interval);

        _twitch.Remove(new ChatDeletion("2", null, false, ChatPlatform.Twitch));

        Assert.Equal(["1"], window.Messages.Shown.Select(m => m.Id));
        Assert.Equal(1, window.Redraws);

        _time.Advance(Interval);

        Assert.Equal(2, window.Redraws);
        Assert.Equal(["1"], window.Messages.Shown.Select(m => m.Id));
    }

    [Fact]
    public void Scrolling_back_holds_what_she_reads_and_following_again_catches_up()
    {
        using var window = NewWindowFeed();
        _twitch.Say("1", "viewer", "one");
        _twitch.Say("2", "rude_viewer", "two");
        _time.Advance(Interval);

        window.Hold();
        _twitch.Say("3", "viewer", "three");
        _time.Advance(Interval);

        Assert.Equal(["1", "2"], window.Messages.Shown.Select(m => m.Id));
        Assert.Equal(1, window.Messages.Unseen);

        _twitch.Remove(new ChatDeletion(null, "rude_viewer", false, ChatPlatform.Twitch));
        Assert.Equal(["1"], window.Messages.Shown.Select(m => m.Id));

        Assert.True(window.Follow());
        Assert.Equal(["1", "3"], window.Messages.Shown.Select(m => m.Id));
        Assert.False(window.Follow());
    }

    [Fact]
    public void One_line_says_when_chat_isnt_set_up_or_connected()
    {
        using var window = NewWindowFeed();
        Assert.Equal(ChatWindowPresenter.GettingReady, window.Status);

        _twitch.SetStatus(ChatConnectionState.NotSetUp, null);
        _time.Advance(Interval);
        Assert.Equal(ChatWindowPresenter.NotSetUp, window.Status);
        Assert.Equal(1, window.Redraws);

        _twitch.SetStatus(ChatConnectionState.Connected, "example_channel");
        _time.Advance(Interval);
        Assert.Equal(ChatWindowPresenter.NoMessages, window.Status);

        _twitch.Say("1", "viewer", "hi");
        _time.Advance(Interval);
        Assert.Null(window.Status);

        _twitch.SetStatus(ChatConnectionState.Reconnecting, "example_channel");
        _time.Advance(Interval);
        Assert.Equal(ChatWindowPresenter.Reconnecting, window.Status);
        Assert.Equal(4, window.Redraws);
    }

    [Fact]
    public void An_emote_picture_arriving_redraws_once_together_with_any_chat_meanwhile()
    {
        using var window = NewWindowFeed();

        window.RequestRedraw();
        window.RequestRedraw();
        _twitch.Say("1", "viewer", "hi");
        _time.Advance(Interval);

        Assert.Equal(1, window.Redraws);
        Assert.Equal(["1"], window.Messages.Shown.Select(m => m.Id));
    }

    [Fact]
    public void It_only_listens_and_lets_go_when_the_window_closes()
    {
        var feed = new ListenOnlyFeed();

        var window = new ChatWindowFeed(feed, _time);
        Assert.True(feed.HasListeners);

        window.Dispose();
        window.Dispose();
        Assert.False(feed.HasListeners);
    }

    [Fact]
    public void Nothing_is_drawn_after_the_window_closes()
    {
        var window = NewWindowFeed();
        _twitch.Say("1", "viewer", "before");

        window.Dispose();
        _time.Advance(Interval);
        _twitch.Say("2", "viewer", "after");
        _twitch.Remove(new ChatDeletion(null, null, true, ChatPlatform.Twitch));
        _time.Advance(Interval);

        Assert.Equal(0, window.Redraws);
        Assert.Empty(window.Messages.Shown);
    }

    [Fact]
    public void Chat_arriving_while_she_scrolls_ends_up_consistent()
    {
        using var window = NewWindowFeed();

        Parallel.For(0, 400, i =>
        {
            if (i % 4 == 0) window.Hold();
            else if (i % 4 == 1) window.Follow();
            else _twitch.Say($"m{i}", "viewer", $"message {i}");
        });

        window.Follow();
        _time.Advance(Interval);

        Assert.Equal(_feed.Recent.Select(m => m.Id), window.Messages.Shown.Select(m => m.Id));
        Assert.Equal(100, window.Messages.Shown.Count);
    }

    [Fact]
    public void A_removal_while_the_window_reads_the_chat_isnt_undone()
    {
        var feed = new RacingFeed(Message("1", "viewer"), Message("2", "rude_viewer"));
        using var window = new ChatWindowFeed(feed, _time);
        Assert.Equal(["1", "2"], window.Messages.Shown.Select(m => m.Id));
        using var removed = new ManualResetEventSlim();
        Thread? moderator = null;
        feed.AfterNextRead(() =>
        {
            // A moderator removes "2" on chat's own thread just after the window read the chat, before it took it in.
            var thread = new Thread(() => feed.Remove(new ChatDeletion("2", null, false, ChatPlatform.Twitch), removed)) { IsBackground = true };
            moderator = thread;
            thread.Start();
            removed.Wait(TimeSpan.FromSeconds(10));

            // Let the removal finish, or wait until it's held up behind the window taking in what it read.
            SpinWait.SpinUntil(
                () => !thread.IsAlive || thread.ThreadState.HasFlag(System.Threading.ThreadState.WaitSleepJoin),
                TimeSpan.FromSeconds(10));
        });

        window.RequestRedraw();
        _time.Advance(Interval);

        Assert.NotNull(moderator);
        Assert.True(moderator.Join(TimeSpan.FromSeconds(10)));
        Assert.Equal(["1"], window.Messages.Shown.Select(m => m.Id));
        Assert.Equal(["1"], window.Messages.Latest.Select(m => m.Id));
    }

    [Fact]
    public void It_needs_the_feed_and_a_clock()
    {
        Assert.Throws<ArgumentNullException>(() => new ChatWindowFeed(null!, _time));
        Assert.Throws<ArgumentNullException>(() => new ChatWindowFeed(_feed, null!));
    }

    private ChatWindowFeed NewWindowFeed() => new(_feed, _time);

    private static ChatMessage Message(string id, string login) =>
        new(id, login, login, null, [new ChatFragment("hello")], [], false, DateTimeOffset.UnixEpoch, ChatPlatform.Twitch);

    /// <summary>
    /// A feed whose chat can change right after the window reads it. Like the real feed, a removal happens under the
    /// feed's own lock and listeners hear about it after.
    /// </summary>
    private sealed class RacingFeed(params ChatMessage[] messages) : IChatFeed
    {
        private readonly Lock _gate = new();
        private readonly List<ChatMessage> _messages = [.. messages];
        private Action? _afterNextRead;

        public IReadOnlyList<ChatMessage> Recent
        {
            get
            {
                ChatMessage[] copy;
                lock (_gate) copy = [.. _messages];
                Interlocked.Exchange(ref _afterNextRead, null)?.Invoke();
                return copy;
            }
        }

        public IReadOnlyList<ChatSourceStatus> Sources => [new ChatSourceStatus(ChatPlatform.Twitch, ChatConnectionState.Connected, "example_channel", null)];

        public event EventHandler<ChatMessage>? MessageReceived { add { } remove { } }

        public event EventHandler<ChatDeletion>? MessageDeleted;

        public event EventHandler? StateChanged { add { } remove { } }

        public void AfterNextRead(Action action) => Volatile.Write(ref _afterNextRead, action);

        public void Remove(ChatDeletion deletion, ManualResetEventSlim removed)
        {
            lock (_gate) _messages.RemoveAll(deletion.Removes);
            removed.Set();
            MessageDeleted?.Invoke(this, deletion);
        }

        public IDisposable Watch() => throw new InvalidOperationException("The chat window's feed only listens.");
    }

    /// <summary>A feed that fails the test if anything takes a lease: the window's controller holds that, not this.</summary>
    private sealed class ListenOnlyFeed : IChatFeed
    {
        public IReadOnlyList<ChatMessage> Recent => [];

        public IReadOnlyList<ChatSourceStatus> Sources => [];

        public bool HasListeners => MessageReceived is not null || MessageDeleted is not null || StateChanged is not null;

        public event EventHandler<ChatMessage>? MessageReceived;

        public event EventHandler<ChatDeletion>? MessageDeleted;

        public event EventHandler? StateChanged;

        public IDisposable Watch() => throw new InvalidOperationException("The chat window's feed only listens.");
    }
}
