using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Engine.Import.Reimport;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;

namespace StreamStudio.IntegrationTests.Engine;

public sealed class ObsReimportE2ETests
{
    private static readonly string[] EngineProcessNames = ["StreamStudio.Engine", "obs-browser-page", "obs-ffmpeg-mux", "obs-nvenc-test"];

    [Fact(Timeout = 300000)]
    public async Task BringOverFromFakeObsKeepsStreamStudioWorkAndUndoRestoresBytes()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the OBS re-import integration test.");
        var obsZip = RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "ss040-reimport-e2e-" + Guid.NewGuid().ToString("N"));
        var fakeObs = Path.Combine(root, "fake-appdata", "obs-studio");
        var paths = AppPaths.ForRoot(Path.Combine(root, "data"));
        paths.EnsureCreated();
        var provider = Services(paths);
        EngineSupervisor? supervisor = null;
        ObsController? controller = null;
        Process? engineProcess = null;
        try
        {
            WriteObsConfig(fakeObs, InitialCollection());
            var collectionPath = Path.Combine(fakeObs, "basic", "scenes", "Monica.json");
            var settings = new SettingsService(paths, provider.GetRequiredService<ILogger<SettingsService>>());
            settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
            using var http = new HttpClient();
            var tools = new ToolsManager(paths, settings, http, TimeProvider.System, provider.GetRequiredService<ILogger<ToolsManager>>());
            await tools.ImportZipAsync(obsZip, null, ct);
            var relay = new FakeRelay();
            supervisor = new EngineSupervisor(settings, tools, relay, paths, provider.GetRequiredService<ILogger<EngineSupervisor>>(), new EngineSupervisorOptions { CreateAudioDefaults = false });
            await supervisor.StartAsync(ct);
            var overlay = new FakeOverlay(TestPorts.Next(new HashSet<int>()));
            var import = new ObsImportService(settings, tools, relay, supervisor, overlay, null, paths, TimeProvider.System, provider.GetRequiredService<ILogger<ObsImportService>>(), new ObsImportOptions
            {
                Environment = name => name == ObsImportLocator.ConfigDirVariable ? fakeObs : null,
                AppDataFolder = string.Empty,
                StartTimeout = TimeSpan.FromSeconds(60),
                RequestTimeout = TimeSpan.FromSeconds(5),
                PathExists = _ => true,
            });

            await import.ImportAsync(cancellationToken: ct);
            controller = new ObsController(settings, new FakeSecrets(), relay, overlay, provider.GetRequiredService<ILogger<ObsController>>(), engine: supervisor);
            var connected = await controller.ConnectAsync(ct);
            Assert.True(connected.BuiltInEngine, connected.Error);
            engineProcess = Process.GetProcessById(supervisor.Current!.ProcessId);
            await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = "Stream Studio Only" }, ct);
            await controller.RequestAsync("CreateInput", new JsonObject
            {
                ["sceneName"] = "Stream Studio Only",
                ["inputName"] = "Stream Studio Color",
                ["inputKind"] = "color_source_v3",
                ["inputSettings"] = new JsonObject { ["color"] = 0xFF112233L, ["width"] = 320, ["height"] = 180 },
                ["sceneItemEnabled"] = true,
            }, ct);
            await controller.DisposeAsync();
            controller = null;
            await supervisor.ShutdownAsync(TimeSpan.FromSeconds(15));
            await engineProcess.WaitForExitAsync(ct);
            engineProcess.Dispose();
            engineProcess = null;
            await supervisor.DisposeAsync();
            supervisor = null;

            var beforeApplyBytes = await File.ReadAllBytesAsync(paths.EngineScenesFile, ct);
            var fakeBefore = Snapshot(fakeObs);
            var changedObs = ChangedCollection();
            await File.WriteAllTextAsync(collectionPath, changedObs.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct);
            File.SetLastWriteTimeUtc(collectionPath, new DateTime(2026, 10, 9, 23, 30, 0, DateTimeKind.Utc));
            var fakeAfterEdit = Snapshot(fakeObs);

            await using (new FileStream(collectionPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var bringOver = BringOver(settings, tools, relay, paths, overlay, fakeObs, startEngine: false);
                var options = await bringOver.ListObsCollectionsAsync(ct);
                var selected = Assert.Single(options);
                var plan = await bringOver.PreviewObsAsync(selected.Id, ct);

                // The engine saving the scenes its own way (ids, every default written out) isn't a change; only what she did in OBS is.
                Assert.Equal(
                    ["new-scene:Gaming", "removed-scene:Browser", "rename-scene:Be Right Back", "source:Desk Color"],
                    plan.Changes.Select(c => c.Id).Order(StringComparer.Ordinal).ToList());
                Assert.Equal(SceneImportChangeKind.NewScene, plan.Changes.Single(c => c.Id == "new-scene:Gaming").Kind);
                var removed = Assert.Single(plan.Changes, c => c.Kind == SceneImportChangeKind.RemovedScene);
                Assert.Equal("Browser", removed.Name);
                Assert.Equal(SceneImportChoiceKind.KeepMine, removed.DefaultChoice);
                var renamed = Assert.Single(plan.Changes, c => c.Kind == SceneImportChangeKind.RenamedScene);
                Assert.Equal("Be Right Back", renamed.Name);
                Assert.Equal("Starting Soon", renamed.MyName);
                Assert.Equal(SceneImportChoiceKind.KeepMine, renamed.DefaultChoice);
                var deskColor = plan.Changes.Single(c => c.Id == "source:Desk Color");
                Assert.Equal(SceneImportChangeKind.ChangedSource, deskColor.Kind);
                Assert.False(deskColor.IsConflict);
                Assert.Equal(SceneImportChoiceKind.UseTheirs, deskColor.DefaultChoice);

                var choices = plan.Changes.ToDictionary(c => c.Id, c => c.DefaultChoice);
                var result = await bringOver.ApplyAsync(new SceneImportApplyRequest(plan, choices), cancellationToken: ct);
                Assert.True(File.Exists(result.BackupPath));

                var saved = JsonNode.Parse(await File.ReadAllTextAsync(paths.EngineScenesFile, ct))!.AsObject();
                var names = ((JsonArray)saved["sources"]!).OfType<JsonObject>().Select(s => (string?)s["name"]).ToList();
                Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
                Assert.NotNull(Source(saved, "Gaming"));
                Assert.NotNull(Source(saved, "Browser"));
                Assert.NotNull(Source(saved, "Starting Soon"));
                Assert.NotNull(Source(saved, "Stream Studio Only"));
                Assert.Null(Source(saved, "Be Right Back"));
                Assert.Equal("game_capture", (string?)Source(saved, "Fake Game")!["id"]);
                var card = Source(saved, "AVerMedia Test Card")!;
                Assert.Equal("dshow_input", (string?)card["id"]);
                Assert.Equal("FakeCardDevice://capture-card", (string?)card["settings"]!["video_device_id"]);
                Assert.Equal(1, (int?)card["settings"]!["audio_output_mode"]);
                Assert.True((bool?)card["settings"]!["use_custom_audio_device"]);
                Assert.Equal("FakeCardAudio://capture-card-sound", (string?)card["settings"]!["audio_device_id"]);
                Assert.Equal("FakeWebcamDevice://webcam", (string?)Source(saved, "Desk Cam")!["settings"]!["video_device_id"]);
                Assert.Equal("FakeMicDevice://mic", (string?)Source(saved, "Commentary Mic")!["settings"]!["device_id"]);
                Assert.Equal(0xFF445566L, (long?)Source(saved, "Desk Color")!["settings"]!["color"]);

                var undo = await bringOver.UndoLastAsync(cancellationToken: ct);
                Assert.False(undo.CanUndo);
                Assert.Equal(beforeApplyBytes, await File.ReadAllBytesAsync(paths.EngineScenesFile, ct));
            }

            Assert.Equal(fakeAfterEdit, Snapshot(fakeObs));
            Assert.NotEqual(fakeBefore, fakeAfterEdit);
        }
        finally
        {
            if (controller is not null) await controller.DisposeAsync();
            if (supervisor is not null) await supervisor.DisposeAsync();
            foreach (var leftover in ProcessesUnder(root)) { Stop(leftover); leftover.Dispose(); }
            engineProcess?.Dispose();
            // The log file stays open until the logging provider closes, so close it before deleting the folder.
            await provider.DisposeAsync();
            DeleteFolder(root);
        }
    }

    private static SceneImportBringOverService BringOver(SettingsService settings, ToolsManager tools, IRelayEngine relay, AppPaths paths, IOverlayInfo overlay, string fakeObs, bool startEngine) =>
        new(settings, tools, relay, new NoStartSupervisor(), overlay, null, null, paths, TimeProvider.System, NullLogger<SceneImportBringOverService>.Instance, new ObsImportOptions
        {
            Environment = name => name == ObsImportLocator.ConfigDirVariable ? fakeObs : null,
            AppDataFolder = string.Empty,
            StartEngineAfterBringOver = startEngine,
            PathExists = _ => true,
        });

    private static ServiceProvider Services(AppPaths paths)
    {
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        return services.BuildServiceProvider();
    }

    private static void WriteObsConfig(string fakeObs, JsonObject collection)
    {
        Directory.CreateDirectory(Path.Combine(fakeObs, "basic", "scenes"));
        Directory.CreateDirectory(Path.Combine(fakeObs, "basic", "profiles", "Streaming"));
        File.WriteAllText(Path.Combine(fakeObs, "global.ini"), "[Basic]\nProfile=Streaming\nProfileDir=Streaming\nSceneCollection=Monica\nSceneCollectionFile=Monica\n");
        File.WriteAllText(Path.Combine(fakeObs, "basic", "profiles", "Streaming", "basic.ini"), "[Video]\nBaseCX=1280\nBaseCY=720\nOutputCX=1280\nOutputCY=720\nFPSType=0\nFPSCommon=30\n");
        File.WriteAllText(Path.Combine(fakeObs, "basic", "scenes", "Monica.json"), collection.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static JsonObject InitialCollection() => Collection([
        Scene("Just Chatting", Item("Desk Color")),
        Scene("Browser", Item("Browser Text")),
        Scene("Starting Soon", Item("Starting Text")),
        Source("Desk Color", "color_source_v3", new JsonObject { ["color"] = 0xFF010203L, ["width"] = 1280, ["height"] = 720 }),
        Source("Browser Text", "text_gdiplus_v3", new JsonObject { ["text"] = "Synthetic browser scene" }),
        Source("Starting Text", "text_gdiplus_v3", new JsonObject { ["text"] = "Synthetic starting soon" }),
    ]);

    private static JsonObject ChangedCollection() => Collection([
        Scene("Just Chatting", Item("Desk Color")),
        Scene("Be Right Back", Item("Starting Text")),
        Scene("Gaming", Item("Fake Game"), Item("AVerMedia Test Card"), Item("Desk Cam"), Item("Commentary Mic")),
        Source("Desk Color", "color_source_v3", new JsonObject { ["color"] = 0xFF445566L, ["width"] = 1280, ["height"] = 720 }),
        Source("Starting Text", "text_gdiplus_v3", new JsonObject { ["text"] = "Synthetic starting soon" }),
        Source("Fake Game", "game_capture", new JsonObject { ["capture_mode"] = "window", ["window"] = "Fake Game Window:FakeWnd:fakegame.exe", ["priority"] = 2 }),
        Source("AVerMedia Test Card", "dshow_input", new JsonObject { ["video_device_id"] = "FakeCardDevice://capture-card", ["audio_output_mode"] = 1, ["use_custom_audio_device"] = true, ["audio_device_id"] = "FakeCardAudio://capture-card-sound" }),
        Source("Desk Cam", "dshow_input", new JsonObject { ["video_device_id"] = "FakeWebcamDevice://webcam" }),
        Source("Commentary Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "FakeMicDevice://mic" }),
    ]);

    private static JsonObject Collection(IEnumerable<JsonObject> sources) => new() { ["name"] = "Monica", ["current_scene"] = "Just Chatting", ["sources"] = new JsonArray([.. sources]) };
    private static JsonObject Scene(string name, params JsonObject[] items) => Source(name, "scene", new JsonObject { ["items"] = new JsonArray([.. items]) });
    private static JsonObject Source(string name, string kind, JsonObject? settings = null) => new() { ["name"] = name, ["id"] = kind, ["versioned_id"] = kind, ["settings"] = settings ?? [] };
    private static JsonObject Item(string source) => new() { ["name"] = source, ["source"] = source, ["visible"] = true };
    private static JsonObject? Source(JsonObject collection, string name) => ((JsonArray)collection["sources"]!).OfType<JsonObject>().FirstOrDefault(s => (string?)s["name"] == name);

    private static string Snapshot(string root)
    {
        var entries = Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => File.Exists(path)
                ? $"{Path.GetRelativePath(root, path)}|{new FileInfo(path).Length}|{File.GetLastWriteTimeUtc(path):O}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}"
                : Path.GetRelativePath(root, path) + @"\");
        return string.Join("\n", entries);
    }

    private static string RequiredFile(string variable, string what)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(value) && File.Exists(value), $"Set {variable} to {what}.");
        return value!;
    }

    private static void Stop(Process process) { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { } }
    private static List<Process> ProcessesUnder(string folder)
    {
        var prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var found = new List<Process>();
        foreach (var name in EngineProcessNames)
        foreach (var process in Process.GetProcessesByName(name))
        {
            string? file = null;
            try { file = process.MainModule?.FileName; } catch { }
            if (file is not null && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) found.Add(process); else process.Dispose();
        }
        return found;
    }
    private static void DeleteFolder(string folder) { for (var i = 0; i < 10 && Directory.Exists(folder); i++) { try { Directory.Delete(folder, true); } catch { Thread.Sleep(500); } } }

    private sealed class NoStartSupervisor : IEngineSupervisor
    {
        public BuiltInEngineStatus Status => BuiltInEngineStatus.Off;
        public EngineConnection? Current => null;
        public IReadOnlyList<EngineNotice> RecentNotices => [];
        public event EventHandler? StatusChanged { add { } remove { } }
        public event EventHandler<EngineNotice>? Notice { add { } remove { } }
        public event EventHandler<EngineConnection>? Connected { add { } remove { } }
        public Task<IAsyncDisposable> PauseAsync(string reason, CancellationToken cancellationToken = default) => Task.FromResult<IAsyncDisposable>(new Pause());
        public Task<EngineConnection> GetConnectionAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("The test must not start the engine for device-bearing scenes.");
        public Task ShutdownAsync(TimeSpan timeout) => Task.CompletedTask;
        public void Retry() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        private sealed class Pause : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    }

    private sealed class FakeSecrets : ISecretStore { public string? LoadWarning => null; public event EventHandler<string>? Changed { add { } remove { } } public string? Get(string name) => null; public bool Has(string name) => false; public void Set(string name, string? value) { } }
    private sealed class FakeOverlay(int port) : IOverlayInfo { public string OverlayUrl => $"http://127.0.0.1:{port}/overlay?token=reimport-test"; public int Port => port; public bool PortChanged => false; public int ObsClientCount => 0; public int BrowserClientCount => 0; public event EventHandler? Changed { add { } remove { } } public void ResetOverlayLink() { } }
    private sealed class FakeRelay : IRelayEngine
    {
        public RelayStatus Status => RelayStatus.Initial; public DateTimeOffset? LiveSince => null; public event EventHandler? StatusChanged { add { } remove { } } public event EventHandler? Changed { add { } remove { } }
        public string ObsServerUrl => "rtmp://127.0.0.1:1935"; public string ObsStreamKey => "stream-123?sign=fake";
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask; public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, string.Empty); public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));
    }
}
