using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using StreamStudio.Core;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Relay.Native;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Everything the quit-path tests share: a copy of the built app with its own data root, fake profile folders and
/// ports in 127.0.0.1:19500-19599; the pinned tools; a hidden desktop; a local MediaMTX standing in for Twitch; and
/// stand-ins for the other apps on her PC (Streamlabs' obs64.exe and obs-browser-page.exe, and an OBS she opened
/// herself) that Stream Studio must never touch. Every process the tests start is in one of two kill-on-close jobs.
/// </summary>
public sealed partial class QuitPathsFixture : IAsyncLifetime
{
    internal const string TwitchKey = "live_031_QUITPATHSFAKEKEY";
    internal const string MainScene = "Main";
    internal const string BrbScene = "Be right back";
    internal static readonly string[] FailureMarkers = ["took longer than", "hadn't closed in time"];
    private static readonly string[] StubbedEnginePlugins = ["obs-nvenc", "win-capture", "win-dshow", "win-wasapi"];
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private const string EngineSettingsJson =
        "{\"version\":1,\"profile\":{\"Output\":{\"Mode\":\"Simple\"},\"SimpleOutput\":{\"VBitrate\":\"2500\",\"ABitrate\":\"160\",\"StreamEncoder\":\"x264\"}},\"studioMode\":false,\"video\":{\"baseWidth\":640,\"baseHeight\":360,\"outputWidth\":640,\"outputHeight\":360,\"fpsNumerator\":30,\"fpsDenominator\":1}}";

    private const string PageHtml =
        "<!doctype html><html><head><meta charset=\"utf-8\"></head><body style=\"margin:0;background:transparent;color:#fff;font:28px sans-serif\">Quit test page</body></html>";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _logGate = new();
    private readonly List<(Process Process, ProcessIdentity Identity)> _infra = [];
    private readonly List<(Process Process, ProcessIdentity Identity, string What)> _bystanders = [];
    private Exception? _setupFailure;
    private bool _ready;
    private int _case;
    private string? _caseName;
    private ServiceProvider? _provider;
    private (Process Process, ProcessIdentity Identity)? _sink;

    internal string Root { get; private set; } = string.Empty;

    internal string DataRoot { get; private set; } = string.Empty;

    internal AppPaths Paths { get; private set; } = null!;

    internal string AppDir { get; private set; } = string.Empty;

    internal string AppExe { get; private set; } = string.Empty;

    internal string MutexName { get; private set; } = string.Empty;

    internal string FfmpegPath { get; private set; } = string.Empty;

    internal string PagePath { get; private set; } = string.Empty;

    internal HiddenDesktop Desktop { get; private set; } = null!;

    internal JobObject AppJob { get; private set; } = null!;

    internal JobObject InfraJob { get; private set; } = null!;

    internal IPlaywright Playwright { get; private set; } = null!;

    internal int SinkApi { get; private set; }

    internal int SinkRtmp { get; private set; }

    internal string ObsFolder => Path.Combine(Root, "obs-ss");

    internal string ObsExe => Path.Combine(ObsFolder, PortableObs.ExecutableRelative);

    internal string HersFolder => Path.Combine(Root, "obs-hers");

    internal (Process Process, ProcessIdentity Identity)? HerObs { get; private set; }

    /// <summary>The running stand-ins for Streamlabs' obs64.exe and obs-browser-page.exe (another folder).</summary>
    internal List<ProcessIdentity> StreamlabsDecoys { get; } = [];

    private string ProfileRoaming => Path.Combine(Root, "profile", "Roaming");

    private string ProfileLocal => Path.Combine(Root, "profile", "Local");

