using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Core.Tests.Tools;

namespace StreamStudio.Core.Tests.Engine;

/// <summary>
/// Quality presets and OBS's profile on the built-in engine: the engine's own settings change, and nothing of her OBS is
/// read, changed, closed or restarted.
/// </summary>
public sealed class BuiltInQualityTests : IDisposable
{
    private const string EngineVersion = "32.2.2";
    private const string HerBasicIni =
        "[General]\r\nName=Untitled\r\n\r\n[Output]\r\nMode=Simple\r\n\r\n[SimpleOutput]\r\nStreamEncoder=nvenc\r\nVBitrate=2500\r\n\r\n"
        + "[Twitch]\r\nToken=old-token\r\nRefreshToken=old-refresh\r\n";

    private readonly string _obsConfig = Path.Combine(Path.GetTempPath(), "ss-engine-tests", "obs-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string BasicIniPath => Path.Combine(_obsConfig, "basic", "profiles", "Untitled", ObsProfileFiles.BasicIniName);

    [Fact]
    public async Task ShowsAndChangesTheEngineQualityWithoutTouchingObs()
    {
        await using var rig = await StartAsync();

        var before = await rig.Quality.RefreshAsync(Ct);

        Assert.Null(before.Problem);
        var info = Assert.IsType<ObsQualityInfo>(before.Info);
        Assert.Equal(ObsEncoderFamily.Nvenc, info.Family);
        Assert.True(info.IsCbr);
        Assert.Equal(2500, info.BitrateKbps);
        Assert.Equal(2, info.EffectiveKeyframeSeconds);
        Assert.Empty(before.Warnings);
        Assert.DoesNotContain(before.Description, line => line.Contains("OBS", StringComparison.Ordinal));
        Assert.Contains("Picture: 1280 × 720 (720p), 30 frames a second (Stream Studio draws at 1920 × 1080 and scales it down)", before.Description);
        Assert.False(before.CanRestore);
        Assert.Null(before.MatchingPreset);

        var plan = rig.Quality.Plan(ObsQualityPreset.Recommended);
        Assert.NotNull(plan);
        Assert.Equal(["Picture size: 1280 × 720 → 1920 × 1080", "Bitrate: 2500 kbps → 6000 kbps"], plan.Changes);

        var steps = new List<string>();
        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, new SyncProgress<string>(steps.Add), Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("Done. Stream Studio now sends 1080p · 30 fps · 6000 kbps with a keyframe every 2 seconds. Twitch gets this quality unchanged.", result.Message);
        Assert.Equal(["Changing the picture size…", "Changing the bitrate…"], steps);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), rig.Obs.VideoSettings);
        Assert.Equal("6000", rig.Obs.ProfileParameter("SimpleOutput", "VBitrate"));
        Assert.Equal("Simple", rig.Obs.ProfileParameter("Output", "Mode"));
        Assert.Equal("nvenc", rig.Obs.ProfileParameter("SimpleOutput", "StreamEncoder"));
        Assert.Equal(6000, rig.Harness.Settings.Current.Relay.ObsVideoBitrateKbps);
        Assert.Same(ObsQualityPreset.Recommended, rig.Quality.Current.MatchingPreset);

