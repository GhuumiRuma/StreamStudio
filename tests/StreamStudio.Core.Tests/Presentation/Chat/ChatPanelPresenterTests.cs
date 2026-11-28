using StreamStudio.Core.Chat;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Presentation.Chat;

public sealed class ChatPanelPresenterTests
{
    private static readonly ChatSourceStatus TwitchConnected = new(ChatPlatform.Twitch, ChatConnectionState.Connected, "example_channel", null);

    [Fact]
    public void TikTokSaysPlainlyWhyItsCommentsCantShow()
    {
        var settings = Streaming(DestinationSettings.TwitchId, DestinationSettings.TikTokId);

        var note = Assert.Single(ChatPanelPresenter.Notes(settings, [TwitchConnected]));

        Assert.Equal(DestinationSettings.TikTokId, note.Id);
        Assert.Equal("TikTok comments can't show here, because TikTok doesn't let apps read them yet. You can read them in the TikTok app.", note.Text);
    }

    [Fact]
    public void EachPlatformWithoutChatGetsOneNoteInGoLiveOrder()
    {
        var settings = Streaming(DestinationSettings.Custom2Id, DestinationSettings.KickId, DestinationSettings.TwitchId, DestinationSettings.YouTubeId, DestinationSettings.TikTokId, DestinationSettings.Custom1Id);
        settings.Destinations.Single(d => d.Id == DestinationSettings.Custom1Id).DisplayName = "  Trovo ";
        settings.Destinations.Single(d => d.Id == DestinationSettings.Custom2Id).DisplayName = " ";

        var notes = ChatPanelPresenter.Notes(settings, [TwitchConnected]);

        Assert.Equal(
            [
                (DestinationSettings.TikTokId, ChatPanelPresenter.TikTokNote),
                (DestinationSettings.YouTubeId, "YouTube chat doesn't show here yet. You can read it on YouTube."),
                (DestinationSettings.KickId, "Kick chat doesn't show here yet. You can read it on Kick."),
                (DestinationSettings.Custom1Id, "Chat from Trovo doesn't show here. You can read it on that site."),
                (DestinationSettings.Custom2Id, "Chat from your other site doesn't show here. You can read it on that site."),
            ],
            notes.Select(n => (n.Id, n.Text)));
    }

    [Fact]
    public void NotesAreOnlyForPlatformsSheStreamsToAndHasntDismissed()
    {
        var settings = Streaming(DestinationSettings.TikTokId, DestinationSettings.YouTubeId);
        settings.ChatPanel.DismissedNotes.Add(DestinationSettings.TikTokId);

        var note = Assert.Single(ChatPanelPresenter.Notes(settings, [TwitchConnected]));
        Assert.Equal(DestinationSettings.YouTubeId, note.Id);

        settings.Destinations.Single(d => d.Id == DestinationSettings.YouTubeId).Enabled = false;
        Assert.Empty(ChatPanelPresenter.Notes(settings, [TwitchConnected]));
    }

    [Fact]
    public void TwitchGetsANoteOnlyWhileItsChatIsntRead()
    {
        var settings = Streaming(DestinationSettings.TwitchId);

        Assert.Empty(ChatPanelPresenter.Notes(settings, [new ChatSourceStatus(ChatPlatform.Twitch, ChatConnectionState.NotSetUp, null, null)]));
        var note = Assert.Single(ChatPanelPresenter.Notes(settings, []));
        Assert.Equal("Twitch chat shows here once your Twitch channel name is on the Chat overlay page.", note.Text);
    }

    [Theory]
    [InlineData(ChatConnectionState.Connected, "Connected", StudioTone.Ok)]
    [InlineData(ChatConnectionState.Connecting, "Connecting", StudioTone.Busy)]
    [InlineData(ChatConnectionState.Reconnecting, "Reconnecting", StudioTone.Busy)]
    [InlineData(ChatConnectionState.Failed, "Needs attention", StudioTone.Error)]
    [InlineData(ChatConnectionState.NotSetUp, "Not set up", StudioTone.Neutral)]
    [InlineData(ChatConnectionState.Off, "Off", StudioTone.Neutral)]
    public void EachConnectionStateHasPlainWords(ChatConnectionState state, string words, StudioTone tone)
    {
        var view = ChatPanelPresenter.Source(new ChatSourceStatus(ChatPlatform.Twitch, state, "example_channel", null));

        Assert.Equal((ChatPlatform.Twitch, "Twitch", words, tone), (view.Platform, view.PlatformName, view.State, view.Tone));
        Assert.Equal($"Twitch chat: {words.ToLowerInvariant()}", view.Spoken);
        Assert.Equal(state == ChatConnectionState.Failed ? "Couldn't read Twitch chat." : null, view.Problem);
    }

    [Fact]
    public void ProblemsAreShownWhileTheyMatter()
    {
        Assert.Equal("No channel by that name.", ChatPanelPresenter.Source(new ChatSourceStatus(ChatPlatform.Twitch, ChatConnectionState.Failed, null, "No channel by that name.")).Problem);
        Assert.Equal("Lost the connection.", ChatPanelPresenter.Source(new ChatSourceStatus(ChatPlatform.Twitch, ChatConnectionState.Reconnecting, null, "Lost the connection.")).Problem);
        Assert.Null(ChatPanelPresenter.Source(new ChatSourceStatus(ChatPlatform.Twitch, ChatConnectionState.Connected, null, "Old problem.")).Problem);
    }