    private string ProfileTemp => Path.Combine(Root, "profile", "Temp");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    internal async Task EnsureReadyAsync(string mediaMtxZip, string ffmpegZip, string obsZip, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_setupFailure is not null) throw new InvalidOperationException("Setting up the quit-path tests failed earlier.", _setupFailure);
            if (_ready) return;
            try
            {
                await SetUpAsync(mediaMtxZip, ffmpegZip, obsZip, ct);
                _ready = true;
            }
            catch (Exception ex)
            {
                _setupFailure = ex;
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    internal void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {message}";
        try
        {
            TestContext.Current.TestOutputHelper?.WriteLine(line);
        }
        catch (InvalidOperationException)
        {
        }

        if (Root.Length == 0) return;
        lock (_logGate)
        {
            try
            {
                File.AppendAllText(Path.Combine(Root, "e2e.log"), line + Environment.NewLine);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>The last lines of the app's newest log, for failure messages.</summary>
    internal string AppLogTail(int lines)
    {
        try
        {
            var logs = new DirectoryInfo(Paths.LogsDir);
            var newest = logs.Exists ? logs.GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault() : null;
            if (newest is null) return "(Stream Studio hasn't written a log yet.)";
            var all = ReadShared(newest.FullName).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return $"Last lines of {newest.Name}:\n" + string.Join('\n', all.TakeLast(lines));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"(Couldn't read the app's log: {ex.Message})";
        }
    }

    internal string ReadLogs() => ReadAll(Paths.LogsDir);

    /// <summary>
    /// The environment for every process the tests start: her real profile, data and ports are never used.
    /// <paramref name="extra"/> adds a test's own switches (the stuck-quit stand-in, say).
    /// </summary>
    internal string EnvironmentBlock(int? devToolsPort, IReadOnlyDictionary<string, string>? extra = null)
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

        environment[AppPaths.DataRootVariable] = DataRoot;
        environment["APPDATA"] = ProfileRoaming;
        environment["LOCALAPPDATA"] = ProfileLocal;
        environment["TEMP"] = ProfileTemp;
        environment["TMP"] = ProfileTemp;
        environment[ObsProcessManager.ExtraArgsVariable] = PortableObs.Arguments;
        if (devToolsPort is { } port) environment["STREAMSTUDIO_DEVTOOLS_PORT"] = port.ToString(CultureInfo.InvariantCulture);
        if (extra is not null)
        {
            foreach (var (key, value) in extra) environment[key] = value;
        }

        var block = new StringBuilder();
        foreach (var (key, value) in environment) block.Append(key).Append('=').Append(value).Append('\0');
        block.Append('\0');
        return block.ToString();
    }

    /// <summary>Starts a helper of the test's own (never Stream Studio) on the hidden desktop, in the test's infrastructure job.</summary>
    internal (Process Process, ProcessIdentity Identity) StartInfra(string exe, string arguments, string workingDirectory, uint extraFlags)
    {
        var commandLine = $"\"{exe}\" {arguments}";
        var (processId, processHandle, threadHandle) = E2ENative.StartSuspended(exe, commandLine, workingDirectory, Desktop.FullName, EnvironmentBlock(null), extraFlags);
        Process? process = null;
        try
        {
            process = Process.GetProcessById(processId);
            _ = process.SafeHandle;
            var identity = Win32ProcessInspector.Instance.Identify(processId) ?? throw new InvalidOperationException($"Couldn't read the new process {processId}.");
            if (!InfraJob.TryAssign(process)) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Couldn't put a test helper in the test's job.");
            if (E2ENative.ResumeThread(threadHandle) == uint.MaxValue) throw new InvalidOperationException("Couldn't resume a test helper.");
            _infra.Add((process, identity));
            Log($"Started the test's {Path.GetFileName(exe)} (process {processId}) from {Path.GetDirectoryName(exe)}.");
            return (process, identity);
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

    /// <summary>The portable OBS copies, and a running one standing in for an OBS she opened herself (another folder).</summary>
    internal async Task EnsureHerObsAsync(string obsZip, CancellationToken ct)
    {
        if (!File.Exists(ObsExe)) PortableObs.Create(obsZip, ObsFolder);
        if (HerObs is { } running && !running.Process.HasExited) return;
        var hers = Path.Combine(HersFolder, PortableObs.ExecutableRelative);
        if (!File.Exists(hers)) hers = PortableObs.Create(obsZip, HersFolder);
        var started = StartInfra(hers, PortableObs.Arguments, Path.GetDirectoryName(hers)!, 0);
        HerObs = started;
        _bystanders.Add((started.Process, started.Identity, "The OBS she opened herself (stand-in)"));
        await WaitForObsWindowAsync(started.Identity.ProcessId, TimeSpan.FromSeconds(120), ct);
    }

    /// <summary>OBS's main window, once it's open.</summary>
    internal async Task<nint> WaitForObsWindowAsync(int processId, TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var window = await Desktop.RunAsync(() => FindObsWindow(processId));
            if (window != 0)
            {
                Log($"OBS (process {processId}) has its window open ({watch.ElapsedMilliseconds} ms).");
                return window;
            }

            using (var process = TryGetProcess(processId))
            {
                if (process is null || process.HasExited) throw new InvalidOperationException($"OBS (process {processId}) exited before its window opened.");
            }

            if (watch.Elapsed > timeout) throw new TimeoutException($"OBS (process {processId}) didn't open its window within {timeout.TotalSeconds:0} s.");
            await Task.Delay(250, ct);
        }
    }

    internal Task<nint> FindObsWindowAsync(int processId) => Desktop.RunAsync(() => FindObsWindow(processId));

    /// <summary>Closes an OBS the test itself opened or that Stream Studio left open, the polite way (its window's close).</summary>
    internal async Task CloseObsAsync(Process process, ProcessIdentity identity, TimeSpan timeout, CancellationToken ct)
    {
        if (process.HasExited) return;
        await Desktop.RunAsync(() =>
        {
            var window = FindObsWindow(identity.ProcessId);
            if (window != 0) E2ENative.EnableWindow(window, true);
            return window != 0 && E2ENative.PostMessageW(window, E2ENative.WmClose, 0, 0);
        });
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(wait.Token);
            Log($"The test closed OBS (process {identity.ProcessId}); it exited with code {process.ExitCode}.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (Win32ProcessInspector.Instance.Identify(identity.ProcessId) is { } now && now.IsSameProcessAs(identity))
            {
                Log($"OBS (process {identity.ProcessId}) didn't close within {timeout.TotalSeconds:0} s; the test ended it.");
                process.Kill();
            }
        }
    }

    /// <summary>The stand-ins for her other apps are still the same, untouched processes.</summary>
    internal void AssertBystandersUntouched()
    {
        foreach (var (process, identity, what) in _bystanders)
        {
            Assert.False(process.HasExited, $"{what} (process {identity.ProcessId}) was closed, but Stream Studio must never touch it.");
            var now = Win32ProcessInspector.Instance.Identify(identity.ProcessId);
            Assert.True(now is not null && now.IsSameProcessAs(identity), $"{what} (process {identity.ProcessId}) isn't the same process any more.");
        }
    }

    /// <summary>
    /// A fresh start for one test case: the previous case's copies have exited, its logs are put aside, the runtime
    /// markers are gone, and the settings, scenes and engine settings are the test's own.
    /// </summary>
    internal async Task ResetCaseAsync(string name, Action<AppSettings>? configure, CancellationToken ct, bool legacyCloseToTray = false)
    {
        var watch = Stopwatch.StartNew();
        while (AppJob.ActiveProcessCount > 0)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(20))
            {
                Log($"The previous case left processes {string.Join(", ", AppJob.ProcessIds)} in the app's job; ending them.");
                AppJob.TerminateAll();
                await Task.Delay(1000, ct);
                break;
            }

            await Task.Delay(200, ct);
        }

        if (_caseName is not null && Directory.Exists(Paths.LogsDir))
        {
            var archive = Path.Combine(Root, "logs", $"{_case:00}-{_caseName}-{Guid.NewGuid().ToString("N")[..8]}");
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            MoveWithRetries(Paths.LogsDir, archive);
        }

        _case++;
        _caseName = name;
        Log($"=== Case {_case}: {name} ===");
        Directory.CreateDirectory(Paths.LogsDir);
        DeleteFolder(Paths.RuntimeDir);
        Directory.CreateDirectory(Paths.RuntimeDir);

        var settings = new SettingsService(Paths, _provider!.GetRequiredService<ILogger<SettingsService>>());
        settings.Update(s =>
        {
            s.FirstRunCompleted = true;
            s.StartWithWindows = false;
            s.VideoEngine = VideoEngineKind.BuiltIn;
            s.BuiltInEngine.SetupOfferDismissed = true;
            s.Relay.IngestPort = TestPorts.Next();
            s.Relay.AllowLanIngest = false;
            s.Relay.Encoder = EncoderPreference.X264;
            s.Overlay.Port = TestPorts.Next();
            s.Obs.Host = "127.0.0.1";
            s.Obs.Port = TestPorts.Next();
            s.Obs.AutoConnect = false;
            s.Obs.LaunchObsOnStart = false;
            s.Obs.CloseObsOnQuit = true;
            s.Obs.ObsPath = null;
            s.Obs.BackgroundObsNoticeShown = true;
            s.CloseWindow = CloseWindowAction.Quit;
            s.Problems.DetailedLog = true;
            s.CloseToTray = null;
            s.CloseToTrayHintShown = true;
            s.Window = null;
            // A test app mustn't take Ctrl+Alt+C, the chat window's shortcut, from the desktop it runs on.
            s.Hotkeys.ChatWindow = null;
            foreach (var destination in s.Destinations) destination.Enabled = false;
            var twitch = s.Destinations.FirstOrDefault(d => d.Id == DestinationSettings.TwitchId);
            if (twitch is null)
            {
                twitch = new DestinationSettings { Id = DestinationSettings.TwitchId, Kind = DestinationKind.Twitch, DisplayName = "Twitch" };
                s.Destinations.Insert(0, twitch);
            }

            twitch.Enabled = true;
            twitch.ServerUrl = $"rtmp://127.0.0.1:{SinkRtmp}/app";
            twitch.Mode = DestinationMode.Copy;
            configure?.Invoke(s);
        });

        if (legacyCloseToTray)
        {
            // What 0.3.0 saved for her: no "When I close the window" choice yet, and "Close to tray" on.
            var json = JsonNode.Parse(File.ReadAllText(Paths.SettingsFile))!.AsObject();
            foreach (var key in json.Select(p => p.Key).Where(k => k.Equals("closeWindow", StringComparison.OrdinalIgnoreCase)
                || k.Equals("closeToTray", StringComparison.OrdinalIgnoreCase) || k.Equals("closeToTrayHintShown", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                json.Remove(key);
            }

            json["closeToTray"] = true;
            json["closeToTrayHintShown"] = true;
            File.WriteAllText(Paths.SettingsFile, json.ToJsonString(Indented));
        }

        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, ScenesJson().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }

    /// <summary>"When I close the window" as saved in settings.json (Ask, Quit or Tray), or null.</summary>
    internal string? SavedCloseWindow()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var json = JsonNode.Parse(ReadShared(Paths.SettingsFile))?.AsObject();
                var value = json?.FirstOrDefault(p => p.Key.Equals("closeWindow", StringComparison.OrdinalIgnoreCase)).Value;
                return value?.GetValueKind() switch
                {
                    JsonValueKind.String => Enum.TryParse<CloseWindowAction>(value.GetValue<string>(), ignoreCase: true, out var named) ? named.ToString() : value.GetValue<string>(),
                    JsonValueKind.Number => ((CloseWindowAction)value.GetValue<int>()).ToString(),
                    _ => null,
                };
            }
            catch (Exception ex) when (attempt < 10 && ex is IOException or JsonException or UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }
    }

    internal async Task<bool> SinkPathAvailableAsync(string path, CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        using var doc = JsonDocument.Parse(await client.GetStringAsync($"http://127.0.0.1:{SinkApi}/v3/paths/list", ct));
        return doc.RootElement.TryGetProperty("items", out var items) && items.EnumerateArray().Any(item =>
            item.TryGetProperty("name", out var name) && name.GetString() == path
            && item.TryGetProperty("available", out var available) && available.GetBoolean());
    }

    /// <summary>One "Quitting" line and one "Shutdown cleanup completed" line more than before, and no sign of a slow or forced cleanup.</summary>
    internal void AssertCleanQuit(string before, string after, string reason)
    {
        var quitting = $"Quitting ({reason}): closing everything Stream Studio started.";
        Assert.True(Count(after, quitting) == Count(before, quitting) + 1, $"Expected one more \"{quitting}\" in the log.\n{AppLogTail(25)}");
        Assert.True(Count(after, "Shutdown cleanup completed in") == Count(before, "Shutdown cleanup completed in") + 1, $"Expected one more \"Shutdown cleanup completed\" in the log.\n{AppLogTail(25)}");
        foreach (var marker in FailureMarkers)
        {
            Assert.True(Count(after, marker) == Count(before, marker), $"The quit log says \"{marker}\".\n{AppLogTail(25)}");
        }

        var took = CleanupTook().Matches(after).Select(m => m.Groups[1].Value).LastOrDefault();
        Log($"Clean quit ({reason}); cleanup took {took ?? "?"} ms.");
    }

    /// <summary>The built-in engine shut libobs down cleanly, with nothing leaked.</summary>
    internal static void AssertEngineClean(string before, string after)
    {
        foreach (var line in new[] { "libobs shut down in", "The video engine shut down in", "Engine exiting: The video engine stopped normally" })
        {
            Assert.True(Count(after, line) > Count(before, line), $"Expected the engine to log \"{line}\" when quitting.");
        }

        foreach (Match match in AllocationsLeft().Matches(after)) Assert.True(match.Groups[1].Value == "0", $"The engine left allocations: {match.Value}");
        foreach (Match match in Leaks().Matches(after)) Assert.True(match.Groups[1].Value == "0", $"The engine leaked: {match.Value}");
    }

    /// <summary>The engine saved the scenes when it shut down: the program scene she picked is in scenes.json.</summary>
    internal void AssertScenesSaved(string programScene)
    {
        var json = JsonNode.Parse(ReadShared(Paths.EngineScenesFile))!.AsObject();
        Assert.Equal(programScene, json["current_program_scene"]?.GetValue<string>());
    }

    /// <summary>
    /// Waits until nothing Stream Studio started is running: its job is empty, and no process runs from the app's
    /// folder, its tools folder or the OBS copy it uses (except the ones in <paramref name="allowed"/>).
    /// </summary>
    internal async Task AssertNothingLeftAsync(string what, TimeSpan budget, Stopwatch since, IReadOnlySet<int>? allowed, CancellationToken ct)
    {
        while (true)
        {
            var left = Leftovers(allowed);
            if (left.Count == 0)
            {
                Log($"{what}: nothing Stream Studio started was left, {since.ElapsedMilliseconds} ms after the quit began.");
                return;
            }

            if (since.Elapsed > budget)
            {
                Assert.Fail($"{what}: still running {budget.TotalSeconds:0} s after the quit began: {string.Join("; ", left)}\n{AppLogTail(25)}");
            }

            await Task.Delay(200, ct);
        }
    }

    /// <summary>Writes the leftover-helper marker the way an earlier Stream Studio would have.</summary>
    internal void WriteHelperMarker(HelperMarker marker)
    {
        Directory.CreateDirectory(Paths.RuntimeDir);
        File.WriteAllText(Path.Combine(Paths.RuntimeDir, HelperProcesses.MarkerFileName), JsonSerializer.Serialize(marker, StudioJson.File));
    }

    internal async Task WaitForAppJobAsync(Func<IReadOnlyList<int>, bool> done, TimeSpan timeout, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (!done(AppJob.ProcessIds))
        {
            if (watch.Elapsed > timeout) throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0} s waiting for {what}; the app's job still has {string.Join(", ", AppJob.ProcessIds.Select(Describe))}.");
            await Task.Delay(200, ct);
        }
    }