        var again = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);
        Assert.True(again.Ok);
        Assert.Equal("Stream Studio already uses these settings.", again.Message);

        var restore = await rig.Quality.RestoreAsync(cancellationToken: Ct);
        Assert.False(restore.Ok);
        Assert.Equal(ObsProcessManager.BuiltInEngineMessage, restore.Message);

        AssertObsUntouched(rig);
    }

    [Fact]
    public async Task The_engines_quality_is_changed_with_the_same_requests()
    {
        await using var rig = await StartAsync();
        rig.Obs.ClearRequests();

        Assert.True((await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct)).Ok);

        ObsWire.AssertSent(rig.Obs, """
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"StreamEncoder"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"Encoder"}
            GetStreamStatus {}
            SetVideoSettings {"outputWidth":1920,"outputHeight":1080,"fpsNumerator":30,"fpsDenominator":1}
            SetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate","parameterValue":"6000"}
            GetVideoSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"StreamEncoder"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"Encoder"}
            """);
    }

    [Fact]
    public async Task SharpAndSmoothMakesTheEngineSend1080pAt60WithoutTouchingObs()
    {
        await using var rig = await StartAsync();
        var before = await rig.Quality.RefreshAsync(Ct);
        Assert.Equal(ObsPresetFit.BestFit, ObsQuality.Fit(Assert.IsType<ObsQualityInfo>(before.Info), ObsQualityPreset.SharpSmooth));

        var plan = rig.Quality.Plan(ObsQualityPreset.SharpSmooth);
        Assert.NotNull(plan);
        Assert.Equal(["Picture size: 1280 × 720 → 1920 × 1080", "Frames a second: 30 → 60", "Bitrate: 2500 kbps → 6000 kbps"], plan.Changes);
        Assert.Null(plan.Caution);

        var steps = new List<string>();
        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.SharpSmooth, new SyncProgress<string>(steps.Add), Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("Done. Stream Studio now sends 1080p · 60 fps · 6000 kbps with a keyframe every 2 seconds. Twitch gets this quality unchanged.", result.Message);
        Assert.Equal(["Changing the picture size…", "Changing the bitrate…"], steps);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 60, 1), rig.Obs.VideoSettings);
        Assert.Equal("6000", rig.Obs.ProfileParameter("SimpleOutput", "VBitrate"));
        Assert.Equal("nvenc", rig.Obs.ProfileParameter("SimpleOutput", "StreamEncoder"));
        Assert.Equal(6000, rig.Harness.Settings.Current.Relay.ObsVideoBitrateKbps);
        Assert.Same(ObsQualityPreset.SharpSmooth, rig.Quality.Current.MatchingPreset);
        Assert.Empty(rig.Quality.Current.Warnings);
        AssertObsUntouched(rig);
    }

    [Fact]
    public async Task FromItsOwnDefaultTheEngineOnlyChangesTo60FramesASecond()
    {
        await using var rig = await StartAsync(configure: s =>
        {
            s.SetVideoSettings(1920, 1080, 1920, 1080, 30, 1);
            s.SetProfileParameter("SimpleOutput", "VBitrate", "6000");
        });
        rig.Harness.Settings.Current.Relay.ObsVideoBitrateKbps = 6000;
        Assert.Same(ObsQualityPreset.Recommended, (await rig.Quality.RefreshAsync(Ct)).MatchingPreset);
        var steps = new List<string>();

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.SharpSmooth, new SyncProgress<string>(steps.Add), Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(["Changing to 60 frames a second…"], steps);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 60, 1), rig.Obs.VideoSettings);
        Assert.Equal("6000", rig.Obs.ProfileParameter("SimpleOutput", "VBitrate"));
        Assert.Equal(6000, rig.Harness.Settings.Current.Relay.ObsVideoBitrateKbps);
        AssertObsUntouched(rig);
    }

    [Fact]
    public async Task OnTheProcessorSharpAndSmoothStillAppliesButSaysPlainlyThePcMayNotKeepUp()
    {
        await using var rig = await StartAsync(configure: s => s.SetProfileParameter("SimpleOutput", "StreamEncoder", "x264"));
        var before = await rig.Quality.RefreshAsync(Ct);
        Assert.Equal(ObsPresetFit.MayNotKeepUp, ObsQuality.Fit(Assert.IsType<ObsQualityInfo>(before.Info), ObsQualityPreset.SharpSmooth));
        Assert.Empty(before.Warnings);
        Assert.NotNull(rig.Quality.Plan(ObsQualityPreset.SharpSmooth)?.Caution);

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.SharpSmooth, cancellationToken: Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 60, 1), rig.Obs.VideoSettings);
        Assert.Equal("x264", rig.Obs.ProfileParameter("SimpleOutput", "StreamEncoder"));
        var warning = Assert.Single(rig.Quality.Current.Warnings);
        Assert.StartsWith("Your processor (x264) makes the video, and 1080p at 60 frames a second is a lot of work for it.", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("OBS", warning, StringComparison.Ordinal);
        AssertObsUntouched(rig);
    }

    [Fact]
    public async Task NeverChangesQualityWhileSheIsLive()
    {
        await using var rig = await StartAsync(streaming: true);
        await rig.Quality.RefreshAsync(Ct);

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Light, cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.StartsWith("You're live", result.Message, StringComparison.Ordinal);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1280, 720, 30, 1), rig.Obs.VideoSettings);
        Assert.Equal("2500", rig.Obs.ProfileParameter("SimpleOutput", "VBitrate"));
        Assert.Equal(2500, rig.Harness.Settings.Current.Relay.ObsVideoBitrateKbps);
        AssertObsUntouched(rig);
    }

    [Fact]
    public async Task SaysTheEngineIsStartingUntilItAnswers()
    {
        await using var rig = await StartAsync(connect: false);

        var state = await rig.Quality.RefreshAsync(Ct);

        Assert.Same(ObsQualityState.EngineStarting, state);
        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);
        Assert.False(result.Ok);
        Assert.Equal(ObsQualityState.EngineStarting.Problem, result.Message);
        AssertObsUntouched(rig);
    }

    [Fact]
    public async Task NeverOffersOrRunsTheTwitchSignInFixForObs()
    {
        await using var rig = await StartAsync();

        var info = await rig.Profile.RefreshAsync(Ct);

        Assert.Null(info.Location);
        Assert.False(info.StaleTwitchSignIn);
        Assert.Equal(ObsProcessManager.BuiltInEngineMessage, info.Problem);
        var fix = await rig.Profile.FixTwitchSignInAsync(cancellationToken: Ct);
        Assert.False(fix.Ok);
        Assert.Equal(ObsProcessManager.BuiltInEngineMessage, fix.Message);
        AssertObsUntouched(rig);
    }

    private void AssertObsUntouched(Rig rig)
    {
        Assert.Equal(0, rig.Process.ClosedRuns);
        Assert.Equal(HerBasicIni, File.ReadAllText(BasicIniPath));
        Assert.False(Directory.Exists(rig.Harness.Paths.ObsBackupsDir) && Directory.EnumerateFileSystemEntries(rig.Harness.Paths.ObsBackupsDir).Any());
    }

    /// <summary>A running fake engine (answering like the real one's Simple-mode profile), the app's controller connected to it, and the real services.</summary>
    private async Task<Rig> StartAsync(bool streaming = false, bool connect = true, Action<FakeObsServer>? configure = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BasicIniPath)!);
        File.WriteAllText(Path.Combine(_obsConfig, "global.ini"), "[Basic]\r\nProfileDir=Untitled\r\n", Encoding.UTF8);
        File.WriteAllText(BasicIniPath, HerBasicIni, Encoding.UTF8);

        var obs = await FakeObsServer.StartAsync(obsVersion: EngineVersion, streaming: streaming, configure: s =>
        {
            s.SetVideoSettings(1920, 1080, 1280, 720, 30, 1);
            s.SetProfileParameter("Output", "Mode", "Simple");
            s.SetProfileParameter("SimpleOutput", "StreamEncoder", "nvenc");
            s.SetProfileParameter("SimpleOutput", "VBitrate", "2500");
            configure?.Invoke(s);
        });
        var harness = new EngineTestHarness();
        harness.Launcher.Obs = obs;
        harness.Settings.Current.Relay.ObsVideoBitrateKbps = 2500;
        var controller = new ObsController(
            harness.Settings,
            new TestSecrets(),
            harness.Relay,
            new TestOverlay(),
            NullLogger<ObsController>.Instance,
            new ObsWebSocketOptions { RequestTimeout = TimeSpan.FromSeconds(5) },
            harness.Supervisor);
        if (connect)
        {
            await harness.StartAsync();
            Assert.Equal(ObsConnectionState.Connected, (await controller.ConnectAsync(Ct)).State);
        }

        var process = new TestObsProcess(_obsConfig);
        var profile = new ObsProfileService(process, controller, harness.Settings, harness.Paths, TimeProvider.System, NullLogger<ObsProfileService>.Instance);
        var quality = new ObsQualityService(controller, process, profile, harness.Settings, harness.Paths, TimeProvider.System, NullLogger<ObsQualityService>.Instance);
        return new Rig(obs, harness, controller, process, profile, quality);
    }

    private sealed record Rig(FakeObsServer Obs, EngineTestHarness Harness, ObsController Controller, TestObsProcess Process, ObsProfileService Profile, ObsQualityService Quality) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Quality.Dispose();
            Profile.Dispose();
            await Controller.DisposeAsync();
            await Harness.DisposeAsync();
            await Obs.DisposeAsync();
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_obsConfig)) Directory.Delete(_obsConfig, recursive: true);
    }
}
