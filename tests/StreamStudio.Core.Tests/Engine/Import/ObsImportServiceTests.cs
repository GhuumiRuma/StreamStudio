using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.Core.Tools;
using StreamStudio.Engine.Contracts;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Tests.Engine.Import;

/// <summary>
/// Copying her OBS scenes into the built-in engine, end to end with in-process fake engines: from a made-up OBS
/// settings folder (never the real one) to the engine running the copied scenes, or everything put back.
/// </summary>
public sealed class ObsImportServiceTests : IAsyncDisposable
{
    private const string CameraId = "test-camera-id";
    private const string MicId = "{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}";
    private const string LiveMessage = "You're live right now. Stop streaming first, then copy your scenes from OBS.";
    private const string PutBack = "so Stream Studio put everything back the way it was.";

    private const string Profile = """
        [General]
        Name=Streaming

        [Output]
        Mode=Simple

        [SimpleOutput]
        VBitrate=2500
        StreamEncoder=nvenc
        ABitrate=160

        [Video]
        BaseCX=1920
        BaseCY=1080
        OutputCX=1280
        OutputCY=720
        FPSType=0
        FPSCommon=30
        """;

    private static readonly EngineSupervisorOptions QuickToGiveUp = EngineTestHarness.DefaultOptions with { ConnectTimeout = TimeSpan.FromSeconds(1) };

