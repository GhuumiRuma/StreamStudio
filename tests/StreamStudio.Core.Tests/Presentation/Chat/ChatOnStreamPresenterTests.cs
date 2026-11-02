using StreamStudio.Core.Chat;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Presentation.Tools;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Presentation.Chat;

public sealed class ChatOnStreamPresenterTests
{
    private const string Rules = "TikTok's rules for going live don't allow chat from other sites.";
    private const string KeptOff = "Twitch chat stays off your TikTok picture.";

    private static readonly LayoutBox Middle = new() { X = 760, Y = 200, Width = 400, Height = 600 };

    [Theory]
    [InlineData(VideoEngineKind.BuiltIn, DestinationMode.Vertical, EncoderPreference.Auto, TikTokPictureKind.Own)]
    [InlineData(VideoEngineKind.BuiltIn, DestinationMode.Vertical, EncoderPreference.Nvenc, TikTokPictureKind.Own)]
    [InlineData(VideoEngineKind.BuiltIn, DestinationMode.Vertical, EncoderPreference.X264, TikTokPictureKind.Own)]
    [InlineData(VideoEngineKind.BuiltIn, DestinationMode.Vertical, EncoderPreference.Qsv, TikTokPictureKind.Middle)]
    [InlineData(VideoEngineKind.BuiltIn, DestinationMode.Vertical, EncoderPreference.Amf, TikTokPictureKind.Middle)]
    [InlineData(VideoEngineKind.BuiltIn, DestinationMode.VerticalFit, EncoderPreference.Auto, TikTokPictureKind.Whole)]
    [InlineData(VideoEngineKind.BuiltIn, DestinationMode.Copy, EncoderPreference.Auto, TikTokPictureKind.Whole)]
    [InlineData(VideoEngineKind.OwnObs, DestinationMode.Vertical, EncoderPreference.Auto, TikTokPictureKind.Middle)]
    [InlineData(VideoEngineKind.OwnObs, DestinationMode.VerticalFit, EncoderPreference.Auto, TikTokPictureKind.Whole)]
    [InlineData(VideoEngineKind.OwnObs, DestinationMode.Copy, EncoderPreference.Nvenc, TikTokPictureKind.Whole)]
    public void WhatTikTokGetsFollowsHerChoices(VideoEngineKind engine, DestinationMode mode, EncoderPreference encoder, TikTokPictureKind expected)
    {
        Assert.Equal(expected, ChatOnStreamPresenter.TikTokPicture(Settings(engine, mode, encoder)));
        Assert.Equal(TikTokPictureKind.Off, ChatOnStreamPresenter.TikTokPicture(Settings(engine, tiktok: null, encoder: encoder)));
    }

    [Fact]
    public void BeforeSheChoosesAnEngineTikTokGetsTheMiddle()
    {
        var settings = Settings(VideoEngineKind.BuiltIn);
        settings.VideoEngine = null;

        Assert.Equal(TikTokPictureKind.Middle, ChatOnStreamPresenter.TikTokPicture(settings));
        Assert.False(ChatOnStreamPresenter.OffersShowOnTikTok(settings));
    }

    [Fact]
    public void ShowingChatOnTikTokIsOfferedOnlyWhereStreamStudioKeepsItOff()
    {
        Assert.True(ChatOnStreamPresenter.OffersShowOnTikTok(Settings(VideoEngineKind.BuiltIn)));
        Assert.True(ChatOnStreamPresenter.OffersShowOnTikTok(Settings(VideoEngineKind.BuiltIn, tiktok: null)));
        Assert.False(ChatOnStreamPresenter.OffersShowOnTikTok(Settings(VideoEngineKind.BuiltIn, encoder: EncoderPreference.Qsv)));
        Assert.False(ChatOnStreamPresenter.OffersShowOnTikTok(Settings(VideoEngineKind.BuiltIn, DestinationMode.VerticalFit)));
        Assert.False(ChatOnStreamPresenter.OffersShowOnTikTok(Settings(VideoEngineKind.OwnObs)));
        Assert.False(ChatOnStreamPresenter.OffersShowOnTikTok(Settings(VideoEngineKind.OwnObs, tiktok: null)));
    }

