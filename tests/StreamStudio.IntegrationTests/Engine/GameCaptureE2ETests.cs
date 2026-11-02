using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// Game capture end to end: the built-in engine hooks a tiny Direct3D 11 game that the tests build (64-bit, and 32-bit
/// under the 32-bit dotnet.exe when that's installed) and the captured picture is checked pixel by pixel. No real
/// games and no anti-cheat. The game's window sits far off screen and never takes focus. The shared hook folder
/// (C:\ProgramData\obs-studio-hook, shared with OBS Studio and Streamlabs) and the Vulkan layer and Run registry keys
/// are compared before and after: nothing may be removed, downgraded or registered.
/// </summary>
public sealed class GameCaptureE2ETests
{
    private const string SharedHookFolder = @"C:\ProgramData\obs-studio-hook";
    private const string InputName = "Test game";

    private static readonly string[] EngineProcessNames =
    [
        "StreamStudio.Engine", "obs-browser-page", "obs-ffmpeg-mux", "obs-nvenc-test",
        "inject-helper64", "inject-helper32", "get-graphics-offsets64", "get-graphics-offsets32",
    ];

    private static readonly string[] RegistryKeys =
    [
        @"SOFTWARE\Khronos\Vulkan\ImplicitLayers",
        @"SOFTWARE\Khronos\Vulkan\ExplicitLayers",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
    ];

    [Fact(Timeout = 300000)]
    public async Task Captures64BitDirect3D11Game()
    {
        var obsZip = RequireOptIn();
        var exe = Path.Combine(AppContext.BaseDirectory, "testgame", "StreamStudio.TestGame.exe");
        Assert.True(File.Exists(exe), "The test game wasn't built next to the tests.");
        await CaptureGameAsync(obsZip, exe, [], expectedBits: 64, colour: "FF00FF", expected: (255, 0, 255), TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 300000)]
    public async Task Captures32BitDirect3D11Game()
    {
        var obsZip = RequireOptIn();
        var dotnet32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet", "dotnet.exe");
        Assert.SkipUnless(File.Exists(dotnet32) && Has32BitRuntime(dotnet32), "Install the 32-bit .NET 10 runtime to check 32-bit games.");
        var dll = Path.Combine(AppContext.BaseDirectory, "testgame", "StreamStudio.TestGame.dll");
        Assert.True(File.Exists(dll), "The test game wasn't built next to the tests.");
        await CaptureGameAsync(obsZip, dotnet32, [dll], expectedBits: 32, colour: "00FFFF", expected: (0, 255, 255), TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// What game capture costs on this PC with a 1440p60 canvas: the engine with a full-canvas colour (the game running
    /// but not captured), then with the game captured. Opt-in twice over (STREAMSTUDIO_PERF=1) and only when nobody is
    /// live. Writes plain numbers to the test output, and to STREAMSTUDIO_PERF_OUT when that's set.
    /// </summary>
    [Fact(Timeout = 900000)]
    public async Task MeasuresGameCaptureAt1440p60()
    {
        var obsZip = RequireOptIn();
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_PERF") == "1", "Set STREAMSTUDIO_PERF=1 to measure game capture's cost.");
        var exe = Path.Combine(AppContext.BaseDirectory, "testgame", "StreamStudio.TestGame.exe");
        Assert.True(File.Exists(exe), "The test game wasn't built next to the tests.");
        var ct = TestContext.Current.CancellationToken;
        var report = new List<string>();
        await WithEngineAsync(obsZip, async run =>
        {
            await run.Controller.RequestAsync("SetVideoSettings", new JsonObject { ["baseWidth"] = 2560, ["baseHeight"] = 1440, ["outputWidth"] = 2560, ["outputHeight"] = 1440, ["fpsNumerator"] = 60, ["fpsDenominator"] = 1 }, ct);
            await run.Controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = run.Scene, ["inputName"] = "Backdrop", ["inputKind"] = "color_source_v3", ["inputSettings"] = new JsonObject { ["color"] = 0xFF402010, ["width"] = 2560, ["height"] = 1440 }, ["sceneItemEnabled"] = true }, ct);
            using var game = await TestGame.StartAsync(exe, [], "00FF00", "2560x1440", ct);
            run.Log($"Test game: {game.Bits}-bit, 2560x1440 at 60 fps");

            var warmUp = TimeSpan.FromSeconds(5);
            var window = TimeSpan.FromSeconds(20);
            await Task.Delay(warmUp, ct);
            SkipIfLive();
            var without = await MeasureAsync(run, game.Process, window, ct);

            await AddGameCaptureAsync(run, game, ct);
            await WaitForCaptureAsync(run, InputName, (0, 255, 0), TimeSpan.FromSeconds(45), ct);
            await Task.Delay(warmUp, ct);
            SkipIfLive();
            var with = await MeasureAsync(run, game.Process, window, ct);

            report.Add($"PC: {Environment.ProcessorCount} logical processors. Canvas 2560x1440 at 60 fps, no encoding (nothing streamed).");
            report.Add("Without game capture (full-canvas colour, game running): " + without.Describe());
            report.Add("With game capture of the 1440p60 game:                   " + with.Describe());
            report.Add(string.Create(CultureInfo.InvariantCulture, $"Game capture adds: engine CPU {with.EngineCpuPercent - without.EngineCpuPercent:+0.00;-0.00} % of the PC, GPU {Delta(with.GpuAverage, without.GpuAverage)} points, frame render {with.RenderMs - without.RenderMs:+0.000;-0.000} ms"));
            Assert.True(with.ActiveFps > 55, $"The engine should keep 60 fps while capturing the game, got {with.ActiveFps:0.0}.");
        }, ct);

        foreach (var line in report)
        {
            TestContext.Current.TestOutputHelper?.WriteLine(line);
        }

        if (Environment.GetEnvironmentVariable("STREAMSTUDIO_PERF_OUT") is { Length: > 0 } outFile)
        {
            await File.WriteAllLinesAsync(outFile, report, ct);
        }
    }

