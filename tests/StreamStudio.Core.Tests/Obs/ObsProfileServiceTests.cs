using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>Finding the OBS profile in use and removing the old Twitch sign-in behind OBS's "Failed to authenticate Twitch" message.</summary>
public sealed class ObsProfileServiceTests : IDisposable
{
    private const string StaleTwitchIni =
        "[General]\r\nName=Untitled\r\n\r\n[Output]\r\nMode=Simple\r\n\r\n[Auth]\r\nType=Twitch\r\n\r\n[Twitch]\r\nName=herchannel\r\nUUID=1234\r\nDockState=AAAA\r\n"
        + "RefreshToken=old-refresh\r\nToken=old-token\r\nExpireTime=1696000000\r\nScopeVer=2\r\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "StreamStudioCoreTests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConfigRoot => Path.Combine(_root, "obs-studio");

    private AppPaths Paths => AppPaths.ForRoot(Path.Combine(_root, "app"));

    [Fact]
    public async Task UsesTheProfileOBSSaysItsUsingWhenConnected()
    {
        var untitled = CreateProfile("Untitled", "[General]\r\nName=Untitled\r\n");
        CreateProfile("Gaming", "[General]\r\nName=Gaming\r\n");
        WriteGlobalIni("Gaming");
        await using var server = await FakeObsServer.StartAsync();
        var settings = new TestSettings(server.Port);
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server, settings);
        using var service = NewService(new TestObsProcess(ConfigRoot), controller, settings);

        var info = await service.RefreshAsync(Ct);

