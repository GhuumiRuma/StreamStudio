using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Chat;

public sealed class ChatFeedTests
{
    [Fact]
    public void Filters_apply_and_each_platform_keeps_its_own_capped_history()
    {
        var studio = new FakeStudio();
        studio.Current.Chat.BlockedUsers.Add("blocked");
        var twitch = new FakeChatSource(ChatPlatform.Twitch);
        var tiktok = new FakeChatSource(ChatPlatform.TikTok);
        using var feed = NewFeed(studio, out _, twitch, tiktok);

        twitch.Say("b1", "nightbot", "hello");
        twitch.Say("b2", "blocked", "hello");
        twitch.Say("b3", "user", "!cmd");
        tiktok.Say("t1", "user", "first from another platform");
        for (var i = 0; i < 105; i++) twitch.Say($"m{i}", "user", $"message {i}");

        var recent = feed.Recent;
        Assert.Equal(101, recent.Count);
        Assert.Equal(100, recent.Count(m => m.Platform == ChatPlatform.Twitch));
        Assert.Equal("t1", recent[0].Id);
        Assert.Equal("m5", recent[1].Id);
        Assert.Equal("m104", recent[^1].Id);
        Assert.DoesNotContain(recent, m => m.UserLogin is "nightbot" or "blocked" || m.PlainText.StartsWith('!'));
    }

    [Fact]
    public void YouTube_chatters_are_filtered_by_their_name_since_their_login_is_a_channel_id()
    {
        var studio = new FakeStudio();
        studio.Current.Chat.BlockedUsers.Add("blocked");
        var youtube = new FakeChatSource(ChatPlatform.YouTube);
        var twitch = new FakeChatSource(ChatPlatform.Twitch);
        using var feed = NewFeed(studio, out _, youtube, twitch);

        youtube.Say("y1", "UC-bot", "hello", "@Nightbot");
        youtube.Say("y2", "UC-blocked", "hello", "Blocked");
        youtube.Say("y3", "UC-viewer", "hello", "@Viewer");
        twitch.Say("t1", "someone", "hello", "Blocked");

        Assert.Equal(["y3", "t1"], feed.Recent.Select(m => m.Id));
    }

    [Fact]
    public void Messages_from_every_platform_are_merged_in_the_order_they_arrive()
    {
        var studio = new FakeStudio();
        var twitch = new FakeChatSource(ChatPlatform.Twitch);
        var youtube = new FakeChatSource(ChatPlatform.YouTube);
        using var feed = NewFeed(studio, out _, twitch, youtube);
        var raised = new List<ChatMessage>();
        feed.MessageReceived += (_, m) => raised.Add(m);

        twitch.Say("1", "a", "one");
        youtube.Say("1", "b", "two");
        twitch.Say("2", "c", "three");

        Assert.Equal([ChatPlatform.Twitch, ChatPlatform.YouTube, ChatPlatform.Twitch], feed.Recent.Select(m => m.Platform));
        Assert.Equal(feed.Recent, raised);
        Assert.Equal(["Twitch", "YouTube", "Twitch"], raised.Select(m => m.PlatformName));
    }

    [Fact]
    public void Filtered_messages_are_not_raised()
    {
        var studio = new FakeStudio();
        studio.Current.Chat.HideCommands = true;
        var twitch = new FakeChatSource(ChatPlatform.Twitch);
        using var feed = NewFeed(studio, out _, twitch);
        var raised = 0;
        feed.MessageReceived += (_, _) => raised++;
        twitch.Say("1", "user", "!so someone");
        Assert.Equal(0, raised);
        Assert.Empty(feed.Recent);
    }

    [Fact]
    public void Removals_only_touch_their_own_platform()
    {
        var studio = new FakeStudio();
        var twitch = new FakeChatSource(ChatPlatform.Twitch);
        var kick = new FakeChatSource(ChatPlatform.Kick);
        using var feed = NewFeed(studio, out _, twitch, kick);
        var removals = new List<ChatDeletion>();
        feed.MessageDeleted += (_, d) => removals.Add(d);

        twitch.Say("same-id", "viewer", "twitch one");
        kick.Say("same-id", "viewer", "kick one");
        twitch.Say("t2", "viewer", "twitch two");
        twitch.Say("t3", "other", "twitch three");
        kick.Say("k2", "other", "kick two");

        twitch.Remove(new ChatDeletion("same-id", null, false, ChatPlatform.Twitch));
        Assert.Equal(["kick one", "twitch two", "twitch three", "kick two"], feed.Recent.Select(m => m.PlainText));

        // A timeout or ban removes that person's messages on that platform only.
        twitch.Remove(new ChatDeletion(null, "VIEWER", false, ChatPlatform.Twitch));
        Assert.Equal(["kick one", "twitch three", "kick two"], feed.Recent.Select(m => m.PlainText));

        // Clearing Twitch chat leaves the others.
        twitch.Remove(new ChatDeletion(null, null, true, ChatPlatform.Twitch));
        Assert.Equal(["kick one", "kick two"], feed.Recent.Select(m => m.PlainText));
        Assert.Equal(3, removals.Count);
    }