    private static async Task CaptureGameAsync(string obsZip, string fileName, string[] prefixArgs, int expectedBits, string colour, (byte R, byte G, byte B) expected, CancellationToken ct)
    {
        await WithEngineAsync(obsZip, async run =>
        {
            var info = run.Supervisor.Current!.Info.GameCapture;
            Assert.NotNull(info);
            Assert.True(info.Loaded, "Game capture should be loaded in the built-in engine.");
            Assert.True(info.FilesReady, "Game capture's files should be ready after the engine package is installed.");
            run.Log($"Engine game capture: loaded={info.Loaded}, files ready={info.FilesReady}, Vulkan ready={info.VulkanReady}");
            await run.Controller.RequestAsync("SetVideoSettings", new JsonObject { ["baseWidth"] = 320, ["baseHeight"] = 180, ["outputWidth"] = 320, ["outputHeight"] = 180, ["fpsNumerator"] = 30, ["fpsDenominator"] = 1 }, ct);

            var game = await TestGame.StartAsync(fileName, prefixArgs, colour, "320x180", ct);
            try
            {
                Assert.Equal(expectedBits, game.Bits);
                run.Log($"Test game: {game.Bits}-bit {game.Exe}");
                await AddGameCaptureAsync(run, game, ct);
                var centre = await WaitForCaptureAsync(run, InputName, expected, TimeSpan.FromSeconds(60), ct);
                run.Log($"Captured the game: centre pixel {centre}");
            }
            finally
            {
                game.Dispose();
            }

            // When the game closes, game capture lets go and the engine keeps running.
            var released = await UntilAsync(async () =>
            {
                try
                {
                    await CentrePixelAsync(run.Controller, InputName, ct);
                    return false;
                }
                catch (ObsRequestException)
                {
                    return true;
                }
            }, TimeSpan.FromSeconds(20), ct);
            Assert.True(released, "Game capture should let go of the game once it closes.");
            Assert.True(run.Supervisor.Status.IsRunning, "The engine should keep running after the game closes.");
            await run.Controller.RequestAsync("GetStats", null, ct);
        }, ct);
    }

