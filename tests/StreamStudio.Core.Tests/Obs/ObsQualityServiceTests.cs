using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Tools;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>
/// One-click quality presets against a fake OBS and real profile files: her setup is OBS's Simple mode with NVENC at 2500 kbps,
/// drawing at 1920 × 1080 and scaling to 1280 × 720 at 30 fps.
/// </summary>
public sealed class ObsQualityServiceTests : IDisposable
{
    private const string HerBasicIni =
        "[General]\r\nName=Untitled\r\n\r\n[Output]\r\nMode=Simple\r\n\r\n[SimpleOutput]\r\nFilePath=C:\\Users\\her\\Videos\r\nRecFormat2=mkv\r\n"
        + "StreamEncoder=nvenc\r\nVBitrate=2500\r\nABitrate=160\r\nNVENCPreset2=p5\r\n";

    private static readonly ObsVideoSettings HerVideo = new(1920, 1080, 1280, 720, 30, 1);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "StreamStudioCoreTests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConfigRoot => Path.Combine(_root, "obs-studio");

    private string ProfileFolder => Path.Combine(ConfigRoot, "basic", "profiles", "Untitled");

    private string BasicIniPath => Path.Combine(ProfileFolder, ObsProfileFiles.BasicIniName);

    private string StreamEncoderPath => Path.Combine(ProfileFolder, ObsProfileFiles.StreamEncoderName);

