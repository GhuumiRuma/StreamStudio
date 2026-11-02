using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class CaptureDevicesTests
{
    [Theory]
    [InlineData("AVerMedia HD Capture GC573 1", true)]
    [InlineData("Elgato Game Capture HD60 S+", true)]
    [InlineData("Cam Link 4K", true)]
    [InlineData("USB Video", true)]
    [InlineData("Depstech webcam", false)]
    [InlineData("EOS Webcam Utility", false)]
    [InlineData("OBS Virtual Camera", false)]
    [InlineData("HD Pro Webcam C920", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TellsCaptureCardsFromWebcams(string? name, bool expected) => Assert.Equal(expected, CaptureDevices.LooksLikeCaptureCard(name));

    [Theory]
    [InlineData("AVerMedia HD Capture GC573 1", true)]
    [InlineData("Elgato 4K60 Pro MK.2", true)]
    [InlineData("USB Video", false)]
    [InlineData("Depstech webcam", false)]
    public void SpotsHdrCards(string name, bool expected) => Assert.Equal(expected, CaptureDevices.MayReceiveHdr(name));

    [Theory]
    [InlineData(@"AVerMedia HD Capture GC573 1:\\?\pci#ven_1af2&dev_a001#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global", "AVerMedia HD Capture GC573 1")]
    [InlineData("Depstech webcam", "Depstech webcam")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ReadsTheNameFromADeviceId(string? id, string expected) => Assert.Equal(expected, CaptureDevices.NameFromDeviceId(id));
}