    /// <summary>Adds game capture the way "Add a game" does: list the windows, pick the game's, use the wizard's settings.</summary>
    private static async Task AddGameCaptureAsync(EngineRun run, TestGame game, CancellationToken ct)
    {
        await run.Controller.RequestAsync("CreateInput", new JsonObject
        {
            ["sceneName"] = run.Scene,
            ["inputName"] = InputName,
            ["inputKind"] = "game_capture",
            ["inputSettings"] = ObsSources.DraftSettings(ObsNewSourceType.Game),
            ["sceneItemEnabled"] = true,
        }, ct);

        string? windowValue = null;
        var listed = await UntilAsync(async () =>
        {
            var items = await run.Controller.RequestAsync("GetInputPropertiesListPropertyItems", new JsonObject { ["inputName"] = InputName, ["propertyName"] = "window" }, ct);
            foreach (var item in items.GetProperty("propertyItems").EnumerateArray())
            {
                if (item.TryGetProperty("itemValue", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text && text.Contains(":" + game.ClassName + ":", StringComparison.Ordinal))
                {
                    windowValue = text;
                    return true;
                }
            }

            return false;
        }, TimeSpan.FromSeconds(15), ct);
        Assert.True(listed && windowValue is not null, "The game's window should be in game capture's window list.");

        var settings = ObsSources.InitialSettings(new ObsNewSource(ObsNewSourceType.Game, InputName, DeviceValue: windowValue), 320, 180, null);
        Assert.Equal("window", settings["capture_mode"]?.GetValue<string>());
        await run.Controller.RequestAsync("SetInputSettings", new JsonObject { ["inputName"] = InputName, ["inputSettings"] = settings, ["overlay"] = true }, ct);
    }

    private static async Task<(byte R, byte G, byte B)> WaitForCaptureAsync(EngineRun run, string source, (byte R, byte G, byte B) expected, TimeSpan timeout, CancellationToken ct)
    {
        (byte R, byte G, byte B)? last = null;
        string? lastAnswer = null;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            try
            {
                var centre = await CentrePixelAsync(run.Controller, source, ct);
                last = centre;
                if (Near(centre.R, expected.R) && Near(centre.G, expected.G) && Near(centre.B, expected.B))
                {
                    run.Log(string.Create(CultureInfo.InvariantCulture, $"Game captured after {watch.Elapsed.TotalSeconds:0.0} s"));
                    return centre;
                }
            }
            catch (ObsRequestException ex)
            {
                lastAnswer = ex.Message;
            }

            await Task.Delay(500, ct);
        }

        Assert.Fail($"The game wasn't captured within {timeout.TotalSeconds:0} s (last centre pixel {last?.ToString() ?? "none"}, last answer: {lastAnswer ?? "none"}).{Environment.NewLine}{CaptureLog(run.Root)}");
        return default;

        static bool Near(byte actual, byte wanted) => Math.Abs(actual - wanted) <= 40;
    }

    private static async Task<(byte R, byte G, byte B)> CentrePixelAsync(ObsController controller, string source, CancellationToken ct)
    {
        var response = await controller.RequestAsync("GetSourceScreenshot", new JsonObject { ["sourceName"] = source, ["imageFormat"] = "png", ["imageWidth"] = 64, ["imageHeight"] = 36 }, ct);
        var data = response.GetProperty("imageData").GetString()!;
        return PngCentre(Convert.FromBase64String(data[(data.IndexOf(',') + 1)..]));
    }

    internal sealed record EngineRun(ObsController Controller, EngineSupervisor Supervisor, Process EngineProcess, string Root, string Scene)
    {
        public void Log(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);
    }

