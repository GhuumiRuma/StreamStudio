using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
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
/// The real, built app for opt-in end-to-end tests: on a hidden desktop with its own data folder, profile folders and
/// 127.0.0.1 ports, and pretend cameras (STREAMSTUDIO_TEST_FAKE_DEVICES), so nothing on screen is real. The engine's
/// camera, sound-device and graphics-encoder plugins are stubbed, so no device or NVENC session is ever opened; game
/// capture stays real but only ever gets an empty window to look at. Pictures go to STREAMSTUDIO_SHOTS_DIR, and every
/// screen is checked first for the made-up stream key, widget token, widget links and folders under the user profile.
/// </summary>
public abstract class StudioAppTestBase
{
    protected const string TwitchKey = "live_040_TOURFAKEKEY";
    protected const string FakeToken = "TOURFAKETOKEN0000000000000000";
    private const string MainWindowTitle = "Stream Studio";
    private const string PagePrefix = "https://0.0.0.";

    protected const string EngineSettingsJson =
        "{\"version\":1,\"profile\":{\"Output\":{\"Mode\":\"Simple\"},\"SimpleOutput\":{\"VBitrate\":\"2500\",\"ABitrate\":\"160\",\"StreamEncoder\":\"x264\"}},\"studioMode\":false,\"video\":{\"baseWidth\":1920,\"baseHeight\":1080,\"outputWidth\":1920,\"outputHeight\":1080,\"fpsNumerator\":30,\"fpsDenominator\":1}}";

    private const string NavigateScript = """
        path => {
            if (!window.Blazor || typeof window.Blazor.navigateTo !== 'function') return false;
            window.Blazor.navigateTo(path);
            return true;
        }
        """;

    protected const string ClickButtonScript = """
        ([scope, text, prefix]) => {
            const root = scope ? document.querySelector(scope) : document;
            if (!root) return false;
            for (const el of root.querySelectorAll('fluent-button, button')) {
                const label = (el.textContent || '').replace(/\s+/g, ' ').trim();
                if (prefix ? !label.startsWith(text) : label !== text) continue;
                if (el.disabled || el.hasAttribute('disabled') || el.getAttribute('aria-disabled') === 'true') continue;
                const box = el.getBoundingClientRect();
                if (box.width === 0 || box.height === 0) continue;
                el.click();
                return true;
            }
            return false;
        }
        """;

    protected const string ItemShownScript = """
        name => [...document.querySelectorAll('li.item span.item-name')].some(el => el.textContent.trim() === name)
        """;

    protected const string SelectItemScript = """
        name => {
            for (const li of document.querySelectorAll('li.item')) {
                if (li.querySelector('span.item-name')?.textContent.trim() !== name) continue;
                const main = li.querySelector('button.item-main');
                if (!main) return false;
                if (main.getAttribute('aria-pressed') !== 'true') main.click();
                return true;
            }
            return false;
        }
        """;

    protected const string ItemSelectedScript = """
        name => [...document.querySelectorAll('li.item.is-selected')].some(li => li.querySelector('span.item-name')?.textContent.trim() === name && !!li.querySelector('.item-actions'))
        """;

    protected const string ClickItemActionScript = """
        ([name, text]) => {
            for (const li of document.querySelectorAll('li.item')) {
                if (li.querySelector('span.item-name')?.textContent.trim() !== name) continue;
                for (const el of li.querySelectorAll('.item-actions fluent-button, .item-actions button')) {
                    const label = (el.textContent || '').replace(/\s+/g, ' ').trim();
                    if (!label.startsWith(text) || el.hasAttribute('disabled')) continue;
                    el.click();
                    return true;
                }
            }
            return false;
        }
        """;

    private const string ScrollScript = """
        ([selector, block]) => {
            const el = document.querySelector(selector);
            if (!el) return false;
            el.scrollIntoView({ block });
            return true;
        }
        """;

    /// <summary>Everything the page has in it, seen or not (rendered text, field values, links): for the made-up secrets.</summary>
    private const string AllTextScript = """
        () => {
            const parts = [document.body.innerText];
            for (const el of document.querySelectorAll('input, textarea, select, fluent-text-field, fluent-text-area, fluent-number-field, fluent-select, fluent-combobox, fluent-search')) {
                if (el.type === 'password') continue;
                if (typeof el.value === 'string') parts.push(el.value);
            }
            for (const el of document.querySelectorAll('[src], [href]')) parts.push(el.getAttribute('src') || el.getAttribute('href') || '');
            return parts.join('\n');
        }
        """;

