using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsLaunchOnStartServiceTests
{
    [Theory]
    [InlineData(true, true, "127.0.0.1", true)]
    [InlineData(false, true, "127.0.0.1", false)]
    [InlineData(true, false, "127.0.0.1", false)]
    [InlineData(true, true, "192.168.1.50", false)]
    [InlineData(true, true, "localhost", true)]
    [InlineData(true, true, "127.2.3.4", true)]
    [InlineData(true, true, "::1", true)]
    [InlineData(true, true, "[::1]", true)]
    [InlineData(true, true, "", true)]
    [InlineData(true, true, " 127.0.0.1 ", true)]
    [InlineData(true, true, "obs-pc", false)]
    [InlineData(true, true, "10.0.0.5", false)]
    public void ShouldLaunchRequiresCompletedFirstRunSettingAndLocalObs(bool firstRunCompleted, bool launch, string host, bool expected)
    {
        var settings = new AppSettings { FirstRunCompleted = firstRunCompleted, Obs = new ObsSettings { LaunchObsOnStart = launch, Host = host } };
        Assert.Equal(expected, ObsLaunchOnStartService.ShouldLaunch(settings));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(VideoEngineKind.OwnObs, true)]
    [InlineData(VideoEngineKind.BuiltIn, false)]
    public void NeverOpensObsWhileTheBuiltInEngineIsUsed(VideoEngineKind? engine, bool expected)
    {
        var settings = new AppSettings { FirstRunCompleted = true, VideoEngine = engine, Obs = new ObsSettings { LaunchObsOnStart = true, Host = "127.0.0.1" } };
        Assert.Equal(expected, ObsLaunchOnStartService.ShouldLaunch(settings));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("localhost", true)]
    [InlineData("127.255.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("[::1]", true)]
    [InlineData("LocalHost", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("[::ffff:127.0.0.1]", true)]
    [InlineData(" 127.0.0.1 ", true)]
    [InlineData("192.168.0.2", false)]
    [InlineData("remote-host", false)]
    // Names that only start like this PC's address or name can lead to another computer.
    [InlineData("127.obs.example.com", false)]
    [InlineData("127.0.0.1.example.com", false)]
    [InlineData("localhost.example.com", false)]
    // A user name before "@" leaves the computer after it: these connect to evil.example.
    [InlineData("127.0.0.1@evil.example", false)]
    [InlineData("localhost@evil.example", false)]
    [InlineData("[::1]@evil.example", false)]
    // .NET can't read this one at all (so the connection fails), and other programs read a user name before its "@".
    [InlineData(@"127.0.0.1\@evil.example", false)]
    // A user name before this PC's address or name isn't just a host either.
    [InlineData("user@127.0.0.1", false)]
    [InlineData("user:pass@localhost", false)]
    // Only exactly "localhost": .NET reads "loopback" as this PC too, but Windows may not.
    [InlineData("loopback", false)]
    [InlineData("localhost.", false)]
    // More than a host: the connection to OBS can't use these.
    [InlineData("localhost:4455", false)]
    [InlineData("[::1]:4455", false)]
    [InlineData("127.0.0.1/obs", false)]
    [InlineData("127.0.0.1?x", false)]
    [InlineData("localhost#x", false)]
    public void ProcessManagerLocalHostMatchesLaunchSafety(string? host, bool expected) =>
        Assert.Equal(expected, ObsProcessManager.IsLocalHost(host));
}