    /// <summary>
    /// Starts the built-in engine in a temporary folder, runs <paramref name="body"/>, and always cleans up and checks the
    /// shared hook folder and registry. <paramref name="relay"/> (one that never streams anywhere by default) is what both
    /// the engine and Stream Studio's controller stream to.
    /// </summary>
    internal static async Task WithEngineAsync(string obsZip, Func<EngineRun, Task> body, CancellationToken ct, IRelayEngine? relay = null, string rootPrefix = "ss040-gamecap-e2e-")
    {
        relay ??= new FakeRelay();
        var hooksBefore = HookFolder();
        var aclBefore = HookFolderAcl();
        var registryBefore = RegistrySnapshot();
        var root = Path.Combine(Path.GetTempPath(), rootPrefix + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        Version? ownHookVersion = null;
        try
        {
            await using var provider = Services(paths);
            using var http = new HttpClient();
            EngineSupervisor? supervisor = null;
            ObsController? controller = null;
            Process? engineProcess = null;
            try
            {
                var settings = new SettingsService(paths, provider.GetRequiredService<ILogger<SettingsService>>());
                settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
                var tools = new ToolsManager(paths, settings, http, TimeProvider.System, provider.GetRequiredService<ILogger<ToolsManager>>());
                await tools.ImportZipAsync(obsZip, null, ct);
                ownHookVersion = Directory.EnumerateFiles(root, "graphics-hook64.dll", SearchOption.AllDirectories).Select(FileVersion).FirstOrDefault(v => v is not null);
                supervisor = new EngineSupervisor(settings, tools, relay, paths, provider.GetRequiredService<ILogger<EngineSupervisor>>(), new EngineSupervisorOptions { CreateAudioDefaults = false });
                await supervisor.StartAsync(ct);
                controller = new ObsController(settings, new FakeSecrets(), relay, new FakeOverlay(), provider.GetRequiredService<ILogger<ObsController>>(), engine: supervisor);
                var connected = await controller.ConnectAsync(ct);
                Assert.True(connected.BuiltInEngine, connected.Error);
                engineProcess = Process.GetProcessById(supervisor.Current!.ProcessId);
                var scene = (await controller.RequestAsync("GetCurrentProgramScene", null, ct)).GetProperty("currentProgramSceneName").GetString()!;
                await body(new EngineRun(controller, supervisor, engineProcess, root, scene));
            }
            finally
            {
                if (controller is not null) await controller.DisposeAsync();
                if (supervisor is not null) await supervisor.DisposeAsync();
                foreach (var leftover in ProcessesUnder(root)) { Stop(leftover); leftover.Dispose(); }
                engineProcess?.Dispose();
            }
        }
        finally
        {
            DeleteFolder(root);
            CheckSharedStateUnchanged(hooksBefore, aclBefore, registryBefore, ownHookVersion);
        }
    }

    /// <summary>
    /// The shared hook folder may only change the way OBS Studio's own game capture changes it: a newer hook copied in.
    /// When the folder already had hooks at least as new as ours, nothing at all may change (files, times, permissions).
    /// The Vulkan layer and Run registry keys may never change.
    /// </summary>
    internal static void CheckSharedStateUnchanged(Dictionary<string, HookFile> before, string aclBefore, string registryBefore, Version? ownHookVersion)
    {
        var after = HookFolder();
        var aclAfter = HookFolderAcl();
        var output = TestContext.Current.TestOutputHelper;
        foreach (var file in before.Values)
        {
            Assert.True(after.ContainsKey(file.Name), $"{file.Name} was removed from the shared hook folder.");
            var now = after[file.Name];
            if (file.Version is not null && now.Version is not null)
            {
                Assert.True(now.Version >= file.Version, $"{file.Name} was downgraded in the shared hook folder.");
            }

            if (now != file)
            {
                output?.WriteLine($"Shared hook folder: {file.Name} changed ({file.Version} -> {now.Version}).");
            }
        }

        foreach (var name in after.Keys.Except(before.Keys, StringComparer.OrdinalIgnoreCase))
        {
            output?.WriteLine($"Shared hook folder: {name} was added.");
        }

        var sharedAtLeastOurs = ownHookVersion is not null
            && before.TryGetValue("graphics-hook64.dll", out var hook64) && hook64.Version >= ownHookVersion
            && before.TryGetValue("graphics-hook32.dll", out var hook32) && hook32.Version >= ownHookVersion;
        if (sharedAtLeastOurs)
        {
            Assert.True(after.Count == before.Count && before.All(b => after.TryGetValue(b.Key, out var a) && a == b.Value), "The shared hook folder already had hooks at least as new as ours, so nothing in it may change.");
            Assert.True(aclBefore == aclAfter, "The shared hook folder's permissions changed.");
        }

        output?.WriteLine($"Shared hook folder: {after.Count} file(s), ours {ownHookVersion?.ToString() ?? "unknown"}, shared {(before.TryGetValue("graphics-hook64.dll", out var h) ? h.Version?.ToString() : "none")}, unchanged={(after.Count == before.Count && before.All(b => after.TryGetValue(b.Key, out var a) && a == b.Value) && aclBefore == aclAfter)}");
        Assert.True(registryBefore == RegistrySnapshot(), "The Vulkan layer or Run registry keys changed.");
    }

    internal sealed record HookFile(string Name, long Length, DateTime WrittenUtc, string Sha256, Version? Version);

    internal static Dictionary<string, HookFile> HookFolder()
    {
        var files = new Dictionary<string, HookFile>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(SharedHookFolder))
        {
            return files;
        }

        foreach (var path in Directory.EnumerateFiles(SharedHookFolder))
        {
            var info = new FileInfo(path);
            string hash;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                hash = Convert.ToHexString(SHA256.HashData(stream));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                hash = "unreadable";
            }

            files[info.Name] = new HookFile(info.Name, info.Length, info.LastWriteTimeUtc, hash, FileVersion(path));
        }