    [Fact]
    public void WithTikToksOwnPictureTwitchChatStaysOff()
    {
        var settings = Settings(VideoEngineKind.BuiltIn);

        var item = Assert.Single(ChatOnStreamPresenter.GoLiveItems(settings, Chat(), null));
        Assert.Equal(new PreflightItem(ChatOnStreamPresenter.TikTokItemId, PreflightState.Ok, KeptOff), item);

        // A chat box from another site in her scenes is kept off as well.
        var report = new SceneChatReport([new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: false)]);
        Assert.Equal(KeptOff, Assert.Single(ChatOnStreamPresenter.GoLiveItems(settings, Chat(on: false), report)).Text);
    }

    [Fact]
    public void WithNoChatOnStreamThereIsNothingToSay()
    {
        var settings = Settings(VideoEngineKind.BuiltIn, others: DestinationSettings.YouTubeId);
        var hiddenChat = Chat();
        hiddenChat.Visible = false;
        var hiddenBox = new SceneChatReport([new ChatBoxInScene("Gameplay", "Chat box", Visible: false, ShownOnTikTok: true)]);

        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(settings, Chat(on: false), null));
        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(settings, hiddenChat, SceneChatReport.Empty));
        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(settings, Chat(on: false), hiddenBox));
        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(Settings(VideoEngineKind.BuiltIn, DestinationMode.VerticalFit), Chat(on: false), null));
        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(Settings(VideoEngineKind.BuiltIn, encoder: EncoderPreference.Amf), Chat(on: false), null));
    }

    [Fact]
    public void ShowingTwitchChatOnTikTokAnywayIsAWarningBeforeSheGoesLive()
    {
        var chat = Chat();
        chat.ShowOnTikTok = true;

        var item = Assert.Single(ChatOnStreamPresenter.GoLiveItems(Settings(VideoEngineKind.BuiltIn), chat, null));

        Assert.Equal(PreflightState.Warning, item.State);
        Assert.Equal("Twitch chat shows on your TikTok picture, because you chose to show it there. " + Rules, item.Text);
        Assert.Equal(("Chat settings", "/chat"), (item.ActionText, item.ActionRoute));
        Assert.Contains(Rules.TrimEnd('.'), ChatOnStreamPresenter.ShowAnywayWarning, StringComparison.Ordinal);
    }

    [Fact]
    public void AChatBoxSheShowedOnTikTokIsNamed()
    {
        var report = new SceneChatReport(
        [
            new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: false),
            new ChatBoxInScene("Just Chatting", "Big chat", Visible: true, ShownOnTikTok: true),
        ]);

        var item = Assert.Single(ChatOnStreamPresenter.GoLiveItems(Settings(VideoEngineKind.BuiltIn), Chat(), report));

        Assert.Equal(PreflightState.Warning, item.State);
        Assert.Equal("The chat box “Big chat” shows on your TikTok picture, because you chose to show it there. " + Rules, item.Text);
        Assert.Equal(("Open Studio", "/studio"), (item.ActionText, item.ActionRoute));
    }

    [Fact]
    public void WhenTikTokGetsTheMiddleAChatBoxThereIsAWarning()
    {
        var settings = Settings(VideoEngineKind.BuiltIn, encoder: EncoderPreference.Qsv);
        var chat = Chat(Middle);

        var item = Assert.Single(ChatOnStreamPresenter.GoLiveItems(settings, chat, null));

        Assert.Equal(PreflightState.Warning, item.State);
        Assert.Equal(
            "TikTok shows the middle of your Twitch picture, because the encoder in Settings is Intel. Your Twitch chat box is in the middle, so it shows on TikTok. "
            + Rules + " Move it near the left or right edge, or pick Auto, NVIDIA or CPU there.",
            item.Text);
        Assert.Equal(("Settings", "/settings"), (item.ActionText, item.ActionRoute));

        // Near the edge, Stream Studio's own chat box stays off TikTok's part of the picture.
        Assert.Equal(KeptOff, Assert.Single(ChatOnStreamPresenter.GoLiveItems(settings, Chat(), null)).Text);
    }

    [Fact]
    public void WhenTikTokGetsTheMiddleChatBoxesInScenesAreAWarning()
    {
        var settings = Settings(VideoEngineKind.BuiltIn, encoder: EncoderPreference.Amf);
        var report = new SceneChatReport([new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: false)]);

        var item = Assert.Single(ChatOnStreamPresenter.GoLiveItems(settings, Chat(), report));

        Assert.Equal(PreflightState.Warning, item.State);
        Assert.Equal(
            "TikTok shows the middle of your Twitch picture, because the encoder in Settings is AMD. Any chat box in the middle of a scene shows on TikTok too. "
            + Rules + " To keep chat off TikTok, pick Auto, NVIDIA or CPU there.",
            item.Text);
        Assert.Equal(("Settings", "/settings"), (item.ActionText, item.ActionRoute));
    }

    [Theory]
    [InlineData(DestinationMode.VerticalFit, "TikTok is set to “Vertical (fit)”, so it gets your whole Twitch picture")]
    [InlineData(DestinationMode.Copy, "TikTok is set to “Landscape (as-is)”, so it gets your Twitch picture as it is")]
    public void WhenTikTokGetsTheWholePictureChatShowsThere(DestinationMode mode, string why)
    {
        var settings = Settings(VideoEngineKind.BuiltIn, mode);
        var expected = $"Twitch chat shows on TikTok, because {why}. {Rules} To keep chat off TikTok, pick “Vertical (crop)” for TikTok on Go Live.";

        var ours = Assert.Single(ChatOnStreamPresenter.GoLiveItems(settings, Chat(), null));
        Assert.Equal(new PreflightItem(ChatOnStreamPresenter.TikTokItemId, PreflightState.Warning, expected), ours);

        var report = new SceneChatReport([new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: false)]);
        Assert.Equal(expected, Assert.Single(ChatOnStreamPresenter.GoLiveItems(settings, Chat(on: false), report)).Text);
    }

    [Fact]
    public void WithHerOwnObsTheWordsSayWhatSheCanDo()
    {
        var middle = Settings(VideoEngineKind.OwnObs);
        var moved = Assert.Single(ChatOnStreamPresenter.GoLiveItems(middle, Chat(Middle), null));
        Assert.Equal(PreflightState.Warning, moved.State);
        Assert.Equal("Your Twitch chat box is in the middle of your picture, so it shows on TikTok. " + Rules + " Move it near the left or right edge.", moved.Text);
        Assert.Equal(("Move chat", "/chat"), (moved.ActionText, moved.ActionRoute));

        var edge = Assert.Single(ChatOnStreamPresenter.GoLiveItems(middle, Chat(), null));
        Assert.Equal(PreflightState.Info, edge.State);
        Assert.Equal(ChatOnStreamPresenter.OwnObsNote(middle), edge.Text);
        Assert.StartsWith("With your own OBS, TikTok shows the middle", edge.Text, StringComparison.Ordinal);

        // Stream Studio can't see chat boxes in her own OBS, so the note shows even without its own chat box.
        Assert.Equal(edge, Assert.Single(ChatOnStreamPresenter.GoLiveItems(middle, Chat(on: false), null)));

        var whole = Settings(VideoEngineKind.OwnObs, DestinationMode.VerticalFit);
        var shows = Assert.Single(ChatOnStreamPresenter.GoLiveItems(whole, Chat(), null));
        Assert.Equal(PreflightState.Warning, shows.State);
        Assert.Equal("Twitch chat shows on TikTok, because TikTok gets your whole OBS picture. " + Rules + " To keep chat off TikTok, pick “Vertical (crop)” for TikTok.", shows.Text);
        Assert.Null(shows.ActionRoute);

        var note = Assert.Single(ChatOnStreamPresenter.GoLiveItems(whole, Chat(on: false), null));
        Assert.Equal(PreflightState.Info, note.State);
        Assert.StartsWith("With your own OBS, TikTok gets your whole OBS picture", note.Text, StringComparison.Ordinal);

        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(Settings(VideoEngineKind.OwnObs, tiktok: null), Chat(), null));
    }

    [Fact]
    public void OtherSitesThatGetTheTwitchPictureAreNamed()
    {
        var one = Settings(VideoEngineKind.BuiltIn, tiktok: null, others: DestinationSettings.YouTubeId);
        Assert.Equal(
            new PreflightItem(ChatOnStreamPresenter.OthersItemId, PreflightState.Info, "YouTube gets your Twitch picture, so Twitch chat on it shows there too."),
            Assert.Single(ChatOnStreamPresenter.GoLiveItems(one, Chat(), null)));

        var several = Settings(VideoEngineKind.BuiltIn, others: [DestinationSettings.YouTubeId, DestinationSettings.KickId, DestinationSettings.Custom1Id, DestinationSettings.Custom2Id]);
        several.Destinations.Single(d => d.Id == DestinationSettings.Custom1Id).DisplayName = " Trovo ";
        several.Destinations.Single(d => d.Id == DestinationSettings.Custom2Id).DisplayName = "";
        var items = ChatOnStreamPresenter.GoLiveItems(several, Chat(), null);
        Assert.Equal([ChatOnStreamPresenter.TikTokItemId, ChatOnStreamPresenter.OthersItemId], items.Select(i => i.Id));
        Assert.Equal("YouTube, Kick, Trovo and your other site get your Twitch picture, so Twitch chat on it shows there too.", items[1].Text);

        var unnamed = Settings(VideoEngineKind.BuiltIn, tiktok: null, others: DestinationSettings.Custom1Id);
        unnamed.Destinations.Single(d => d.Id == DestinationSettings.Custom1Id).DisplayName = "  ";
        Assert.Equal("Your other site gets your Twitch picture, so Twitch chat on it shows there too.", Assert.Single(ChatOnStreamPresenter.GoLiveItems(unnamed, Chat(), null)).Text);

        // Chat boxes in her scenes count too; with no chat on stream, there's nothing to say.
        var boxes = new SceneChatReport([new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: false)]);
        Assert.Single(ChatOnStreamPresenter.GoLiveItems(one, Chat(on: false), boxes));
        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(one, Chat(on: false), null));

        // A site that gets a vertical picture of its own isn't sent the Twitch picture.
        var vertical = Settings(VideoEngineKind.BuiltIn, tiktok: null, others: DestinationSettings.YouTubeId);
        vertical.Destinations.Single(d => d.Id == DestinationSettings.YouTubeId).Mode = DestinationMode.Vertical;
        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(vertical, Chat(), null));
    }

    [Fact]
    public void VerticalSitesShowTheMiddleWhenTikToksPictureIsntMade()
    {
        const string ShowsMiddle = "the middle of your Twitch picture, so Twitch chat in the middle shows there too.";

        // With an Intel or AMD encoder, “Vertical (crop)” sites show the middle of the Twitch picture, like TikTok.
        var intel = Vertical(Settings(VideoEngineKind.BuiltIn, tiktok: null, encoder: EncoderPreference.Qsv, others: DestinationSettings.YouTubeId), DestinationSettings.YouTubeId);
        Assert.Equal(
            new PreflightItem(ChatOnStreamPresenter.OthersItemId, PreflightState.Info, "YouTube shows " + ShowsMiddle),
            Assert.Single(ChatOnStreamPresenter.GoLiveItems(intel, Chat(Middle), null)));

        // Only when chat may be in the middle: chat boxes in her scenes count, Stream Studio's chat box near the edge doesn't.
        var boxes = new SceneChatReport([new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: false)]);
        Assert.Equal("YouTube shows " + ShowsMiddle, Assert.Single(ChatOnStreamPresenter.GoLiveItems(intel, Chat(on: false), boxes)).Text);
        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(intel, Chat(), null));

        var own = Vertical(Settings(VideoEngineKind.OwnObs, tiktok: null, others: DestinationSettings.YouTubeId), DestinationSettings.YouTubeId);
        Assert.Equal("YouTube shows " + ShowsMiddle, Assert.Single(ChatOnStreamPresenter.GoLiveItems(own, Chat(Middle), null)).Text);

        // TikTok's own picture keeps Twitch chat off every “Vertical (crop)” site.
        var shared = Vertical(Settings(VideoEngineKind.BuiltIn, tiktok: null, others: DestinationSettings.YouTubeId), DestinationSettings.YouTubeId);
        Assert.Empty(ChatOnStreamPresenter.GoLiveItems(shared, Chat(Middle), boxes));

        var mixed = Vertical(
            Settings(VideoEngineKind.BuiltIn, encoder: EncoderPreference.Amf, others: [DestinationSettings.YouTubeId, DestinationSettings.KickId, DestinationSettings.Custom1Id]),
            DestinationSettings.KickId,
            DestinationSettings.Custom1Id);
        mixed.Destinations.Single(d => d.Id == DestinationSettings.Custom1Id).DisplayName = "Trovo";
        var items = ChatOnStreamPresenter.GoLiveItems(mixed, Chat(Middle), null);
        Assert.Equal([ChatOnStreamPresenter.TikTokItemId, ChatOnStreamPresenter.OthersItemId], items.Select(i => i.Id));
        Assert.Equal(PreflightState.Warning, items[0].State);
        Assert.Equal(PreflightState.Info, items[1].State);
        Assert.Equal("YouTube gets your Twitch picture, so Twitch chat on it shows there too. Kick and Trovo show " + ShowsMiddle, items[1].Text);
    }

    [Fact]
    public void TheChatPageExplainsOnlyWhatItsSwitchCantChange()
    {
        Assert.Null(ChatOnStreamPresenter.ChatPageNote(Settings(VideoEngineKind.BuiltIn), Chat(), null));
        Assert.Null(ChatOnStreamPresenter.ChatPageNote(Settings(VideoEngineKind.BuiltIn, tiktok: null), Chat(), null));

        var middle = Settings(VideoEngineKind.BuiltIn, encoder: EncoderPreference.Qsv);
        Assert.Equal(ChatOnStreamPresenter.GoLiveItems(middle, Chat(Middle), null)[0], ChatOnStreamPresenter.ChatPageNote(middle, Chat(Middle), null));

        var own = Settings(VideoEngineKind.OwnObs);
        Assert.Equal(PreflightState.Info, ChatOnStreamPresenter.ChatPageNote(own, Chat(), null)!.State);
        Assert.Equal(ChatOnStreamPresenter.OwnObsNote(own), ChatOnStreamPresenter.ChatPageNote(own, Chat(), null)!.Text);
    }

    [Fact]
    public void TheBuiltInEngineNeverSaysObs()
    {
        var texts = new List<string> { ChatOnStreamPresenter.ShowAnywayWarning, ChatOnStream.TikTokReason };
        var report = new SceneChatReport([new ChatBoxInScene("Gameplay", "Chat box", Visible: true, ShownOnTikTok: true)]);
        foreach (var settings in new[]
        {
            Settings(VideoEngineKind.BuiltIn, others: DestinationSettings.YouTubeId),
            Settings(VideoEngineKind.BuiltIn, encoder: EncoderPreference.Qsv),
            Settings(VideoEngineKind.BuiltIn, DestinationMode.VerticalFit),
            Settings(VideoEngineKind.BuiltIn, DestinationMode.Copy),
            Vertical(Settings(VideoEngineKind.BuiltIn, encoder: EncoderPreference.Qsv, others: DestinationSettings.KickId), DestinationSettings.KickId),
        })
        {
            foreach (var chat in new[] { Chat(), Chat(Middle), Chat(on: false) })
            {
                texts.AddRange(ChatOnStreamPresenter.GoLiveItems(settings, chat, report).Select(i => i.Text));
                texts.AddRange(ChatOnStreamPresenter.GoLiveItems(settings, chat, null).Select(i => i.Text));
            }
        }

        Assert.True(texts.Count > 10);
        Assert.DoesNotContain(texts, t => t.Contains("OBS", StringComparison.Ordinal));
    }

    [Fact]
    public void TheMiddleOfThePictureIsWhereTikTokLooks()
    {
        Assert.False(SafeZone.Overlaps(new ChatOverlaySettings().Box));
        Assert.True(SafeZone.Overlaps(Middle));
        Assert.True(SafeZone.Overlaps(new LayoutBox { X = 0, Width = 1920, Height = 100 }));

        // Touching the edge isn't overlapping; a little past it is.
        Assert.False(SafeZone.Overlaps(new LayoutBox { X = Stage.VerticalSafeLeft - 200, Width = 200, Height = 100 }));
        Assert.True(SafeZone.Overlaps(new LayoutBox { X = Stage.VerticalSafeLeft - 199, Width = 200, Height = 100 }));
        Assert.False(SafeZone.Overlaps(new LayoutBox { X = Stage.VerticalSafeRight, Width = 200, Height = 100 }));

        // Turned on its side, a wide box takes less room across.
        Assert.True(SafeZone.Overlaps(new LayoutBox { X = 1100, Width = 440, Height = 100 }));
        Assert.False(SafeZone.Overlaps(new LayoutBox { X = 1100, Width = 440, Height = 100, Rotation = 90 }));
    }

    private static ChatOverlaySettings Chat(LayoutBox? box = null, bool on = true)
    {
        var chat = new ChatOverlaySettings { Enabled = on, Channel = "example_channel" };
        if (box is not null) chat.Box = box;
        return chat;
    }

    private static AppSettings Settings(
        VideoEngineKind engine,
        DestinationMode? tiktok = DestinationMode.Vertical,
        EncoderPreference encoder = EncoderPreference.Auto,
        params string[] others)
    {
        var settings = new AppSettings { VideoEngine = engine };
        settings.Relay.Encoder = encoder;
        foreach (var destination in settings.Destinations)
        {
            destination.Enabled = destination.Id == DestinationSettings.TwitchId || others.Contains(destination.Id);
        }

        var tikTok = settings.Destinations.Single(d => d.Id == DestinationSettings.TikTokId);
        tikTok.Enabled = tiktok is not null;
        tikTok.Mode = tiktok ?? DestinationMode.Vertical;
        return settings;
    }

    private static AppSettings Vertical(AppSettings settings, params string[] ids)
    {
        foreach (var id in ids)
        {
            settings.Destinations.Single(d => d.Id == id).Mode = DestinationMode.Vertical;
        }

        return settings;
    }
}
