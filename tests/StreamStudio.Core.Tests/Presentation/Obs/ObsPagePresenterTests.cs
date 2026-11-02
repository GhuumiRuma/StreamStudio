using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Obs;
using StreamStudio.Core.Relay;

namespace StreamStudio.Core.Tests.Presentation.Obs;

public sealed class ObsPagePresenterTests
{
    [Theory]
    [InlineData(ObsConnectionState.Disconnected, null, false, "Not connected", ObsPageChipKind.Neutral)]
    [InlineData(ObsConnectionState.Connecting, null, false, "Connecting…", ObsPageChipKind.Busy)]
    [InlineData(ObsConnectionState.Failed, "Wrong password", false, "Wrong password", ObsPageChipKind.Error)]
    [InlineData(ObsConnectionState.Connected, null, false, "Connected to OBS 30.2", ObsPageChipKind.Ok)]
    [InlineData(ObsConnectionState.Connected, null, true, "Connected and streaming", ObsPageChipKind.Live)]
    public void StatusLineMapsState(ObsConnectionState state, string? error, bool streaming, string text, ObsPageChipKind kind)
    {
        var line = ObsPagePresenter.StatusLine(Status(state, error, streaming, obsVersion: "30.2", webSocketVersion: "5.4.0"));
        Assert.Equal(text, line.Text);
        Assert.Equal(kind, line.Kind);
        if (state == ObsConnectionState.Connected) Assert.Equal("WebSocket 5.4.0", line.Details);
    }

    [Theory]
    [InlineData(null, null, "—", ObsPageChipKind.Neutral)]
    [InlineData(true, null, "Ready", ObsPageChipKind.Ok)]
    [InlineData(false, "OBS is set to stream somewhere else.", "Needs a fix", ObsPageChipKind.Warning)]
    public void ChecklistShowsStreamMatchStates(bool? matches, string? detail, string value, ObsPageChipKind kind)
    {
        var row = ObsPagePresenter.ChecklistRows(Status(streamMatch: matches), 0).Single(r => r.Id == "stream");
        Assert.Equal(value, row.Value);
        Assert.Equal(kind, row.Kind);
        Assert.Equal(detail, row.Detail);
        Assert.Equal(matches == false, row.CanFix);
    }

    [Theory]
    [InlineData(1280, 720, true)]
    [InlineData(2560, 1440, true)]
    [InlineData(1080, 1920, false)]
    [InlineData(1920, 1080, true)]
    public void CanvasDetectsSixteenByNine(int width, int height, bool expected)
    {
        Assert.Equal(expected, ObsPagePresenter.IsSixteenByNine(width, height));
        var row = ObsPagePresenter.ChecklistRows(Status(width: width, height: height), 0).Single(r => r.Id == "canvas");
        Assert.Equal(expected ? ObsPageChipKind.Ok : ObsPageChipKind.Warning, row.Kind);
    }

    [Fact]
    public void SetupStepViewModelsUseFriendlyStateText()
    {
        var views = ObsPagePresenter.SetupSteps([
            new ObsSetupStep("a", "First", ObsSetupStepState.Pending, null),
            new ObsSetupStep("b", "Second", ObsSetupStepState.Running, "Working"),
            new ObsSetupStep("c", "Third", ObsSetupStepState.Done, null),
            new ObsSetupStep("d", "Fourth", ObsSetupStepState.Skipped, null),
            new ObsSetupStep("e", "Fifth", ObsSetupStepState.Failed, "Nope"),
        ]);

        Assert.Collection(views,
            v => Assert.Equal("Pending", v.StateText),
            v => { Assert.Equal("Running", v.StateText); Assert.Equal(ObsPageChipKind.Busy, v.Kind); },
            v => Assert.Equal("Done ✓", v.StateText),
            v => Assert.Equal("Skipped", v.StateText),
            v => { Assert.Equal("Failed ✗", v.StateText); Assert.Equal("Nope", v.Detail); });
    }

    [Theory]
    [InlineData(ObsConnectionState.Disconnected, false, false)]
    [InlineData(ObsConnectionState.Failed, false, false)]
    [InlineData(ObsConnectionState.Connected, false, true)]
    [InlineData(ObsConnectionState.Connected, true, false)]
    public void CanRunSetupOnlyWhenConnectedAndNotStreaming(ObsConnectionState state, bool streaming, bool expected)
    {
        Assert.Equal(expected, ObsPagePresenter.CanRunSetup(Status(state, streaming: streaming)));
    }

