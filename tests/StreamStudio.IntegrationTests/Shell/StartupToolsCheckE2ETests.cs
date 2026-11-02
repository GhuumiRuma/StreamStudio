using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Relay.Native;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;
using StreamStudio.IntegrationTests.Engine;
using Ports = StreamStudio.IntegrationTests.TestPorts;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in: only the copy of Stream Studio that opens checks the tools. The real, built app runs on a hidden desktop with
/// its own data folder and the pinned tools. Every check finishes an earlier clean-up (it deletes a folder left over from
/// one) and writes one line to the app's log, so a planted leftover shows whether a copy checked the tools, and when.
/// Opening Stream Studio again while it's open only brings the open copy's window up; opening it while it's closing waits
/// until it has finished closing. The engine's capture, camera, sound-device and graphics-encoder plugins are stubbed, so
/// nothing opens a device, an NVENC session or the game capture hook folder shared with OBS and Streamlabs.
/// </summary>
public sealed class StartupToolsCheckE2ETests
{
    private const string MainWindowTitle = "Stream Studio";
    private const string CheckFinished = "Startup tools check finished:";
    private const string CheckDeleted = "Startup tools check: deleted ";
    private const string LeftoverReason = "(left over from an earlier clean-up)";
    private const string Quitting = "Quitting (User): closing everything Stream Studio started.";
    private const string CleanupCompleted = "Shutdown cleanup completed in ";
    private const string RemovalMarker = ".ss-remove-";

    private const string EngineSettingsJson =
        "{\"version\":1,\"profile\":{\"Output\":{\"Mode\":\"Simple\"},\"SimpleOutput\":{\"VBitrate\":\"2500\",\"ABitrate\":\"160\",\"StreamEncoder\":\"x264\"}},\"studioMode\":false,\"video\":{\"baseWidth\":640,\"baseHeight\":360,\"outputWidth\":640,\"outputHeight\":360,\"fpsNumerator\":30,\"fpsDenominator\":1}}";

    private static readonly string[] StubbedEnginePlugins = ["obs-nvenc", "win-capture", "win-dshow", "win-wasapi"];
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly Lock _logGate = new();
    private readonly HashSet<int> _ports = [];
    private readonly List<(string Name, Process Process)> _copies = [];
    private string _root = string.Empty;
    private string _dataRoot = string.Empty;
    private AppPaths _paths = null!;
    private string _appDir = string.Empty;
    private string _appExe = string.Empty;
    private int _relayApiPort;
    private ServiceProvider? _provider;
    private HiddenDesktop? _desktop;
    private JobObject? _job;

    private string ProfileRoaming => Path.Combine(_root, "profile", "Roaming");

    private string ProfileLocal => Path.Combine(_root, "profile", "Local");

    private string ProfileTemp => Path.Combine(_root, "profile", "Temp");

    private string FakeObsFolder => Path.Combine(_root, "fake-obs");

    private string FakeStreamlabsFolder => Path.Combine(_root, "fake-slobs");