    [Theory]
    [InlineData(FakeObsServer.Obs29Version, FakeObsServer.WebSocket52Version, "jim_nvenc", "preset2")]
    [InlineData(FakeObsServer.CurrentObsVersion, FakeObsServer.CurrentWebSocketVersion, "obs_nvenc_h264_tex", "preset")]
    public async Task RecommendedMovesHerSimpleNvencSetupToCbrWithTwoSecondKeyframes(string obsVersion, string webSocketVersion, string encoderId, string presetKey)
    {
        await using var rig = await StartAsync(obsVersion, webSocketVersion);
        var before = await rig.Quality.RefreshAsync(Ct);
        Assert.Null(before.Problem);
        Assert.Null(before.MatchingPreset);
        Assert.Contains(before.Warnings, w => w.StartsWith("Twitch and TikTok want a keyframe every 2 seconds.", StringComparison.Ordinal));
        var steps = new List<string>();

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, new SyncProgress<string>(steps.Add), Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("Done. OBS now sends 1080p · 30 fps · 6000 kbps with a keyframe every 2 seconds. Twitch gets this quality unchanged.", result.Message);
        Assert.Equal(new[] { "Backing up OBS's settings…", "Changing the picture size…", "Closing OBS…", "Changing OBS's settings…", "Opening OBS again…" }, steps);
        Assert.Equal(1, rig.Process.ClosedRuns);

        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), rig.Server.VideoSettings);
        var videoRequest = Assert.Single(rig.Server.Payloads("SetVideoSettings"));
        Assert.False(videoRequest.TryGetProperty("baseWidth", out _));

        var basic = IniDocument.Load(BasicIniPath);
        Assert.Equal("Advanced", basic.Get("Output", "Mode"));
        Assert.Equal(encoderId, basic.Get("AdvOut", "Encoder"));
        Assert.Equal(@"C:\Users\her\Videos", basic.Get("AdvOut", "RecFilePath"));
        Assert.Equal("mkv", basic.Get("AdvOut", "RecFormat2"));
        Assert.Equal("160", basic.Get("AdvOut", "Track1Bitrate"));
        Assert.Equal("nvenc", basic.Get("SimpleOutput", "StreamEncoder"));

        var json = JsonNode.Parse(File.ReadAllText(StreamEncoderPath))!.AsObject();
        Assert.Equal("CBR", (string?)json["rate_control"]);
        Assert.Equal(6000, (int?)json["bitrate"]);
        Assert.Equal(2, (int?)json["keyint_sec"]);
        Assert.Equal("p5", (string?)json[presetKey]);
        Assert.False(json.ContainsKey(presetKey == "preset" ? "preset2" : "preset"));

        var backup = Assert.Single(BackupFolders(rig, "*-quality*"));
        Assert.Equal(HerBasicIni, File.ReadAllText(Path.Combine(backup, "Untitled", ObsProfileFiles.BasicIniName)));
        Assert.Equal(6000, rig.Settings.Current.Relay.ObsVideoBitrateKbps);

        var after = rig.Quality.Current;
        Assert.Null(after.Problem);
        Assert.True(after.CanRestore);
        Assert.Same(ObsQualityPreset.Recommended, after.MatchingPreset);
        Assert.Empty(after.Warnings);
    }

    [Fact]
    public async Task Reading_applying_and_restoring_the_quality_sends_the_same_requests()
    {
        await using var rig = await StartAsync();
        rig.Server.ClearRequests();

        await rig.Quality.RefreshAsync(Ct);
        ObsWire.AssertSent(rig.Server, """
            GetVideoSettings {}
            GetStreamServiceSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"StreamEncoder"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"Encoder"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"ApplyServiceSettings"}
            GetProfileList {}
            """);

        Assert.True((await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct)).Ok);
        ObsWire.AssertSent(rig.Server, """
            GetVideoSettings {}
            GetStreamServiceSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"StreamEncoder"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"Encoder"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"ApplyServiceSettings"}
            GetProfileList {}
            SetVideoSettings {"outputWidth":1920,"outputHeight":1080,"fpsNumerator":30,"fpsDenominator":1}
            GetVideoSettings {}
            GetStreamServiceSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"StreamEncoder"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"Encoder"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"ApplyServiceSettings"}
            GetProfileList {}
            """);

        Assert.True((await rig.Quality.RestoreAsync(cancellationToken: Ct)).Ok);
        ObsWire.AssertSent(rig.Server, """
            GetVideoSettings {}
            GetStreamServiceSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"StreamEncoder"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"Encoder"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"ApplyServiceSettings"}
            GetProfileList {}
            SetVideoSettings {"outputWidth":1280,"outputHeight":720,"fpsNumerator":30,"fpsDenominator":1}
            GetVideoSettings {}
            GetStreamServiceSettings {}
            GetProfileParameter {"parameterCategory":"Output","parameterName":"Mode"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"StreamEncoder"}
            GetProfileParameter {"parameterCategory":"SimpleOutput","parameterName":"VBitrate"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"Encoder"}
            GetProfileParameter {"parameterCategory":"AdvOut","parameterName":"ApplyServiceSettings"}
            GetProfileList {}
            """);
    }

    [Fact]
    public async Task RefusesWhileOBSMustStayOpenAndChangesNothing()
    {
        await using var rig = await StartAsync();
        rig.Process.WhyNotSafe = "OBS is streaming. Stop the stream first, then try again.";

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.Equal("OBS is streaming. Stop the stream first, then try again.", result.Message);
        Assert.Equal(HerVideo, rig.Server.VideoSettings);
        Assert.Empty(rig.Server.Payloads("SetVideoSettings"));
        AssertFilesUnchanged();
        Assert.Empty(BackupFolders(rig, "*"));
        Assert.Equal(0, rig.Process.ClosedRuns);
        Assert.False(rig.Quality.Current.CanRestore);
    }

    [Fact]
    public async Task OnlyShowsTheQualityOfOBSOnAnotherComputer()
    {
        await using var rig = await StartAsync();
        rig.Settings.Current.Obs.Host = "192.168.1.20";
        rig.Server.ClearRequests();

        var state = await rig.Quality.RefreshAsync(Ct);
        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);

        Assert.NotNull(state.Info);
        Assert.Equal("Stream Studio is connected to OBS on another computer, so it can only show its quality. Change it in OBS on that computer.", state.Problem);
        Assert.False(result.Ok);
        Assert.Equal(state.Problem, result.Message);
        Assert.Equal(HerVideo, rig.Server.VideoSettings);
        AssertFilesUnchanged();
        Assert.Equal(0, rig.Process.ClosedRuns);
        // Its stream settings include her stream key, so they're never read across the network.
        Assert.Contains("GetVideoSettings", rig.Server.RequestTypes);
        Assert.DoesNotContain("GetStreamServiceSettings", rig.Server.RequestTypes);
    }

    [Fact]
    public async Task StillReadsTheStreamServiceOfOBSOnThisPc()
    {
        await using var rig = await StartAsync();
        rig.Server.ClearRequests();

        var state = await rig.Quality.RefreshAsync(Ct);

        Assert.Null(state.Problem);
        Assert.Equal(HerVideo, state.Info?.Video);
        Assert.Equal(2500, state.Info?.BitrateKbps);
        Assert.Single(rig.Server.RequestTypes, type => type == "GetStreamServiceSettings");
    }

    [Fact]
    public async Task PutsThePictureSizeBackWhenOBSWontClose()
    {
        await using var rig = await StartAsync();
        rig.Process.CloseFailure = ObsActionResult.Failure("OBS is still open, so nothing was changed.");

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.Equal("OBS is still open, so nothing was changed.", result.Message);
        Assert.Equal(HerVideo, rig.Server.VideoSettings);
        Assert.Equal(2, rig.Server.Payloads("SetVideoSettings").Count());
        AssertFilesUnchanged();
        Assert.False(rig.Quality.Current.CanRestore);
        Assert.Equal(2500, rig.Settings.Current.Relay.ObsVideoBitrateKbps);
    }

    [Fact]
    public async Task ChangesNothingWhenOBSWouldOpenAnotherProfileNextTime()
    {
        await using var rig = await StartAsync();
        const string gamingIni = "[General]\r\nName=Gaming\r\n[Output]\r\nMode=Simple\r\n";
        var gaming = Path.Combine(ConfigRoot, "basic", "profiles", "Gaming");
        Directory.CreateDirectory(gaming);
        File.WriteAllText(Path.Combine(gaming, ObsProfileFiles.BasicIniName), gamingIni);
        rig.Process.WhileClosed = () => File.WriteAllText(Path.Combine(ConfigRoot, "global.ini"), "[Basic]\r\nProfileDir=Gaming\r\n");

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.Equal("OBS switched to another profile, so nothing was changed. Try again.", result.Message);
        Assert.Equal(HerVideo, rig.Server.VideoSettings);
        AssertFilesUnchanged();
        Assert.Equal(gamingIni, File.ReadAllText(Path.Combine(gaming, ObsProfileFiles.BasicIniName)));
        Assert.False(File.Exists(Path.Combine(gaming, ObsProfileFiles.StreamEncoderName)));
        Assert.False(rig.Quality.Current.CanRestore);
    }

    [Fact]
    public async Task ChangesNothingWhenOBSRefusesThePictureSize()
    {
        await using var rig = await StartAsync();
        rig.Server.FailRequestType = "SetVideoSettings";

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.StartsWith("OBS didn't accept the new picture size, so nothing was changed.", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, rig.Process.ClosedRuns);
        AssertFilesUnchanged();
        Assert.False(rig.Quality.Current.CanRestore);
        Assert.Equal(2500, rig.Settings.Current.Relay.ObsVideoBitrateKbps);
    }

    [Fact]
    public async Task SaysSoWhenOBSAlreadyUsesThePreset()
    {
        await using var rig = await StartAsync(
            basicIni: "[General]\r\nName=Untitled\r\n[Output]\r\nMode=Advanced\r\n[AdvOut]\r\nEncoder=jim_nvenc\r\n",
            advanced: true,
            configure: s =>
            {
                s.SetVideoSettings(1920, 1080, 1920, 1080, 30, 1);
                s.SetProfileParameter("AdvOut", "Encoder", "jim_nvenc");
            });
        File.WriteAllText(StreamEncoderPath, """{ "rate_control": "CBR", "bitrate": 6000, "keyint_sec": 2, "preset2": "p5" }""");

        var state = await rig.Quality.RefreshAsync(Ct);
        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);

        Assert.Same(ObsQualityPreset.Recommended, state.MatchingPreset);
        Assert.Empty(state.Warnings);
        Assert.True(result.Ok);
        Assert.Equal("OBS already uses these settings.", result.Message);
        Assert.Equal(6000, rig.Settings.Current.Relay.ObsVideoBitrateKbps);
        Assert.Equal(0, rig.Process.ClosedRuns);
        Assert.Empty(rig.Server.Payloads("SetVideoSettings"));
        Assert.Empty(BackupFolders(rig, "*"));
        Assert.False(rig.Quality.Current.CanRestore);
    }

    [Fact]
    public async Task KeepsTheNewSettingsAndTheUndoWhenOBSDoesntOpenAgain()
    {
        await using var rig = await StartAsync();
        rig.Process.ReopenFailure = "OBS didn't open again. Open it from the Start menu.";

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.StartsWith("Done.", result.Message, StringComparison.Ordinal);
        Assert.EndsWith("OBS didn't open again. Open it from the Start menu.", result.Message, StringComparison.Ordinal);
        Assert.Equal("Advanced", IniDocument.Load(BasicIniPath).Get("Output", "Mode"));
        Assert.True(File.Exists(StreamEncoderPath));
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), rig.Server.VideoSettings);
        Assert.Equal(6000, rig.Settings.Current.Relay.ObsVideoBitrateKbps);
        Assert.True(rig.Quality.Current.CanRestore);
    }

    [Fact]
    public async Task PutsBackHerOriginalSettingsAfterTwoPresetsAndARestart()
    {
        await using var rig = await StartAsync();
        var recommended = await rig.Quality.ApplyAsync(ObsQualityPreset.Recommended, cancellationToken: Ct);
        Assert.True(recommended.Ok, recommended.Message);
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        var smooth = await rig.Quality.ApplyAsync(ObsQualityPreset.Smooth, cancellationToken: Ct);
        Assert.True(smooth.Ok, smooth.Message);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1280, 720, 60, 1), rig.Server.VideoSettings);
        var smoothJson = JsonNode.Parse(File.ReadAllText(StreamEncoderPath))!;
        Assert.Equal(4500, (int?)smoothJson["bitrate"]);
        Assert.Equal("p5", (string?)smoothJson["preset2"]);
        Assert.Equal(2, BackupFolders(rig, "*-quality*").Length);

        using var restarted = rig.NewQualityService();
        Assert.True((await restarted.RefreshAsync(Ct)).CanRestore);
        var steps = new List<string>();
        var result = await restarted.RestoreAsync(new SyncProgress<string>(steps.Add), Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("OBS's quality settings are back to how they were.", result.Message);
        Assert.Equal(new[] { "Backing up OBS's settings…", "Putting the picture size back…", "Closing OBS…", "Changing OBS's settings…", "Opening OBS again…" }, steps);
        Assert.Equal(HerVideo, rig.Server.VideoSettings);
        var basic = IniDocument.Load(BasicIniPath);
        Assert.Equal("Simple", basic.Get("Output", "Mode"));
        foreach (var key in new[] { "Encoder", "RecFilePath", "RecFormat2", "Track1Bitrate" }) Assert.Null(basic.Get("AdvOut", key));
        Assert.Equal("nvenc", basic.Get("SimpleOutput", "StreamEncoder"));
        Assert.False(File.Exists(StreamEncoderPath));
        Assert.Equal("Simple", rig.Server.ProfileParameter("Output", "Mode"));
        Assert.Equal(2500, rig.Settings.Current.Relay.ObsVideoBitrateKbps);
        Assert.Single(BackupFolders(rig, "*-before-undo"));
        Assert.False(restarted.Current.CanRestore);
        Assert.Null(restarted.Current.MatchingPreset);

        var again = await restarted.RestoreAsync(cancellationToken: Ct);
        Assert.True(again.Ok);
        Assert.Equal("There's nothing to put back: Stream Studio hasn't changed OBS's quality.", again.Message);
    }

    [Fact]
    public async Task ExplainsWhatsWrongWithAnAdvancedSetup()
    {
        await using var rig = await StartAsync(
            basicIni: "[General]\r\nName=Untitled\r\n[Output]\r\nMode=Advanced\r\n[AdvOut]\r\nEncoder=jim_nvenc\r\n",
            advanced: true,
            configure: s => s.SetProfileParameter("AdvOut", "Encoder", "jim_nvenc"));
        File.WriteAllText(StreamEncoderPath, """{ "rate_control": "VBR", "bitrate": 8000 }""");

        var state = await rig.Quality.RefreshAsync(Ct);

        var info = Assert.IsType<ObsQualityInfo>(state.Info);
        Assert.True(info.AdvancedMode);
        Assert.Equal("VBR", info.RateControl);
        Assert.Equal(8000, info.BitrateKbps);
        Assert.Contains("Bitrate: 8000 kbps, changing (VBR)", state.Description);
        Assert.Equal(3, state.Warnings.Count);
        Assert.Null(state.MatchingPreset);
    }

    [Fact]
    public async Task KnowsOBS31sNvencStreamsAt10000KbpsUntilItsChanged()
    {
        await using var rig = await StartAsync(
            FakeObsServer.CurrentObsVersion,
            FakeObsServer.CurrentWebSocketVersion,
            "[General]\r\nName=Untitled\r\n[Output]\r\nMode=Advanced\r\n[AdvOut]\r\nEncoder=obs_nvenc_h264_tex\r\n",
            advanced: true,
            configure: s => s.SetProfileParameter("AdvOut", "Encoder", "obs_nvenc_h264_tex"));

        var state = await rig.Quality.RefreshAsync(Ct);

        Assert.Equal(10000, Assert.IsType<ObsQualityInfo>(state.Info).BitrateKbps);
        Assert.Contains(state.Warnings, w => w.StartsWith("Twitch recommends 6000 kbps or less.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(FakeObsServer.Obs29Version, FakeObsServer.WebSocket52Version, "jim_nvenc")]
    [InlineData(FakeObsServer.CurrentObsVersion, FakeObsServer.CurrentWebSocketVersion, "obs_nvenc_h264_tex")]
    public async Task SharpAndSmoothSendsHerOwnObs1080pAt60OnHerGraphicsCardAndCanBeUndone(string obsVersion, string webSocketVersion, string encoderId)
    {
        await using var rig = await StartAsync(obsVersion, webSocketVersion);
        var before = await rig.Quality.RefreshAsync(Ct);
        Assert.Equal(ObsPresetFit.BestFit, ObsQuality.Fit(Assert.IsType<ObsQualityInfo>(before.Info), ObsQualityPreset.SharpSmooth));
        var steps = new List<string>();

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.SharpSmooth, new SyncProgress<string>(steps.Add), Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("Done. OBS now sends 1080p · 60 fps · 6000 kbps with a keyframe every 2 seconds. Twitch gets this quality unchanged.", result.Message);
        Assert.Equal(new[] { "Backing up OBS's settings…", "Changing the picture size…", "Closing OBS…", "Changing OBS's settings…", "Opening OBS again…" }, steps);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 60, 1), rig.Server.VideoSettings);
        Assert.Equal(encoderId, IniDocument.Load(BasicIniPath).Get("AdvOut", "Encoder"));
        var json = JsonNode.Parse(File.ReadAllText(StreamEncoderPath))!.AsObject();
        Assert.Equal("CBR", (string?)json["rate_control"]);
        Assert.Equal(6000, (int?)json["bitrate"]);
        Assert.Equal(2, (int?)json["keyint_sec"]);
        Assert.Equal(6000, rig.Settings.Current.Relay.ObsVideoBitrateKbps);
        Assert.Same(ObsQualityPreset.SharpSmooth, rig.Quality.Current.MatchingPreset);
        Assert.Empty(rig.Quality.Current.Warnings);

        var undo = await rig.Quality.RestoreAsync(cancellationToken: Ct);

        Assert.True(undo.Ok, undo.Message);
        Assert.Equal(HerVideo, rig.Server.VideoSettings);
        Assert.False(File.Exists(StreamEncoderPath));
        Assert.Equal(2500, rig.Settings.Current.Relay.ObsVideoBitrateKbps);
    }

    [Fact]
    public async Task FromRecommendedToSharpAndSmoothOnlyTheFramesASecondChangeAndObsStaysOpen()
    {
        await using var rig = await StartAtRecommendedAsync();
        Assert.Same(ObsQualityPreset.Recommended, (await rig.Quality.RefreshAsync(Ct)).MatchingPreset);
        var encoderJson = File.ReadAllText(StreamEncoderPath);
        var steps = new List<string>();

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.SharpSmooth, new SyncProgress<string>(steps.Add), Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(new[] { "Backing up OBS's settings…", "Changing to 60 frames a second…" }, steps);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 60, 1), rig.Server.VideoSettings);
        Assert.Equal(0, rig.Process.ClosedRuns);
        Assert.Equal(encoderJson, File.ReadAllText(StreamEncoderPath));
        Assert.Same(ObsQualityPreset.SharpSmooth, rig.Quality.Current.MatchingPreset);
    }

    [Fact]
    public async Task SaysPlainlyWhenObsRefuses60FramesASecond()
    {
        await using var rig = await StartAtRecommendedAsync();
        rig.Server.FailRequestType = "SetVideoSettings";

        var result = await rig.Quality.ApplyAsync(ObsQualityPreset.SharpSmooth, cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.StartsWith("OBS didn't accept 60 frames a second, so nothing was changed.", result.Message, StringComparison.Ordinal);
        Assert.Equal(new ObsVideoSettings(1920, 1080, 1920, 1080, 30, 1), rig.Server.VideoSettings);
        Assert.Equal(0, rig.Process.ClosedRuns);
        Assert.False(rig.Quality.Current.CanRestore);
    }

    /// <summary>Her OBS already on Recommended: Advanced mode, NVENC, 1080p at 30, CBR 6000 kbps, 2-second keyframes.</summary>
    private async Task<Rig> StartAtRecommendedAsync()
    {
        var rig = await StartAsync(
            basicIni: "[General]\r\nName=Untitled\r\n[Output]\r\nMode=Advanced\r\n[AdvOut]\r\nEncoder=jim_nvenc\r\n",
            advanced: true,
            configure: s =>
            {
                s.SetVideoSettings(1920, 1080, 1920, 1080, 30, 1);
                s.SetProfileParameter("AdvOut", "Encoder", "jim_nvenc");
            });
        File.WriteAllText(StreamEncoderPath, """{ "rate_control": "CBR", "bitrate": 6000, "keyint_sec": 2, "preset2": "p5" }""");
        return rig;
    }

    private void AssertFilesUnchanged()
    {
        Assert.Equal(HerBasicIni, File.ReadAllText(BasicIniPath));
        Assert.False(File.Exists(StreamEncoderPath));
    }

    private static string[] BackupFolders(Rig rig, string pattern) =>
        Directory.Exists(rig.Paths.ObsBackupsDir) ? Directory.GetDirectories(rig.Paths.ObsBackupsDir, pattern) : [];

    /// <summary>
    /// Her OBS profile on disk, a fake OBS reporting the same settings, and the real quality and profile services.
    /// When OBS "opens again", the fake reads the output mode and encoder from basic.ini, the way OBS does when it starts.
    /// </summary>
    private async Task<Rig> StartAsync(
        string obsVersion = FakeObsServer.Obs29Version,
        string webSocketVersion = FakeObsServer.WebSocket52Version,
        string basicIni = HerBasicIni,
        bool advanced = false,
        Action<FakeObsServer>? configure = null)
    {
        Directory.CreateDirectory(ProfileFolder);
        File.WriteAllText(Path.Combine(ConfigRoot, "global.ini"), "[Basic]\r\nProfileDir=Untitled\r\n", Encoding.UTF8);
        File.WriteAllText(BasicIniPath, basicIni, Encoding.UTF8);
        var server = await FakeObsServer.StartAsync(obsVersion: obsVersion, obsWebSocketVersion: webSocketVersion, advancedOutput: advanced, configure: s =>
        {
            s.SetVideoSettings(HerVideo.BaseWidth, HerVideo.BaseHeight, HerVideo.OutputWidth, HerVideo.OutputHeight, HerVideo.FpsNumerator, HerVideo.FpsDenominator);
            s.SetProfileParameter("SimpleOutput", "StreamEncoder", "nvenc");
            s.SetProfileParameter("SimpleOutput", "VBitrate", "2500");
            configure?.Invoke(s);
        });
        var settings = new TestSettings(server.Port);
        settings.Current.Relay.ObsVideoBitrateKbps = 2500;
        var controller = await ObsTestFactory.ConnectedControllerAsync(server, settings);
        var paths = AppPaths.ForRoot(Path.Combine(_root, "app"));
        paths.EnsureCreated();
        var basicIniPath = BasicIniPath;
        var process = new TestObsProcess(ConfigRoot)
        {
            AfterReopen = () =>
            {
                var basic = IniDocument.Load(basicIniPath);
                server.SetProfileParameter("Output", "Mode", basic.Get("Output", "Mode") ?? "Simple");
                server.SetProfileParameter("AdvOut", "Encoder", basic.Get("AdvOut", "Encoder"));
            },
        };
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var profile = new ObsProfileService(process, controller, settings, paths, time, NullLogger<ObsProfileService>.Instance);
        var quality = new ObsQualityService(controller, process, profile, settings, paths, time, NullLogger<ObsQualityService>.Instance);
        return new Rig(server, settings, controller, paths, process, profile, quality, time);
    }

    private sealed record Rig(
        FakeObsServer Server,
        TestSettings Settings,
        ObsController Controller,
        AppPaths Paths,
        TestObsProcess Process,
        ObsProfileService Profile,
        ObsQualityService Quality,
        FakeTimeProvider Time) : IAsyncDisposable
    {
        /// <summary>A fresh quality service, as after restarting Stream Studio (it only has the restore point on disk).</summary>
        public ObsQualityService NewQualityService() => new(Controller, Process, Profile, Settings, Paths, Time, NullLogger<ObsQualityService>.Instance);

        public async ValueTask DisposeAsync()
        {
            Quality.Dispose();
            Profile.Dispose();
            await Controller.DisposeAsync();
            await Server.DisposeAsync();
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