    internal static int Count(string text, string needle)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    internal static Process? TryGetProcess(int processId)
    {
        try
        {
            return Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    internal static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static string Describe(int processId) =>
        Win32ProcessInspector.Instance.Identify(processId) is { } identity ? $"{Path.GetFileName(identity.ExecutablePath)} (process {processId})" : $"process {processId}";

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (AppJob is not null && AppJob.ActiveProcessCount > 0)
            {
                Log($"Ending what's left in the app's job: {string.Join(", ", AppJob.ProcessIds.Select(Describe))}.");
                AppJob.TerminateAll();
            }

            if (HerObs is { } her && !her.Process.HasExited && Desktop is not null)
            {
                await CloseObsAsync(her.Process, her.Identity, TimeSpan.FromSeconds(15), CancellationToken.None);
            }

            foreach (var (process, identity) in _infra)
            {
                try
                {
                    if (!process.HasExited && Win32ProcessInspector.Instance.Identify(identity.ProcessId) is { } now && now.IsSameProcessAs(identity)) process.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                }

                process.Dispose();
            }

            InfraJob?.Dispose();
            AppJob?.Dispose();
            Playwright?.Dispose();
            Desktop?.Dispose();
            if (_provider is not null) await _provider.DisposeAsync();
        }
        finally
        {
            if (Root.Length > 0 && Environment.GetEnvironmentVariable("STREAMSTUDIO_KEEP_E2E") != "1") DeleteFolder(Root);
            _gate.Dispose();
        }
    }