    /// <summary>The text that's on screen right now (anything inside the viewport, even if something covers it).</summary>
    private const string VisibleTextScript = """
        () => {
            const width = window.innerWidth, height = window.innerHeight;
            const onScreen = box => box.width > 0 && box.height > 0 && box.bottom > 0 && box.right > 0 && box.top < height && box.left < width;
            const seen = [];
            const range = document.createRange();
            const walk = root => {
                const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
                while (walker.nextNode()) {
                    const node = walker.currentNode;
                    if (!node.textContent || !node.textContent.trim()) continue;
                    range.selectNodeContents(node);
                    if ([...range.getClientRects()].some(onScreen)) seen.push(node.textContent);
                }
            };
            walk(document.body);
            for (const el of document.querySelectorAll('*')) if (el.shadowRoot) walk(el.shadowRoot);
            for (const el of document.querySelectorAll('input, textarea, select, fluent-text-field, fluent-text-area, fluent-number-field, fluent-select, fluent-combobox, fluent-search')) {
                if (el.type === 'password' || !onScreen(el.getBoundingClientRect())) continue;
                if (el.tagName === 'SELECT') seen.push(el.options[el.selectedIndex]?.text || '');
                else if (typeof el.value === 'string') seen.push(el.value);
            }
            return seen.join('\n');
        }
        """;

    private static readonly string[] StubbedEnginePlugins = ["obs-nvenc", "win-dshow", "win-wasapi"];
    protected static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static readonly (int Width, int Height)[] Sizes = [(1280, 800), (1920, 1080)];

    private readonly Lock _logGate = new();
    private readonly HashSet<int> _ports = [];
    private string _root = string.Empty;
    private string _dataRoot = string.Empty;
    private AppPaths _paths = null!;
    private string _appDir = string.Empty;
    private string _appExe = string.Empty;
    private int _relayApiPort;
    private int _devToolsPort;
    private ServiceProvider? _provider;
    private HiddenDesktop? _desktop;
    private JobObject? _job;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IPage? _page;
    private Process? _process;
    private CancellationTokenSource? _limitStop;
    private Task? _limitTask;
    private volatile bool _limitReached;

    private string ProfileRoaming => Path.Combine(_root, "profile", "Roaming");

    private string ProfileLocal => Path.Combine(_root, "profile", "Local");

    private string ProfileTemp => Path.Combine(_root, "profile", "Temp");

    protected string MediaFolder => Path.Combine(_root, "media");

    protected string FakeObsFolder => Path.Combine(_root, "fake-obs");

    protected string FakeStreamlabsFolder => Path.Combine(_root, "fake-slobs");

    /// <summary>Every page the app's browser has open: the main window's and any other window of the app (such as the Magic Mirror).</summary>
    protected IReadOnlyList<IPage> AllPages => _browser?.Contexts.SelectMany(c => c.Pages).ToList() ?? [];

    protected string ShotsDirectory => ShotsFolder;

    protected IPage Page => _page ?? throw new InvalidOperationException("Connect to Stream Studio's page first.");

    /// <summary>More environment variables for the app, set by a test before it starts (stand-in servers' addresses).</summary>
    protected Dictionary<string, string> AppEnvironment { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The start of the test's folder name under %TEMP%, so a leftover one says which test left it.</summary>
    protected abstract string RootPrefix { get; }

    /// <summary>
    /// When set, Stream Studio and everything it started are ended if it's still running this long after it started, so
    /// the test's copy never runs longer than that (the test then fails). Null, the default, sets no limit.
    /// </summary>
    protected virtual TimeSpan? AppTimeLimit => null;

    protected AppPaths Paths => _paths;

    /// <summary>The processor time Stream Studio and everything it started (its page, the engine, the relay) have used so far.</summary>
    protected TimeSpan AppCpuTime => _job?.TotalCpuTime ?? TimeSpan.Zero;

    protected int NextPort() => Ports.Next(_ports);

    /// <summary>The hidden desktop the app runs on, for a test that looks at its windows.</summary>
    private protected HiddenDesktop Desktop => _desktop ?? throw new InvalidOperationException("Start Stream Studio first.");

    /// <summary>The running app's process id.</summary>
    protected int AppProcessId => _process?.Id ?? throw new InvalidOperationException("Start Stream Studio first.");

    /// <summary>
    /// Runs one opt-in test against the real, built app: installs the pinned tools into the test's own folder, lets
    /// <paramref name="prepare"/> write its settings and files, starts the app on the hidden desktop, connects to its page
    /// and runs <paramref name="body"/>. It always closes everything, deletes the folder (unless STREAMSTUDIO_KEEP_E2E=1)
    /// and checks the shared game-capture hook folder, its permissions and the registry didn't change.
    /// </summary>
    protected Task RunAppAsync(string skipReason, Action prepare, Func<CancellationToken, Task> body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        return RunAppAsync(skipReason, _ => { prepare(); return Task.CompletedTask; }, body, ct);
    }

    /// <summary>Like the other overload, for a test that has to start something (a pretend OBS) before the app starts.</summary>
    protected Task RunAppAsync(string skipReason, Func<CancellationToken, Task> prepareAsync, Func<CancellationToken, Task> body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        return RunCopyAsync(skipReason, prepareAsync, async token =>
        {
            Start();
            await ConnectAsync(TimeSpan.FromSeconds(120), token);
            await body(token);
        }, ct);
    }

    /// <summary>
    /// For a copy that is meant to end by itself (a start that fails): starts it with the same folder, environment, job and
    /// hidden desktop, waits for it to end and hands <paramref name="afterExit"/> its exit code. The test can then start a
    /// normal copy in the same folder with <see cref="StartAgainAsync"/>. Teardown, the folder's deletion and the shared-state
    /// checks are the same as for <see cref="RunAppAsync(string, Action, Func{CancellationToken, Task}, CancellationToken)"/>.
    /// </summary>
    protected Task RunAppUntilItEndsAsync(string skipReason, Action prepare, Func<int, CancellationToken, Task> afterExit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        ArgumentNullException.ThrowIfNull(afterExit);
        return RunCopyAsync(skipReason, _ => { prepare(); return Task.CompletedTask; }, async token =>
        {
            Start();
            var process = _process!;
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                await process.WaitForExitAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException($"Stream Studio didn't end within 60 s.\n{AppLogTail(15)}");
            }

            Log($"Stream Studio ended by itself with code {process.ExitCode}.");
            await afterExit(process.ExitCode, token);
        }, ct);
    }

