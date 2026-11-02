using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Presentation.Chat;

namespace StreamStudio.Core.Tests.Presentation.Chat;

public sealed class ChatListViewTests
{
    [Fact]
    public void FollowingShowsEachMessageOnceOldestFirst()
    {
        var first = Message("1", ChatPlatform.Twitch, 1);
        var second = Message("2", ChatPlatform.Twitch, 2);

        Assert.Equal([first, second], ChatListView.Following([first, second, first with { DisplayName = "Again" }]));
        Assert.Empty(ChatListView.Following([]));
    }

    [Fact]
    public void TheSameIdOnTwoPlatformsIsTwoMessages()
    {
        var twitch = Message("7", ChatPlatform.Twitch, 1);
        var youtube = Message("7", ChatPlatform.YouTube, 2);

        Assert.Equal([twitch, youtube], ChatListView.Following([twitch, youtube]));
        Assert.Equal(1, ChatListView.Unseen([twitch], [twitch, youtube]));
        Assert.NotEqual(ChatListView.Key(twitch), ChatListView.Key(youtube));
    }

    [Fact]
    public void WhileSheReadsOnlyRemovedMessagesGo()
    {
        var old = Message("1", ChatPlatform.Twitch, 1);
        var removed = Message("2", ChatPlatform.Twitch, 2);
        var kept = Message("3", ChatPlatform.Twitch, 3);
        var sameIdElsewhere = Message("2", ChatPlatform.Kick, 4);
        IReadOnlyList<ChatMessage> shown = [old, removed, kept, sameIdElsewhere];

        // "1" may be gone from the feed to save memory; only the moderator's removal of "2" changes what she reads.
        Assert.Equal([old, kept, sameIdElsewhere], ChatListView.Without(shown, new ChatDeletion("2", null, false, ChatPlatform.Twitch)));

        // Nothing to remove: the same list, so nothing is drawn again.
        Assert.Same(shown, ChatListView.Without(shown, new ChatDeletion("9", null, false, ChatPlatform.Twitch)));
        Assert.Same(shown, ChatListView.Without(shown, new ChatDeletion("1", null, false, ChatPlatform.YouTube)));
    }

    [Fact]
    public void ATimeoutOrBanRemovesThatPersonsMessagesWhileSheReads()
    {
        var theirs = Message("1", ChatPlatform.Twitch, 1) with { UserLogin = "rude_viewer" };
        var mine = Message("2", ChatPlatform.Twitch, 2);
        var theirsAgain = Message("3", ChatPlatform.Twitch, 3) with { UserLogin = "rude_viewer" };

        Assert.Equal([mine], ChatListView.Without([theirs, mine, theirsAgain], new ChatDeletion(null, "Rude_Viewer", false, ChatPlatform.Twitch)));
    }

    [Fact]
    public void ClearingAPlatformsChatClearsItWhileSheReadsToo()
    {
        var twitch = Message("1", ChatPlatform.Twitch, 1);
        var kick = Message("1", ChatPlatform.Kick, 2);

        Assert.Equal([kick], ChatListView.Without([twitch, kick], new ChatDeletion(null, null, true, ChatPlatform.Twitch)));
        Assert.Empty(ChatListView.Without([twitch], new ChatDeletion(null, null, true, ChatPlatform.Twitch)));
        Assert.Throws<ArgumentNullException>(() => ChatListView.Without([twitch], null!));
    }

    [Fact]
    public void NothingWaitingMeansNoNewMessages()
    {
        var first = Message("1", ChatPlatform.Twitch, 1);
        var second = Message("2", ChatPlatform.Twitch, 2);

        Assert.Equal(0, ChatListView.Unseen([first, second], [first, second]));
        Assert.Equal(0, ChatListView.Unseen([first, second], [second]));
        Assert.Equal(2, ChatListView.Unseen([], [first, second, second]));
    }

    [Fact]
    public void ABurstOfChatIsDrawnOnce()
    {
        var time = new FakeTimeProvider();
        var draws = 0;
        using var redraw = new ChatRedraw(() => draws++, time);
        Assert.Equal(TimeSpan.FromMilliseconds(250), redraw.Interval);

        for (var i = 0; i < 50; i++) redraw.Request();
        time.Advance(TimeSpan.FromMilliseconds(249));
        Assert.Equal(0, draws);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, draws);

        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, draws);

        redraw.Request();
        time.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Equal(2, draws);
    }

    [Fact]
    public void NothingIsDrawnAfterThePanelCloses()
    {
        var time = new FakeTimeProvider();
        var draws = 0;
        var redraw = new ChatRedraw(() => draws++, time, TimeSpan.FromMilliseconds(100));
        Assert.Equal(TimeSpan.FromMilliseconds(100), redraw.Interval);

        redraw.Request();
        redraw.Dispose();
        redraw.Dispose();
        time.Advance(TimeSpan.FromSeconds(1));
        redraw.Request();
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(0, draws);
    }

    private static ChatMessage Message(string id, ChatPlatform platform, int second) =>
        new(id, "viewer", "Viewer", null, [new ChatFragment("hi " + id)], [], false, DateTimeOffset.UnixEpoch.AddSeconds(second), platform);
}
