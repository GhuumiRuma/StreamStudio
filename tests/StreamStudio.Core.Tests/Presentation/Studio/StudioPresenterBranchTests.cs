using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class StudioPresenterBranchTests
{
    [Theory]
    [InlineData(RelayPhase.Error, ToolsState.Ready, "Needs attention")]
    [InlineData(RelayPhase.Stopped, ToolsState.NotInstalled, "Setup needed")]
    [InlineData(RelayPhase.Starting, ToolsState.Ready, "Getting ready…")]
    [InlineData(RelayPhase.WaitingForObs, ToolsState.Ready, "Waiting for OBS")]
    public void NavPillCoversOfflineBranches(RelayPhase phase, ToolsState toolsState, string text)
    {
        var relay = new RelayStatus(phase, null, null, [], phase == RelayPhase.Error ? "bad" : null, []);
        var tools = new ToolsStatus(toolsState, null, null, false, null);
        Assert.Equal(text, StudioPresenter.NavPill(relay, tools, TimeProvider.System).Text);
    }

    [Theory]
    [InlineData(RelayPhase.Live, DestinationPhase.Live, "LIVE", true, StudioTone.Live)]
    [InlineData(RelayPhase.Live, DestinationPhase.Retrying, "Not live", false, StudioTone.Warning)]
    [InlineData(RelayPhase.Live, DestinationPhase.Connecting, "Connecting…", false, StudioTone.Busy)]
    [InlineData(RelayPhase.WaitingForObs, DestinationPhase.Off, "Not live", false, StudioTone.Busy)]
    [InlineData(RelayPhase.Stopped, DestinationPhase.Off, "Not live", false, StudioTone.Neutral)]
    public void LiveBadgeTruthTable(RelayPhase relayPhase, DestinationPhase destinationPhase, string text, bool isLive, StudioTone tone)
    {
        var relay = new RelayStatus(relayPhase, null, null, [Destination(destinationPhase)], null, []);
        var badge = StudioPresenter.LiveBadge(relay);
        Assert.Equal(text, badge.Text);
        Assert.Equal(isLive, badge.IsLive);
        Assert.Equal(tone, badge.Tone);
    }

    [Theory]
    [InlineData("Program", true, "On air")]
    [InlineData("Program", false, "Showing")]
    [InlineData("Preview", true, "In OBS's preview")]
    [InlineData("Other", true, null)]
    public void SceneTileStatusUsesProgramPreviewAndLive(string scene, bool live, string? expected)
    {
        var state = ObsStudioState.Disconnected("Overlay") with { ProgramScene = "Program", PreviewScene = "Preview", StudioMode = true };
        Assert.Equal(expected, StudioPresenter.SceneTileStatus(state, scene, live));
    }

    [Fact]
    public void MissingFeaturesReportUnavailableCapabilities()
    {
        var caps = new ObsCapabilities("29.1.3", "5.2.3", 1, new HashSet<string>(StringComparer.Ordinal) { "GetVersion" }, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var missing = StudioPresenter.MissingFeatures(caps);
        Assert.Contains(missing, m => m.Contains("picture", StringComparison.Ordinal));
        Assert.Contains(missing, m => m.Contains("move sources", StringComparison.Ordinal));
        Assert.Contains(missing, m => m.Contains("sound levels", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ObsConnectionState.Connected, ObsProcessState.Running, true, null)]
    [InlineData(ObsConnectionState.Disconnected, ObsProcessState.NotFound, true, "Stream Studio can't find OBS")]
    [InlineData(ObsConnectionState.Disconnected, ObsProcessState.NotRunning, true, "OBS is closed")]
    [InlineData(ObsConnectionState.Connecting, ObsProcessState.Running, true, "Connecting to OBS…")]
    [InlineData(ObsConnectionState.Failed, ObsProcessState.Running, true, "OBS is open, but Stream Studio can't reach it")]
    [InlineData(ObsConnectionState.Disconnected, ObsProcessState.Running, false, "OBS isn't connected")]
    public void ObsBannerTruthTable(ObsConnectionState connection, ObsProcessState processState, bool local, string? title)
    {
        var install = new ObsInstall("C:\\OBS", "C:\\OBS\\bin\\64bit\\obs64.exe", false);
        var process = new ObsProcessStatus(processState, processState == ObsProcessState.NotFound ? null : install, true, null, null);
        var obs = new ObsStatus(connection, connection == ObsConnectionState.Failed ? "No route" : null, null, null, false, null, null, null, null, null);
        Assert.Equal(title, StudioPresenter.ObsBanner(process, obs, local)?.Title);
    }

    [Theory]
    [InlineData(ObsSourceKind.Camera, ObsLayoutPreset.CameraSmallBottomRight)]
    [InlineData(ObsSourceKind.Camera, ObsLayoutPreset.CameraSmallBottomLeft)]
    [InlineData(ObsSourceKind.Screen, ObsLayoutPreset.Fill)]
    [InlineData(ObsSourceKind.Text, ObsLayoutPreset.Center)]
    public void LayoutChoicesIncludeExpectedPresets(ObsSourceKind kind, ObsLayoutPreset preset) =>
        Assert.Contains(StudioPresenter.Layouts(kind), l => l.Preset == preset);

    [Fact]
    public void TikTokLayoutsSuitTheTallPictureAndPutTheHalvesFirstForACamera()
    {
        var game = StudioPresenter.TikTokLayouts(ObsSourceKind.Game).Select(l => l.Preset).ToArray();
        Assert.Equal(
        [
            ObsLayoutPreset.Fill, ObsLayoutPreset.Fit, ObsLayoutPreset.Center, ObsLayoutPreset.TopHalf, ObsLayoutPreset.BottomHalf,
            ObsLayoutPreset.CameraSmallBottomRight, ObsLayoutPreset.CameraSmallBottomLeft, ObsLayoutPreset.CameraSmallTopRight, ObsLayoutPreset.CameraSmallTopLeft,
            ObsLayoutPreset.CameraMediumBottomRight, ObsLayoutPreset.CameraMediumBottomLeft,
        ], game);

        var camera = StudioPresenter.TikTokLayouts(ObsSourceKind.Camera).Select(l => l.Preset).ToArray();
        Assert.Equal(game.Order(), camera.Order());
        Assert.Equal(ObsLayoutPreset.TopHalf, camera[0]);
        Assert.Equal([ObsLayoutPreset.Fill, ObsLayoutPreset.Fit, ObsLayoutPreset.Center], camera[^3..]);

        // Twitch's side-by-side halves and the TikTok area don't fit a tall picture.
        Assert.DoesNotContain(game, p => p is ObsLayoutPreset.LeftHalf or ObsLayoutPreset.RightHalf or ObsLayoutPreset.TikTokSafeZone);
        Assert.All(StudioPresenter.TikTokLayouts(ObsSourceKind.Text), l => Assert.DoesNotContain("OBS", l.Title + l.Description, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, DestinationMode.Vertical, EncoderPreference.Auto, null)]
    [InlineData(true, DestinationMode.Vertical, EncoderPreference.Nvenc, null)]
    [InlineData(true, DestinationMode.Vertical, EncoderPreference.X264, null)]
    [InlineData(false, DestinationMode.VerticalFit, EncoderPreference.Qsv, null)]
    [InlineData(true, DestinationMode.VerticalFit, EncoderPreference.Auto, "“Vertical (fit)”")]
    [InlineData(true, DestinationMode.VerticalFit, EncoderPreference.Amf, "“Vertical (fit)”")]
    [InlineData(true, DestinationMode.Copy, EncoderPreference.Auto, "“Landscape (as-is)”")]
    [InlineData(true, DestinationMode.Vertical, EncoderPreference.Qsv, "is Intel")]
    [InlineData(true, DestinationMode.Vertical, EncoderPreference.Amf, "is AMD")]
    public void TikTokLayoutNotUsedSaysWhyWhenTikTokWontShowItsOwnPicture(bool enabled, DestinationMode mode, EncoderPreference encoder, string? says)
    {
        var settings = new AppSettings();
        settings.Relay.Encoder = encoder;
        var tiktok = settings.Destinations.Single(d => d.Kind == DestinationKind.TikTok);
        tiktok.Enabled = enabled;
        tiktok.Mode = mode;

        var note = StudioPresenter.TikTokLayoutNotUsed(settings);

        if (says is null)
        {
            Assert.Null(note);
            return;
        }

        Assert.NotNull(note);
        Assert.Contains(says, note, StringComparison.Ordinal);
        Assert.Contains("To use what you arrange here", note, StringComparison.Ordinal);
        Assert.DoesNotContain("OBS", note, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("wasapi_input_capture,wasapi_output_capture", false)]
    [InlineData("wasapi_process_output_capture", true)]
    public void SourceTypesReflectAvailableInputKinds(string? csvKinds, bool appAudioAvailable)
    {
        var kinds = csvKinds?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var appAudio = StudioPresenter.SourceTypes(kinds).Single(s => s.Type == ObsNewSourceType.AppAudio);
        Assert.Equal(appAudioAvailable, appAudio.Available);
    }

    [Theory]
    [InlineData(ObsProcessState.NotFound, false, false, false, StudioTone.Warning)]
    [InlineData(ObsProcessState.NotRunning, true, true, false, StudioTone.Neutral)]
    [InlineData(ObsProcessState.Running, false, true, true, StudioTone.Ok)]
    public void BackgroundActionsMatchProcessState(ObsProcessState state, bool canStart, bool canShow, bool canRestart, StudioTone tone)
    {
        var install = new ObsInstall("C:\\OBS", "C:\\OBS\\bin\\64bit\\obs64.exe", false);
        var view = StudioPresenter.Background(new ObsProcessStatus(state, state == ObsProcessState.NotFound ? null : install, false, null, null), true, "127.0.0.1");
        Assert.Equal(canStart, view.CanStart);
        Assert.Equal(canShow, view.CanShow);
        Assert.Equal(canRestart, view.CanRestart);
        Assert.Equal(tone, view.Tone);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("::1", true)]
    [InlineData("192.168.1.2", false)]
    public void IsLocalObsRecognizesLoopback(string host, bool expected) => Assert.Equal(expected, StudioPresenter.IsLocalObs(host));

    [Fact]
    public void RemoveConfirmTextsCoverBlockedAndSharedCases()
    {
        var item = new ObsSceneItem(1, "Camera", "dshow_input", ObsSourceKind.Camera, 0, true, false, false, ObsTransform.Identity);
        var state = ObsStudioState.Disconnected("Overlay") with { ProgramScene = "Scene", Scenes = [new ObsScene("Scene", 0, [item]), new ObsScene("Other", 1, [item])] };
        Assert.False(StudioPresenter.RemoveScene(state with { Scenes = [state.Scenes[0]] }, "Scene").CanConfirm);
        Assert.False(StudioPresenter.RemoveScene(state, "Scene").CanConfirm);
        Assert.Contains("stays in your other scenes", StudioPresenter.RemoveItem(state, "Scene", item).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SceneDeleteBlockOnlyStopsTheLastSceneAndTheSceneViewersSee()
    {
        var state = ObsStudioState.Disconnected("Overlay") with { ProgramScene = "Live", Scenes = [new ObsScene("Live", 0, []), new ObsScene("Other", 1, [])] };
        const string LastScene = "You need at least one scene, so this one can't be deleted.";
        const string OnAir = "Viewers are seeing this scene right now. Switch to another scene first, then delete it.";

        Assert.Null(StudioPresenter.SceneDeleteBlock(state, "Other"));
        Assert.Null(StudioPresenter.SceneDeleteBlock(state with { StudioMode = true, PreviewScene = "Other" }, "Other"));
        Assert.Equal(OnAir, StudioPresenter.SceneDeleteBlock(state, "Live"));
        Assert.Equal(LastScene, StudioPresenter.SceneDeleteBlock(state with { Scenes = [state.Scenes[1]] }, "Other"));
        Assert.Equal(LastScene, StudioPresenter.SceneDeleteBlock(state with { Scenes = [state.Scenes[0]] }, "Live"));

        // The confirmation says the same thing, and only offers Delete when nothing stops it.
        Assert.Equal(OnAir, StudioPresenter.RemoveScene(state, "Live").Message);
        Assert.True(StudioPresenter.RemoveScene(state, "Other").CanConfirm);
    }

    [Fact]
    public void FindInObsWarnsOnlyWhenClickingTheSceneWouldShowItToViewers()
    {
        var item = new ObsSceneItem(1, "Camera", "dshow_input", ObsSourceKind.Camera, 0, true, false, false, ObsTransform.Identity);
        var state = ObsStudioState.Disconnected("Overlay") with { ProgramScene = "Live", Scenes = [new ObsScene("Live", 0, [item]), new ObsScene("Other", 1, [item])] };

        Assert.Equal("In OBS, click \"Live\" in the Scenes list, then double-click \"Camera\" in the Sources list.", StudioPresenter.FindInObs(state, "Live", "Camera"));
        Assert.Contains("shows it to viewers", StudioPresenter.FindInObs(state, "Other", "Camera"), StringComparison.Ordinal);
        Assert.DoesNotContain("viewers", StudioPresenter.FindInObs(state with { StudioMode = true }, "Other", "Camera"), StringComparison.Ordinal);
        Assert.Equal("In OBS, find \"Camera\" in the Sources list and double-click it.", StudioPresenter.FindInObs(state, null, "Camera"));
        Assert.Equal("In OBS, find \"Camera\" in the Sources list and double-click it.", StudioPresenter.FindInObs(state, "Gone", "Camera"));
    }

    [Fact]
    public void QualityAndTwitchCardsExposeDisabledReasons()
    {
        var obs = new ObsStatus(ObsConnectionState.Connected, null, null, null, true, null, null, null, null, null);
        Assert.Equal("Stop streaming first. Quality never changes while you're live.", StudioPresenter.QualityDisabledReason(obs, RelayStatus.Initial, true));
        var profile = new ObsProfileInfo(new ObsProfileLocation("C:\\cfg", "C:\\cfg\\basic\\profiles\\p", "p"), true, null);
        var twitch = StudioPresenter.TwitchFix(profile, ObsProcessStatus.Unknown with { State = ObsProcessState.Running }, obs, RelayStatus.Initial);
        Assert.Equal("Stop streaming first. OBS is never closed while you're live.", twitch?.DisabledReason);
    }

    private static DestinationStatus Destination(DestinationPhase phase) => new("id", "Twitch", DestinationKind.Twitch, DestinationMode.Copy, phase, phase == DestinationPhase.Live ? DateTimeOffset.UtcNow : null, null, null, 0, null, null, null, false, null);
}
