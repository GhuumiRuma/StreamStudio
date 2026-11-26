using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class DuplicateDeviceWordsTests
{
    [Fact]
    public void TwoCopiesSayBothAndThreeSayAll()
    {
        var two = new ObsDuplicateDevice("Capture card", ["Capture card 2"], true);
        var three = new ObsDuplicateDevice("Cam", ["Cam 2", "Cam 3"], false);

        Assert.Contains("both use your capture card", StudioPresenter.DuplicateDeviceMessage(two));
        Assert.Contains("all use your camera", StudioPresenter.DuplicateDeviceMessage(three));
    }

    [Fact]
    public void DifferentSetupsAreExplainedAndAreNotMixed()
    {
        var device = new ObsDuplicateDevice("Capture card", ["Capture card 2"], true, SetupsMatch: false);

        var message = StudioPresenter.DuplicateDeviceMessage(device);

        Assert.Contains("differ", message);
        Assert.Contains("not mixed", message);
        Assert.Equal("Keep the set-up from “Capture card 2”", StudioPresenter.KeepSetupLabel("Capture card 2"));
    }

    [Fact]
    public void ABlockedShareSaysWhy()
    {
        var device = new ObsDuplicateDevice("A", ["B"], false, BlockedReason: "One of these is inside a group.");

        Assert.EndsWith("inside a group.", StudioPresenter.DuplicateDeviceMessage(device));
    }

    [Fact]
    public void ADismissKeyIsTheSameWhateverTheOrder()
    {
        Assert.Equal(
            StudioPresenter.DuplicateDismissKey(new ObsDuplicateDevice("A", ["B"], false)),
            StudioPresenter.DuplicateDismissKey(new ObsDuplicateDevice("B", ["A"], false)));
    }

    [Fact]
    public void AHalfDoneFailureTellsHerToCheckHerScenes()
    {
        Assert.Contains("half", StudioPresenter.ShareDeviceFailed(true));
        Assert.Contains("Nothing was changed", StudioPresenter.ShareDeviceFailed(false));
    }
}