    [Fact]
    public void PlatformsThatArentReadAreOff()
    {
        Assert.Same(TwitchConnected, ChatPanelPresenter.Find([TwitchConnected], ChatPlatform.Twitch));
        Assert.Equal(new ChatSourceStatus(ChatPlatform.TikTok, ChatConnectionState.Off, null, null), ChatPanelPresenter.Find([TwitchConnected], ChatPlatform.TikTok));
    }

    [Fact]
    public void TheEmptyPanelSaysWhatsHappening()
    {
        Assert.Equal(("Chat isn't set up yet", true), Summary(ChatPanelPresenter.Empty([])));
        Assert.Equal(("Chat isn't set up yet", true), Summary(ChatPanelPresenter.Empty([Twitch(ChatConnectionState.NotSetUp)])));
        Assert.Equal(("No messages yet", false), Summary(ChatPanelPresenter.Empty([Twitch(ChatConnectionState.Connected)])));
        Assert.Equal(("Chat can't be read right now", true), Summary(ChatPanelPresenter.Empty([Twitch(ChatConnectionState.Failed)])));
        Assert.Equal(("Getting chat ready", false), Summary(ChatPanelPresenter.Empty([Twitch(ChatConnectionState.Connecting)])));
        Assert.Equal(("Getting chat ready", false), Summary(ChatPanelPresenter.Empty([Twitch(ChatConnectionState.Reconnecting)])));
        Assert.All(Enum.GetValues<ChatConnectionState>(), state => Assert.False(string.IsNullOrWhiteSpace(ChatPanelPresenter.Empty([Twitch(state)]).Text)));

        static ChatSourceStatus Twitch(ChatConnectionState state) => new(ChatPlatform.Twitch, state, null, null);
        static (string, bool) Summary(ChatPanelEmpty empty) => (empty.Title, empty.OffersSetup);
    }

    [Fact]
    public void Kick_failure_does_not_direct_people_to_Twitch_setup()
    {
        var empty = ChatPanelPresenter.Empty([
            new(ChatPlatform.Twitch, ChatConnectionState.NotSetUp, null, null),
            new(ChatPlatform.Kick, ChatConnectionState.Failed, null, "Check your Kick chat pairing key.")]);
        Assert.Contains("Kick", empty.Text);
        Assert.False(empty.OffersSetup);
    }

    [Theory]
    [InlineData("broadcaster", "streamer", "STREAMER", "streamer")]
    [InlineData("Moderator", "mod", "MOD", "moderator")]
    [InlineData("vip", "vip", "VIP", "VIP")]
    [InlineData("subscriber", "sub", "SUB", "subscriber")]
    [InlineData("founder", "sub", "SUB", "subscriber")]
    public void BadgesHaveShortLabelsAndSpokenNames(string badge, string kind, string label, string spoken) =>
        Assert.Equal(new ChatBadgeView(kind, label, spoken), ChatPanelPresenter.Badge(badge));

    [Theory]
    [InlineData("premium")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherBadgesArentShown(string? badge) => Assert.Null(ChatPanelPresenter.Badge(badge));

    [Theory]
    [InlineData(0, "Chat")]
    [InlineData(-3, "Chat")]
    [InlineData(1, "Chat · 1 new")]
    [InlineData(99, "Chat · 99 new")]
    [InlineData(100, "Chat · 99+ new")]
    public void TheFoldedPanelCountsNewMessages(int unseen, string title) => Assert.Equal(title, ChatPanelPresenter.CollapsedTitle(unseen));

    [Theory]
    [InlineData(1, "1 new message")]
    [InlineData(2, "2 new messages")]
    [InlineData(99, "99 new messages")]
    [InlineData(250, "99+ new messages")]
    public void TheNewMessagesButtonCounts(int count, string words) => Assert.Equal(words, ChatPanelPresenter.NewMessages(count));

    [Theory]
    [InlineData("#1E90FF", "#1E90FF")]
    [InlineData("#abcdef", "#abcdef")]
    [InlineData(null, "#A78BFA")]
    [InlineData("", "#A78BFA")]
    [InlineData("red", "#A78BFA")]
    [InlineData("#12345", "#A78BFA")]
    [InlineData("#12345G", "#A78BFA")]
    [InlineData("#123456;background:url(x)", "#A78BFA")]
    public void NameColoursAreSafeToUse(string? color, string expected) => Assert.Equal(expected, ChatPanelPresenter.NameColor(color));

    [Fact]
    public void TheWordsArePlain()
    {
        var settings = Streaming(GoLivePresenter.DestinationOrder);
        var states = Enum.GetValues<ChatConnectionState>().Select(s => new ChatSourceStatus(ChatPlatform.Twitch, s, null, null)).ToList();
        var words = ChatPanelPresenter.Notes(settings, []).Select(n => n.Text)
            .Concat(states.Select(ChatPanelPresenter.Source).SelectMany(v => new[] { v.State, v.Spoken, v.Problem ?? string.Empty }))
            .Concat(states.Select(s => ChatPanelPresenter.Empty([s])).SelectMany(e => new[] { e.Title, e.Text }))
            .ToList();

        foreach (var jargon in new[] { "OBS", "IRC", "API", "websocket", "token", "OAuth", "connector", "server" })
        {
            Assert.DoesNotContain(words, w => w.Contains(jargon, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static AppSettings Streaming(params string[] ids)
    {
        var settings = new AppSettings();
        foreach (var destination in settings.Destinations)
        {
            destination.Enabled = ids.Contains(destination.Id);
        }

        return settings;
    }
}