    [Fact(Timeout = 600000)]
    public async Task OnlyTheCopyThatOpensChecksTheTools()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the startup tools check test.");
        var mediaMtxZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX_ZIP", "mediamtx_v1.21.1_windows_amd64.zip");
        var ffmpegZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_FFMPEG_ZIP", "ffmpeg-9.0.2-essentials_build.zip");
        var obsZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        GameCaptureE2ETests.SkipIfLive();
        var ct = TestContext.Current.CancellationToken;
        var hooksBefore = GameCaptureE2ETests.HookFolder();
        var aclBefore = GameCaptureE2ETests.HookFolderAcl();
        var registryBefore = GameCaptureE2ETests.RegistrySnapshot();
        try
        {
            await SetUpAsync(mediaMtxZip, ffmpegZip, obsZip, ct);
            await OpenThreeTimesAsync(ct);
        }
        finally
        {
            await TearDownAsync();
            if (_root.Length > 0 && Environment.GetEnvironmentVariable("STREAMSTUDIO_KEEP_E2E") != "1") DeleteFolder(_root);
            GameCaptureE2ETests.CheckSharedStateUnchanged(hooksBefore, aclBefore, registryBefore, ownHookVersion: null);
            var hooksAfter = GameCaptureE2ETests.HookFolder();
            Assert.True(
                hooksAfter.Count == hooksBefore.Count && hooksBefore.All(b => hooksAfter.TryGetValue(b.Key, out var a) && a == b.Value) && aclBefore == GameCaptureE2ETests.HookFolderAcl(),
                "Game capture is stubbed in this test, so the shared hook folder must not change at all.");
        }
    }

    private async Task OpenThreeTimesAsync(CancellationToken ct)
    {
        var manifest = ToolManifest.CreateDefault();
        var allOk = $"0 moved, 1 deleted, 0 skipped, 0 failed, {manifest.Packages.Count} OK";
        var engine = manifest.Packages.Single(p => p.Id == ToolManifest.EngineId);
        var mediaMtx = manifest.Packages.Single(p => p.Id == "mediamtx");

        // 1. Stream Studio opens. It checks the tools before it starts any, and finishes an earlier clean-up.
        var leftoverA = PlantLeftover(engine);
        var first = Start("copy 1");
        await WaitForWindowAsync("copy 1", first, TimeSpan.FromSeconds(120), ct);
        var log = await WaitForLogAsync(text => QuitPathsFixture.Count(text, CheckFinished) >= 1, TimeSpan.FromSeconds(30), "copy 1's tools check", ct);
        var finished = LinesWith(log, CheckFinished);
        Log($"copy 1: {finished.LastOrDefault()}");
        Assert.Single(finished);
        Assert.Contains(allOk, finished[0], StringComparison.Ordinal);
        Assert.False(Directory.Exists(leftoverA), "The copy that opened should have finished the earlier clean-up.");
        Assert.Contains(LinesWith(log, CheckDeleted), line => line.Contains(Path.GetFileName(leftoverA), StringComparison.OrdinalIgnoreCase) && line.Contains(LeftoverReason, StringComparison.Ordinal));

        // 2. Opened again while it's open (from the Start menu while it's in the tray and live, say). The open copy brings
        //    its window up and the new copy closes straight away, without checking the tools: the leftover stays.
        var leftoverB = PlantLeftover(mediaMtx);
        var opened = Stopwatch.StartNew();
        var second = Start("copy 2");
        await WaitForExitAsync("copy 2", second, TimeSpan.FromSeconds(30), ct);
        Log($"copy 2 closed after {opened.ElapsedMilliseconds} ms.");
        Assert.Equal(0, second.ExitCode);
        Assert.True(Directory.Exists(leftoverB), "Opening Stream Studio again while it was open must not touch the tools.");
        Assert.Equal(1, QuitPathsFixture.Count(ReadAppLogs(), CheckFinished));
        Assert.False(first.HasExited, "copy 1 should still be open.");

        // 3. Opened again while it's closing. The new copy waits until the open one has finished closing, and only then
        //    checks the tools.
        Assert.True(await PostCloseAsync(first), "Couldn't find copy 1's window to close it.");
        await WaitForLogAsync(text => text.Contains(Quitting, StringComparison.Ordinal), TimeSpan.FromSeconds(30), "copy 1 to start quitting", ct);
        var thirdStarted = DateTime.Now;
        var third = Start("copy 3");
        DateTime? leftoverGone = null;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (!Directory.Exists(leftoverB))
            {
                leftoverGone = DateTime.Now;
                break;
            }

            ThrowIfExited("copy 3", third, "it to check the tools");
            await Task.Delay(20, ct);
        }

        Assert.True(leftoverGone is not null, $"copy 3 didn't check the tools within 60 s.\n{AppLogTail(25)}");
        await WaitForExitAsync("copy 1", first, TimeSpan.FromSeconds(30), ct);
        log = await WaitForLogAsync(text => QuitPathsFixture.Count(text, CheckFinished) >= 2, TimeSpan.FromSeconds(30), "copy 3's tools check", ct);
        var cleanup = LinesWith(log, CleanupCompleted);
        Assert.True(cleanup.Count > 0, "copy 1 should have logged that it finished closing.");
        var cleanupDone = Timestamp(cleanup[0]);
        Log($"copy 3 started {(cleanupDone - thirdStarted).TotalMilliseconds:0} ms before copy 1 finished closing, and checked the tools {(leftoverGone!.Value - cleanupDone).TotalMilliseconds:0} ms after.");
        Assert.True(thirdStarted < cleanupDone, "copy 3 should have been started while copy 1 was still closing.");
        Assert.True(leftoverGone > cleanupDone, "copy 3 checked the tools before copy 1 had finished closing.");
        finished = LinesWith(log, CheckFinished);
        Log($"copy 3: {finished.LastOrDefault()}");
        Assert.Equal(2, finished.Count);
        Assert.Contains(allOk, finished[1], StringComparison.Ordinal);
        Assert.Contains(LinesWith(log, CheckDeleted), line => line.Contains(Path.GetFileName(leftoverB), StringComparison.OrdinalIgnoreCase) && line.Contains(LeftoverReason, StringComparison.Ordinal));
        await WaitForWindowAsync("copy 3", third, TimeSpan.FromSeconds(120), ct);
    }

    /// <summary>A folder an earlier start renamed to delete but couldn't finish deleting (a virus scan had a file open, say).</summary>
    private string PlantLeftover(ToolPackage package)
    {
        var folder = Path.Combine(_paths.ToolsDir, package.Id, package.Version + RemovalMarker + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "bin"));
        File.WriteAllText(Path.Combine(folder, "bin", "partly-deleted.txt"), "Left over from an earlier clean-up.");
        Log($"Planted {Path.GetRelativePath(_paths.ToolsDir, folder)}.");
        return folder;
    }

    private async Task SetUpAsync(string mediaMtxZip, string ffmpegZip, string obsZip, CancellationToken ct)
    {
        E2ENative.SetErrorMode(E2ENative.QuietErrorMode);
        var root = Path.Combine(Path.GetTempPath(), "ss040-startcheck-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        _root = Win32ProcessInspector.LongPath(root);
        Log($"The startup tools check test uses {_root}.");
        _dataRoot = Path.Combine(_root, "data");
        _paths = AppPaths.ForRoot(_dataRoot);
        _paths.EnsureCreated();
        foreach (var folder in new[] { ProfileRoaming, ProfileLocal, ProfileTemp, FakeObsFolder, FakeStreamlabsFolder }) Directory.CreateDirectory(folder);
        _appDir = Path.Combine(_root, "app");
        var built = FindAppOutput();
        CopyDirectory(built, _appDir);
        _appExe = Path.Combine(_appDir, "StreamStudio.exe");
        Assert.True(File.Exists(_appExe), $"StreamStudio.exe should be built into {built}.");

        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging();
        _provider = services.BuildServiceProvider();
        using var http = new HttpClient();
        var settings = new SettingsService(_paths, _provider.GetRequiredService<ILogger<SettingsService>>());
        var tools = new ToolsManager(_paths, settings, http, TimeProvider.System, _provider.GetRequiredService<ILogger<ToolsManager>>());
        await tools.ImportZipAsync(mediaMtxZip, null, ct);
        await tools.ImportZipAsync(ffmpegZip, null, ct);
        await tools.ImportZipAsync(obsZip, null, ct);
        Assert.True(tools.IsReady, tools.Status.Error);
        Assert.True(tools.Status.EngineState == ToolsState.Ready, tools.Status.EngineError);
        StubEnginePlugins(Path.GetFullPath(tools.EngineRuntimeDirectory!));
        var check = new ToolsManager(_paths, settings, http, TimeProvider.System, _provider.GetRequiredService<ILogger<ToolsManager>>());
        Assert.True(check.IsReady, check.Status.Error);
        Assert.True(check.Status.EngineState == ToolsState.Ready, "The engine should still be ready with its capture, camera, sound-device and graphics-encoder plugins stubbed: " + check.Status.EngineError);
        Log("Installed the pinned tools and stubbed the engine's capture, camera, sound-device and graphics-encoder plugins.");

        WriteSettings();
        Directory.CreateDirectory(_paths.EngineDir);
        File.WriteAllText(_paths.EngineScenesFile, ScenesJson().ToJsonString(Indented));
        File.WriteAllText(_paths.EngineSettingsFile, EngineSettingsJson);
        _desktop = new HiddenDesktop();
        _job = new JobObject();
        Log($"Hidden desktop {_desktop.FullName} is ready.");
    }

    /// <summary>Built-in engine, closing the window quits, nothing to stream to, and only 127.0.0.1 ports from the test range.</summary>
    private void WriteSettings()
    {
        var ingest = Ports.Next(_ports);
        var overlay = Ports.Next(_ports);
        var obs = Ports.Next(_ports);
        _relayApiPort = Ports.Next(_ports);
        var settings = new SettingsService(_paths, _provider!.GetRequiredService<ILogger<SettingsService>>());
        settings.Update(s =>
        {
            s.FirstRunCompleted = true;
            s.StartWithWindows = false;
            s.VideoEngine = VideoEngineKind.BuiltIn;
            s.BuiltInEngine.SetupOfferDismissed = true;
            s.Relay.IngestPort = ingest;
            s.Relay.AllowLanIngest = false;
            s.Relay.Encoder = EncoderPreference.X264;
            s.Overlay.Port = overlay;
            s.Obs.Host = "127.0.0.1";
            s.Obs.Port = obs;
            s.Obs.AutoConnect = false;
            s.Obs.LaunchObsOnStart = false;
            s.Obs.CloseObsOnQuit = true;
            s.Obs.ObsPath = null;
            s.Obs.BackgroundObsNoticeShown = true;
            s.CloseWindow = CloseWindowAction.Quit;
            s.CloseToTray = null;
            s.CloseToTrayHintShown = true;
            s.Window = null;
            // A test app mustn't take Ctrl+Alt+C, the chat window's shortcut, from the desktop it runs on.
            s.Hotkeys.ChatWindow = null;
            foreach (var destination in s.Destinations) destination.Enabled = false;
        });
    }

    private static JsonObject ScenesJson()
    {
        static JsonObject Item(string source, int id, double x, double y) => new()
        {
            ["name"] = source,
            ["id"] = id,
            ["visible"] = true,
            ["locked"] = false,
            ["pos"] = new JsonObject { ["x"] = x, ["y"] = y },
            ["scale"] = new JsonObject { ["x"] = 1.0, ["y"] = 1.0 },
            ["rot"] = 0.0,
            ["align"] = 5,
            ["bounds_type"] = 0,
            ["bounds_align"] = 0,
            ["bounds"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
        };

        static JsonObject Source(string id, string versionedId, string name, JsonObject settings) => new()
        {
            ["id"] = id,
            ["versioned_id"] = versionedId,
            ["name"] = name,
            ["enabled"] = true,
            ["settings"] = settings,
        };

        return new JsonObject
        {
            ["name"] = "Startup check test",
            ["current_scene"] = "Main",
            ["current_program_scene"] = "Main",
            ["current_transition"] = "Fade",
            ["transition_duration"] = 300,
            ["scene_order"] = new JsonArray(new JsonObject { ["name"] = "Main" }),
            ["groups"] = new JsonArray(),
            ["sources"] = new JsonArray(
                Source("color_source", "color_source_v3", "Background", new JsonObject { ["color"] = 4287249454L, ["width"] = 640, ["height"] = 360 }),
                Source("text_gdiplus", "text_gdiplus_v3", "Title", new JsonObject { ["text"] = "Startup check" }),
                Source("scene", "scene", "Main", new JsonObject
                {
                    ["id_counter"] = 2,
                    ["custom_size"] = false,
                    ["items"] = new JsonArray(Item("Background", 1, 0, 0), Item("Title", 2, 40, 40)),
                })),
        };
    }

    private Process Start(string name)
    {
        var (processId, processHandle, threadHandle) = E2ENative.StartSuspended(_appExe, $"\"{_appExe}\"", _appDir, _desktop!.FullName, EnvironmentBlock(), 0);
        Process? process = null;
        try
        {
            process = Process.GetProcessById(processId);
            _ = process.SafeHandle;
            _ = Win32ProcessInspector.Instance.Identify(processId) ?? throw new InvalidOperationException($"Couldn't read {name} (process {processId}).");
            if (!_job!.TryAssign(process)) throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Couldn't put {name} in the test's job.");
            if (E2ENative.ResumeThread(threadHandle) == uint.MaxValue) throw new InvalidOperationException($"Couldn't resume {name}.");
            _copies.Add((name, process));
            Log($"Started {name} (process {processId}).");
            return process;
        }
        catch
        {
            E2ENative.TerminateProcess(processHandle, 1);
            process?.Dispose();
            throw;
        }
        finally
        {
            E2ENative.CloseHandle(threadHandle);
            E2ENative.CloseHandle(processHandle);
        }
    }

    /// <summary>The app's environment: its own data, profile folders and ports, empty made-up OBS and Streamlabs folders, and pretend cameras.</summary>
    private string EnvironmentBlock()
    {
        var environment = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var key = (string)entry.Key;
            if (key.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase) || key.StartsWith("COR_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase) || key.StartsWith("STREAMSTUDIO_", StringComparison.OrdinalIgnoreCase)
                || key.Equals("DOTNET_STARTUP_HOOKS", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            environment[key] = entry.Value as string ?? string.Empty;
        }

        environment[AppPaths.DataRootVariable] = _dataRoot;
        environment["APPDATA"] = ProfileRoaming;
        environment["LOCALAPPDATA"] = ProfileLocal;
        environment["TEMP"] = ProfileTemp;
        environment["TMP"] = ProfileTemp;
        environment["STREAMSTUDIO_TEST_FAKE_DEVICES"] = "1";
        environment[RelayEngine.TestApiPortVariable] = _relayApiPort.ToString(CultureInfo.InvariantCulture);
        environment[ObsImportLocator.ConfigDirVariable] = FakeObsFolder;
        environment["STREAMSTUDIO_SLOBS_CONFIG_DIR"] = FakeStreamlabsFolder;
        var block = new StringBuilder();
        foreach (var (key, value) in environment) block.Append(key).Append('=').Append(value).Append('\0');
        block.Append('\0');
        return block.ToString();
    }

    /// <summary>The copy's main window. Call it on the hidden desktop's thread.</summary>
    private nint FindMainWindow(int processId)
    {
        foreach (var handle in _desktop!.Windows())
        {
            if (E2ENative.ProcessIdOf(handle) != processId || E2ENative.HasOwner(handle)) continue;
            if (!string.Equals(E2ENative.Title(handle), MainWindowTitle, StringComparison.Ordinal)) continue;
            if (!E2ENative.ClassName(handle).StartsWith("HwndWrapper[", StringComparison.Ordinal)) continue;
            return handle;
        }

        return 0;
    }

    private async Task WaitForWindowAsync(string name, Process process, TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var processId = process.Id;
        while (true)
        {
            ThrowIfExited(name, process, "its window");
            var shown = await _desktop!.RunAsync(() =>
            {
                var handle = FindMainWindow(processId);
                return handle != 0 && E2ENative.IsWindowVisible(handle);
            });
            if (shown)
            {
                Log($"{name} shows its window ({watch.ElapsedMilliseconds} ms).");
                return;
            }

            if (watch.Elapsed > timeout) throw new TimeoutException($"{name} didn't show its window within {timeout.TotalSeconds:0} s.\n{AppLogTail(25)}");
            await Task.Delay(250, ct);
        }
    }

    private Task<bool> PostCloseAsync(Process process)
    {
        var processId = process.Id;
        return _desktop!.RunAsync(() =>
        {
            var handle = FindMainWindow(processId);
            return handle != 0 && E2ENative.PostMessageW(handle, E2ENative.WmClose, 0, 0);
        });
    }

    private async Task WaitForExitAsync(string name, Process process, TimeSpan timeout, CancellationToken ct)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(wait.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"{name} didn't close within {timeout.TotalSeconds:0} s.\n{AppLogTail(25)}");
        }

        Log($"{name} closed with code {process.ExitCode}.");
    }

    private async Task<string> WaitForLogAsync(Func<string, bool> done, TimeSpan timeout, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var text = ReadAppLogs();
            if (done(text)) return text;
            if (watch.Elapsed > timeout) throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0} s waiting for {what}.\n{AppLogTail(25)}");
            await Task.Delay(20, ct);
        }
    }

    private void ThrowIfExited(string name, Process process, string what)
    {
        if (process.HasExited)
        {
            throw new InvalidOperationException($"{name} (process {process.Id}) exited with code {process.ExitCode} while the test waited for {what}.\n{AppLogTail(25)}");
        }
    }

    /// <summary>All of the app's logs. Every copy writes to the same daily log.</summary>
    private string ReadAppLogs()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var logs = new DirectoryInfo(_paths.LogsDir);
                if (!logs.Exists) return string.Empty;
                var text = new StringBuilder();
                foreach (var file in logs.GetFiles("streamstudio-*.log").OrderBy(f => f.Name, StringComparer.Ordinal))
                {
                    text.Append(QuitPathsFixture.ReadShared(file.FullName)).Append('\n');
                }

                return text.ToString();
            }
            catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>The log lines that contain <paramref name="needle"/>, oldest first.</summary>
    private static List<string> LinesWith(string log, string needle) =>
        log.Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Contains(needle, StringComparison.Ordinal))
            .OrderBy(line => line, StringComparer.Ordinal)
            .ToList();

    /// <summary>When a log line was written (the app logs local time to the millisecond).</summary>
    private static DateTime Timestamp(string line) =>
        DateTime.ParseExact(line[..23], "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal);

    private async Task TearDownAsync()
    {
        foreach (var (name, process) in _copies)
        {
            try
            {
                if (process.HasExited || _desktop is null) continue;
                var posted = await PostCloseAsync(process);
                Log(posted ? $"Asked {name} to close." : $"Couldn't find {name}'s window to close it.");
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    await process.WaitForExitAsync(wait.Token);
                    Log($"{name} closed with code {process.ExitCode}.");
                }
                catch (OperationCanceledException)
                {
                    Log($"{name} didn't close within 30 s.");
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                Log($"Couldn't close {name}: {ex.Message}");
            }
        }

        if (_job is { } job)
        {
            var watch = Stopwatch.StartNew();
            while (job.ActiveProcessCount > 0 && watch.Elapsed < TimeSpan.FromSeconds(15)) await Task.Delay(250);
            if (job.ActiveProcessCount > 0)
            {
                Log($"Ending {job.ActiveProcessCount} process(es) left in the test's job.");
                job.TerminateAll();
            }
        }

        foreach (var (_, process) in _copies) process.Dispose();
        _copies.Clear();
        _job?.Dispose();
        _desktop?.Dispose();
        if (_provider is not null) await _provider.DisposeAsync();
    }

    private void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {message}";
        try
        {
            TestContext.Current.TestOutputHelper?.WriteLine(line);
        }
        catch (InvalidOperationException)
        {
        }

        if (_root.Length == 0) return;
        lock (_logGate)
        {
            try
            {
                File.AppendAllText(Path.Combine(_root, "e2e.log"), line + Environment.NewLine);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>The last lines of the app's newest log, for failure messages.</summary>
    private string AppLogTail(int lines)
    {
        try
        {
            var logs = new DirectoryInfo(_paths.LogsDir);
            var newest = logs.Exists ? logs.GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault() : null;
            if (newest is null) return "(Stream Studio hasn't written a log yet.)";
            var all = QuitPathsFixture.ReadShared(newest.FullName).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return $"Last lines of {newest.Name}:\n" + string.Join('\n', all.TakeLast(lines));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"(Couldn't read the app's log: {ex.Message})";
        }
    }

    /// <summary>
    /// Replaces the engine's capture, camera, sound-device and NVIDIA-encoder plugins with a harmless DLL (libobs skips a
    /// module without exports), so the copies under test can't open her devices, an NVENC session or the shared hook
    /// folder. installed.json is updated so the engine still counts as installed.
    /// </summary>
    private static void StubEnginePlugins(string runtimeDirectory)
    {
        var installDir = FindInstallDir(runtimeDirectory) ?? throw new InvalidOperationException($"No installed.json near {runtimeDirectory}.");
        var stub = new[] { "zlib.dll", "w32-pthreads.dll" }
            .Select(name => Directory.EnumerateFiles(installDir, name, SearchOption.AllDirectories).FirstOrDefault())
            .FirstOrDefault(path => path is not null) ?? throw new InvalidOperationException("No harmless DLL to stub the engine's device plugins with.");
        var bytes = File.ReadAllBytes(stub);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var installed = Path.Combine(installDir, "installed.json");
        var json = JsonNode.Parse(File.ReadAllText(installed))!.AsObject();
        var files = Child(json, "files");
        var sizes = Child(json, "sizes");
        var stubbed = new List<string>();
        foreach (var plugin in StubbedEnginePlugins)
        {
            foreach (var dll in Directory.EnumerateFiles(installDir, plugin + ".dll", SearchOption.AllDirectories).ToList())
            {
                File.WriteAllBytes(dll, bytes);
                var relative = Path.GetRelativePath(installDir, dll).Replace('\\', '/');
                SetMatching(files, relative, existing => existing is { } text && text.Any(char.IsUpper) ? hash.ToUpperInvariant() : hash);
                SetMatching(sizes, relative, _ => null, bytes.LongLength);
                stubbed.Add(relative);
            }
        }

        Assert.True(stubbed.Count >= StubbedEnginePlugins.Length, $"Expected to stub {string.Join(", ", StubbedEnginePlugins)}; found {string.Join(", ", stubbed)}.");
        File.WriteAllText(installed, json.ToJsonString(Indented));
    }

    private static string? FindInstallDir(string runtimeDirectory)
    {
        for (var dir = new DirectoryInfo(runtimeDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "installed.json"))) return dir.FullName;
            if (dir.Name.Equals("tools", StringComparison.OrdinalIgnoreCase)) break;
        }

        return Directory.EnumerateFiles(runtimeDirectory, "installed.json", SearchOption.AllDirectories).Select(Path.GetDirectoryName).FirstOrDefault();
    }

    private static JsonObject? Child(JsonObject parent, string name) =>
        parent.FirstOrDefault(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value as JsonObject;

    private static void SetMatching(JsonObject? map, string relative, Func<string?, string?> text, long? number = null)
    {
        if (map is null) return;
        foreach (var key in map.Select(p => p.Key).ToList())
        {
            var normalized = key.Replace('\\', '/');
            if (!normalized.Equals(relative, StringComparison.OrdinalIgnoreCase) && !normalized.EndsWith("/" + relative, StringComparison.OrdinalIgnoreCase)
                && !relative.EndsWith("/" + normalized, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (number is { } value) map[key] = value;
            else map[key] = text(map[key]?.GetValueKind() == JsonValueKind.String ? map[key]!.GetValue<string>() : null);
        }
    }

    private static string FindAppOutput()
    {
        if (Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_APP_DIR") is { Length: > 0 } configured) return Path.GetFullPath(configured);
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var framework = output.Name;
        var configuration = output.Parent?.Name ?? "Release";
        for (var dir = output; dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "StreamStudio.App", "StreamStudio.App.csproj")))
            {
                return Path.Combine(dir.FullName, "src", "StreamStudio.App", "bin", configuration, framework);
            }
        }

        throw new InvalidOperationException("Couldn't find the built Stream Studio app. Set STREAMSTUDIO_TEST_APP_DIR to its folder.");
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }

    private static void DeleteFolder(string folder)
    {
        for (var attempt = 0; attempt < 10 && Directory.Exists(folder); attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(500);
            }
        }
    }
}