    [Fact]
    public void ManualStepsUseProvidedValuesAndRecommendedSettings()
    {
        var steps = ObsPagePresenter.ManualSteps("rtmp://127.0.0.1:1935", "the copied key", "the copied overlay URL");
        Assert.Contains("rtmp://127.0.0.1:1935", steps[0]);
        Assert.Contains("the copied key", steps[0]);
        Assert.Contains("CBR", steps[1]);
        Assert.Contains("Control audio via OBS", steps[2]);
        Assert.Contains("Start Streaming", steps[3]);
    }

    [Theory]
    [InlineData(ObsConnectionState.Disconnected, null, "Open OBS")]
    [InlineData(ObsConnectionState.Connecting, null, "Trying")]
    [InlineData(ObsConnectionState.Connected, null, "connected")]
    [InlineData(ObsConnectionState.Failed, "Wrong password", "password")]
    [InlineData(ObsConnectionState.Failed, "OBS isn't running", "WebSocket server")]
    public void GuidanceMapsConnectionState(ObsConnectionState state, string? error, string expectedText)
    {
        Assert.Contains(expectedText, ObsPagePresenter.Guidance(state, error), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GuidanceAsksForThePasswordWhenNoneWasGivenInsteadOfSayingItDidNotMatch()
    {
        var text = ObsPagePresenter.Guidance(ObsConnectionState.Failed, "OBS needs a WebSocket password. Copy it from OBS: Tools → WebSocket Server Settings → Show Connect Info.");

        Assert.Contains("needs its password", text, StringComparison.Ordinal);
        Assert.DoesNotContain("did not match", text, StringComparison.Ordinal);
        Assert.Contains("did not match", ObsPagePresenter.Guidance(ObsConnectionState.Failed, "Wrong OBS WebSocket password. In OBS: Tools → WebSocket Server Settings → Show Connect Info, then copy the password."), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ObsConnectionState.Disconnected, false, true, true, "Connect")]
    [InlineData(ObsConnectionState.Disconnected, true, true, false, "Connect")]
    [InlineData(ObsConnectionState.Connected, true, false, false, "Reconnect")]
    public void ConnectionCardControlsButtonsAndPasswordGuide(ObsConnectionState state, bool hasSavedPassword, bool primaryAccent, bool guideOpen, string primaryText)
    {
        var card = ObsPagePresenter.ConnectionCard(Status(state), "127.0.0.1", 4455, hasSavedPassword);

        Assert.Equal(primaryAccent, card.PrimaryIsAccent);
        Assert.Equal(guideOpen, card.PasswordGuideOpen);
        Assert.Equal(primaryText, card.PrimaryText);
    }

    [Fact]
    public void ConnectionCardSummarizesLocalAndRemoteHosts()
    {
        var local = ObsPagePresenter.ConnectionCard(Status(obsVersion: "30.2.0"), "127.0.0.1", 4455, true);
        var remote = ObsPagePresenter.ConnectionCard(Status(obsVersion: "30.2.0"), "192.168.1.42", 14452, true);

        Assert.Equal("Connected to OBS 30.2.0 on this PC", local.Summary);
        Assert.Equal("Connected to OBS 30.2.0 on 192.168.1.42:14452", remote.Summary);
    }

    [Fact]
    public void SetupActionSwitchesToRunAgainWhenStepsCompleted()
    {
        var steps = new[]
        {
            new ObsSetupStep("check", "Check OBS", ObsSetupStepState.Done, null),
            new ObsSetupStep("manual", "Manual step", ObsSetupStepState.Skipped, null),
        };

        var action = ObsPagePresenter.SetupAction(Status(streamMatch: false, overlay: false), steps);

        Assert.True(action.IsDone);
        Assert.False(action.IsAccent);
        Assert.Equal("Run setup again", action.ButtonText);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void SetupDoneCanComeFromCurrentObsStatus(bool streamMatches, bool overlayInstalled, bool expected)
    {
        var action = ObsPagePresenter.SetupAction(Status(streamMatch: streamMatches, overlay: overlayInstalled), []);

        Assert.Equal(expected, action.IsDone);
        Assert.Equal(expected ? "Run setup again" : "Set up OBS for me", action.ButtonText);
        Assert.Equal(!expected, action.IsAccent);
    }

    [Fact]
    public void OBSOnAnotherPc_StreamRowSaysToCheckOnThatPc_WithoutReadingItsSettings()
    {
        var row = ObsPagePresenter.ChecklistRows(Status(streamMatch: null) with { OnAnotherComputer = true }, 0).Single(r => r.Id == "stream");
        var disconnected = ObsPagePresenter.ChecklistRows(Status(ObsConnectionState.Disconnected, streamMatch: null) with { OnAnotherComputer = true }, 0).Single(r => r.Id == "stream");

        Assert.Equal(new ObsChecklistRow("stream", "OBS sends to Stream Studio", "Check on that PC", ObsPageChipKind.Neutral, ObsPagePresenter.RemoteStreamRowDetail), row);
        Assert.False(row.CanFix);
        Assert.Equal("—", disconnected.Value);
    }

    [Theory]
    [InlineData(true, null, true, true)]
    [InlineData(true, null, false, false)]
    [InlineData(false, null, true, false)]
    [InlineData(true, false, true, false)]
    public void OBSOnAnotherPc_CountsAsSetUp_OnceTheOverlayIsThere(bool onAnotherComputer, bool? streamMatch, bool overlay, bool expected)
    {
        var status = Status(streamMatch: streamMatch, overlay: overlay) with { OnAnotherComputer = onAnotherComputer };

        Assert.Equal(expected, ObsPagePresenter.IsSetupDone(status, []));
    }

    [Fact]
    public void SetupIntro_PromisesABackupOnlyForOBSOnThisPc()
    {
        Assert.Equal(ObsPagePresenter.SetupIntroThisPc, ObsPagePresenter.SetupIntro(onAnotherComputer: false));
        Assert.Equal(ObsController.RemoteBackupSkipped, ObsPagePresenter.SetupIntro(onAnotherComputer: true));
        Assert.Contains("Settings → Stream", ObsPagePresenter.SetupIntro(onAnotherComputer: true), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void OBSOnAnotherPc_AsksToAllowIt_BeforeSetup(bool onAnotherComputer, bool otherPcAllowed, bool asks)
    {
        var problem = ObsPagePresenter.OtherPcSetupProblem(Status() with { OnAnotherComputer = onAnotherComputer }, otherPcAllowed);

        Assert.Equal(asks ? ObsController.TurnOnLanFirst : null, problem);
    }

    [Fact]
    public void ServerFields_GiveEachOBSTheAddressThatReachesThisPc()
    {
        const string thisPc = "rtmp://127.0.0.1:1935";
        var otherPc = new LanIngestStatus(true, "rtmp://192.168.1.10:1935", true, LanIngest.FoundMessage);
        var noAddress = new LanIngestStatus(true, null, false, LanIngest.NoAddressMessage);

        Assert.Equal([new ObsServerField("Server", thisPc)], ObsPagePresenter.ServerFields(false, thisPc, LanIngestStatus.Off));
        Assert.Equal([new ObsServerField("Server", thisPc), new ObsServerField("Server for OBS on another PC", "rtmp://192.168.1.10:1935")], ObsPagePresenter.ServerFields(false, thisPc, otherPc));
        Assert.Equal([new ObsServerField("Server", "rtmp://192.168.1.10:1935")], ObsPagePresenter.ServerFields(true, thisPc, otherPc));
        Assert.Empty(ObsPagePresenter.ServerFields(true, thisPc, LanIngestStatus.Off));
        Assert.Empty(ObsPagePresenter.ServerFields(true, thisPc, noAddress));
    }

    private static ObsStatus Status(
        ObsConnectionState state = ObsConnectionState.Connected,
        string? error = null,
        bool streaming = false,
        string? obsVersion = "30.2",
        string? webSocketVersion = "5.4.0",
        int? width = 1920,
        int? height = 1080,
        bool? streamMatch = true,
        bool? overlay = true,
        bool? simple = true) => new(state, error, obsVersion, webSocketVersion, streaming, width, height, streamMatch, overlay, simple);
}