    private readonly List<EngineTestHarness> _harnesses = [];
    private readonly string _testRoot = Path.Combine(Path.GetTempPath(), "ss-engine-tests", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
    private readonly string _obs;
    private readonly EngineTestHarness _harness;
    private readonly TestOverlay _overlay = new();
    private readonly CaptureLogger<ObsImportService> _logger = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2025, 5, 4, 18, 30, 0, TimeSpan.Zero));

    public ObsImportServiceTests()
    {
        _obs = Path.Combine(_testRoot, "obs-studio");
        WriteObs("global.ini", "[General]\nLanguage=en-US\n\n[Basic]\nProfile=Streaming\nProfileDir=Streaming\nSceneCollection=Untitled\nSceneCollectionFile=Untitled\n");
        WriteObs(@"basic\profiles\Streaming\basic.ini", Profile);
        WriteObs(@"basic\scenes\Untitled.json", HerCollection().ToJsonString());
        _harness = NewHarness();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var harness in _harnesses)
        {
            await harness.DisposeAsync();
        }

        try
        {
            Directory.Delete(_testRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // --- Looking for her scenes ------------------------------------------------------------------------------

    [Fact]
    public async Task CheckFindsHerScenes()
    {
        var availability = await Service().CheckAsync(Ct);

        Assert.Equal(new ObsImportAvailability(true, "Untitled", 2, 4, null), availability);
    }

    [Fact]
    public async Task CheckSaysSoWhenThereIsNoObs()
    {
        var availability = await Service(environment: _ => null).CheckAsync(Ct);

        Assert.Equal(ObsImportAvailability.NotFound("Stream Studio couldn't find OBS's settings on this PC."), availability);
    }

    [Fact]
    public async Task AnObsWithoutScenesHasNothingToCopy()
    {
        Directory.Delete(Path.Combine(_obs, "basic", "scenes"), recursive: true);
        await _harness.StartAsync();

        var availability = await Service().CheckAsync(Ct);
        var error = await Assert.ThrowsAsync<ObsImportException>(() => Service().ImportAsync(cancellationToken: Ct));

        Assert.Equal(ObsImportAvailability.NotFound("OBS on this PC doesn't have any scenes to copy."), availability);
        Assert.Equal("OBS on this PC doesn't have any scenes to copy.", error.Message);
        AssertNothingChanged(_harness);
    }

    // --- Copying them ----------------------------------------------------------------------------------------

    [Fact]
    public async Task CopiesHerScenesAndSwitchesToTheBuiltInEngine()
    {
        await _harness.StartAsync();
        var obsBefore = Snapshot(_obs);
        var steps = new Steps();

        var report = await Service().ImportAsync(steps, Ct);

        Assert.Equal("Untitled", report.CollectionName);
        Assert.Equal(2, report.Scenes);
        Assert.Equal(4, report.Sources);
        Assert.Equal("1280×720 at 30 fps, 2500 kbps", report.Picture);
        Assert.Empty(report.Notes);
        Assert.True(report.Complete);
        Assert.Equal(_time.GetUtcNow(), report.ImportedAt);
        Assert.Null(report.PreviousScenesBackup);

        // The engine's scenes show this PC's overlay link; its settings have her picture and quality.
        var scenes = JsonNode.Parse(File.ReadAllText(_harness.Paths.EngineScenesFile))!.AsObject();
        var overlay = ObsImportMapper.AllSources(scenes).Single(s => (string?)s["name"] == "Stream Studio Overlay");
        Assert.Equal(_overlay.OverlayUrl, (string?)overlay["settings"]!["url"]);
        Assert.Equal(new string?[] { "Just Chatting", "Browser" }, ObsImportMapper.AllSources(scenes).Where(s => (string?)s["id"] == "scene").Select(s => (string?)s["name"]));
        Assert.Equal(CameraId, (string?)ObsImportMapper.AllSources(scenes).Single(s => (string?)s["name"] == "Webcam")["settings"]!["video_device_id"]);
        var engineSettings = JsonNode.Parse(File.ReadAllText(_harness.Paths.EngineSettingsFile))!;
        Assert.Equal(1920, (int)engineSettings["video"]!["baseWidth"]!);
        Assert.Equal(720, (int)engineSettings["video"]!["outputHeight"]!);
        Assert.Equal(30, (int)engineSettings["video"]!["fpsNumerator"]!);
        Assert.Equal("Simple", (string?)engineSettings["profile"]!["Output"]!["Mode"]);
        Assert.Equal("2500", (string?)engineSettings["profile"]!["SimpleOutput"]!["VBitrate"]);
        Assert.Equal("160", (string?)engineSettings["profile"]!["SimpleOutput"]!["ABitrate"]);
        Assert.Equal("nvenc", (string?)engineSettings["profile"]!["SimpleOutput"]!["StreamEncoder"]);
        Assert.Empty(Directory.EnumerateFiles(_harness.Paths.EngineDir, "*.tmp", SearchOption.AllDirectories));
        Assert.True(File.Exists(Path.Combine(_harness.Paths.EngineDir, ObsImportService.ReportFileName)));

        var settings = _harness.Settings.Current;
        Assert.Equal(VideoEngineKind.BuiltIn, settings.VideoEngine);
        Assert.Equal(_time.GetUtcNow(), settings.BuiltInEngine.ImportedFromObsAt);
        Assert.True(settings.BuiltInEngine.SetupOfferDismissed);
        Assert.Equal(2500, settings.Relay.ObsVideoBitrateKbps);
        Assert.Equal(160, settings.Relay.ObsAudioBitrateKbps);

        Assert.True(_harness.Supervisor.Status.IsRunning);
        Assert.Single(_harness.Launcher.Started);
        Assert.Equal(0, _harness.Tools.InstallEngineCalls);
        Assert.Equal(
            new[] { "Reading your OBS scenes…", "Copying your scenes…", "Starting the video engine with your scenes…", "Checking your cameras and microphones…" },
            steps.Items.Select(s => s.Step));

        Assert.Equal(obsBefore, Snapshot(_obs));
        Assert.DoesNotContain("token=", _logger.AllText + _harness.Logger.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopsTheRunningEngineAndKeepsACopyOfTheScenesItReplaces()
    {
        const string Existing = """{ "name": "Stream Studio", "sources": [] }""";
        Directory.CreateDirectory(_harness.Paths.EngineDir);
        File.WriteAllText(_harness.Paths.EngineScenesFile, Existing);
        File.WriteAllText(_harness.Paths.EngineSettingsFile, """{ "version": 1, "studioMode": true, "monitoringDevice": { "id": "headphones-id", "name": "Headphones" } }""");
        _harness.Settings.Current.VideoEngine = VideoEngineKind.BuiltIn;
        await _harness.StartRunningAsync();

        var report = await Service().ImportAsync(cancellationToken: Ct);

        var backup = report.PreviousScenesBackup;
        Assert.NotNull(backup);
        Assert.Equal(_harness.Paths.EngineBackupsDir, Path.GetDirectoryName(backup));
        Assert.StartsWith("before-import-", Path.GetFileName(backup), StringComparison.Ordinal);
        Assert.Equal(Existing, File.ReadAllText(backup));

        // What the engine saved itself (headphones, Studio Mode) stays.
        var engineSettings = JsonNode.Parse(File.ReadAllText(_harness.Paths.EngineSettingsFile))!;
        Assert.True((bool)engineSettings["studioMode"]!);
        Assert.Equal("headphones-id", (string?)engineSettings["monitoringDevice"]!["id"]);
        Assert.Equal(1280, (int)engineSettings["video"]!["outputWidth"]!);

        // The engine that ran the old scenes was closed properly, and a new one runs the copied scenes.
        await _harness.WaitForRunningEngineAsync(2);
        Assert.True(_harness.Launcher.Started[0].ShutdownRequested);
    }

    [Fact]
    public async Task TheReportSaysWhatNeedsHerAttention()
    {
        _harness.Launcher.DefaultPlan = new FakeEnginePlan
        {
            Unsupported = [("Visualizer", "spectralizer", null), ("Mic/Aux", "vst_filter", "VST 2.x Plug-in")],
            Devices = new Dictionary<string, IReadOnlyList<(string Id, string Name)>>
            {
                [EngineProtocol.DeviceKinds.Camera] = [("some-other-camera", "Another camera")],
                [EngineProtocol.DeviceKinds.Microphone] = [(MicId, "Microphone")],
            },
            Notices = ["Your scenes were saved by a newer OBS, so some settings may look different."],
        };
        await _harness.StartAsync();

        var report = await Service().ImportAsync(cancellationToken: Ct);

        Assert.False(report.Complete);
        Assert.Equal(
            new[]
            {
                new ObsImportNote(ObsImportNoteKind.NotImported, "“Visualizer” needs the Spectralizer plugin, which Stream Studio doesn't include, so it stays blank."),
                new ObsImportNote(ObsImportNoteKind.NotImported, "The “VST 2.x Plug-in” filter on “Mic/Aux” needs a VST plugin, which Stream Studio doesn't include, so it's skipped."),
                new ObsImportNote(ObsImportNoteKind.Action, "Camera not found: pick your camera for “Webcam” in Studio."),
                new ObsImportNote(ObsImportNoteKind.Changed, "Your scenes were saved by a newer OBS, so some settings may look different."),
            },
            report.Notes);

        // The report is kept for Settings, readable by the next start of the app.
        Assert.Contains("\"NotImported\"", File.ReadAllText(Path.Combine(_harness.Paths.EngineDir, ObsImportService.ReportFileName)), StringComparison.Ordinal);
        var remembered = Service().LastReport;
        Assert.NotNull(remembered);
        Assert.Equal(report.CollectionName, remembered.CollectionName);
        Assert.Equal(report.Picture, remembered.Picture);
        Assert.Equal(report.ImportedAt, remembered.ImportedAt);
        Assert.Equal(report.Notes, remembered.Notes);
    }

    [Fact]
    public async Task DevicesThatArePluggedInNeedNothing()
    {
        _harness.Launcher.DefaultPlan = new FakeEnginePlan
        {
            Devices = new Dictionary<string, IReadOnlyList<(string Id, string Name)>>
            {
                [EngineProtocol.DeviceKinds.Camera] = [(CameraId.ToUpperInvariant(), "Camera")],
                [EngineProtocol.DeviceKinds.Microphone] = [(MicId, "Microphone")],
            },
        };
        await _harness.StartAsync();

        var report = await Service().ImportAsync(cancellationToken: Ct);

        Assert.Empty(report.Notes);
    }

    [Fact]
    public async Task NoReportUntilSheCopiesHerScenes()
    {
        Assert.Null(Service().LastReport);

        Directory.CreateDirectory(_harness.Paths.EngineDir);
        File.WriteAllText(Path.Combine(_harness.Paths.EngineDir, ObsImportService.ReportFileName), "not json");

        Assert.Null(Service().LastReport);
    }

    // --- The video engine download -----------------------------------------------------------------------------

    [Fact]
    public async Task DownloadsTheVideoEngineFirstWhenItIsntThereYet()
    {
        _harness.Tools.EngineRuntimeDirectory = null;
        _harness.Tools.Status = _harness.Tools.Status with { EngineState = ToolsState.NotInstalled };
        _harness.Tools.OnInstallEngine = progress =>
        {
            progress?.Report(new ToolInstallProgress("Downloading the video engine", 50, 200));
            _harness.Tools.EngineRuntimeDirectory = @"C:\fake\obs-runtime";
            _harness.Tools.Status = _harness.Tools.Status with { EngineState = ToolsState.Ready };
            _harness.Tools.RaiseChanged();
            return Task.CompletedTask;
        };
        await _harness.StartAsync();
        var steps = new Steps();

        await Service().ImportAsync(steps, Ct);

        Assert.Equal(1, _harness.Tools.InstallEngineCalls);
        Assert.Equal(
            new[]
            {
                new ObsImportProgress("Reading your OBS scenes…"),
                new ObsImportProgress("Downloading the video engine…", 0),
                new ObsImportProgress("Downloading the video engine", 0.25),
                new ObsImportProgress("Copying your scenes…"),
                new ObsImportProgress("Starting the video engine with your scenes…"),
                new ObsImportProgress("Checking your cameras and microphones…"),
            },
            steps.Items);
        await _harness.WaitForRunningEngineAsync(1);
    }

    [Fact]
    public async Task ADownloadThatFailsChangesNothing()
    {
        const string Failure = "Couldn't download the video engine — check your internet connection and try again.";
        _harness.Tools.EngineRuntimeDirectory = null;
        _harness.Tools.OnInstallEngine = _ =>
        {
            _harness.Tools.Status = _harness.Tools.Status with { EngineState = ToolsState.Failed, EngineError = Failure };
            return Task.CompletedTask;
        };
        await _harness.StartAsync();

        var error = await Assert.ThrowsAsync<ObsImportException>(() => Service().ImportAsync(cancellationToken: Ct));

        Assert.Equal(Failure, error.Message);
        AssertNothingChanged(_harness);
        Assert.Empty(_harness.Launcher.Started);
    }

    [Fact]
    public async Task OnlyOneCopyRunsAtATime()
    {
        var download = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _harness.Tools.EngineRuntimeDirectory = null;
        _harness.Tools.OnInstallEngine = async _ =>
        {
            await download.Task;
            _harness.Tools.EngineRuntimeDirectory = @"C:\fake\obs-runtime";
            _harness.Tools.RaiseChanged();
        };
        await _harness.StartAsync();
        var service = Service();

        var first = service.ImportAsync(cancellationToken: Ct);
        await EngineTestHarness.EventuallyAsync(() => _harness.Tools.InstallEngineCalls == 1, "the first copy to start downloading the engine");
        var second = await Assert.ThrowsAsync<ObsImportException>(() => service.ImportAsync(cancellationToken: Ct));
        download.SetResult();
        var report = await first.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal("Stream Studio is already copying your scenes.", second.Message);
        Assert.Equal("Untitled", report.CollectionName);
        Assert.Equal(1, _harness.Tools.InstallEngineCalls);
    }

    // --- Never while live --------------------------------------------------------------------------------------

    [Fact]
    public async Task WaitsUntilSheStopsStreaming()
    {
        _harness.Relay.Status = RelayStatus.Initial with { Phase = RelayPhase.Live };
        await _harness.StartAsync();

        var error = await Assert.ThrowsAsync<ObsImportException>(() => Service().ImportAsync(cancellationToken: Ct));

        Assert.Equal(LiveMessage, error.Message);
        AssertNothingChanged(_harness);
        Assert.Empty(_harness.Launcher.Started);
    }

    [Fact]
    public async Task WaitsUntilTheBuiltInEngineStopsStreaming()
    {
        _harness.Settings.Current.VideoEngine = VideoEngineKind.BuiltIn;
        var connection = await _harness.StartRunningAsync();
        await connection.Channel.RequestAsync("StartStream", null, TimeSpan.FromSeconds(5), Ct);

        var error = await Assert.ThrowsAsync<ObsImportException>(() => Service().ImportAsync(cancellationToken: Ct));

        Assert.Equal(LiveMessage, error.Message);
        Assert.True(connection.IsOpen);
        Assert.True(_harness.Launcher.Latest!.Streaming);
        Assert.Single(_harness.Launcher.Started);
        Assert.False(File.Exists(_harness.Paths.EngineScenesFile));
        Assert.Null(_harness.Settings.Current.BuiltInEngine.ImportedFromObsAt);
    }

    // --- Putting everything back -------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ScenesTheEngineCantOpenPutEverythingBack(bool hadScenes, bool engineFellBackToABackup)
    {
        const string Scenes = """{ "name": "Stream Studio", "sources": [] }""";
        const string EngineSettings = """{ "version": 1, "studioMode": true }""";
        if (hadScenes)
        {
            Directory.CreateDirectory(_harness.Paths.EngineDir);
            File.WriteAllText(_harness.Paths.EngineScenesFile, Scenes);
            File.WriteAllText(_harness.Paths.EngineSettingsFile, EngineSettings);
            _harness.Settings.Current.VideoEngine = VideoEngineKind.OwnObs;
        }

        _harness.Launcher.Enqueue(engineFellBackToABackup
            ? new FakeEnginePlan { FromBackup = "scenes-20250504-120000.json" }
            : new FakeEnginePlan { CreatedDefaultCollection = true });
        await _harness.StartAsync();

        var error = await Assert.ThrowsAsync<ObsImportException>(() => Service().ImportAsync(cancellationToken: Ct));

        Assert.Equal($"The video engine couldn't open your OBS scenes, {PutBack}", error.Message);
        AssertNothingChanged(_harness, hadScenes ? Scenes : null, hadScenes ? EngineSettings : null, hadScenes ? VideoEngineKind.OwnObs : null);
        await _harness.WaitForStateAsync(BuiltInEngineState.Off);
        Assert.True(_harness.Launcher.Started[0].ShutdownRequested);
    }

    [Fact]
    public async Task AnEngineThatWontStartPutsEverythingBackAndSheCanTryAgain()
    {
        _harness.Launcher.Enqueue(new FakeEnginePlan { ExitBeforeConnect = EngineExitCodes.LibobsLoadFailed });
        await _harness.StartAsync();
        var service = Service();

        var error = await Assert.ThrowsAsync<ObsImportException>(() => service.ImportAsync(cancellationToken: Ct));

        Assert.StartsWith($"The video engine couldn't start, {PutBack} ", error.Message, StringComparison.Ordinal);
        Assert.Contains("missing or damaged", error.Message, StringComparison.Ordinal);
        AssertNothingChanged(_harness);
        await _harness.WaitForStateAsync(BuiltInEngineState.Off);

        var report = await service.ImportAsync(cancellationToken: Ct);

        Assert.Equal("Untitled", report.CollectionName);
        Assert.Equal(VideoEngineKind.BuiltIn, _harness.Settings.Current.VideoEngine);
        await _harness.WaitForRunningEngineAsync(2);
    }

    [Fact]
    public async Task AnEngineThatTakesTooLongPutsEverythingBack()
    {
        var harness = NewHarness(QuickToGiveUp);
        harness.Launcher.Enqueue(new FakeEnginePlan { NeverConnect = true });
        await harness.StartAsync();

        var error = await Assert.ThrowsAsync<ObsImportException>(() => Service(harness, startTimeout: TimeSpan.FromMilliseconds(300)).ImportAsync(cancellationToken: Ct));

        Assert.Equal($"The video engine took too long to start, {PutBack} Try again.", error.Message);
        AssertNothingChanged(harness);
        await harness.WaitForStateAsync(BuiltInEngineState.Off);
    }

    [Fact]
    public async Task CancellingWhileTheEngineStartsPutsEverythingBack()
    {
        var harness = NewHarness(QuickToGiveUp);
        harness.Launcher.Enqueue(new FakeEnginePlan { NeverConnect = true });
        await harness.StartAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var steps = new Steps(step =>
        {
            if (step.Step.StartsWith("Starting the video engine", StringComparison.Ordinal))
            {
                cancel.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(harness).ImportAsync(steps, cancel.Token));

        AssertNothingChanged(harness);
        await harness.WaitForStateAsync(BuiltInEngineState.Off);
    }

    // --- Words -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("vlc_source", "the VLC plugin")]
    [InlineData("ndi_source", "the NDI plugin")]
    [InlineData("streamfx-filter-blur", "the StreamFX plugin")]
    [InlineData("shader_filter", "the Shaderfilter plugin")]
    [InlineData("move_source_filter", "the Move plugin")]
    [InlineData("decklink-input", "a Blackmagic DeckLink card")]
    [InlineData("game_capture", "OBS's game capture")]
    [InlineData("some_plugin_source", "the “some_plugin_source” plugin")]
    public void NamesThePluginASourceNeeds(string kind, string expected) =>
        Assert.Equal(expected, ObsImportService.FriendlyKind(kind));

    [Fact]
    public void DescribesThePictureInPlainWords()
    {
        Assert.Null(ObsImportService.Describe(null, null));
        Assert.Equal("1920×1080 at 59.94 fps", ObsImportService.Describe(new ObsImportVideo(1920, 1080, 1920, 1080, 60000, 1001), null));
        Assert.Equal("4500 kbps", ObsImportService.Describe(null, new ObsImportQuality(4500, 160, null)));
    }

    // --- Helpers -----------------------------------------------------------------------------------------------

    private static JsonObject HerCollection() => ObsImportMapperTests.Collection(
        [
            ObsImportMapperTests.Scene("Just Chatting"),
            ObsImportMapperTests.Scene("Browser"),
            ObsImportMapperTests.Source("Webcam", "dshow_input", new JsonObject { ["video_device_id"] = CameraId }),
        ],
        desktopAudio: ObsImportMapperTests.Source("Desktop Audio", "wasapi_output_capture", new JsonObject { ["device_id"] = "default" }),
        mic: ObsImportMapperTests.Source("Mic/Aux", "wasapi_input_capture", new JsonObject { ["device_id"] = MicId }));

    /// <summary>A fake-engine supervisor for someone who hasn't picked a video engine yet.</summary>
    private EngineTestHarness NewHarness(EngineSupervisorOptions? options = null)
    {
        var harness = new EngineTestHarness(options);
        harness.Settings.Current.VideoEngine = null;
        _harnesses.Add(harness);
        return harness;
    }

    private ObsImportService Service(EngineTestHarness? harness = null, Func<string, string?>? environment = null, TimeSpan? startTimeout = null)
    {
        harness ??= _harness;
        return new ObsImportService(
            harness.Settings,
            harness.Tools,
            harness.Relay,
            harness.Supervisor,
            _overlay,
            null,
            harness.Paths,
            _time,
            _logger,
            new ObsImportOptions
            {
                Environment = environment ?? (name => name == ObsImportLocator.ConfigDirVariable ? _obs : null),
                AppDataFolder = string.Empty,
                StartTimeout = startTimeout ?? TimeSpan.FromSeconds(10),
                RequestTimeout = TimeSpan.FromSeconds(5),
                PathExists = _ => true,
            });
    }

    /// <summary>The engine's files are as they were (null: not there), the settings unchanged, and no report.</summary>
    private static void AssertNothingChanged(EngineTestHarness harness, string? scenes = null, string? engineSettings = null, VideoEngineKind? engine = null)
    {
        AssertFile(harness.Paths.EngineScenesFile, scenes);
        AssertFile(harness.Paths.EngineSettingsFile, engineSettings);
        Assert.False(File.Exists(Path.Combine(harness.Paths.EngineDir, ObsImportService.ReportFileName)));
        if (Directory.Exists(harness.Paths.EngineDir))
        {
            Assert.Empty(Directory.EnumerateFiles(harness.Paths.EngineDir, "*.tmp", SearchOption.AllDirectories));
        }

        var settings = harness.Settings.Current;
        Assert.Equal(engine, settings.VideoEngine);
        Assert.Null(settings.BuiltInEngine.ImportedFromObsAt);
        Assert.False(settings.BuiltInEngine.SetupOfferDismissed);
        Assert.Equal(6000, settings.Relay.ObsVideoBitrateKbps);
        Assert.Equal(160, settings.Relay.ObsAudioBitrateKbps);
    }

    private static void AssertFile(string path, string? text)
    {
        if (text is null)
        {
            Assert.False(File.Exists(path), $"{Path.GetFileName(path)} should not be there.");
        }
        else
        {
            Assert.Equal(text, File.ReadAllText(path));
        }
    }

    private void WriteObs(string relative, string text)
    {
        var path = Path.Combine(_obs, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.ReplaceLineEndings("\r\n"));
    }

    /// <summary>Every folder and file with its size, time and contents' hash.</summary>
    private static string Snapshot(string root)
    {
        var entries = Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => File.Exists(path)
                ? string.Create(CultureInfo.InvariantCulture, $"{Path.GetRelativePath(root, path)}|{new FileInfo(path).Length}|{File.GetLastWriteTimeUtc(path):O}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}")
                : Path.GetRelativePath(root, path) + @"\");
        return string.Join(Environment.NewLine, entries);
    }

    /// <summary>Records the steps as they're reported (on the import's own thread).</summary>
    private sealed class Steps(Action<ObsImportProgress>? onReport = null) : IProgress<ObsImportProgress>
    {
        private readonly List<ObsImportProgress> _items = [];

        public IReadOnlyList<ObsImportProgress> Items { get { lock (_items) return [.. _items]; } }

        public void Report(ObsImportProgress value)
        {
            lock (_items) _items.Add(value);
            onReport?.Invoke(value);
        }
    }
}
