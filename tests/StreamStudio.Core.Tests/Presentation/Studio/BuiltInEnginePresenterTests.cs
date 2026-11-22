using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Presentation.Studio;

/// <summary>Studio and Go Live when Stream Studio makes the picture with its built-in video engine: nothing waits for, or mentions, OBS.</summary>
public sealed class BuiltInEnginePresenterTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 4, 18, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(ToolsState.Installing, BuiltInEngineState.Off, RelayPhase.WaitingForObs, "Downloading…", "busy")]
    [InlineData(ToolsState.NotInstalled, BuiltInEngineState.Off, RelayPhase.WaitingForObs, "Setup needed", "setup")]
    [InlineData(ToolsState.Failed, BuiltInEngineState.Off, RelayPhase.WaitingForObs, "Setup needed", "setup")]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Failed, RelayPhase.WaitingForObs, "Needs attention", "problem")]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Starting, RelayPhase.WaitingForObs, "Getting ready…", "busy")]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Restarting, RelayPhase.WaitingForObs, "Getting ready…", "busy")]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Running, RelayPhase.Starting, "Getting ready…", "busy")]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Running, RelayPhase.WaitingForObs, "Ready", "ready")]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Running, RelayPhase.Stopped, "Ready", "ready")]
    public void NavPillNeverWaitsForObs(ToolsState engineDownload, BuiltInEngineState engineState, RelayPhase phase, string text, string css)
    {
        var relay = new RelayStatus(phase, null, null, [], null, []);
        var tools = ReadyTools() with { EngineState = engineDownload };

        var pill = StudioPresenter.NavPill(relay, tools, TimeProvider.System, new BuiltInEngineStatus(engineState, null));

        Assert.Equal(text, pill.Text);
        Assert.Equal(css, pill.CssClass);
        Assert.DoesNotContain("OBS", pill.AccessibleText, StringComparison.Ordinal);
    }

    [Fact]
    public void NavPillStillSaysLiveAndKeepsOwnObsWording()
    {
        var live = new RelayStatus(RelayPhase.Live, Now.AddMinutes(-3), null, [Destination(DestinationPhase.Live, Now.AddMinutes(-3))], null, []);
        Assert.Equal("● Live on 1 of 1", StudioPresenter.NavPill(live, ReadyTools(), TimeProvider.System, new BuiltInEngineStatus(BuiltInEngineState.Running, null)).Text);

        var waiting = new RelayStatus(RelayPhase.WaitingForObs, null, null, [], null, []);
        Assert.Equal("Waiting for OBS", StudioPresenter.NavPill(waiting, ReadyTools(), TimeProvider.System).Text);
    }

    [Fact]
    public void LiveBadgeIsCalmWhileTheEngineIsReady()
    {
        var waiting = new RelayStatus(RelayPhase.WaitingForObs, null, null, [], null, []);

        var badge = StudioPresenter.LiveBadge(waiting, builtInEngine: true);

        Assert.Equal("Not live", badge.Text);
        Assert.Equal(StudioTone.Neutral, badge.Tone);
        Assert.Equal("Only you can see this until you go live.", badge.Detail);
        Assert.Equal(StudioTone.Busy, StudioPresenter.LiveBadge(waiting).Tone);
    }

    [Fact]
    public void SceneTilesAndStudioModeNoteDontMentionObs()
    {
        var state = ObsStudioState.Disconnected("Overlay") with { ProgramScene = "Program", PreviewScene = "Preview", StudioMode = true };

        Assert.Equal("In preview", StudioPresenter.SceneTileStatus(state, "Preview", false, builtInEngine: true));
        var note = StudioPresenter.StudioModeNote(state, builtInEngine: true);
        Assert.DoesNotContain("OBS", note, StringComparison.Ordinal);
        Assert.Null(StudioPresenter.StudioModeNote(state with { StudioMode = false }, builtInEngine: true));

        // A click only selects a scene now, so the note names the button that switches.
        foreach (var text in new[] { note, StudioPresenter.StudioModeNote(state) })
        {
            Assert.Contains("“Show to viewers”", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Clicking a scene", text, StringComparison.Ordinal);
        }
    }

    public static TheoryData<BuiltInEngineState, string?, ObsConnectionState, ToolsState, string?, ObsBannerAction> BannerCases => new()
    {
        { BuiltInEngineState.Running, null, ObsConnectionState.Connected, ToolsState.Ready, null, ObsBannerAction.None },
        { BuiltInEngineState.Off, "The video engine isn't downloaded yet.", ObsConnectionState.Disconnected, ToolsState.Installing, "Downloading the video engine…", ObsBannerAction.None },
        { BuiltInEngineState.Off, "The video engine isn't downloaded yet.", ObsConnectionState.Disconnected, ToolsState.NotInstalled, "Download the video engine", ObsBannerAction.OpenSetup },
        { BuiltInEngineState.Off, "Bad download.", ObsConnectionState.Disconnected, ToolsState.Failed, "The video engine couldn't be downloaded", ObsBannerAction.OpenSetup },
        { BuiltInEngineState.Starting, "Starting the video engine…", ObsConnectionState.Connecting, ToolsState.Ready, "Starting the video engine…", ObsBannerAction.None },
        { BuiltInEngineState.Running, null, ObsConnectionState.Connecting, ToolsState.Ready, "Loading your scenes…", ObsBannerAction.None },
        { BuiltInEngineState.Restarting, "Restarting the video engine…", ObsConnectionState.Disconnected, ToolsState.Ready, "Restarting the video engine…", ObsBannerAction.None },
        { BuiltInEngineState.Failed, "It keeps stopping.", ObsConnectionState.Disconnected, ToolsState.Ready, "The video engine isn't working", ObsBannerAction.RetryEngine },
        { BuiltInEngineState.Stopping, "Closing the video engine…", ObsConnectionState.Disconnected, ToolsState.Ready, "Closing the video engine…", ObsBannerAction.None },
        { BuiltInEngineState.Off, "Repairing the video engine…", ObsConnectionState.Disconnected, ToolsState.Ready, "Repairing the video engine…", ObsBannerAction.None },
        { BuiltInEngineState.Off, null, ObsConnectionState.Disconnected, ToolsState.Ready, "Starting the video engine…", ObsBannerAction.None },
    };

    [Theory]
    [MemberData(nameof(BannerCases))]
    public void EngineBannerTruthTable(BuiltInEngineState state, string? message, ObsConnectionState connection, ToolsState download, string? title, ObsBannerAction action)
    {
        var tools = ReadyTools() with { EngineState = download, EngineError = download == ToolsState.Failed ? "Bad download." : null };

        var banner = StudioPresenter.EngineBanner(new BuiltInEngineStatus(state, message), EngineStatus(connection), tools);

        Assert.Equal(title, banner?.Title);
        if (banner is null) return;
        Assert.Equal(action, banner.Action);
        Assert.Equal(action == ObsBannerAction.None, banner.ActionText is null);
        Assert.DoesNotContain("OBS", banner.Title + banner.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EngineBannerExplainsRestartsWithoutRepeatingTheTitle()
    {
        var plain = StudioPresenter.EngineBanner(new BuiltInEngineStatus(BuiltInEngineState.Restarting, "Restarting the video engine…"), EngineStatus(ObsConnectionState.Disconnected), ReadyTools());
        Assert.Equal("It stopped unexpectedly. Your scenes come back in a few seconds.", plain?.Message);

        var reason = StudioPresenter.EngineBanner(new BuiltInEngineStatus(BuiltInEngineState.Restarting, "The video engine stopped unexpectedly. Starting it again…"), EngineStatus(ObsConnectionState.Disconnected), ReadyTools());
        Assert.Equal("The video engine stopped unexpectedly. Starting it again…", reason?.Message);
        Assert.Equal(StudioTone.Warning, reason?.Tone);
    }

    [Theory]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Running, ObsConnectionState.Connected, "Video engine: Ready", "connected")]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Running, ObsConnectionState.Connecting, "Video engine: Starting", "idle")]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Restarting, ObsConnectionState.Disconnected, "Video engine: Restarting", "problem")]
    [InlineData(ToolsState.Ready, BuiltInEngineState.Failed, ObsConnectionState.Disconnected, "Video engine: Not working", "problem")]
    [InlineData(ToolsState.Installing, BuiltInEngineState.Off, ObsConnectionState.Disconnected, "Video engine: Downloading", "idle")]
    [InlineData(ToolsState.NotInstalled, BuiltInEngineState.Off, ObsConnectionState.Disconnected, "Video engine: Not downloaded", "idle")]
    public void EnginePillSaysWhatTheEngineIsDoing(ToolsState download, BuiltInEngineState state, ObsConnectionState connection, string text, string css)
    {
        var pill = StudioPresenter.EnginePill(new BuiltInEngineStatus(state, null), EngineStatus(connection), ReadyTools() with { EngineState = download });

        Assert.Equal(text, pill.Text);
        Assert.Equal(css, pill.CssClass);
        Assert.Equal(text + ". Open Studio.", pill.AccessibleText);
    }

    [Fact]
    public void RemoveConfirmationsDontMentionObs()
    {
        var camera = new ObsSceneItem(1, "Camera", "dshow_input", ObsSourceKind.Camera, 0, true, false, false, ObsTransform.Identity);
        var picture = new ObsSceneItem(2, "Logo", "image_source", ObsSourceKind.Picture, 1, true, false, false, ObsTransform.Identity);
        var state = ObsStudioState.Disconnected("Overlay") with
        {
            ProgramScene = "Live",
            Scenes = [new ObsScene("Live", 0, [camera]), new ObsScene("Break", 1, [camera, picture])],
        };

        var scene = StudioPresenter.RemoveScene(state, "Break", builtInEngine: true);
        Assert.Equal("The scene \"Break\" will be deleted. \"Logo\" is only in this scene, so it's deleted too. You can undo this straight after.", scene.Message);
        Assert.Contains("OBS deletes it too", StudioPresenter.RemoveScene(state, "Break").Message, StringComparison.Ordinal);

        var item = StudioPresenter.RemoveItem(state, "Break", picture, builtInEngine: true);
        Assert.Equal("It's taken out of \"Break\". No other scene uses it, so it's deleted. You can undo this straight after.", item.Message);
    }

    [Fact]
    public void SourceTypesExplainWhatTheEngineCantDo()
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal) { "dshow_input", "monitor_capture", "window_capture", "image_source", "ffmpeg_source", "text_gdiplus", "browser_source", "wasapi_input_capture", "wasapi_output_capture" };

        var types = StudioPresenter.SourceTypes(kinds, builtInEngine: true);

        var game = types.Single(t => t.Type == ObsNewSourceType.Game);
        Assert.False(game.Available);
        Assert.Equal("Game capture didn't start this time. Restarting Stream Studio usually fixes this.", game.UnavailableReason);
        Assert.True(types.Single(t => t.Type == ObsNewSourceType.Screen).Available);
        Assert.False(types.Single(t => t.Type == ObsNewSourceType.AppAudio).Available);
        Assert.All(types, t => Assert.DoesNotContain("OBS", t.UnavailableReason ?? string.Empty, StringComparison.Ordinal));
        Assert.True(types.Single(t => t.Type == ObsNewSourceType.Camera).Available);
    }

    [Fact]
    public void QualityPlanForTheEngineHasNoBackupOrClosingButKeepsTheTwitchNote()
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), true, "obs_nvenc_h264_tex", "CBR", 2500, 2, false, "32.2.2");
        var plan = ObsQuality.Plan(info, ObsQualityPreset.Recommended);

        var view = StudioPresenter.QualityPlan(plan, obsRunning: true, builtInEngine: true);

        Assert.Equal("Use Recommended?", view.Title);
        Assert.StartsWith("Stream Studio will send 1080p · 30 fps · 6000 kbps", view.Intro, StringComparison.Ordinal);
        Assert.Contains("Bitrate: 2500 kbps → 6000 kbps", view.Changes);
        Assert.Single(view.Notes);
        Assert.Contains("same or better quality", view.Notes[0], StringComparison.Ordinal);
        Assert.Equal("Apply", view.ConfirmText);
        Assert.False(view.ClosesObs);

        var same = StudioPresenter.QualityPlan(ObsQuality.Plan(info with { BitrateKbps = 6000 }, ObsQualityPreset.Recommended), true, builtInEngine: true);
        Assert.Equal("Stream Studio already uses these settings.", same.Intro);
    }

    [Fact]
    public void SharpAndSmoothOnTheGraphicsCardSaysOnlyTheTwitchNote()
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), true, "obs_nvenc_h264_tex", "CBR", 6000, 2, false, "32.2.2");

        var view = StudioPresenter.QualityPlan(ObsQuality.Plan(info, ObsQualityPreset.SharpSmooth), obsRunning: false, builtInEngine: true);

        Assert.Equal("Use Sharp and smooth?", view.Title);
        Assert.StartsWith("Stream Studio will send 1080p · 60 fps · 6000 kbps", view.Intro, StringComparison.Ordinal);
        Assert.Equal(["Frames a second: 30 → 60"], view.Changes);
        Assert.Contains("same or better quality", Assert.Single(view.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public void SharpAndSmoothOnTheProcessorSaysPlainlyThePcMayNotKeepUp()
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), true, "obs_x264", "CBR", 6000, 2, false, "32.2.2");

        var view = StudioPresenter.QualityPlan(ObsQuality.Plan(info, ObsQualityPreset.SharpSmooth), obsRunning: false, builtInEngine: true);

        Assert.Equal(2, view.Notes.Count);
        Assert.Equal(
            "Your processor (x264) makes the video, and 1080p at 60 frames a second is a lot of work for it. While you play, your PC may not keep up and the stream can stutter. If it does, pick Recommended or Smooth motion.",
            view.Notes[0]);
        Assert.Contains("same or better quality", view.Notes[1], StringComparison.Ordinal);
        Assert.All(view.Notes, n => Assert.DoesNotContain("OBS", n, StringComparison.Ordinal));

        // Lighter presets are easy for the processor too, so they say nothing more.
        foreach (var preset in new[] { ObsQualityPreset.Recommended, ObsQualityPreset.Smooth, ObsQualityPreset.Light })
        {
            var lighter = StudioPresenter.QualityPlan(ObsQuality.Plan(info, preset), obsRunning: false, builtInEngine: true);
            Assert.DoesNotContain(lighter.Notes, n => n.Contains("x264", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void SharpAndSmoothWithHerOwnObsOnTheProcessorWarnsFirstThenKeepsTheUsualNotes()
    {
        var info = new ObsQualityInfo(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), false, "x264", "CBR", 2500, 0, false, "31.1.0");

        var view = StudioPresenter.QualityPlan(ObsQuality.Plan(info, ObsQualityPreset.SharpSmooth), obsRunning: true);

        Assert.StartsWith("Your processor (x264) makes the video, and 1080p at 60 frames a second", view.Notes[0], StringComparison.Ordinal);
        Assert.Contains(view.Notes, n => n.StartsWith("Stream Studio backs up OBS's settings first.", StringComparison.Ordinal));
        Assert.Contains("same or better quality", view.Notes[^1], StringComparison.Ordinal);
        Assert.True(view.ClosesObs);

        var nvenc = StudioPresenter.QualityPlan(ObsQuality.Plan(info with { EncoderId = "nvenc" }, ObsQualityPreset.SharpSmooth), obsRunning: true);
        Assert.DoesNotContain(nvenc.Notes, n => n.Contains("x264", StringComparison.Ordinal));
    }

    [Fact]
    public void QualityIsBlockedOnlyWhileTheEngineStartsOrSheIsLive()
    {
        var starting = EngineStatus(ObsConnectionState.Connecting);
        Assert.Equal("The video engine is starting. Try again in a moment.", StudioPresenter.QualityDisabledReason(starting, RelayStatus.Initial, localHost: false));
        Assert.Null(StudioPresenter.QualityDisabledReason(EngineStatus(ObsConnectionState.Connected), RelayStatus.Initial, localHost: false));
        Assert.Equal("Stop streaming first. Quality never changes while you're live.", StudioPresenter.QualityDisabledReason(EngineStatus(ObsConnectionState.Connected) with { Streaming = true }, RelayStatus.Initial, localHost: false));
    }

    [Fact]
    public void WhatsNewDoesNotOfferToStopOpeningObs()
    {
        var settings = new AppSettings { FirstRunCompleted = true, VideoEngine = VideoEngineKind.BuiltIn };
        settings.Obs.LaunchObsOnStart = true;

        var view = StudioPresenter.WhatsNew(settings);

        Assert.NotNull(view);
        Assert.False(view.OffersTurnOff);
        Assert.Contains("OBS doesn't need to be open", view.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GoLiveHeaderAndChipsSayReady()
    {
        var waiting = new RelayStatus(RelayPhase.WaitingForObs, null, null, [], null, []);
        var time = TimeProvider.System;
        var twitch = new DestinationSettings { Id = "twitch", DisplayName = "Twitch", Kind = DestinationKind.Twitch, Enabled = true };

        Assert.Equal("Ready to go live", GoLivePresenter.StatusHeader(waiting, time, builtInEngine: true));
        Assert.Equal("Waiting for OBS", GoLivePresenter.StatusHeader(waiting, time));
        Assert.Equal("Ready", GoLivePresenter.DestinationChip(twitch, null, time, builtInEngine: true));
        Assert.Equal("Ready", GoLivePresenter.DestinationChip(twitch, Destination(DestinationPhase.Waiting, null), time, builtInEngine: true));
        Assert.Equal("Waiting for OBS", GoLivePresenter.DestinationChip(twitch, null, time));
    }

    [Theory]
    [InlineData(ToolsState.NotInstalled, ObsConnectionState.Disconnected, PreflightState.Warning, "Download the video engine (one-time download, about 180 MB).")]
    [InlineData(ToolsState.Installing, ObsConnectionState.Disconnected, PreflightState.Info, "Downloading the video engine…")]
    [InlineData(ToolsState.Failed, ObsConnectionState.Disconnected, PreflightState.Error, "Bad download.")]
    [InlineData(ToolsState.Ready, ObsConnectionState.Connecting, PreflightState.Info, "Starting the video engine…")]
    [InlineData(ToolsState.Ready, ObsConnectionState.Connected, PreflightState.Ok, "The video engine is ready.")]
    public void ChecklistAsksAboutTheEngineInsteadOfObs(ToolsState download, ObsConnectionState connection, PreflightState state, string text)
    {
        var settings = new AppSettings { VideoEngine = VideoEngineKind.BuiltIn };
        var tools = ReadyTools() with { EngineState = download, EngineError = download == ToolsState.Failed ? "Bad download." : null };

        var items = GoLivePresenter.BuildChecklist(settings, tools, RelayStatus.Initial, EngineStatus(connection), false, _ => null, Now);

        var engine = Assert.Single(items, i => i.Id == "engine");
        Assert.Equal(state, engine.State);
        Assert.Equal(text, engine.Text);
        Assert.DoesNotContain(items, i => i.Id.StartsWith("obs-", StringComparison.Ordinal));
        Assert.All(items, i => Assert.DoesNotContain("OBS", i.Text + i.ActionText, StringComparison.Ordinal));
        var overlay = Assert.Single(items, i => i.Id == "overlay");
        Assert.Equal("/studio", overlay.ActionRoute);
    }

    [Fact]
    public void ChecklistSaysTheEngineIsSendingOnceTheRelayHasThePicture()
    {
        var live = new RelayStatus(RelayPhase.Live, Now.AddSeconds(-5), new IngestInfo("h264", 1920, 1080, "aac", 10), [], null, []);

        var items = GoLivePresenter.BuildChecklist(new AppSettings { VideoEngine = VideoEngineKind.BuiltIn }, ReadyTools(), live, EngineStatus(ObsConnectionState.Connected) with { OverlayInstalled = true }, false, _ => null, Now);

        Assert.Contains(items, i => i.Id == "engine" && i.Text == "The video engine is sending your picture.");
        Assert.Contains(items, i => i.Id == "overlay" && i.State == PreflightState.Ok);
    }

    [Theory]
    [InlineData(ToolsState.NotInstalled, "Download the video engine first.")]
    [InlineData(ToolsState.Installing, "Wait for the video engine to finish downloading.")]
    [InlineData(ToolsState.Ready, "Turn on a platform and paste its stream key first.")]
    public void GoLiveButtonWaitsForTheEngineDownload(ToolsState download, string reason)
    {
        var settings = new AppSettings { VideoEngine = VideoEngineKind.BuiltIn };
        foreach (var destination in settings.Destinations) destination.Enabled = false;

        Assert.Equal(reason, GoLivePresenter.DisabledReason(settings, ReadyTools() with { EngineState = download }, _ => null));
        Assert.Equal("Turn on a platform and paste its stream key first.", GoLivePresenter.DisabledReason(new AppSettings { VideoEngine = VideoEngineKind.OwnObs }, ReadyTools() with { EngineState = download }, _ => null));
    }

    private static ObsStatus EngineStatus(ObsConnectionState state) =>
        new ObsStatus(state, null, null, null, false, null, null, null, null, null) { BuiltInEngine = true };

    private static ToolsStatus ReadyTools() => new(ToolsState.Ready, "mediamtx", "ffmpeg", false, null) { EngineState = ToolsState.Ready, EngineVersion = "32.2.2" };

    private static DestinationStatus Destination(DestinationPhase phase, DateTimeOffset? liveSince) =>
        new("twitch", "Twitch", DestinationKind.Twitch, DestinationMode.Copy, phase, liveSince, null, null, 0, null, null, null, false, null);
}
