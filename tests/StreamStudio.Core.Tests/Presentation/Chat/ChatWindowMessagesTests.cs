using StreamStudio.Core.Chat;
using StreamStudio.Core.Presentation.Chat;

namespace StreamStudio.Core.Tests.Presentation.Chat;

/// <summary>
/// The chat window's message rules (her answer: messages stay on screen until newer ones push them out). Newest at the
/// bottom, from every platform, nothing fades; scrolling back holds what she's reading, and locking jumps back to the newest.
/// </summary>
public sealed class ChatWindowMessagesTests
{
    [Fact]
    public void It_starts_empty_and_following()
    {
        var empty = ChatWindowMessages.Empty;

        Assert.Empty(empty.Shown);
        Assert.Empty(empty.Latest);
        Assert.True(empty.Following);
        Assert.Equal(0, empty.Unseen);
    }

    [Fact]
    public void New_messages_show_at_the_bottom_oldest_first()
    {
        var first = Message("1");
        var second = Message("2");

        var messages = ChatWindowMessages.Empty.With([first]).With([first, second]);

        Assert.Equal([first, second], messages.Shown);
        Assert.Equal([first, second], messages.Latest);
        Assert.True(messages.Following);
        Assert.Equal(0, messages.Unseen);
    }

    [Fact]
    public void Messages_stay_until_newer_ones_push_them_out_of_the_hundred_kept()
    {
        var all = Enumerable.Range(0, 101).Select(i => Message($"m{i}")).ToArray();

        var full = ChatWindowMessages.Empty.With(all[..100]);
        Assert.Equal(100, full.Shown.Count);
        Assert.Equal("m0", full.Shown[0].Id);

        // Nothing goes away on its own: the same messages give the same window.
        Assert.Equal(full.Shown, full.With(all[..100]).Shown);

        // The 101st pushes the oldest off the top.
        var pushed = full.With(all[1..]);
        Assert.Equal(100, pushed.Shown.Count);
        Assert.Equal("m1", pushed.Shown[0].Id);
        Assert.Equal("m100", pushed.Shown[^1].Id);
    }

    [Fact]
    public void Chat_from_every_platform_shows_in_order()
    {
        var twitch = Message("1");
        var youtube = Message("2", ChatPlatform.YouTube);
        var kick = Message("3", ChatPlatform.Kick);
        var tiktok = Message("4", ChatPlatform.TikTok);
        var twitchAgain = Message("5");

        var messages = ChatWindowMessages.Empty.With([twitch, youtube, kick, tiktok, twitchAgain]);

        Assert.Equal([twitch, youtube, kick, tiktok, twitchAgain], messages.Shown);
        Assert.Equal([twitch, youtube, kick, tiktok, twitchAgain], messages.Latest);
    }

    [Fact]
    public void Each_message_shows_once()
    {
        var first = Message("1");
        var again = first with { DisplayName = "Again" };
        var second = Message("2");

        var messages = ChatWindowMessages.Empty.With([first, again, second]);

        Assert.Equal([first, second], messages.Shown);
    }

    [Fact]
    public void While_she_scrolls_back_what_she_reads_holds_still_and_new_messages_wait_below()
    {
        var first = Message("1");
        var second = Message("2");
        var third = Message("3");
        var fourth = Message("4");

        var reading = ChatWindowMessages.Empty.With([first, second]).Hold();
        Assert.False(reading.Following);

        var waiting = reading.With([first, second, third, fourth]);

        Assert.Equal([first, second], waiting.Shown);
        Assert.Equal([first, second, third, fourth], waiting.Latest);
        Assert.Equal(2, waiting.Unseen);
    }

    [Fact]
    public void While_she_reads_back_old_messages_the_feed_let_go_of_stay_where_she_is()
    {
        var all = Enumerable.Range(0, 101).Select(i => Message($"m{i}")).ToArray();

        var reading = ChatWindowMessages.Empty.With(all[..100]).Hold().With(all[1..]);

        Assert.Equal("m0", reading.Shown[0].Id);
        Assert.Equal(100, reading.Shown.Count);
        Assert.Equal(1, reading.Unseen);
    }

    [Fact]
    public void Locking_or_scrolling_to_the_bottom_jumps_back_to_the_newest()
    {
        var first = Message("1");
        var second = Message("2");
        var third = Message("3");

        var back = ChatWindowMessages.Empty.With([first]).Hold().With([first, second, third]).Follow();

        Assert.True(back.Following);
        Assert.Equal([first, second, third], back.Shown);
        Assert.Equal(0, back.Unseen);

        // From here new messages show as they arrive again.
        var fourth = Message("4");
        Assert.Equal([first, second, third, fourth], back.With([first, second, third, fourth]).Shown);
    }

    [Fact]
    public void Following_or_holding_twice_changes_nothing()
    {
        var following = ChatWindowMessages.Empty.With([Message("1")]);
        Assert.Same(following, following.Follow());

        var holding = following.Hold();
        Assert.Same(holding, holding.Hold());
    }

    [Fact]
    public void A_message_a_moderator_removes_goes_at_once()
    {
        var first = Message("1");
        var removed = Message("2");
        var third = Message("3");

        var messages = ChatWindowMessages.Empty.With([first, removed, third]).Without(new ChatDeletion("2", null, false, ChatPlatform.Twitch));

        Assert.Equal([first, third], messages.Shown);
        Assert.Equal([first, third], messages.Latest);
    }

    [Fact]
    public void A_removal_also_takes_messages_out_of_what_she_is_reading_back_through()
    {
        var mine = Message("1");
        var theirs = Message("2", login: "rude_viewer");
        var waitingTheirs = Message("3", login: "rude_viewer");
        var waitingMine = Message("4");

        var reading = ChatWindowMessages.Empty.With([mine, theirs]).Hold().With([mine, theirs, waitingTheirs, waitingMine]);
        var afterTimeout = reading.Without(new ChatDeletion(null, "Rude_Viewer", false, ChatPlatform.Twitch));

        Assert.False(afterTimeout.Following);
        Assert.Equal([mine], afterTimeout.Shown);
        Assert.Equal([mine, waitingMine], afterTimeout.Latest);
        Assert.Equal(1, afterTimeout.Unseen);
    }

    [Fact]
    public void Clearing_twitch_chat_empties_the_window()
    {
        var messages = ChatWindowMessages.Empty.With([Message("1"), Message("2")]).Hold();

        var cleared = messages.Without(new ChatDeletion(null, null, true, ChatPlatform.Twitch));

        Assert.Empty(cleared.Shown);
        Assert.Empty(cleared.Latest);
    }

    [Fact]
    public void A_removal_that_doesnt_match_or_is_for_another_platform_changes_nothing()
    {
        var messages = ChatWindowMessages.Empty.With([Message("1"), Message("2")]);

        Assert.Same(messages, messages.Without(new ChatDeletion("9", null, false, ChatPlatform.Twitch)));
        Assert.Same(messages, messages.Without(new ChatDeletion("1", null, false, ChatPlatform.YouTube)));
        Assert.Same(messages, messages.Without(new ChatDeletion(null, null, true, ChatPlatform.Kick)));
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => ChatWindowMessages.Empty.With(null!));
        Assert.Throws<ArgumentNullException>(() => ChatWindowMessages.Empty.Without(null!));
    }

    private static ChatMessage Message(string id, ChatPlatform platform = ChatPlatform.Twitch, string login = "viewer") =>
        new(id, login, login, null, [new ChatFragment("hi " + id)], [], false, DateTimeOffset.UnixEpoch, platform);
}