    /// <summary>After <see cref="RunAppUntilItEndsAsync"/>: starts a normal copy in the same folder and connects to its page.</summary>
    protected async Task StartAgainAsync(CancellationToken ct)
    {
        await EndLimitAsync();
        _process?.Dispose();
        _process = null;
        Start();
        await ConnectAsync(TimeSpan.FromSeconds(120), ct);
    }

    private async Task RunCopyAsync(string skipReason, Func<CancellationToken, Task> prepareAsync, Func<CancellationToken, Task> run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prepareAsync);
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", skipReason);
        var mediaMtxZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX_ZIP", "mediamtx_v1.21.1_windows_amd64.zip");
        var ffmpegZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_FFMPEG_ZIP", "ffmpeg-9.0.2-essentials_build.zip");
        var obsZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        GameCaptureE2ETests.SkipIfLive();
        var hooksBefore = GameCaptureE2ETests.HookFolder();
        var aclBefore = GameCaptureE2ETests.HookFolderAcl();
        var registryBefore = GameCaptureE2ETests.RegistrySnapshot();
        Version? ownHookVersion = null;
        try
        {
            await SetUpAsync(mediaMtxZip, ffmpegZip, obsZip, ct);
            ownHookVersion = Directory.EnumerateFiles(_root, "graphics-hook64.dll", SearchOption.AllDirectories).Select(GameCaptureE2ETests.FileVersion).FirstOrDefault(v => v is not null);
            WriteMedia();
            await prepareAsync(ct);
            await run(ct);

        }
        finally
        {
            await TearDownAsync();
            if (_root.Length > 0 && Environment.GetEnvironmentVariable("STREAMSTUDIO_KEEP_E2E") != "1") DeleteFolder(_root);
            GameCaptureE2ETests.CheckSharedStateUnchanged(hooksBefore, aclBefore, registryBefore, ownHookVersion);
        }

