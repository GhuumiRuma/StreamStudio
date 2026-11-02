using System.Globalization;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Engine;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Presentation.Engine;

/// <summary>Setting up and switching the video engine: the Go Live offer, the setup page, the report, Settings and the notices banner.</summary>
public sealed class VideoEnginePresenterTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 4, 18, 0, 0, TimeSpan.Zero);
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // ---------- Offer ----------

    [Fact]
    public void OwnEngineChoiceStillExplainsItselfWithoutSayingObsInBuiltInWording()
    {
        Assert.False(string.IsNullOrWhiteSpace(VideoEnginePresenter.OwnObsBriefDescription));
        Assert.DoesNotContain("OBS", VideoEnginePresenter.OwnObsBriefDescription, StringComparison.Ordinal);
        Assert.Contains("OBS", VideoEnginePresenter.OwnObsTitle, StringComparison.Ordinal);
    }

    [Fact]
    public void OfferShowsOnceForPeopleWhoUpgradedWithTheirOwnObs()
    {
        var offer = VideoEnginePresenter.EngineOffer(Upgraded(), live: false);

        Assert.NotNull(offer);
        Assert.Equal("New: stream without OBS", offer.Title);
        Assert.Contains("your current setup stays just as it is", offer.Message, StringComparison.Ordinal);
        Assert.Contains("switch back to your own OBS any time in Settings", offer.Message, StringComparison.Ordinal);
        Assert.Equal("Set it up", offer.ActionText);
    }

    [Theory]
    [InlineData("live")]
    [InlineData("first run")]
    [InlineData("chose built-in")]
    [InlineData("chose own OBS")]
    [InlineData("not now")]
    [InlineData("what's new showing")]
    public void OfferStaysAwayWhenItIsNotTheRightMoment(string situation)
    {
        var settings = Upgraded();
        var live = false;
        switch (situation)
        {
            case "live": live = true; break;
            case "first run": settings.FirstRunCompleted = false; break;
            case "chose built-in": settings.VideoEngine = VideoEngineKind.BuiltIn; break;
            case "chose own OBS": settings.VideoEngine = VideoEngineKind.OwnObs; break;
            case "not now": settings.BuiltInEngine.SetupOfferDismissed = true; break;
            case "what's new showing": settings.Obs.BackgroundObsNoticeShown = false; break;
        }

        Assert.Null(VideoEnginePresenter.EngineOffer(settings, live));
    }

    // ---------- Setup intro ----------

    [Fact]
    public void SetupOffersToCopyHerScenesAndSwitch()
    {
        var intro = VideoEnginePresenter.SetupIntro(Found(), Upgraded(), NoEngine(), engineHasScenes: false, live: false);

        Assert.Equal("Stream without OBS", intro.Title);
        Assert.Contains("“Untitled”, with 2 scenes and 5 sources.", intro.Message, StringComparison.Ordinal);
        Assert.Equal(3, intro.Steps.Count);
        Assert.StartsWith("Download Stream Studio's video engine", intro.Steps[0], StringComparison.Ordinal);
        Assert.Contains("Your OBS stays exactly as it is.", intro.Steps[1], StringComparison.Ordinal);
        Assert.Null(intro.Warning);
        Assert.Equal(new EngineSetupButton(EngineSetupAction.CopyAndSwitch, "Copy my scenes and switch"), intro.Primary);
        Assert.Equal(new EngineSetupButton(EngineSetupAction.SwitchOnly, "Start fresh instead"), intro.Secondary);
        Assert.Null(intro.DisabledReason);
    }

    [Fact]
    public void SetupWarnsBeforeReplacingScenesTheEngineAlreadyHas()
    {
        var intro = VideoEnginePresenter.SetupIntro(Found(), Upgraded(), ReadyTools(), engineHasScenes: true, live: false);

        Assert.Equal(2, intro.Steps.Count);
        Assert.DoesNotContain(intro.Steps, s => s.Contains("Download", StringComparison.Ordinal));
        Assert.NotNull(intro.Warning);
        Assert.Contains("A backup copy is kept.", intro.Warning, StringComparison.Ordinal);
        Assert.Equal("Switch without copying", intro.Secondary?.Text);
    }

    [Theory]
    [InlineData(false, "Copy your scenes from OBS", "Copy my scenes")]
    [InlineData(true, "Copy your scenes from OBS again", "Copy them again")]
    public void SetupOnTheBuiltInEngineOnlyCopies(bool copiedBefore, string title, string button)
    {
        var settings = Upgraded();
        settings.VideoEngine = VideoEngineKind.BuiltIn;
        settings.BuiltInEngine.ImportedFromObsAt = copiedBefore ? Now : null;

        var intro = VideoEnginePresenter.SetupIntro(Found(), settings, ReadyTools(), engineHasScenes: true, live: false);

        Assert.Equal(title, intro.Title);
        Assert.Equal(new EngineSetupButton(EngineSetupAction.CopyAndSwitch, button), intro.Primary);
        Assert.Null(intro.Secondary);
        Assert.NotNull(intro.Warning);
        Assert.Equal("Restart the video engine with your scenes.", intro.Steps[^1]);
    }

    [Fact]
    public void SetupWithoutObsScenesStartsFresh()
    {
        var intro = VideoEnginePresenter.SetupIntro(ObsImportAvailability.NotFound("Stream Studio couldn't find OBS's settings on this PC."), Upgraded(), NoEngine(), engineHasScenes: false, live: false);

        Assert.Equal("Stream without OBS", intro.Title);
        Assert.StartsWith("Stream Studio couldn't find OBS's settings on this PC. You can start fresh", intro.Message, StringComparison.Ordinal);
        Assert.Equal(new EngineSetupButton(EngineSetupAction.SwitchOnly, "Start fresh"), intro.Primary);
        Assert.Null(intro.Secondary);
        Assert.Equal(3, intro.Steps.Count);
    }

    [Fact]
    public void SetupWithoutObsScenesKeepsScenesTheEngineAlreadyHas()
    {
        var intro = VideoEnginePresenter.SetupIntro(ObsImportAvailability.NotFound(" "), Upgraded(), ReadyTools(), engineHasScenes: true, live: false);

        Assert.StartsWith("Stream Studio couldn't find OBS's scenes on this PC.", intro.Message, StringComparison.Ordinal);
        Assert.Equal(new EngineSetupButton(EngineSetupAction.SwitchOnly, "Switch to the built-in engine"), intro.Primary);
        Assert.Equal(2, intro.Steps.Count);
    }

    [Fact]
    public void SetupOnTheBuiltInEngineWithoutObsScenesHasNothingToDo()
    {
        var settings = Upgraded();
        settings.VideoEngine = VideoEngineKind.BuiltIn;

        var intro = VideoEnginePresenter.SetupIntro(ObsImportAvailability.NotFound("OBS on this PC doesn't have any scenes to copy."), settings, ReadyTools(), engineHasScenes: true, live: true);

        Assert.Equal("No OBS scenes to copy", intro.Title);
        Assert.Equal("OBS on this PC doesn't have any scenes to copy. Add your camera, screen and sound in Studio instead.", intro.Message);
        Assert.Empty(intro.Steps);
        Assert.Null(intro.Primary);
        Assert.Null(intro.Secondary);
        Assert.Null(intro.DisabledReason);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void SetupWaitsUntilSheStopsStreaming(bool found, bool builtIn)
    {
        var settings = Upgraded();
        if (builtIn) settings.VideoEngine = VideoEngineKind.BuiltIn;
        var availability = found ? Found() : ObsImportAvailability.NotFound("Stream Studio couldn't find OBS's settings on this PC.");

        var intro = VideoEnginePresenter.SetupIntro(availability, settings, ReadyTools(), engineHasScenes: false, live: true);

        Assert.NotNull(intro.Primary);
        Assert.Equal(VideoEnginePresenter.SetupWhileLive, intro.DisabledReason);
    }

    [Fact]
    public void SetupCountsInPlainEnglish()
    {
        var intro = VideoEnginePresenter.SetupIntro(new ObsImportAvailability(true, "Main", 1, 1, null), Upgraded(), ReadyTools(), engineHasScenes: false, live: false);

        Assert.Contains("“Main”, with 1 scene and 1 source.", intro.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "with the scenes it had before")]
    [InlineData(false, "Add your camera, screen and sound in Studio.")]
    public void SwitchingWithoutCopyingSaysWhatSheHas(bool engineHasScenes, string expected)
    {
        Assert.Contains(expected, VideoEnginePresenter.Switched(engineHasScenes), StringComparison.Ordinal);
    }

    [Fact]
    public void StepsNameTheButtonTheyBelongTo()
    {
        var button = new EngineSetupButton(EngineSetupAction.CopyAndSwitch, "Copy my scenes and switch");

        Assert.Equal("What happens when you press “Copy my scenes and switch”:", VideoEnginePresenter.StepsLead(button));
    }

    [Fact]
    public void SetupWordsFollowTheButtonShePressed()
    {
        Assert.Equal("Copying your scenes from OBS", VideoEnginePresenter.WorkingTitle(EngineSetupAction.CopyAndSwitch));
        Assert.Equal("Switching to the built-in engine", VideoEnginePresenter.WorkingTitle(EngineSetupAction.SwitchOnly));
        Assert.Equal("Your scenes weren't copied", VideoEnginePresenter.FailedTitle(EngineSetupAction.CopyAndSwitch));
        Assert.Equal("Stream Studio didn't switch", VideoEnginePresenter.FailedTitle(EngineSetupAction.SwitchOnly));
        Assert.Contains("couldn't copy your scenes. Nothing was changed.", VideoEnginePresenter.Failed(EngineSetupAction.CopyAndSwitch), StringComparison.Ordinal);
        Assert.Contains("couldn't switch to its video engine. Nothing was changed.", VideoEnginePresenter.Failed(EngineSetupAction.SwitchOnly), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(EngineSetupAction.CopyAndSwitch, false, "Your scenes were copied, and Stream Studio uses its built-in video engine now.")]
    [InlineData(EngineSetupAction.SwitchOnly, true, "Stream Studio switched to its built-in video engine, with the scenes it had before.")]
    [InlineData(EngineSetupAction.SwitchOnly, false, "Stream Studio switched to its built-in video engine. Add your camera, screen and sound in Studio.")]
    public void SetupThatFinishedAfterSheLeftSaysWhatHappened(EngineSetupAction action, bool engineHadScenes, string expected)
    {
        Assert.Equal(expected, VideoEnginePresenter.FinishedElsewhere(action, engineHadScenes));
    }

    // ---------- Welcome ----------

    [Theory]
    [InlineData(null)]
    [InlineData(VideoEngineKind.OwnObs)]
    public void WelcomeSaysNothingAboutScenesWithHerOwnObs(VideoEngineKind? chosen)
    {
        var settings = Upgraded();
        settings.VideoEngine = chosen;

        Assert.Null(VideoEnginePresenter.WelcomeNote(settings, Found()));
    }

    [Fact]
    public void WelcomeImportOfferIsRenderedByTheWelcomePage()
    {
        Assert.Null(VideoEnginePresenter.WelcomeNote(BuiltIn(), Found()));
    }

    [Fact]
    public void WelcomeSaysWhenHerScenesWereCopied()
    {
        var note = VideoEnginePresenter.WelcomeNote(BuiltIn(Now), Found(), Invariant, TimeZoneInfo.Utc);

        Assert.NotNull(note);
        Assert.True(note.Copied);
        Assert.Equal("Your scenes were copied on Sunday, 04 October 2026.", note.Text);
        Assert.Equal("See what was copied", note.ActionText);
    }

    [Fact]
    public void WelcomeWaitsWhileItLooksForObsScenes()
    {
        Assert.Null(VideoEnginePresenter.WelcomeNote(BuiltIn(), obsScenes: null));
    }

    [Fact]
    public void WelcomeWithoutObsScenesPointsToStudio()
    {
        var note = VideoEnginePresenter.WelcomeNote(BuiltIn(), ObsImportAvailability.NotFound("OBS isn't on this PC."));

        Assert.NotNull(note);
        Assert.False(note.Copied);
        Assert.Null(note.ActionText);
        Assert.Equal("You'll add your camera, screen and sound in Studio after setup.", note.Text);
    }

    // ---------- Report ----------

    [Fact]
    public void ReportGroupsNotesByWhatSheNeedsToDo()
    {
        var report = Report(
            new ObsImportNote(ObsImportNoteKind.NotImported, "The “Move” filter isn't part of Stream Studio."),
            new ObsImportNote(ObsImportNoteKind.Action, "Camera not found: pick your camera for “Webcam” in Studio."),
            new ObsImportNote(ObsImportNoteKind.Changed, "Push-to-talk is off."),
            new ObsImportNote(ObsImportNoteKind.Action, "  Pick the window for “Browser”.  "),
            new ObsImportNote(ObsImportNoteKind.Changed, " "));

        var view = VideoEnginePresenter.Report(report, Invariant, TimeZoneInfo.Utc);

        Assert.Equal("Your scenes are in Stream Studio", view.Title);
        Assert.Equal("Stream Studio copied 2 scenes and 5 sources from “Untitled” and switched to its built-in video engine.", view.Summary);
        Assert.Equal("Picture and quality: 1280×720 at 30 fps, 2500 kbps.", view.Picture);
        Assert.Equal("Copied on Sunday, 04 October 2026.", view.Copied);
        Assert.Equal(new[] { "needs-you", "changed", "not-copied" }, view.Groups.Select(g => g.Id).ToArray());
        Assert.Equal(new[] { "Needs you", "Changed so it works here", "Didn't come across" }, view.Groups.Select(g => g.Title).ToArray());
        Assert.Equal(new[] { "Camera not found: pick your camera for “Webcam” in Studio.", "Pick the window for “Browser”." }, view.Groups[0].Items.ToArray());
        Assert.Equal(new[] { "Push-to-talk is off." }, view.Groups[1].Items.ToArray());
        Assert.Null(view.AllGood);
        Assert.Contains("Your OBS is unchanged.", view.Reassurance, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportSaysWhenEverythingCameAcross()
    {
        var report = Report() with { Picture = null, Scenes = 1, Sources = 1 };

        var view = VideoEnginePresenter.Report(report, Invariant, TimeZoneInfo.Utc);

        Assert.Empty(view.Groups);
        Assert.Equal("Everything came across as it was.", view.AllGood);
        Assert.Null(view.Picture);
        Assert.Equal("Stream Studio copied 1 scene and 1 source from “Untitled” and switched to its built-in video engine.", view.Summary);
    }

    [Fact]
    public void ReportDateIsHerLocalDay()
    {
        var plusTwo = TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2");
        var report = Report() with { ImportedAt = new DateTimeOffset(2026, 10, 4, 23, 30, 0, TimeSpan.Zero) };

        Assert.Equal("Copied on Monday, 05 October 2026.", VideoEnginePresenter.Report(report, Invariant, plusTwo).Copied);
    }

    // ---------- Settings card ----------

    [Theory]
    [InlineData(null)]
    [InlineData(VideoEngineKind.OwnObs)]
    public void CardWithHerOwnObsShowsNoEngineStatus(VideoEngineKind? chosen)
    {
        var settings = Upgraded();
        settings.VideoEngine = chosen;

        var card = VideoEnginePresenter.Card(settings, Running(), Connected(), ReadyTools(), hasReport: true, live: false, Invariant, TimeZoneInfo.Utc);

        Assert.Equal(VideoEngineKind.OwnObs, card.Selected);
        Assert.Null(card.Status);
        Assert.Null(card.Details);
        Assert.Null(card.Copied);
        Assert.False(card.CanSeeReport);
        Assert.Equal("Copy my scenes from OBS", card.CopyText);
        Assert.Null(card.LockedReason);
    }

    [Fact]
    public void CardOnTheBuiltInEngineSaysHowItIsDoing()
    {
        var settings = BuiltIn(copiedAt: Now);

        var card = VideoEnginePresenter.Card(settings, Running() with { VideoEncoder = "obs_nvenc_h264_tex" }, Connected(), ReadyTools(), hasReport: true, live: false, Invariant, TimeZoneInfo.Utc);

        Assert.Equal(VideoEngineKind.BuiltIn, card.Selected);
        Assert.Equal("Ready", card.Status);
        Assert.Equal(StudioTone.Ok, card.Tone);
        Assert.Equal("Video engine 32.2.2. Makes the video with your NVIDIA graphics card (NVENC).", card.Details);
        Assert.Equal("Your scenes were copied on Sunday, 04 October 2026.", card.Copied);
        Assert.Equal("Copy my scenes from OBS again", card.CopyText);
        Assert.True(card.CanSeeReport);
    }

    [Fact]
    public void CardNamesTheProcessorWhenThereIsNoNvidiaCard()
    {
        var card = VideoEnginePresenter.Card(BuiltIn(), Running() with { VideoEncoder = "obs_x264", ObsVersion = null }, Connected(), ReadyTools(), hasReport: false, live: false);

        Assert.Equal("Video engine 32.2.2. Makes the video with your processor (x264).", card.Details);
        Assert.Null(card.Copied);
        Assert.Equal("Copy my scenes from OBS", card.CopyText);
        Assert.False(card.CanSeeReport);
    }

    [Fact]
    public void CardExplainsProblems()
    {
        var failedDownload = ReadyTools() with { EngineState = ToolsState.Failed, EngineError = "The download didn't match its pinned SHA-256." };
        var download = VideoEnginePresenter.Card(BuiltIn(), BuiltInEngineStatus.Off, Connected(), failedDownload, hasReport: false, live: false);
        Assert.Equal("Not downloaded", download.Status);
        Assert.Equal(StudioTone.Error, download.Tone);
        Assert.Equal("The download didn't match its pinned SHA-256.", download.Details);

        var failed = VideoEnginePresenter.Card(BuiltIn(), new BuiltInEngineStatus(BuiltInEngineState.Failed, "It stopped several times in a row."), Connected(), ReadyTools(), hasReport: false, live: false);
        Assert.Equal("Not working", failed.Status);
        Assert.Equal(StudioTone.Error, failed.Tone);
        Assert.Equal("It stopped several times in a row.", failed.Details);

        var starting = VideoEnginePresenter.Card(BuiltIn(), new BuiltInEngineStatus(BuiltInEngineState.Starting, null), Connected(), ReadyTools(), hasReport: false, live: false);
        Assert.Equal("Starting", starting.Status);
        Assert.Equal(StudioTone.Busy, starting.Tone);
    }

    [Fact]
    public void CardIsLockedWhileLive()
    {
        Assert.Equal(VideoEnginePresenter.LockedWhileLive, VideoEnginePresenter.Card(BuiltIn(), Running(), Connected(), ReadyTools(), hasReport: false, live: true).LockedReason);
        Assert.Equal(VideoEnginePresenter.LockedWhileLive, VideoEnginePresenter.Card(Upgraded(), Running(), Connected(), ReadyTools(), hasReport: false, live: true).LockedReason);
    }

    [Fact]
    public void GoingBackToHerOwnObsAsksFirst()
    {
        var ask = VideoEnginePresenter.SwitchToOwnObs(live: false);
        Assert.True(ask.CanConfirm);
        Assert.Equal("Use my own OBS", ask.ConfirmText);
        Assert.Contains("Your scenes in Stream Studio are kept", ask.Message, StringComparison.Ordinal);

        var live = VideoEnginePresenter.SwitchToOwnObs(live: true);
        Assert.False(live.CanConfirm);
        Assert.Equal(VideoEnginePresenter.LockedWhileLive, live.Message);
    }

    // ---------- Notices ----------

    [Fact]
    public void BannerShowsTheNewestNoticesFirst()
    {
        var notices = new[]
        {
            Notice(EngineNoticeLevel.Warning, "one", 1),
            Notice(EngineNoticeLevel.Info, "two", 2),
            Notice(EngineNoticeLevel.Error, "three", 3),
            Notice(EngineNoticeLevel.Warning, "four", 4),
            Notice(EngineNoticeLevel.Warning, "four", 4),
        };

        var views = VideoEnginePresenter.Notices(notices, dismissedAt: null);

        Assert.Equal(new[] { "four", "three", "two" }, views.Select(v => v.Text).ToArray());
    }

    [Fact]
    public void BannerForgetsNoticesSheDismissed()
    {
        var notices = new[] { Notice(EngineNoticeLevel.Warning, "old", 1), Notice(EngineNoticeLevel.Error, "new", 3), Notice(EngineNoticeLevel.Info, " ", 4) };

        var views = VideoEnginePresenter.Notices(notices, dismissedAt: Now.AddSeconds(2));

        Assert.Equal("new", Assert.Single(views).Text);
        Assert.Empty(VideoEnginePresenter.Notices(notices, Now.AddSeconds(3)));
    }

    [Theory]
    [InlineData(EngineNoticeLevel.Error, "ss-problem", "alert", StudioTone.Error)]
    [InlineData(EngineNoticeLevel.Warning, "ss-warning", "status", StudioTone.Warning)]
    [InlineData(EngineNoticeLevel.Info, "ss-note", "status", StudioTone.Neutral)]
    public void NoticesLookLikeOtherMessages(EngineNoticeLevel level, string css, string role, StudioTone tone)
    {
        var view = VideoEnginePresenter.View(Notice(level, "The video engine stopped unexpectedly and was restarted.", 1));

        Assert.Equal(css, view.CssClass);
        Assert.Equal(role, view.Role);
        Assert.Equal(tone, view.Tone);
        Assert.Equal(Now.AddSeconds(1), view.At);
    }

    [Theory]
    [InlineData(EngineNoticeLevel.Error, "It stopped.", true)]
    [InlineData(EngineNoticeLevel.Warning, "It stopped.", true)]
    [InlineData(EngineNoticeLevel.Info, "It's back.", false)]
    [InlineData(EngineNoticeLevel.Error, " ", false)]
    public void OnlyProblemsGetATrayBalloon(EngineNoticeLevel level, string message, bool expected)
    {
        Assert.Equal(expected, VideoEnginePresenter.WorthABalloon(new EngineNotice(level, message, Now)));
    }

    [Fact]
    public void BalloonTitlesSayHowUrgentItIs()
    {
        Assert.Equal("The video engine needs you", VideoEnginePresenter.BalloonTitle(EngineNoticeLevel.Error));
        Assert.Equal("Video engine", VideoEnginePresenter.BalloonTitle(EngineNoticeLevel.Warning));
    }

    [Fact]
    public void BannerIsEmptyWhileTheEngineRunsQuietly()
    {
        var banner = VideoEnginePresenter.Banner(Running(), [], dismissedAt: null);

        Assert.True(banner.IsEmpty);
        Assert.Null(banner.Restarting);
        Assert.Null(banner.Failed);
    }

    [Fact]
    public void BannerSaysWhileTheEngineStartsAgain()
    {
        var restarting = new BuiltInEngineStatus(BuiltInEngineState.Restarting, " The video engine stopped unexpectedly. Starting it again… ");

        var banner = VideoEnginePresenter.Banner(restarting, [], dismissedAt: null);

        Assert.False(banner.IsEmpty);
        Assert.Equal("The video engine stopped unexpectedly. Starting it again…", banner.Restarting);
        Assert.Equal("The video engine stopped. Starting it again…", VideoEnginePresenter.Restarting(restarting with { Message = null }));
    }

    [Fact]
    public void BannerKeepsAFailureUntilItIsOverAndDoesNotRepeatIt()
    {
        const string GaveUp = "The video engine stopped. It keeps happening, so Stream Studio stopped trying. Press Try again, or restart your PC if it keeps happening.";
        var failed = new BuiltInEngineStatus(BuiltInEngineState.Failed, GaveUp);
        var notices = new[]
        {
            Notice(EngineNoticeLevel.Warning, "The video engine stopped unexpectedly and was restarted. Your scenes are back.", 1),
            Notice(EngineNoticeLevel.Error, GaveUp, 2),
        };

        var banner = VideoEnginePresenter.Banner(failed, notices, dismissedAt: Now.AddSeconds(5));
        var undismissed = VideoEnginePresenter.Banner(failed, notices, dismissedAt: null);

        Assert.Equal(GaveUp, banner.Failed);
        Assert.Empty(banner.Notices);
        Assert.Equal(new[] { "The video engine stopped unexpectedly and was restarted. Your scenes are back." }, undismissed.Notices.Select(n => n.Text).ToArray());
        Assert.Contains("Try again", VideoEnginePresenter.Banner(failed with { Message = " " }, [], null).Failed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "0 scenes")]
    [InlineData(1, "1 scene")]
    [InlineData(12, "12 scenes")]
    public void CountsArePlain(int count, string expected) => Assert.Equal(expected, VideoEnginePresenter.Count(count, "scene"));

    [Fact]
    public void ToolsWithHerOwnObsNameOnlyTheRelay()
    {
        Assert.Equal("Ready — MediaMTX mediamtx, FFmpeg ffmpeg", VideoEnginePresenter.ToolsSummary(NoEngine(), builtIn: false));
        Assert.Equal("Ready — MediaMTX mediamtx, FFmpeg ffmpeg (your FFmpeg)", VideoEnginePresenter.ToolsSummary(ReadyTools() with { UsingCustomFfmpeg = true }, builtIn: false));
        Assert.Equal("The download failed.", VideoEnginePresenter.ToolsSummary(new ToolsStatus(ToolsState.Failed, null, null, false, " The download failed. "), builtIn: false));
        Assert.Equal("MediaMTX and FFmpeg aren't downloaded yet.", VideoEnginePresenter.ToolsSummary(new ToolsStatus(ToolsState.NotInstalled, null, null, false, null), builtIn: false));
    }

    [Fact]
    public void ToolsOnTheBuiltInEngineIncludeTheEngine()
    {
        var nothing = new ToolsStatus(ToolsState.NotInstalled, null, null, false, null);

        Assert.Equal("Ready — video engine 32.2.2, MediaMTX mediamtx, FFmpeg ffmpeg", VideoEnginePresenter.ToolsSummary(ReadyTools(), builtIn: true));
        Assert.Equal("MediaMTX and FFmpeg are ready. The video engine isn't downloaded yet.", VideoEnginePresenter.ToolsSummary(NoEngine(), builtIn: true));
        Assert.Equal("The video engine, MediaMTX and FFmpeg aren't downloaded yet.", VideoEnginePresenter.ToolsSummary(nothing, builtIn: true));
        Assert.Equal("Downloading…", VideoEnginePresenter.ToolsSummary(NoEngine() with { EngineState = ToolsState.Installing }, builtIn: true));
        Assert.Equal("Downloading…", VideoEnginePresenter.ToolsSummary(nothing with { State = ToolsState.Installing }, builtIn: true));
        Assert.Equal("Relay tools failed.", VideoEnginePresenter.ToolsSummary(nothing with { State = ToolsState.Failed, Error = "Relay tools failed.", EngineState = ToolsState.Failed, EngineError = "Engine failed." }, builtIn: true));
        Assert.Equal("Engine failed.", VideoEnginePresenter.ToolsSummary(NoEngine() with { EngineState = ToolsState.Failed, EngineError = "Engine failed." }, builtIn: true));
        Assert.Equal("MediaMTX and FFmpeg are ready. The video engine isn't downloaded yet.", VideoEnginePresenter.ToolsSummary(NoEngine() with { EngineState = ToolsState.Failed, EngineError = " " }, builtIn: true));
    }

    // ---------- Helpers ----------

    private static AppSettings Upgraded()
    {
        var settings = new AppSettings { FirstRunCompleted = true };
        settings.Obs.BackgroundObsNoticeShown = true;
        return settings;
    }

    private static AppSettings BuiltIn(DateTimeOffset? copiedAt = null)
    {
        var settings = Upgraded();
        settings.VideoEngine = VideoEngineKind.BuiltIn;
        settings.BuiltInEngine.ImportedFromObsAt = copiedAt;
        return settings;
    }

    private static ObsImportAvailability Found() => new(true, "Untitled", 2, 5, null);

    private static ObsImportReport Report(params ObsImportNote[] notes) => new("Untitled", 2, 5, "1280×720 at 30 fps, 2500 kbps", notes, Now, null);

    private static ToolsStatus ReadyTools() => new(ToolsState.Ready, "mediamtx", "ffmpeg", false, null) { EngineState = ToolsState.Ready, EngineVersion = "32.2.2" };

    private static ToolsStatus NoEngine() => ReadyTools() with { EngineState = ToolsState.NotInstalled, EngineVersion = null };

    private static BuiltInEngineStatus Running() => new(BuiltInEngineState.Running, null) { ObsVersion = "32.2.2" };

    private static ObsStatus Connected() => new(ObsConnectionState.Connected, null, null, null, false, null, null, null, null, null) { BuiltInEngine = true };

    private static EngineNotice Notice(EngineNoticeLevel level, string message, int second) => new(level, message, Now.AddSeconds(second));
}
