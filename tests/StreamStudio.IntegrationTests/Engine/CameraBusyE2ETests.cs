using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;

namespace StreamStudio.IntegrationTests.Engine;

public sealed class CameraBusyE2ETests
{
    private static readonly string[] EngineProcessNames = ["StreamStudio.Engine", "obs-browser-page", "obs-ffmpeg-mux", "obs-nvenc-test"];

    [Fact(Timeout = 300000)]
    public async Task BusyCameraLogBecomesFriendlyMessageAndTryAgainReactivatesSource()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the camera busy end-to-end test.");
        var obsZip = RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        var usedPorts = new HashSet<int>();
        var overlayPort = TestPorts.Next(usedPorts);
        var root = Path.Combine(Path.GetTempPath(), "ss040-devices-camera-busy-e2e-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var provider = Services(paths);
        using var http = new HttpClient();
        EngineSupervisor? supervisor = null;
        ObsController? controller = null;
        ObsStudioService? studio = null;
        Process? engineProcess = null;
        var oldHook = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_DSHOW_BUSY_HOOK");
        Environment.SetEnvironmentVariable("STREAMSTUDIO_TEST_DSHOW_BUSY_HOOK", "1");
        try
        {
            var settings = new SettingsService(paths, provider.GetRequiredService<ILogger<SettingsService>>());
            settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
            var tools = new ToolsManager(paths, settings, http, TimeProvider.System, provider.GetRequiredService<ILogger<ToolsManager>>());
            await tools.ImportZipAsync(obsZip, null, TestContext.Current.CancellationToken);
            var relay = new FakeRelay();
            var overlay = new FakeOverlay(overlayPort);
            supervisor = new EngineSupervisor(settings, tools, relay, paths, provider.GetRequiredService<ILogger<EngineSupervisor>>(), new EngineSupervisorOptions { CreateAudioDefaults = false });
            await supervisor.StartAsync(TestContext.Current.CancellationToken);
            controller = new ObsController(settings, new FakeSecrets(), relay, overlay, provider.GetRequiredService<ILogger<ObsController>>(), engine: supervisor);
            var connected = await controller.ConnectAsync(TestContext.Current.CancellationToken);
            Assert.True(connected.BuiltInEngine, connected.Error);
            engineProcess = Process.GetProcessById(supervisor.Current!.ProcessId);
            studio = new ObsStudioService(controller, settings, overlay, provider.GetRequiredService<ILogger<ObsStudioService>>());
            await studio.RefreshAsync(TestContext.Current.CancellationToken);
            var scene = (await controller.RequestAsync("GetCurrentProgramScene", null, TestContext.Current.CancellationToken)).GetProperty("currentProgramSceneName").GetString()!;
            await CreateSafeColorAsync(controller, scene, "Camera", TestContext.Current.CancellationToken);
            await CreateSafeColorAsync(controller, scene, "AVerMedia HD Capture GC573 1 test", TestContext.Current.CancellationToken);
            await studio.RefreshAsync(TestContext.Current.CancellationToken);

            await controller.RequestAsync("EngineTestInjectDShowBusy", new JsonObject { ["sourceName"] = "Camera" }, TestContext.Current.CancellationToken);
            await Until(() => studio.State.SourceIssues.Any(i => i.SourceName == "Camera" && i.Kind == "camera-busy"), "camera busy issue");
            var cameraIssue = studio.State.SourceIssues.Single(i => i.SourceName == "Camera");
            Assert.Equal("Your camera is being used by another app. Close the other app, then press Try again.", StudioPresenter.CameraBusyMessage(cameraIssue, new StreamingAppStatus(false, false)));
            Assert.Equal("Your camera is being used by another app. OBS Studio is open and may be using it. Close it there, then press Try again.", StudioPresenter.CameraBusyMessage(cameraIssue, new StreamingAppStatus(true, false)));
            Assert.Equal("Your camera is being used by another app. Streamlabs is open and may be using it. Close it there, then press Try again.", StudioPresenter.CameraBusyMessage(cameraIssue, new StreamingAppStatus(false, true)));

            await controller.RequestAsync("EngineTestInjectDShowBusy", new JsonObject { ["sourceName"] = "AVerMedia HD Capture GC573 1 test" }, TestContext.Current.CancellationToken);
            await Until(() => studio.State.SourceIssues.Any(i => i.SourceName == "AVerMedia HD Capture GC573 1 test" && i.LooksLikeCaptureCard), "capture card busy issue");
            var cardIssue = studio.State.SourceIssues.Single(i => i.SourceName == "AVerMedia HD Capture GC573 1 test");
            Assert.StartsWith("Your capture card is being used by another app.", StudioPresenter.CameraBusyMessage(cardIssue, new StreamingAppStatus(false, false)), StringComparison.Ordinal);

            var before = (await controller.RequestAsync("EngineTestDShowBusyReopenCount", null, TestContext.Current.CancellationToken)).GetProperty("count").GetInt32();
            await studio.TryReopenInputAsync("Camera", TestContext.Current.CancellationToken);
            var after = (await controller.RequestAsync("EngineTestDShowBusyReopenCount", null, TestContext.Current.CancellationToken)).GetProperty("count").GetInt32();
            Assert.Equal(before + 1, after);
            Assert.DoesNotContain(studio.State.SourceIssues, i => i.SourceName == "Camera");
        }
        finally
        {
            Environment.SetEnvironmentVariable("STREAMSTUDIO_TEST_DSHOW_BUSY_HOOK", oldHook);
            studio?.Dispose();
            if (controller is not null) await controller.DisposeAsync();
            if (supervisor is not null) await supervisor.DisposeAsync();
            foreach (var leftover in ProcessesUnder(root)) { Stop(leftover); leftover.Dispose(); }
            engineProcess?.Dispose();
            // The log file stays open until the logging provider closes, so close it before deleting the folder.
            await provider.DisposeAsync();
            DeleteFolder(root);
        }
    }

    private static ServiceProvider Services(AppPaths paths)
    {
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        return services.BuildServiceProvider();
    }

    private static async Task CreateSafeColorAsync(ObsController controller, string scene, string name, CancellationToken ct) =>
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = scene, ["inputName"] = name, ["inputKind"] = "color_source_v3", ["inputSettings"] = new JsonObject { ["color"] = 0xFF202020L, ["width"] = 64, ["height"] = 64 }, ["sceneItemEnabled"] = true }, ct);

    private static async Task Until(Func<bool> condition, string what)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > until) Assert.True(condition(), $"Timed out waiting for {what}.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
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

    private sealed class FakeSecrets : ISecretStore { public string? LoadWarning => null; public event EventHandler<string>? Changed { add { } remove { } } public string? Get(string name) => null; public bool Has(string name) => false; public void Set(string name, string? value) { } }
    private sealed class FakeOverlay(int port) : IOverlayInfo { public string OverlayUrl => $"http://127.0.0.1:{port}/overlay?token=camera-busy-test"; public int Port => port; public bool PortChanged => false; public int ObsClientCount => 0; public int BrowserClientCount => 0; public event EventHandler? Changed { add { } remove { } } public void ResetOverlayLink() { } }
    private sealed class FakeRelay : IRelayEngine
    {
        public RelayStatus Status => RelayStatus.Initial; public DateTimeOffset? LiveSince => null; public event EventHandler? StatusChanged { add { } remove { } } public event EventHandler? Changed { add { } remove { } }
        public string ObsServerUrl => "rtmp://127.0.0.1:1935"; public string ObsStreamKey => "stream-123?sign=fake";
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask; public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, string.Empty); public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));
    }
}
