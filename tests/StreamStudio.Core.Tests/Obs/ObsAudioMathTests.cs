using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsAudioMathTests
{
    [Theory]
    [InlineData(0, double.NegativeInfinity)]
    [InlineData(1, 0)]
    public void SliderEndpointsMatchObsFader(double slider, double expectedDb)
    {
        Assert.Equal(expectedDb, ObsAudioMath.SliderToDb(slider));
        Assert.Equal(slider, ObsAudioMath.DbToSlider(expectedDb));
    }

    [Theory]
    [InlineData(-60, 0, "ok")]
    [InlineData(-20, 0.6666666667, "loud")]
    [InlineData(-9, 0.85, "too-loud")]
    public void MeterFractionsZonesAndFormattingAreStable(double db, double fraction, string zone)
    {
        Assert.Equal(fraction, ObsAudioMath.MeterFraction(db), 6);
        Assert.Equal(zone, ObsAudioMath.MeterZone(db));
        Assert.EndsWith(" dB", ObsAudioMath.FormatDb(db), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ObsAudioMath.MonitorNone, false, false)]
    [InlineData(ObsAudioMath.MonitorAndOutput, true, false)]
    [InlineData(ObsAudioMath.MonitorOnly, true, true)]
    [InlineData("", false, false)]
    public void MonitorOnlyMeansHeardInHeadphonesButNotOnStream(string monitorType, bool monitoring, bool onlyInHeadphones)
    {
        var channel = new ObsAudioChannel("Mic", ObsSourceKind.Microphone, 0, false, monitorType, true, true, true, null, null);

        Assert.Equal(monitoring, channel.Monitoring);
        Assert.Equal(onlyInHeadphones, channel.OnlyInHeadphones);
    }

    [Fact]
    public void VolumeRequestUsesMultiplierOnlyForSilence()
    {
        Assert.Equal(("inputVolumeMul", 0), ObsAudioMath.VolumeRequest(double.NegativeInfinity));
        Assert.Equal(("inputVolumeDb", -12), ObsAudioMath.VolumeRequest(-12));
        Assert.Equal(("inputVolumeDb", 26), ObsAudioMath.VolumeRequest(40));
    }
}