    private async Task SetUpAsync(string mediaMtxZip, string ffmpegZip, string obsZip, CancellationToken ct)
    {
        E2ENative.SetErrorMode(E2ENative.QuietErrorMode);
        var root = Path.Combine(Path.GetTempPath(), "ss031-e2e-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        Root = Win32ProcessInspector.LongPath(root);
        Log($"The quit-path tests use {Root}.");
        DataRoot = Path.Combine(Root, "data");
        Paths = AppPaths.ForRoot(DataRoot);
        Paths.EnsureCreated();
        foreach (var folder in new[] { ProfileRoaming, ProfileLocal, ProfileTemp }) Directory.CreateDirectory(folder);
        AppDir = Path.Combine(Root, "app");
        var built = FindAppOutput();
        CopyDirectory(built, AppDir);
        AppExe = Path.Combine(AppDir, "StreamStudio.exe");
        Assert.True(File.Exists(AppExe), $"StreamStudio.exe should be built into {built}.");
        MutexName = SingleInstanceNames.ForRoamingRoot(Paths.RoamingRoot);
        Log($"Copied the built app from {built}.");

        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging();
        _provider = services.BuildServiceProvider();
        using var http = new HttpClient();
        var settings = new SettingsService(Paths, _provider.GetRequiredService<ILogger<SettingsService>>());
        var tools = new ToolsManager(Paths, settings, http, TimeProvider.System, _provider.GetRequiredService<ILogger<ToolsManager>>());
        await tools.ImportZipAsync(mediaMtxZip, null, ct);
        await tools.ImportZipAsync(ffmpegZip, null, ct);
        await tools.ImportZipAsync(obsZip, null, ct);
        Assert.True(tools.IsReady, tools.Status.Error);
        Assert.True(tools.Status.EngineState == ToolsState.Ready, tools.Status.EngineError);
        StubEnginePlugins(Path.GetFullPath(tools.EngineRuntimeDirectory!));
        var check = new ToolsManager(Paths, settings, http, TimeProvider.System, _provider.GetRequiredService<ILogger<ToolsManager>>());
        Assert.True(check.IsReady, check.Status.Error);
        Assert.True(check.Status.EngineState == ToolsState.Ready, "The engine runtime should still be ready with its device plugins stubbed: " + check.Status.EngineError);
        FfmpegPath = Win32ProcessInspector.LongPath(Path.GetFullPath(check.FfmpegPath!));
        var mediaMtx = Path.GetFullPath(check.MediaMtxPath!);
        Log("Installed the pinned tools and stubbed the engine's capture, camera, sound-device and graphics-encoder plugins.");

        using (var secrets = new SecretStore(Paths, _provider.GetRequiredService<ISecretRegistry>(), _provider.GetRequiredService<ILogger<SecretStore>>()))
        {
            secrets.Set(SecretNames.DestinationKey(DestinationSettings.TwitchId), TwitchKey);
        }

        PagePath = Path.Combine(Root, "page.html");
        File.WriteAllText(PagePath, PageHtml);

        Desktop = new HiddenDesktop();
        AppJob = new JobObject();
        InfraJob = new JobObject();
        Playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        Log($"Hidden desktop {Desktop.FullName} is ready.");

        var sinkFolder = Path.Combine(Root, "sink");
        Directory.CreateDirectory(sinkFolder);
        var sinkExe = Path.Combine(sinkFolder, "mediamtx.exe");
        File.Copy(mediaMtx, sinkExe);
        SinkApi = TestPorts.Next();
        SinkRtmp = TestPorts.Next();
        var sinkConfig = Path.Combine(sinkFolder, "sink.yml");
        File.WriteAllText(sinkConfig, SinkConfig(SinkApi, SinkRtmp));
        _sink = StartInfra(sinkExe, $"\"{sinkConfig}\"", sinkFolder, E2ENative.CreateNoWindow);
        await WaitForSinkAsync(ct);
        Log($"The stand-in for Twitch listens on 127.0.0.1:{SinkRtmp}.");

        var slobs = PortableObs.CreateStreamlabsDecoys(FfmpegPath, Root);
        foreach (var exe in new[] { slobs.Obs, slobs.BrowserPage })
        {
            var started = StartInfra(exe, PortableObs.DecoyArguments, Path.GetDirectoryName(exe)!, E2ENative.CreateNoWindow);
            StreamlabsDecoys.Add(started.Identity);
            _bystanders.Add((started.Process, started.Identity, $"Streamlabs' {Path.GetFileName(exe)} (stand-in)"));
        }
    }

    private List<string> Leftovers(IReadOnlySet<int>? allowed)
    {
        var left = new List<string>();
        var counted = new HashSet<int>();
        foreach (var processId in AppJob.ProcessIds)
        {
            if (allowed?.Contains(processId) == true) continue;
            counted.Add(processId);
            left.Add(Describe(processId) + " in the app's job");
        }

        var self = Environment.ProcessId;
        string[] folders = [AppDir, Paths.ToolsDir, ObsFolder];
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                var processId = process.Id;
                if (processId <= 4 || processId == self || counted.Contains(processId) || allowed?.Contains(processId) == true) continue;
                var identity = Win32ProcessInspector.Instance.Identify(processId);
                if (identity is null || !folders.Any(folder => ProcessIdentity.IsUnder(identity.ExecutablePath, folder))) continue;
                left.Add($"{identity.ExecutablePath} (process {processId})");
            }
        }

