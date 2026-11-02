using StreamStudio.Core.Chat;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Chat;

public sealed class ChatPlatformsTests
{
    [Fact]
    public void EveryPlatformHasANameASlugAndADestination()
    {
        Assert.Equal(Enum.GetValues<ChatPlatform>(), ChatPlatforms.All.Select(p => p.Platform));
        foreach (var platform in ChatPlatforms.All)
        {
            Assert.Same(platform, ChatPlatforms.Get(platform.Platform));
            Assert.False(string.IsNullOrWhiteSpace(platform.Name));
            Assert.Matches("^[a-z0-9-]+$", platform.Slug);
            Assert.Same(platform, ChatPlatforms.FromDestination(platform.Destination));
        }

        var twitch = ChatPlatforms.Get(ChatPlatform.Twitch);
        Assert.Equal(("Twitch", "twitch", "platform-twitch.svg"), (twitch.Name, twitch.Slug, twitch.Logo));

        // Platforms whose brand rules don't allow a small logo show their name instead.
        Assert.All(ChatPlatforms.All.Where(p => p.Platform != ChatPlatform.Twitch), p => Assert.Null(p.Logo));
        Assert.Null(ChatPlatforms.FromDestination(DestinationKind.Custom));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChatPlatforms.Get((ChatPlatform)99));
    }

    [Fact]
    public void TheOverlayServesOnlyTheLogosAndPictureServersItNeeds()
    {
        Assert.Equal(["platform-twitch.svg"], ChatPlatforms.LogoFiles);
        Assert.Equal(["static-cdn.jtvnw.net"], ChatPlatforms.PictureHosts);
        Assert.All(ChatPlatforms.LogoFiles, file => Assert.Matches(@"^platform-[a-z0-9-]+\.svg$", file));
    }

    [Fact]
    public void EachPictureShowsOnlyItsOwnPlatformsChat()
    {
        Assert.True(ChatOnStream.Shows(StreamPicture.Main, ChatPlatform.Twitch));
        Assert.False(ChatOnStream.Shows(StreamPicture.TikTok, ChatPlatform.Twitch));
        Assert.True(ChatOnStream.Shows(StreamPicture.TikTok, ChatPlatform.TikTok));
        Assert.False(ChatOnStream.Shows(StreamPicture.Main, ChatPlatform.TikTok));

        // YouTube and Kick have no picture of their own yet, so their chat shows on neither.
        foreach (var picture in Enum.GetValues<StreamPicture>())
        {
            Assert.False(ChatOnStream.Shows(picture, ChatPlatform.YouTube));
            Assert.False(ChatOnStream.Shows(picture, ChatPlatform.Kick));
        }
    }

    [Fact]
    public void TwitchChatShowsOnTikTokOnlyWhenSheAsksForIt()
    {
        var chat = new ChatOverlaySettings();
        Assert.False(chat.ShowOnTikTok);
        Assert.False(ChatOnStream.Shows(StreamPicture.TikTok, ChatPlatform.Twitch, chat));

        chat.ShowOnTikTok = true;
        Assert.True(ChatOnStream.Shows(StreamPicture.TikTok, ChatPlatform.Twitch, chat));

        // Her choice is about Twitch chat on TikTok only.
        Assert.False(ChatOnStream.Shows(StreamPicture.Main, ChatPlatform.TikTok, chat));
        Assert.False(ChatOnStream.Shows(StreamPicture.TikTok, ChatPlatform.YouTube, chat));
        Assert.DoesNotContain("OBS", ChatOnStream.TikTokReason, StringComparison.Ordinal);
    }

    [Fact]
    public void MessagesCarryTheirPlatformsNameAndLogo()
    {
        var twitch = Message("1", ChatPlatform.Twitch);
        var kick = Message("1", ChatPlatform.Kick);

        Assert.Equal(("Twitch", "platform-twitch.svg"), (twitch.PlatformName, twitch.PlatformLogo));
        Assert.Equal("Kick", kick.PlatformName);
        Assert.Null(kick.PlatformLogo);
    }

    [Fact]
    public void RemovalsNeverCrossPlatforms()
    {
        var twitch = Message("same", ChatPlatform.Twitch, "Viewer");
        var youtube = Message("same", ChatPlatform.YouTube, "Viewer");

        Assert.True(new ChatDeletion("same", null, false, ChatPlatform.Twitch).Removes(twitch));
        Assert.False(new ChatDeletion("same", null, false, ChatPlatform.Twitch).Removes(youtube));
        Assert.True(new ChatDeletion(null, "viewer", false, ChatPlatform.Twitch).Removes(twitch));
        Assert.False(new ChatDeletion(null, "viewer", false, ChatPlatform.Twitch).Removes(youtube));
        Assert.True(new ChatDeletion(null, null, true, ChatPlatform.YouTube).Removes(youtube));
        Assert.False(new ChatDeletion(null, null, true, ChatPlatform.YouTube).Removes(twitch));
        Assert.False(new ChatDeletion(null, null, false, ChatPlatform.Twitch).Removes(twitch));
        Assert.False(new ChatDeletion("other", null, false, ChatPlatform.Twitch).Removes(twitch));
    }

    [Fact]
    public void TheSceneReportListsChatBoxesThatShowAndOnesShownOnTikTok()
    {
        Assert.False(SceneChatReport.Empty.AnyVisible);
        Assert.Empty(SceneChatReport.Empty.ShownOnTikTok);

        var hidden = new ChatBoxInScene("Gameplay", "Chat box", Visible: false, ShownOnTikTok: true);
        var shown = new ChatBoxInScene("Just Chatting", "Chat box", Visible: true, ShownOnTikTok: false);
        var onTikTok = new ChatBoxInScene("Gameplay", "Big chat", Visible: true, ShownOnTikTok: true);

        Assert.False(new SceneChatReport([hidden]).AnyVisible);
        Assert.Empty(new SceneChatReport([hidden]).ShownOnTikTok);
        var report = new SceneChatReport([hidden, shown, onTikTok]);
        Assert.True(report.AnyVisible);
        Assert.Equal([onTikTok], report.ShownOnTikTok);
    }

    internal static ChatMessage Message(string id, ChatPlatform platform, string login = "viewer", DateTimeOffset? at = null) =>
        new(id, login.ToLowerInvariant(), login, null, [new ChatFragment("hello " + id)], [], false, at ?? DateTimeOffset.UnixEpoch, platform);
}