        return files;
    }

    internal static string HookFolderAcl()
    {
        if (!Directory.Exists(SharedHookFolder))
        {
            return "missing";
        }

        var text = new StringBuilder();
        text.AppendLine(new DirectoryInfo(SharedHookFolder).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner));
        foreach (var path in Directory.EnumerateFiles(SharedHookFolder).Order(StringComparer.OrdinalIgnoreCase))
        {
            text.Append(Path.GetFileName(path)).Append(' ').AppendLine(new FileInfo(path).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner));
        }

        return text.ToString();
    }

    internal static string RegistrySnapshot()
    {
        var text = new StringBuilder();
        foreach (var (hive, label) in new[] { (RegistryHive.CurrentUser, "HKCU"), (RegistryHive.LocalMachine, "HKLM") })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                foreach (var path in RegistryKeys)
                {
                    using var key = baseKey.OpenSubKey(path, writable: false);
                    text.Append(label).Append(' ').Append(view).Append(' ').Append(path).AppendLine(key is null ? " (none)" : string.Empty);
                    if (key is null)
                    {
                        continue;
                    }

                    foreach (var name in key.GetValueNames().Order(StringComparer.OrdinalIgnoreCase))
                    {
                        text.Append("  ").Append(name).Append('=').AppendLine(Convert.ToString(key.GetValue(name), CultureInfo.InvariantCulture));
                    }
                }
            }
        }

        return text.ToString();
    }

    internal static Version? FileVersion(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return info.FileMajorPart + info.FileMinorPart + info.FileBuildPart + info.FilePrivatePart == 0
            ? null
            : new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
    }

    /// <summary>The engine's game capture lines from its log, for a failure message (the test's temporary log has no secrets).</summary>
    private static string CaptureLog(string root)
    {
        var lines = new List<string>();
        foreach (var file in Directory.Exists(root) ? Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories) : [])
        {
            if (!file.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (line.Contains("game-capture", StringComparison.OrdinalIgnoreCase) || line.Contains("graphics-hook", StringComparison.OrdinalIgnoreCase) || line.Contains("win-capture", StringComparison.OrdinalIgnoreCase))
                    {
                        lines.Add(line);
                    }
                }
            }
            catch (IOException)
            {
            }
        }

        return lines.Count == 0 ? "(no game capture lines in the engine log)" : string.Join(Environment.NewLine, lines.TakeLast(40));
    }

    private sealed record Measurement(double EngineCpuPercent, double EngineCores, double GameCpuPercent, double? GpuAverage, double? GpuMax, double ActiveFps, double RenderMs, long RenderSkipped, long RenderTotal)
    {
        public string Describe() => string.Create(CultureInfo.InvariantCulture,
            $"engine CPU {EngineCpuPercent:0.00} % of the PC ({EngineCores:0.00} of a core), game CPU {GameCpuPercent:0.00} %, GPU {(GpuAverage is { } a ? a.ToString("0.0", CultureInfo.InvariantCulture) : "?")} % average / {(GpuMax is { } m ? m.ToString("0", CultureInfo.InvariantCulture) : "?")} % peak, {ActiveFps:0.0} fps, frame render {RenderMs:0.000} ms, {RenderSkipped} of {RenderTotal} frames skipped");
    }

    private static string Delta(double? with, double? without) =>
        with is { } a && without is { } b ? (a - b).ToString("+0.0;-0.0", CultureInfo.InvariantCulture) : "?";

    private static async Task<Measurement> MeasureAsync(EngineRun run, Process game, TimeSpan window, CancellationToken ct)
    {
        using var gpu = GpuSampler.Start();
        var first = await run.Controller.RequestAsync("GetStats", null, ct);
        run.EngineProcess.Refresh();
        game.Refresh();
        var engineStart = run.EngineProcess.TotalProcessorTime;
        var gameStart = game.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        var fps = new List<double>();
        var render = new List<double>();
        while (watch.Elapsed < window)
        {
            await Task.Delay(1000, ct);
            var stats = await run.Controller.RequestAsync("GetStats", null, ct);
            fps.Add(stats.GetProperty("activeFps").GetDouble());
            render.Add(stats.GetProperty("averageFrameRenderTime").GetDouble());
        }

        var last = await run.Controller.RequestAsync("GetStats", null, ct);
        run.EngineProcess.Refresh();
        game.Refresh();
        var seconds = watch.Elapsed.TotalSeconds;
        var engineCores = (run.EngineProcess.TotalProcessorTime - engineStart).TotalSeconds / seconds;
        var gameCores = (game.TotalProcessorTime - gameStart).TotalSeconds / seconds;
        var (gpuAverage, gpuMax) = gpu.Stop();
        return new Measurement(
            engineCores * 100 / Environment.ProcessorCount,
            engineCores,
            gameCores * 100 / Environment.ProcessorCount,
            gpuAverage,
            gpuMax,
            fps.Average(),
            render.Average(),
            last.GetProperty("renderSkippedFrames").GetInt64() - first.GetProperty("renderSkippedFrames").GetInt64(),
            last.GetProperty("renderTotalFrames").GetInt64() - first.GetProperty("renderTotalFrames").GetInt64());
    }

    /// <summary>
    /// Whole-GPU use from nvidia-smi every half second, and its video encoder's (NVENC) when asked (null when there's no
    /// NVIDIA card). Stopped by its own process.
    /// </summary>
    internal sealed class GpuSampler : IDisposable
    {
        private readonly Process? _process;
        private readonly List<int> _samples = [];
        private readonly List<int> _encoder = [];

        private GpuSampler(Process? process)
        {
            _process = process;
            if (process is null)
            {
                return;
            }

            process.OutputDataReceived += (_, e) =>
            {
                var values = e.Data?.Split(',', StringSplitOptions.TrimEntries) ?? [];
                if (values.Length > 0 && int.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                {
                    lock (_samples)
                    {
                        _samples.Add(value);
                        if (values.Length > 1 && int.TryParse(values[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var encoder))
                        {
                            _encoder.Add(encoder);
                        }
                    }
                }
            };
            process.BeginOutputReadLine();
        }

        /// <summary>The video encoder's use so far (null when it wasn't asked for).</summary>
        public (double? Average, double? Max) Encoder
        {
            get
            {
                lock (_samples)
                {
                    return _encoder.Count == 0 ? (null, null) : (_encoder.Average(), _encoder.Max());
                }
            }
        }

        public static GpuSampler Start(bool encoder = false)
        {
            var query = encoder ? "utilization.gpu,utilization.encoder" : "utilization.gpu";
            try
            {
                return new GpuSampler(Process.Start(new ProcessStartInfo("nvidia-smi", $"--query-gpu={query} --format=csv,noheader,nounits -lms 500") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }));
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return new GpuSampler(null);
            }
        }

        public (double? Average, double? Max) Stop()
        {
            Dispose();
            lock (_samples)
            {
                return _samples.Count == 0 ? (null, null) : (_samples.Average(), _samples.Max());
            }
        }

        public void Dispose()
        {
            if (_process is null)
            {
                return;
            }

            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill();
                    _process.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    /// <summary>The tiny Direct3D 11 game: started with a unique window class, stopped by closing its input (or by its own process if it lingers).</summary>
    private sealed class TestGame : IDisposable
    {
        private readonly StringBuilder _output = new();

        private TestGame(Process process, string className)
        {
            Process = process;
            ClassName = className;
        }

        public Process Process { get; }

        public string ClassName { get; }

        public int Bits { get; private set; }

        public string Exe { get; private set; } = string.Empty;

        public static async Task<TestGame> StartAsync(string fileName, string[] prefixArgs, string colour, string size, CancellationToken ct)
        {
            var id = Guid.NewGuid().ToString("N")[..8];
            var start = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var arg in prefixArgs.Concat(["--class", "ss040gc" + id, "--title", "Stream Studio test game " + id, "--color", colour, "--size", size, "--fps", "60", "--seconds", "600", "--exit-with-input"]))
            {
                start.ArgumentList.Add(arg);
            }

            // The 32-bit dotnet.exe finds its own runtime; a 64-bit DOTNET_ROOT from the test host mustn't point it elsewhere.
            foreach (var name in new[] { "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT(x86)", "DOTNET_ROOT_X86", "DOTNET_HOST_PATH" })
            {
                start.Environment.Remove(name);
            }

            var process = Process.Start(start) ?? throw new InvalidOperationException("The test game didn't start.");
            var game = new TestGame(process, "ss040gc" + id);
            var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not { } line) return;
                lock (game._output) game._output.AppendLine(line);
                if (line.StartsWith("ready ", StringComparison.Ordinal)) ready.TrySetResult(line);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is { } line) lock (game._output) game._output.AppendLine(line);
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var finished = await Task.WhenAny(ready.Task, process.WaitForExitAsync(ct), Task.Delay(TimeSpan.FromSeconds(30), ct));
            if (finished != ready.Task)
            {
                string said;
                lock (game._output) said = game._output.ToString();
                game.Dispose();
                Assert.Fail($"The test game didn't start drawing: {said}");
            }

            var fields = (await ready.Task).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
            game.Bits = int.Parse(fields["bits"], CultureInfo.InvariantCulture);
            game.Exe = fields["exe"];
            return game;
        }

        public void Dispose()
        {
            try
            {
                Process.StandardInput.Close();
            }
            catch (IOException)
            {
            }
            catch (InvalidOperationException)
            {
            }

            try
            {
                if (!Process.WaitForExit(5000))
                {
                    Process.Kill();
                    Process.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }

            Process.Dispose();
        }
    }

    private static string RequireOptIn()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the game capture test.");
        var zip = RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        SkipIfLive();
        return zip;
    }

    /// <summary>Never use the graphics card while someone on this PC is live: an NVENC session or a connection on port 1935 means wait.</summary>
    internal static void SkipIfLive()
    {
        var streaming = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(c => c.State == TcpState.Established && (c.RemoteEndPoint.Port == 1935 || c.LocalEndPoint.Port == 1935));
        Assert.SkipWhen(streaming, "Something on this PC is streaming (port 1935), so the game capture test waits.");
        Assert.SkipWhen(NvencSessions() > 0, "The graphics card is encoding a stream, so the game capture test waits.");
    }

    internal static int NvencSessions()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("nvidia-smi", "--query-gpu=encoder.stats.sessionCount --format=csv,noheader,nounits") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true });
            if (process is null)
            {
                return 0;
            }

            var text = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(10000))
            {
                process.Kill();
                return 0;
            }

            return text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Sum(line => int.TryParse(line, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    private static bool Has32BitRuntime(string dotnet32)
    {
        var shared = Path.Combine(Path.GetDirectoryName(dotnet32)!, "shared", "Microsoft.NETCore.App");
        return Directory.Exists(shared) && Directory.EnumerateDirectories(shared, "10.*").Any();
    }

    private static async Task<bool> UntilAsync(Func<Task<bool>> condition, TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(500, ct);
        }

        return await condition();
    }

    private static ServiceProvider Services(AppPaths paths)
    {
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        return services.BuildServiceProvider();
    }

    private static (byte R, byte G, byte B) PngCentre(byte[] png)
    {
        using var input = new MemoryStream(png);
        Span<byte> signature = stackalloc byte[8];
        Assert.Equal(8, input.Read(signature));
        int width = 0, height = 0;
        using var compressed = new MemoryStream();
        while (input.Position < input.Length)
        {
            var length = ReadInt(input);
            var type = new byte[4];
            Assert.Equal(4, input.Read(type));
            var data = new byte[length];
            Assert.Equal(length, input.Read(data));
            input.Position += 4;
            var name = Encoding.ASCII.GetString(type);
            if (name == "IHDR") { width = ReadInt(data, 0); height = ReadInt(data, 4); Assert.Equal(8, data[8]); Assert.Equal(6, data[9]); }
            else if (name == "IDAT") compressed.Write(data);
            else if (name == "IEND") break;
        }

        compressed.Position = 0;
        using var z = new ZLibStream(compressed, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var bytes = raw.ToArray();
        var stride = width * 4;
        var rows = new byte[height][];
        var pos = 0;
        for (var y = 0; y < height; y++)
        {
            var filter = bytes[pos++];
            var row = bytes.AsSpan(pos, stride).ToArray();
            pos += stride;
            Unfilter(row, y == 0 ? null : rows[y - 1], filter, 4);
            rows[y] = row;
        }

        var offset = (width / 2) * 4;
        var centre = rows[height / 2];
        return (centre[offset], centre[offset + 1], centre[offset + 2]);
    }

    private static int ReadInt(Stream s)
    {
        Span<byte> b = stackalloc byte[4];
        Assert.Equal(4, s.Read(b));
        return ReadInt(b, 0);
    }

    private static int ReadInt(ReadOnlySpan<byte> b, int offset) => (b[offset] << 24) | (b[offset + 1] << 16) | (b[offset + 2] << 8) | b[offset + 3];

    private static void Unfilter(byte[] row, byte[]? prev, int filter, int bpp)
    {
        for (var i = 0; i < row.Length; i++)
        {
            var left = i >= bpp ? row[i - bpp] : 0;
            var up = prev?[i] ?? 0;
            var upLeft = i >= bpp ? prev?[i - bpp] ?? 0 : 0;
            row[i] = (byte)(row[i] + (filter switch
            {
                1 => left,
                2 => up,
                3 => (left + up) / 2,
                4 => Paeth(left, up, upLeft),
                _ => 0,
            }));
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    internal static string RequiredFile(string variable, string what)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(value) && File.Exists(value), $"Set {variable} to {what}.");
        return value!;
    }

    internal static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private static List<Process> ProcessesUnder(string folder)
    {
        var prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var found = new List<Process>();
        foreach (var name in EngineProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                string? file = null;
                try { file = process.MainModule?.FileName; } catch (System.ComponentModel.Win32Exception) { } catch (InvalidOperationException) { }
                if (file is not null && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) found.Add(process); else process.Dispose();
            }
        }

        return found;
    }

    private static void DeleteFolder(string folder)
    {
        for (var i = 0; i < 10 && Directory.Exists(folder); i++)
        {
            try { Directory.Delete(folder, true); } catch (IOException) { Thread.Sleep(500); } catch (UnauthorizedAccessException) { Thread.Sleep(500); }
        }
    }

    private sealed class FakeSecrets : ISecretStore { public string? LoadWarning => null; public event EventHandler<string>? Changed { add { } remove { } } public string? Get(string name) => null; public bool Has(string name) => false; public void Set(string name, string? value) { } }

    private sealed class FakeOverlay : IOverlayInfo { public string OverlayUrl => "http://127.0.0.1:9/overlay?token=game-capture-test"; public int Port => 9; public bool PortChanged => false; public int ObsClientCount => 0; public int BrowserClientCount => 0; public event EventHandler? Changed { add { } remove { } } public void ResetOverlayLink() { } }

    private sealed class FakeRelay : IRelayEngine
    {
        public RelayStatus Status => RelayStatus.Initial; public DateTimeOffset? LiveSince => null; public event EventHandler? StatusChanged { add { } remove { } } public event EventHandler? Changed { add { } remove { } }
        public string ObsServerUrl => "rtmp://127.0.0.1:1935"; public string ObsStreamKey => "stream-123?sign=fake";
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask; public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, string.Empty); public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));
    }
}