        return left;
    }

    /// <summary>OBS's main window, like Stream Studio finds it: hidden is fine (OBS that Stream Studio opens starts in the tray), visible preferred.</summary>
    private nint FindObsWindow(int processId)
    {
        nint hidden = 0;
        foreach (var handle in Desktop.Windows())
        {
            if (E2ENative.ProcessIdOf(handle) != processId || E2ENative.HasOwner(handle)) continue;
            if (!E2ENative.Title(handle).StartsWith("OBS ", StringComparison.Ordinal)) continue;
            if (E2ENative.IsWindowVisible(handle)) return handle;
            if (hidden == 0) hidden = handle;
        }

        return hidden;
    }

    private async Task WaitForSinkAsync(CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (_sink is { } sink && sink.Process.HasExited) throw new InvalidOperationException($"The test's MediaMTX exited with code {sink.Process.ExitCode}.");
            try
            {
                using var response = await client.GetAsync($"http://127.0.0.1:{SinkApi}/v3/paths/list", ct);
                if (response.IsSuccessStatusCode) return;
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
            }

            await Task.Delay(200, ct);
        }

        throw new TimeoutException($"The test's MediaMTX didn't answer on port {SinkApi}.");
    }

    private JsonObject ScenesJson()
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

        static JsonObject Scene(string name, params JsonObject[] items) =>
            Source("scene", "scene", name, new JsonObject { ["id_counter"] = items.Length, ["custom_size"] = false, ["items"] = new JsonArray(items) });

        return new JsonObject
        {
            ["name"] = "Quit test",
            ["current_scene"] = MainScene,
            ["current_program_scene"] = MainScene,
            ["current_transition"] = "Fade",
            ["transition_duration"] = 300,
            ["scene_order"] = new JsonArray(new JsonObject { ["name"] = MainScene }, new JsonObject { ["name"] = BrbScene }),
            ["groups"] = new JsonArray(),
            ["sources"] = new JsonArray(
                Source("color_source", "color_source_v3", "Background", new JsonObject { ["color"] = 4287249454L, ["width"] = 640, ["height"] = 360 }),
                Source("text_gdiplus", "text_gdiplus_v3", "Main title", new JsonObject { ["text"] = "Quit test" }),
                Source("text_gdiplus", "text_gdiplus_v3", "BRB text", new JsonObject { ["text"] = BrbScene }),
                Source("browser_source", "browser_source", "Page", new JsonObject { ["is_local_file"] = true, ["local_file"] = PagePath, ["width"] = 320, ["height"] = 90, ["reroute_audio"] = true }),
                Scene(MainScene, Item("Background", 1, 0, 0), Item("Main title", 2, 40, 40), Item("Page", 3, 40, 200)),
                Scene(BrbScene, Item("Background", 1, 0, 0), Item("BRB text", 2, 40, 140))),
        };
    }

    /// <summary>
    /// Replaces the engine runtime's capture, camera, sound-device and NVIDIA-encoder plugins with a harmless DLL
    /// (libobs skips a module without exports), so the engine under test can't open her devices or a GPU encoder
    /// session while she may be live. installed.json is updated so the runtime still counts as installed.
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

    private static void MoveWithRetries(string from, string to)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (attempt < 20 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(250);
            }
        }
    }

    private static string SinkConfig(int apiPort, int rtmpPort) =>
        "{\"logLevel\":\"info\",\"api\":true,\"apiAddress\":\"127.0.0.1:__API__\",\"metrics\":false,\"pprof\":false,\"rtsp\":false,\"hls\":false,\"webrtc\":false,\"srt\":false,\"moq\":false,\"rtmp\":true,\"rtmpAddress\":\"127.0.0.1:__RTMP__\",\"authMethod\":\"internal\",\"authInternalUsers\":[{\"user\":\"any\",\"pass\":\"\",\"ips\":[\"127.0.0.1/32\",\"::1/128\"],\"permissions\":[{\"action\":\"publish\"},{\"action\":\"read\"},{\"action\":\"api\"}]}],\"paths\":{\"all_others\":{}}}"
            .Replace("__API__", apiPort.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__RTMP__", rtmpPort.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static string ReadAll(string folder)
    {
        if (!Directory.Exists(folder)) return string.Empty;
        var text = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) text.AppendLine(ReadShared(file));
        return text.ToString();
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

    [GeneratedRegex(@"\((\d+) allocations left\)")]
    private static partial Regex AllocationsLeft();

    [GeneratedRegex(@"\((\d+) leaks\)")]
    private static partial Regex Leaks();

    [GeneratedRegex(@"Shutdown cleanup completed in (\d+) ms")]
    private static partial Regex CleanupTook();
}