        Assert.False(_limitReached, $"Stream Studio was still running {AppTimeLimit?.TotalSeconds:0} s after it started, so it was ended.");
    }

    protected async Task NavigateAsync(string path)
    {
        Assert.True(await Page.EvaluateAsync<bool>(NavigateScript, path), $"Couldn't go to {path}.");
        Log($"Went to {path}.");
    }

    /// <summary>Closes the open window with its ×, which cancels anything half-made in it.</summary>
    protected async Task CloseDialogAsync(CancellationToken ct)
    {
        await WaitForAsync("() => { const b = document.querySelector('button.studio-dialog-close'); return !!b && !b.disabled; }", TimeSpan.FromSeconds(15), "the window's close button", ct);
        Assert.True(await Page.EvaluateAsync<bool>("() => { const b = document.querySelector('button.studio-dialog-close'); if (!b) return false; b.click(); return true; }"), "Couldn't close the window.");
        await WaitForAsync("() => !document.querySelector('button.studio-dialog-close')", TimeSpan.FromSeconds(15), "the window to close", ct);
        await Task.Delay(1000, ct);
    }

    /// <summary>
    /// Makes the page this size and act as if it has focus (the window is on a hidden desktop), until the caller sends
    /// Emulation.clearDeviceMetricsOverride on the session it gets back and detaches it. Don't take pictures meanwhile:
    /// <see cref="ShootAsync"/> sets its own sizes.
    /// </summary>
    protected async Task<ICDPSession> EmulateAsync(int width, int height, CancellationToken ct)
    {
        var session = await Page.Context.NewCDPSessionAsync(Page);
        await session.SendAsync("Emulation.setDeviceMetricsOverride", new Dictionary<string, object> { ["width"] = width, ["height"] = height, ["deviceScaleFactor"] = 1, ["mobile"] = false });
        await session.SendAsync("Emulation.setFocusEmulationEnabled", new Dictionary<string, object> { ["enabled"] = true });
        await Task.Delay(800, ct);
        Log($"The page is {width}x{height} now.");
        return session;
    }

    /// <summary>Undoes <see cref="EmulateAsync"/>, never throwing, so it can go in a finally.</summary>
    protected static async Task StopEmulatingAsync(ICDPSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        await Capped(session.SendAsync("Emulation.setFocusEmulationEnabled", new Dictionary<string, object> { ["enabled"] = false }));
        await Capped(session.SendAsync("Emulation.clearDeviceMetricsOverride"));
        await Capped(session.DetachAsync());
    }

    /// <summary>
    /// Takes the picture at each size (1280x800 and 1920x1080, or <paramref name="sizes"/>), after checking the screen has nothing
    /// private on it. <paramref name="stage"/> runs at each size after scrolling, for something that has to be set up again once
    /// the page changes size (a menu opened at a point), or for measuring the page at that size.
    /// </summary>
    protected async Task ShootAsync(string name, CancellationToken ct, string? scrollTo = null, string? settle = null, string scrollBlock = "center", Func<Task>? stage = null, (int Width, int Height)[]? sizes = null)
    {
        var session = await Page.Context.NewCDPSessionAsync(Page);
        try
        {
            foreach (var (width, height) in sizes ?? Sizes)
            {
                await session.SendAsync("Emulation.setDeviceMetricsOverride", new Dictionary<string, object> { ["width"] = width, ["height"] = height, ["deviceScaleFactor"] = 1, ["mobile"] = false });
                await Task.Delay(800, ct);
                if (scrollTo is not null)
                {
                    Assert.True(await Page.EvaluateAsync<bool>(ScrollScript, new object[] { scrollTo, scrollBlock }), $"Nothing to show at {scrollTo}.");
                    await Task.Delay(400, ct);
                }

                if (stage is not null) await stage();
                if (settle is not null) await WaitQuietlyAsync(settle, TimeSpan.FromSeconds(10), "the picture to settle", ct);
                var label = $"{name} at {width}x{height}";
                await CheckScreenAsync(label);
                var capture = session.SendAsync("Page.captureScreenshot", new Dictionary<string, object> { ["format"] = "png" });
                if (await Task.WhenAny(capture, Task.Delay(TimeSpan.FromSeconds(30), ct)) != capture) throw new TimeoutException($"The picture of {label} took more than 30 s.");
                var result = await capture;
                var data = result is { } json && json.TryGetProperty("data", out var value) ? value.GetString() : null;
                if (string.IsNullOrEmpty(data)) throw new InvalidOperationException($"The picture of {label} came back empty.");
                var folder = ShotsFolder;
                Directory.CreateDirectory(folder);
                var file = $"{name}-{width}x{height}.png";
                await File.WriteAllBytesAsync(Path.Combine(folder, file), Convert.FromBase64String(data), ct);
                Log($"Saved {file}.");
            }
        }
        finally
        {
            await Capped(session.SendAsync("Emulation.clearDeviceMetricsOverride"));
            await Capped(session.DetachAsync());
        }
    }

    /// <summary>Saves a picture the test read itself (top-down RGBA, 4 bytes a pixel) as a PNG with the others.</summary>
    protected void SavePicture(string name, int width, int height, byte[] rgba)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        var folder = ShotsFolder;
        Directory.CreateDirectory(folder);
        var file = $"{name}-{width}x{height}.png";
        File.WriteAllBytes(Path.Combine(folder, file), Png(width, height, rgba));
        Log($"Saved {file}.");
    }

    private string ShotsFolder => Environment.GetEnvironmentVariable("STREAMSTUDIO_SHOTS_DIR") is { Length: > 0 } shots ? shots : Path.Combine(_root, "shots");

    /// <summary>
    /// The made-up stream key, widget token and widget links may never be anywhere in the page, and no folder under the
    /// user profile (her Windows user name) may be on screen. Failures name what was found, never the text itself.
    /// </summary>
    private async Task CheckScreenAsync(string label)
    {
        var everything = await Page.EvaluateAsync<string>(AllTextScript);
        foreach (var (secret, what) in new[] { (FakeToken, "the made-up widget token"), (TwitchKey, "the made-up stream key"), ("streamlabs.com/", "a Streamlabs widget link") })
        {
            Assert.False(everything.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{label}: the page has {what} in it.");
        }

        var onScreen = await Page.EvaluateAsync<string>(VisibleTextScript);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var folder in new[] { profile, _root }.Where(f => f.Length > 3).SelectMany(f => new[] { f, f.Replace('\\', '/') }))
        {
            Assert.False(onScreen.Contains(folder, StringComparison.OrdinalIgnoreCase), $"{label}: the screen shows a folder under the user profile.");
        }
    }

    private async Task SetUpAsync(string mediaMtxZip, string ffmpegZip, string obsZip, CancellationToken ct)
    {
        E2ENative.SetErrorMode(E2ENative.QuietErrorMode);
        var root = Path.Combine(Path.GetTempPath(), RootPrefix + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        _root = Win32ProcessInspector.LongPath(root);
        Log($"{GetType().Name} uses {_root}.");
        _dataRoot = Path.Combine(_root, "data");
        _paths = AppPaths.ForRoot(_dataRoot);
        _paths.EnsureCreated();
        foreach (var folder in new[] { ProfileRoaming, ProfileLocal, ProfileTemp, MediaFolder }) Directory.CreateDirectory(folder);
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
        Assert.True(check.Status.EngineState == ToolsState.Ready, "The engine should still be ready with its camera, sound-device and graphics-encoder plugins stubbed: " + check.Status.EngineError);
        Log("Installed the pinned tools and stubbed the engine's camera, sound-device and graphics-encoder plugins (game capture stays real).");

        using (var secrets = new SecretStore(_paths, _provider.GetRequiredService<ISecretRegistry>(), _provider.GetRequiredService<ILogger<SecretStore>>()))
        {
            secrets.Set(SecretNames.DestinationKey(DestinationSettings.TwitchId), TwitchKey);
        }

        _desktop = new HiddenDesktop();
        _job = new JobObject();
        _playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        Log($"Hidden desktop {_desktop.FullName} is ready.");
    }

    protected void WriteSettings(Action<AppSettings>? more = null)
    {
        var ingest = Ports.Next(_ports);
        var overlay = Ports.Next(_ports);
        var obs = Ports.Next(_ports);
        var twitch = Ports.Next(_ports);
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
            var destinationTwitch = s.Destinations.FirstOrDefault(d => d.Id == DestinationSettings.TwitchId);
            if (destinationTwitch is null)
            {
                destinationTwitch = new DestinationSettings { Id = DestinationSettings.TwitchId, Kind = DestinationKind.Twitch, DisplayName = "Twitch" };
                s.Destinations.Insert(0, destinationTwitch);
            }

            destinationTwitch.Enabled = true;
            destinationTwitch.ServerUrl = $"rtmp://127.0.0.1:{twitch}/app";
            destinationTwitch.Mode = DestinationMode.Copy;
            more?.Invoke(s);
        });
    }

    private void WriteMedia()
    {
        File.WriteAllBytes(Path.Combine(MediaFolder, "green-screen-sample.png"), GreenScreenSample());
        File.WriteAllBytes(Path.Combine(MediaFolder, "logo.png"), Logo());
        File.WriteAllBytes(Path.Combine(MediaFolder, "music.wav"), MusicWav());
    }

    private void Start()
    {
        _devToolsPort = Ports.Next(_ports);
        var (processId, processHandle, threadHandle) = E2ENative.StartSuspended(_appExe, $"\"{_appExe}\"", _appDir, _desktop!.FullName, EnvironmentBlock(), 0);
        try
        {
            _process = Process.GetProcessById(processId);
            _ = _process.SafeHandle;
            _ = Win32ProcessInspector.Instance.Identify(processId) ?? throw new InvalidOperationException($"Couldn't read the new Stream Studio (process {processId}).");
            if (!_job!.TryAssign(_process)) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Couldn't put Stream Studio in the test's job.");
            if (AppTimeLimit is { } limit)
            {
                _limitStop = new CancellationTokenSource();
                _limitTask = EndAfterAsync(_job!, limit, _limitStop.Token);
            }

            if (E2ENative.ResumeThread(threadHandle) == uint.MaxValue) throw new InvalidOperationException("Couldn't resume Stream Studio.");
            Log($"Started Stream Studio (process {processId}), DevTools on port {_devToolsPort}, relay API on port {_relayApiPort}.");
        }
        catch
        {
            E2ENative.TerminateProcess(processHandle, 1);
            _process?.Dispose();
            _process = null;
            throw;
        }
        finally
        {
            E2ENative.CloseHandle(threadHandle);
            E2ENative.CloseHandle(processHandle);
        }
    }

    /// <summary>Ends Stream Studio and everything it started once it has run for <paramref name="limit"/>, unless the test is over first.</summary>
    private async Task EndAfterAsync(JobObject job, TimeSpan limit, CancellationToken stop)
    {
        try
        {
            await Task.Delay(limit, stop);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (job.ActiveProcessCount == 0) return;
        _limitReached = true;
        Log($"Stream Studio has run for {limit.TotalSeconds:0} s, this test's limit, so it was ended.");
        job.TerminateAll();
    }

    /// <summary>The app's environment: its own data, profile folders and ports, the made-up OBS and Streamlabs folders, and pretend cameras.</summary>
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
        environment["STREAMSTUDIO_DEVTOOLS_PORT"] = _devToolsPort.ToString(CultureInfo.InvariantCulture);
        environment["STREAMSTUDIO_TEST_FAKE_DEVICES"] = "1";
        environment[RelayEngine.TestApiPortVariable] = _relayApiPort.ToString(CultureInfo.InvariantCulture);
        environment[ObsImportLocator.ConfigDirVariable] = FakeObsFolder;
        environment["STREAMSTUDIO_SLOBS_CONFIG_DIR"] = FakeStreamlabsFolder;
        foreach (var (key, value) in AppEnvironment) environment[key] = value;
        var block = new StringBuilder();
        foreach (var (key, value) in environment) block.Append(key).Append('=').Append(value).Append('\0');
        block.Append('\0');
        return block.ToString();
    }

    private async Task ConnectAsync(TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var endpoint = $"http://127.0.0.1:{_devToolsPort}";
        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) })
        {
            while (true)
            {
                ThrowIfExited("its page");
                try
                {
                    using var response = await http.GetAsync(endpoint + "/json/version", ct);
                    if (response.IsSuccessStatusCode) break;
                }
                catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
                {
                }

                if (watch.Elapsed > timeout) throw new TimeoutException($"Stream Studio's page didn't open its DevTools port within {timeout.TotalSeconds:0} s.\n{AppLogTail(15)}");
                await Task.Delay(250, ct);
            }
        }

        _browser = await _playwright!.Chromium.ConnectOverCDPAsync(endpoint, new BrowserTypeConnectOverCDPOptions { Timeout = 30000 });
        while (_page is null)
        {
            _page = _browser.Contexts.SelectMany(c => c.Pages).FirstOrDefault(p => p.Url.StartsWith(PagePrefix, StringComparison.OrdinalIgnoreCase));
            if (_page is not null) break;
            ThrowIfExited("its page");
            if (watch.Elapsed > timeout) throw new TimeoutException($"Stream Studio's page didn't load within {timeout.TotalSeconds:0} s.");
            await Task.Delay(250, ct);
        }

        await WaitForAsync("() => !!document.querySelector('.app-shell')", timeout - watch.Elapsed + TimeSpan.FromSeconds(5), "the app to finish loading", ct);
        Log($"Connected to Stream Studio's page ({watch.ElapsedMilliseconds} ms).");
    }

    protected async Task WaitForAsync(string expression, TimeSpan timeout, string what, CancellationToken ct, object? arg = null)
    {
        var watch = Stopwatch.StartNew();
        string? lastError = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            ThrowIfExited(what);
            try
            {
                if (await Page.EvaluateAsync<bool>(expression, arg)) return;
            }
            catch (PlaywrightException ex)
            {
                lastError = ex.Message;
            }

            if (watch.Elapsed > timeout)
            {
                throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0} s waiting for {what}.{(lastError is null ? string.Empty : " Last error: " + lastError)}\n{AppLogTail(15)}");
            }

            await Task.Delay(200, ct);
        }
    }

    /// <summary>Like <see cref="WaitForAsync"/>, but only notes it in the log when it doesn't happen.</summary>
    protected async Task WaitQuietlyAsync(string expression, TimeSpan timeout, string what, CancellationToken ct)
    {
        try
        {
            await WaitForAsync(expression, timeout, what, ct);
        }
        catch (TimeoutException)
        {
            Log($"Went on without {what}.");
        }
    }

    private void ThrowIfExited(string what)
    {
        if (_process is { HasExited: true } process)
        {
            throw new InvalidOperationException($"Stream Studio (process {process.Id}) exited with code {process.ExitCode} while the test waited for {what}.\n{AppLogTail(25)}");
        }
    }

    /// <summary>
    /// Closes Stream Studio with its main window's X (the test's settings make that quit, like hers) and waits until it
    /// has quit. The page is gone afterwards.
    /// </summary>
    protected async Task CloseAppAsync(TimeSpan timeout, CancellationToken ct)
    {
        var process = _process ?? throw new InvalidOperationException("Start Stream Studio first.");
        Assert.True(await PostCloseAsync(Desktop, process.Id), "Couldn't find Stream Studio's window to close it.");
        Log("Closed Stream Studio's main window.");
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(wait.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Stream Studio didn't quit within {timeout.TotalSeconds:0} s of closing its window.\n{AppLogTail(15)}");
        }

        Log($"Stream Studio quit with code {process.ExitCode}.");
    }

    /// <summary>Posts WM_CLOSE to Stream Studio's main window, the same as pressing its X.</summary>
    private static Task<bool> PostCloseAsync(HiddenDesktop desktop, int processId) => desktop.RunAsync(() =>
    {
        foreach (var handle in desktop.Windows())
        {
            if (E2ENative.ProcessIdOf(handle) != processId || E2ENative.HasOwner(handle)) continue;
            if (!string.Equals(E2ENative.Title(handle), MainWindowTitle, StringComparison.Ordinal)) continue;
            if (!E2ENative.ClassName(handle).StartsWith("HwndWrapper[", StringComparison.Ordinal)) continue;
            return E2ENative.PostMessageW(handle, E2ENative.WmClose, 0, 0);
        }

        return false;
    });

    private async Task EndLimitAsync()
    {
        if (_limitStop is { } limitStop)
        {
            await limitStop.CancelAsync();
            if (_limitTask is { } limitTask) await limitTask;
            limitStop.Dispose();
            _limitStop = null;
            _limitTask = null;
        }
    }

    private async Task TearDownAsync()
    {
        if (_browser is { } browser)
        {
            _browser = null;
            _page = null;
            await Capped(browser.CloseAsync());
        }

        if (_process is { } process && _desktop is { } desktop)
        {
            try
            {
                if (!process.HasExited)
                {
                    var posted = await PostCloseAsync(desktop, process.Id);
                    Log(posted ? "Asked Stream Studio to close." : "Couldn't find Stream Studio's window to close it.");
                    using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    try
                    {
                        await process.WaitForExitAsync(wait.Token);
                        Log($"Stream Studio closed with code {process.ExitCode}.");
                    }
                    catch (OperationCanceledException)
                    {
                        Log("Stream Studio didn't close within 30 s.");
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                Log($"Couldn't close Stream Studio: {ex.Message}");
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

        await EndLimitAsync();
        _process?.Dispose();

        _job?.Dispose();
        _playwright?.Dispose();
        _desktop?.Dispose();
        if (_provider is not null) await _provider.DisposeAsync();
    }

    protected void Log(string message)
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

    /// <summary>The last lines of the app's own newest log and of the engine's newest log, for failure messages.</summary>
    protected string AppLogTail(int lines)
    {
        try
        {
            var logs = new DirectoryInfo(_paths.LogsDir);
            if (!logs.Exists) return "(Stream Studio hasn't written a log yet.)";
            var parts = new List<string>();
            foreach (var prefix in new[] { "streamstudio-", "engine-" })
            {
                var newest = logs.GetFiles(prefix + "*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (newest is null) continue;
                var all = QuitPathsFixture.ReadShared(newest.FullName).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                parts.Add($"Last lines of {newest.Name}:\n" + string.Join('\n', all.TakeLast(lines)));
            }

            return parts.Count == 0 ? "(Stream Studio hasn't written a log yet.)" : string.Join("\n", parts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"(Couldn't read the app's log: {ex.Message})";
        }
    }

    private static async Task Capped(Task task)
    {
        try
        {
            if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))) == task) await task;
            else _ = task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        }
        catch (Exception ex) when (ex is PlaywrightException or InvalidOperationException or ObjectDisposedException or TimeoutException)
        {
        }
    }

    /// <summary>A made-up person in front of a green screen, drawn with 2x2 supersampling so the edges are smooth.</summary>
    private static byte[] GreenScreenSample()
    {
        const int width = 640, height = 720;
        (byte R, byte G, byte B) green = (0, 177, 64), hoodie = (124, 77, 255), skin = (233, 184, 150), hair = (54, 38, 32), eyes = (40, 30, 30), smile = (150, 60, 60);
        static bool InEllipse(double x, double y, double cx, double cy, double rx, double ry) => (x - cx) * (x - cx) / (rx * rx) + (y - cy) * (y - cy) / (ry * ry) <= 1;
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                int r = 0, g = 0, b = 0;
                for (var sample = 0; sample < 4; sample++)
                {
                    var px = x + (sample % 2 + 0.5) / 2;
                    var py = y + (sample / 2 + 0.5) / 2;
                    var colour = green;
                    if (px >= 285 && px <= 355 && py >= 360 && py <= 450) colour = skin;
                    if (InEllipse(px, py, 320, 760, 250, 330)) colour = hoodie;
                    if (py <= 236 && InEllipse(px, py, 320, 236, 132, 128)) colour = hair;
                    if (InEllipse(px, py, 320, 262, 112, 124)) colour = skin;
                    if (InEllipse(px, py, 280, 250, 10, 12) || InEllipse(px, py, 360, 250, 10, 12)) colour = eyes;
                    var distance = Math.Sqrt((px - 320) * (px - 320) + (py - 280) * (py - 280));
                    if (py > 300 && distance >= 40 && distance <= 46) colour = smile;
                    r += colour.R;
                    g += colour.G;
                    b += colour.B;
                }

                var offset = (y * width + x) * 4;
                rgba[offset] = (byte)(r / 4);
                rgba[offset + 1] = (byte)(g / 4);
                rgba[offset + 2] = (byte)(b / 4);
                rgba[offset + 3] = 255;
            }
        }

        return Png(width, height, rgba);
    }

    /// <summary>A made-up logo: a white "play" triangle on purple.</summary>
    private static byte[] Logo()
    {
        const int size = 128;
        static double Side(double x, double y, double ax, double ay, double bx, double by) => (bx - ax) * (y - ay) - (by - ay) * (x - ax);
        var rgba = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var white = 0;
                for (var sample = 0; sample < 4; sample++)
                {
                    var px = x + (sample % 2 + 0.5) / 2;
                    var py = y + (sample / 2 + 0.5) / 2;
                    var d1 = Side(px, py, 48, 36, 48, 92);
                    var d2 = Side(px, py, 48, 92, 96, 64);
                    var d3 = Side(px, py, 96, 64, 48, 36);
                    if ((d1 >= 0 && d2 >= 0 && d3 >= 0) || (d1 <= 0 && d2 <= 0 && d3 <= 0)) white++;
                }

                var offset = (y * size + x) * 4;
                rgba[offset] = (byte)((124 * (4 - white) + 255 * white) / 4);
                rgba[offset + 1] = (byte)((77 * (4 - white) + 255 * white) / 4);
                rgba[offset + 2] = 255;
                rgba[offset + 3] = 255;
            }
        }

        return Png(size, size, rgba);
    }

    /// <summary>Three seconds of a soft C major chord (48 kHz, mono, 16-bit), so the mixer has something to show.</summary>
    private static byte[] MusicWav()
    {
        const int rate = 48000, seconds = 3;
        const int samples = rate * seconds;
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + samples * 2);
            writer.Write("WAVE"u8);
            writer.Write("fmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(rate);
            writer.Write(rate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(samples * 2);
            for (var i = 0; i < samples; i++)
            {
                var t = (double)i / rate;
                var fade = Math.Min(1.0, Math.Min(t / 0.05, (seconds - t) / 0.05));
                var level = 0.12 * (Math.Sin(2 * Math.PI * 261.63 * t) + Math.Sin(2 * Math.PI * 329.63 * t) + Math.Sin(2 * Math.PI * 392.0 * t)) * fade;
                writer.Write((short)Math.Round(level * short.MaxValue));
            }
        }

        return stream.ToArray();
    }

    private static byte[] Png(int width, int height, byte[] rgba)
    {
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        using (var header = new MemoryStream())
        {
            WriteUInt32(header, (uint)width);
            WriteUInt32(header, (uint)height);
            header.WriteByte(8);
            header.WriteByte(6);
            header.WriteByte(0);
            header.WriteByte(0);
            header.WriteByte(0);
            WriteChunk(png, "IHDR", header.ToArray());
        }

        using (var raw = new MemoryStream())
        {
            for (var y = 0; y < height; y++)
            {
                raw.WriteByte(0);
                raw.Write(rgba, y * width * 4, width * 4);
            }

            using var compressed = new MemoryStream();
            using (var z = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                raw.Position = 0;
                raw.CopyTo(z);
            }

            WriteChunk(png, "IDAT", compressed.ToArray());
        }

        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        WriteUInt32(stream, (uint)data.Length);
        var name = Encoding.ASCII.GetBytes(type);
        stream.Write(name);
        stream.Write(data);
        var crc = 0xffffffffu;
        foreach (var value in name.Concat(data))
        {
            crc ^= value;
            for (var k = 0; k < 8; k++) crc = (crc & 1) == 1 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
        }

        WriteUInt32(stream, ~crc);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    /// <summary>
    /// Replaces the engine's camera, sound-device and NVIDIA-encoder plugins with a harmless DLL (libobs skips a module
    /// without exports), so the app under test can't open her devices or an NVENC session. installed.json is updated so
    /// the engine still counts as installed. Game capture (win-capture) stays real.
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
