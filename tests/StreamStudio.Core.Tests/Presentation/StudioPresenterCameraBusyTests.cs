using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;

namespace StreamStudio.Core.Tests.Presentation;

public sealed class StudioPresenterCameraBusyTests
{
    [Theory]
    [InlineData(false, false, false, "Your camera is being used by another app. Close the other app, then press Try again.")]
    [InlineData(true, false, false, "Your capture card is being used by another app. Close the other app, then press Try again.")]
    [InlineData(false, true, false, "Your camera is being used by another app. OBS Studio is open and may be using it. Close it there, then press Try again.")]
    [InlineData(false, false, true, "Your camera is being used by another app. Streamlabs is open and may be using it. Close it there, then press Try again.")]
    public void CameraBusyMessageNamesDeviceAndOtherApp(bool captureCard, bool obs, bool streamlabs, string expected)
    {
        var issue = new ObsSourceIssue("Camera", "camera-busy", captureCard);
        Assert.Equal(expected, StudioPresenter.CameraBusyMessage(issue, new StreamingAppStatus(obs, streamlabs)));
    }
}