        Assert.Null(info.Problem);
        Assert.Equal(untitled, info.Location?.Folder);
        Assert.Equal("Untitled", info.Location?.Name);
        Assert.False(info.StaleTwitchSignIn);
    }

    [Fact]
    public async Task UsesOBSsSettingsFilesWhenNotConnected()
    {
        CreateProfile("Untitled", "[General]\r\nName=Untitled\r\n");
        var gaming = CreateProfile("Gaming", "[General]\r\nName=Gaming\r\n");
        WriteGlobalIni("Gaming");
        var settings = new TestSettings();
        await using var controller = ObsTestFactory.Controller(0, settings);
        using var service = NewService(new TestObsProcess(ConfigRoot), controller, settings);

        Assert.Equal(gaming, (await service.RefreshAsync(Ct)).Location?.Folder);

        // OBS 31 and later keep the profile in user.ini.
        File.WriteAllText(Path.Combine(ConfigRoot, "user.ini"), "[Basic]\r\nProfileDir=Untitled\r\n");
        Assert.Equal("Untitled", (await service.RefreshAsync(Ct)).Location?.Name);
    }

    [Fact]
    public async Task FixesTheOldTwitchSignInWithOBSClosedAndKeepsABackup()
    {
        var folder = CreateProfile("Untitled", StaleTwitchIni);
        WriteGlobalIni("Untitled");
        var settings = new TestSettings();
        await using var controller = ObsTestFactory.Controller(0, settings);
        var process = new TestObsProcess(ConfigRoot);
        using var service = NewService(process, controller, settings);
        Assert.True((await service.RefreshAsync(Ct)).StaleTwitchSignIn);

        var result = await service.FixTwitchSignInAsync(cancellationToken: Ct);

        Assert.True(result.Ok, result.Message);
        Assert.StartsWith("Fixed. OBS won't show the Twitch sign-in message any more.", result.Message, StringComparison.Ordinal);
        Assert.Equal(1, process.ClosedRuns);
        Assert.False(service.Current.StaleTwitchSignIn);

        var basic = IniDocument.Load(Path.Combine(folder, ObsProfileFiles.BasicIniName));
        Assert.Null(basic.Get("Auth", "Type"));
        foreach (var key in ObsProfileFiles.TwitchTokenKeys) Assert.Null(basic.Get("Twitch", key));
        Assert.Equal("herchannel", basic.Get("Twitch", "Name"));
        Assert.Equal("1234", basic.Get("Twitch", "UUID"));
        Assert.Equal("AAAA", basic.Get("Twitch", "DockState"));
        Assert.Equal("Simple", basic.Get("Output", "Mode"));

        var backup = Assert.Single(Directory.GetDirectories(Paths.ObsBackupsDir, "*-twitch-sign-in"));
        Assert.Contains(backup, result.Message, StringComparison.Ordinal);
        Assert.Equal(StaleTwitchIni, File.ReadAllText(Path.Combine(backup, "Untitled", ObsProfileFiles.BasicIniName)));
        Assert.True(File.Exists(Path.Combine(backup, "README.txt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesOBSsSettingsAloneWhenOBSCantBeClosed(bool streaming)
    {
        var folder = CreateProfile("Untitled", StaleTwitchIni);
        WriteGlobalIni("Untitled");
        var settings = new TestSettings();
        await using var controller = ObsTestFactory.Controller(0, settings);
        var process = new TestObsProcess(ConfigRoot);
        if (streaming) process.WhyNotSafe = "OBS is streaming. Stop the stream first, then try again.";
        else process.CloseFailure = ObsActionResult.Failure("OBS is still open, so nothing was changed.");
        using var service = NewService(process, controller, settings);

        var result = await service.FixTwitchSignInAsync(cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.Equal(streaming ? "OBS is streaming. Stop the stream first, then try again." : "OBS is still open, so nothing was changed.", result.Message);
        Assert.Equal(0, process.ClosedRuns);
        Assert.Equal(StaleTwitchIni, File.ReadAllText(Path.Combine(folder, ObsProfileFiles.BasicIniName)));
        Assert.False(Directory.Exists(Paths.ObsBackupsDir));
        Assert.True(service.Current.StaleTwitchSignIn);
    }

    [Fact]
    public async Task DoesntCloseOBSWhenTheresNothingToFix()
    {
        CreateProfile("Untitled", "[General]\r\nName=Untitled\r\n");
        WriteGlobalIni("Untitled");
        var settings = new TestSettings();
        await using var controller = ObsTestFactory.Controller(0, settings);
        var process = new TestObsProcess(ConfigRoot);
        using var service = NewService(process, controller, settings);

        var result = await service.FixTwitchSignInAsync(cancellationToken: Ct);

        Assert.True(result.Ok);
        Assert.Equal("OBS isn't signed in to Twitch any more, so there's nothing to fix.", result.Message);
        Assert.Equal(0, process.ClosedRuns);
    }

    [Fact]
    public async Task ExplainsWhyItCantUseOBSsSettings()
    {
        var settings = new TestSettings();
        await using var controller = ObsTestFactory.Controller(0, settings);

        using (var missing = NewService(new TestObsProcess(Path.Combine(_root, "missing")), controller, settings))
        {
            Assert.Equal("OBS hasn't saved any settings yet. Open OBS once, then try again.", (await missing.RefreshAsync(Ct)).Problem);
        }

        var notFound = new TestObsProcess(null) { Status = new ObsProcessStatus(ObsProcessState.NotFound, null, false, null, "Stream Studio can't find OBS. Install OBS Studio, then try again.") };
        using (var none = NewService(notFound, controller, settings))
        {
            Assert.Equal("Stream Studio can't find OBS. Install OBS Studio, then try again.", (await none.RefreshAsync(Ct)).Problem);
        }

        CreateProfile("Untitled", StaleTwitchIni);
        using (var noProfile = NewService(new TestObsProcess(ConfigRoot), controller, settings))
        {
            Assert.Equal("Stream Studio couldn't find the OBS profile in use.", (await noProfile.RefreshAsync(Ct)).Problem);
        }

        WriteGlobalIni("Untitled");
        settings.Current.Obs.Host = "192.168.1.20";
        var process = new TestObsProcess(ConfigRoot);
        using var remote = NewService(process, controller, settings);
        var info = await remote.RefreshAsync(Ct);
        var fix = await remote.FixTwitchSignInAsync(cancellationToken: Ct);

        Assert.Null(info.Location);
        Assert.Equal("Stream Studio is connected to OBS on another computer, so it can't change OBS's settings files.", info.Problem);
        Assert.False(fix.Ok);
        Assert.Equal(info.Problem, fix.Message);
        Assert.Equal(0, process.ClosedRuns);
    }

    [Fact]
    public async Task SaysTheProfileChangedOnlyWhenItDidAndOnlyLogsAListenerThatThrows()
    {
        var settings = new TestSettings();
        settings.Current.VideoEngine = StreamStudio.Core.Settings.VideoEngineKind.BuiltIn;
        await using var controller = ObsTestFactory.Controller(0, settings);
        var log = new CaptureLogger<ObsProfileService>();
        using var service = new ObsProfileService(new TestObsProcess(ConfigRoot), controller, settings, Paths, new FakeTimeProvider(), log);
        var seen = new List<string?>();
        service.Changed += (sender, _) =>
        {
            Assert.Same(service, sender);
            seen.Add(service.Current.Problem);
        };

        await service.RefreshAsync(Ct);
        await service.RefreshAsync(Ct);
        Assert.Equal([ObsProcessManager.BuiltInEngineMessage], seen);

        var later = 0;
        service.Changed += (_, _) => throw new InvalidOperationException("The page broke.");
        service.Changed += (_, _) => later++;
        settings.Current.Obs.Host = "192.168.1.20";
        settings.Current.VideoEngine = StreamStudio.Core.Settings.VideoEngineKind.OwnObs;
        var info = await service.RefreshAsync(Ct);

        Assert.Equal(info, service.Current);
        Assert.Equal(2, seen.Count);
        Assert.Equal(0, later);
        Assert.Contains(log.Messages, m => m.StartsWith("Debug: An OBS profile listener failed.", StringComparison.Ordinal) && m.Contains("The page broke.", StringComparison.Ordinal));
    }

    private ObsProfileService NewService(TestObsProcess process, IObsConnection obs, TestSettings settings) =>
        new(process, obs, settings, Paths, new FakeTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)), NullLogger<ObsProfileService>.Instance);

    private string CreateProfile(string dir, string basicIni)
    {
        var folder = Path.Combine(ConfigRoot, "basic", "profiles", dir);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ObsProfileFiles.BasicIniName), basicIni, Encoding.UTF8);
        return folder;
    }

    private void WriteGlobalIni(string profileDir) =>
        File.WriteAllText(Path.Combine(ConfigRoot, "global.ini"), $"[Basic]\r\nProfileDir={profileDir}\r\n", Encoding.UTF8);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