    [Fact]
    public void Nothing_is_read_while_nothing_shows_chat()
    {
        var studio = new FakeStudio();
        var twitch = new FakeChatSource(ChatPlatform.Twitch);
        using var feed = NewFeed(studio, out _, twitch);
        feed.Start();
        Assert.False(twitch.Wanted);
        Assert.False(feed.Wanted);

        // On but not shown on stream: still nothing to read.
        studio.Change(c => { c.Enabled = true; c.Visible = false; });
        Assert.False(twitch.Wanted);

        studio.Change(c => c.Visible = true);
        Assert.True(twitch.Wanted);

        studio.Change(c => c.Enabled = false);
        Assert.False(twitch.Wanted);
    }

    [Fact]
    public void Chat_stays_connected_for_a_minute_after_the_last_viewer_closes()
    {
        var studio = new FakeStudio();
        var twitch = new FakeChatSource(ChatPlatform.Twitch);
        using var feed = NewFeed(studio, out var time, twitch);
        feed.Start();

        var panel = feed.Watch();
        var page = feed.Watch();
        Assert.True(twitch.Wanted);
        Assert.Equal(2, feed.Watchers);

        panel.Dispose();
        panel.Dispose();
        Assert.Equal(1, feed.Watchers);
        page.Dispose();
        Assert.Equal(0, feed.Watchers);
        Assert.True(twitch.Wanted);

        time.Advance(TimeSpan.FromSeconds(59));
        Assert.True(twitch.Wanted);

        // Opening chat again in that minute keeps the same connection.
        var again = feed.Watch();
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.True(twitch.Wanted);
        Assert.Equal(1, twitch.WantedChanges);

        again.Dispose();
        time.Advance(TimeSpan.FromSeconds(60));
        Assert.False(twitch.Wanted);
        Assert.False(feed.Wanted);
    }

    [Fact]
    public void Sources_report_each_platform_and_raise_state_changes()
    {
        var studio = new FakeStudio();
        var twitch = new FakeChatSource(ChatPlatform.Twitch);
        using var feed = NewFeed(studio, out _, twitch);
        var changes = 0;
        feed.StateChanged += (_, _) => changes++;

        twitch.SetStatus(ChatConnectionState.Connected, "sample_channel");

        var status = Assert.Single(feed.Sources);
        Assert.Equal(new ChatSourceStatus(ChatPlatform.Twitch, ChatConnectionState.Connected, "sample_channel", null), status);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void After_dispose_nothing_more_arrives()
    {
        var studio = new FakeStudio();
        var twitch = new FakeChatSource(ChatPlatform.Twitch);
        var feed = NewFeed(studio, out _, twitch);
        var raised = 0;
        feed.MessageReceived += (_, _) => raised++;
        feed.Dispose();

        twitch.Say("1", "user", "hello");
        Assert.Equal(0, raised);
        Assert.Empty(feed.Recent);
        Assert.False(twitch.HasListeners);
        Assert.Throws<ObjectDisposedException>(() => feed.Watch());
    }

    private static ChatFeed NewFeed(FakeStudio studio, out FakeTimeProvider time, params FakeChatSource[] sources)
    {
        time = new FakeTimeProvider(DateTimeOffset.Parse("2026-10-11T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        return new ChatFeed(studio, sources, time, new ChatFeedOptions());
    }

    internal sealed class FakeStudio : IStudioStateProvider
    {
        public StudioState Current { get; } = StudioState.CreateDefault();

        public event EventHandler<StudioChangedEventArgs>? Changed;

        public void Change(Action<ChatOverlaySettings> change)
        {
            change(Current.Chat);
            Changed?.Invoke(this, new StudioChangedEventArgs(StudioAreas.Chat));
        }
    }

    internal sealed class FakeChatSource(ChatPlatform platform) : IChatSource
    {
        private ChatSourceStatus _status = new(platform, ChatConnectionState.Off, null, null);

        public ChatPlatform Platform => platform;

        public ChatSourceStatus Status => _status;

        public bool Wanted { get; private set; }

        public int WantedChanges { get; private set; }

        public bool HasListeners => MessageReceived is not null || MessageDeleted is not null || StatusChanged is not null;

        public event EventHandler<ChatMessage>? MessageReceived;

        public event EventHandler<ChatDeletion>? MessageDeleted;

        public event EventHandler? StatusChanged;

        public void SetWanted(bool wanted)
        {
            if (Wanted != wanted) WantedChanges++;
            Wanted = wanted;
        }

        public void Say(string id, string login, string text, string? name = null) =>
            MessageReceived?.Invoke(this, new ChatMessage(id, login, name ?? login, null, [new ChatFragment(text)], [], false, DateTimeOffset.UnixEpoch, platform));

        public void Remove(ChatDeletion deletion) => MessageDeleted?.Invoke(this, deletion);

        public void SetStatus(ChatConnectionState state, string? channel)
        {
            _status = new ChatSourceStatus(platform, state, channel, null);
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
