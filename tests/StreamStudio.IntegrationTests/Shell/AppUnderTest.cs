using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Playwright;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Shell;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// One copy of the real, built Stream Studio under test: started suspended on the hidden desktop, put in the test's
/// job (so nothing it starts can outlive the test), then resumed. Its page is driven over WebView2's DevTools port;
/// its window gets the same messages Windows sends for X, Alt+F4, "Close window" and signing out.
/// </summary>
internal sealed class AppUnderTest : IAsyncDisposable
{
    public const string MainWindowTitle = "Stream Studio";
    private const string PagePrefix = "https://0.0.0.";
    private const string ClickScript = "s => { const el = document.querySelector(s); if (!el) return false; el.click(); return true; }";

    private readonly QuitPathsFixture _fixture;
    private IBrowser? _browser;
    private IPage? _page;

    private AppUnderTest(QuitPathsFixture fixture, Process process, ProcessIdentity identity, int devToolsPort)
    {
        _fixture = fixture;
        Process = process;
        Identity = identity;
        DevToolsPort = devToolsPort;
    }

    public Process Process { get; }

    public ProcessIdentity Identity { get; }

    public int ProcessId => Identity.ProcessId;

    public int DevToolsPort { get; }

    public bool HasExited => Process.HasExited;

    public IPage Page => _page ?? throw new InvalidOperationException("Connect to Stream Studio's page first.");

    public static AppUnderTest Start(QuitPathsFixture fixture, string? arguments = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var port = TestPorts.Next();
        var commandLine = $"\"{fixture.AppExe}\"" + (string.IsNullOrWhiteSpace(arguments) ? string.Empty : " " + arguments);
        var (processId, processHandle, threadHandle) = E2ENative.StartSuspended(fixture.AppExe, commandLine, fixture.AppDir, fixture.Desktop.FullName, fixture.EnvironmentBlock(port, environment), 0);
        Process? process = null;
        try
        {
            process = Process.GetProcessById(processId);
            _ = process.SafeHandle;
            var identity = Win32ProcessInspector.Instance.Identify(processId) ?? throw new InvalidOperationException($"Couldn't read the new Stream Studio (process {processId}).");
            if (!fixture.AppJob.TryAssign(process)) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Couldn't put Stream Studio in the test's job.");
            if (E2ENative.ResumeThread(threadHandle) == uint.MaxValue) throw new InvalidOperationException("Couldn't resume Stream Studio.");
            fixture.Log($"Started Stream Studio (process {processId}){(arguments is null ? string.Empty : " with " + arguments)}, DevTools on port {port}.");
            return new AppUnderTest(fixture, process, identity, port);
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

    /// <summary>Velopack's "before update" hook, the way Update.exe runs it on the old version.</summary>
    public static async Task<int> RunUpdateHookAsync(QuitPathsFixture fixture, TimeSpan timeout, CancellationToken ct)
    {
        await using var hook = Start(fixture, "--veloapp-obsolete 0.3.2");
        await hook.WaitForExitAsync(timeout, ct);
        return hook.Process.ExitCode;
    }

    /// <summary>Stream Studio's main window (visible or not), or 0.</summary>
    public Task<nint> FindWindowAsync(bool visibleOnly) =>
        _fixture.Desktop.RunAsync(() =>
        {
            foreach (var handle in _fixture.Desktop.Windows())
            {
                if (E2ENative.ProcessIdOf(handle) != ProcessId || E2ENative.HasOwner(handle)) continue;
                if (visibleOnly && !E2ENative.IsWindowVisible(handle)) continue;
                if (!string.Equals(E2ENative.Title(handle), MainWindowTitle, StringComparison.Ordinal)) continue;
                if (!E2ENative.ClassName(handle).StartsWith("HwndWrapper[", StringComparison.Ordinal)) continue;
                return handle;
            }

            return (nint)0;
        });

    public async Task<nint> WaitForWindowAsync(TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            ThrowIfExited("its window to open");
            var window = await FindWindowAsync(visibleOnly: true);
            if (window != 0)
            {
                _fixture.Log($"Stream Studio's window is open ({watch.ElapsedMilliseconds} ms).");
                return window;
            }

            if (watch.Elapsed > timeout) throw new TimeoutException($"Stream Studio's window didn't open within {timeout.TotalSeconds:0} s.\n{_fixture.AppLogTail(15)}");
            await Task.Delay(200, ct);
        }
    }

    public async Task WaitForHiddenAsync(TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (await FindWindowAsync(visibleOnly: true) != 0)
        {
            ThrowIfExited("its window to hide");
            if (watch.Elapsed > timeout) throw new TimeoutException($"Stream Studio's window didn't hide within {timeout.TotalSeconds:0} s.\n{_fixture.AppLogTail(15)}");
            await Task.Delay(200, ct);
        }

        Assert.NotEqual(0, await FindWindowAsync(visibleOnly: false));
    }

    public async Task ConnectAsync(TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var endpoint = $"http://127.0.0.1:{DevToolsPort}";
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

                if (watch.Elapsed > timeout) throw new TimeoutException($"Stream Studio's page didn't open its DevTools port within {timeout.TotalSeconds:0} s.\n{_fixture.AppLogTail(15)}");
                await Task.Delay(250, ct);
            }
        }

        _browser = await _fixture.Playwright.Chromium.ConnectOverCDPAsync(endpoint, new BrowserTypeConnectOverCDPOptions { Timeout = 30000 });
        while (_page is null)
        {
            _page = _browser.Contexts.SelectMany(c => c.Pages).FirstOrDefault(p => p.Url.StartsWith(PagePrefix, StringComparison.OrdinalIgnoreCase));
            if (_page is not null) break;
            ThrowIfExited("its page");
            if (watch.Elapsed > timeout) throw new TimeoutException($"Stream Studio's page didn't load within {timeout.TotalSeconds:0} s.");
            await Task.Delay(250, ct);
        }

        await WaitForAsync("() => !!document.querySelector('.app-shell')", timeout - watch.Elapsed + TimeSpan.FromSeconds(5), "the app to finish loading", ct);
        _fixture.Log($"Connected to Stream Studio's page ({watch.ElapsedMilliseconds} ms).");
    }

    public Task<T> EvalAsync<T>(string expression, object? arg = null) => Page.EvaluateAsync<T>(expression, arg);

    public async Task WaitForAsync(string expression, TimeSpan timeout, string what, CancellationToken ct, object? arg = null)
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
                throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0} s waiting for {what}.{(lastError is null ? string.Empty : " Last error: " + lastError)}\n{_fixture.AppLogTail(15)}");
            }

            await Task.Delay(200, ct);
        }
    }

    public async Task ClickAsync(string selector)
    {
        if (!await EvalAsync<bool>(ClickScript, selector)) throw new InvalidOperationException($"Nothing to click at {selector}.");
    }

    public async Task NavigateToSettingsAsync(CancellationToken ct)
    {
        var started = await EvalAsync<bool>("""
            () => {
                if (window.Blazor && typeof window.Blazor.navigateTo === 'function') { window.Blazor.navigateTo('/settings'); return true; }
                const link = document.querySelector('a[href$="settings"]');
                if (!link) return false;
                link.click();
                return true;
            }
            """);
        Assert.True(started, "Couldn't open Settings.");
        await WaitForAsync("() => !!document.querySelector('#close-window')", TimeSpan.FromSeconds(30), "Settings → App", ct);
        await EvalAsync<bool>("() => { const el = document.querySelector('#close-window'); if (!el) return false; el.scrollIntoView({ block: 'center' }); return true; }");
        await Task.Delay(300, ct);
    }

    /// <summary>A 1280x800 picture of the page, for the pull request, with <paramref name="scrollTo"/> (if given) in the middle.</summary>
    public async Task<string> ScreenshotAsync(string name, CancellationToken ct, string? scrollTo = null)
    {
        var session = await Page.Context.NewCDPSessionAsync(Page);
        try
        {
            await session.SendAsync("Emulation.setDeviceMetricsOverride", new Dictionary<string, object> { ["width"] = 1280, ["height"] = 800, ["deviceScaleFactor"] = 1, ["mobile"] = false });
            await Task.Delay(500, ct);
            if (scrollTo is not null)
            {
                Assert.True(await EvalAsync<bool>("s => { const el = document.querySelector(s); if (!el) return false; el.scrollIntoView({ block: 'center' }); return true; }", scrollTo), $"Nothing to show at {scrollTo}.");
                await Task.Delay(300, ct);
            }
            var capture = session.SendAsync("Page.captureScreenshot", new Dictionary<string, object> { ["format"] = "png" });
            if (await Task.WhenAny(capture, Task.Delay(TimeSpan.FromSeconds(30), ct)) != capture) throw new TimeoutException("The screenshot took more than 30 s.");
            var result = await capture;
            var data = result is { } json && json.TryGetProperty("data", out var value) ? value.GetString() : null;
            if (string.IsNullOrEmpty(data)) throw new InvalidOperationException("The screenshot came back empty.");
            var folder = Environment.GetEnvironmentVariable("STREAMSTUDIO_SHOTS_DIR") is { Length: > 0 } shots ? shots : Path.Combine(_fixture.Root, "shots");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name);
            await File.WriteAllBytesAsync(path, Convert.FromBase64String(data), ct);
            _fixture.Log($"Saved the screenshot {path}.");
            return path;
        }
        finally
        {
            await Capped(session.SendAsync("Emulation.clearDeviceMetricsOverride"));
            await Capped(session.DetachAsync());
        }
    }

    /// <summary>The window's X (or its title-bar menu's Close).</summary>
    public Task CloseWithXAsync() => PostAsync(E2ENative.WmSysCommand, E2ENative.ScClose, 0);

    /// <summary>The taskbar's "Close window", which sends WM_CLOSE.</summary>
    public Task CloseFromTaskbarAsync() => PostAsync(E2ENative.WmClose, 0, 0);

    /// <summary>Alt+F4 as the window receives it (posted, so nothing is typed on her real keyboard).</summary>
    public async Task PressAltF4Async()
    {
        await PostAsync(E2ENative.WmSysKeyDown, E2ENative.VkF4, 0x203E0001);
        await PostAsync(E2ENative.WmSysKeyUp, E2ENative.VkF4, unchecked((nint)0xE03E0001L));
    }

    /// <summary>The tray icon's Quit (test copies listen for this; the icon itself can't be clicked on a hidden desktop).</summary>
    public async Task QuitFromTrayAsync(CancellationToken ct)
    {
        var name = SingleInstanceNames.TrayQuitTestEventForMutex(_fixture.MutexName);
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (EventWaitHandle.TryOpenExisting(name, out var signal))
            {
                using (signal) signal.Set();
                _fixture.Log($"Chose Quit from the tray of process {ProcessId}.");
                return;
            }

            ThrowIfExited("the tray menu");
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Stream Studio's tray menu isn't listening.");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>What Windows sends every top-level window when she signs out: WM_QUERYENDSESSION, then WM_ENDSESSION.</summary>
    public Task<int> EndSessionAsync() =>
        _fixture.Desktop.RunAsync(() =>
        {
            var windows = _fixture.Desktop.Windows().Where(h => E2ENative.ProcessIdOf(h) == ProcessId).ToList();
            var allowed = true;
            foreach (var window in windows)
            {
                if (!E2ENative.IsWindow(window)) continue;
                var sent = E2ENative.SendMessageTimeoutW(window, E2ENative.WmQueryEndSession, 0, E2ENative.EndSessionLogoff, E2ENative.SmtoAbortIfHung, 10000, out var answer);
                if (sent != 0 && answer == 0) allowed = false;
            }

            foreach (var window in windows)
            {
                if (!E2ENative.IsWindow(window)) continue;
                E2ENative.SendMessageTimeoutW(window, E2ENative.WmEndSession, allowed ? 1 : 0, E2ENative.EndSessionLogoff, E2ENative.SmtoAbortIfHung, 10000, out _);
            }

            return windows.Count;
        });

    /// <summary>Ends this copy the way Task Manager's "End task" on a hung app does.</summary>
    public void Kill()
    {
        var current = Win32ProcessInspector.Instance.Identify(ProcessId);
        if (current is null || !current.IsSameProcessAs(Identity)) throw new InvalidOperationException($"Process {ProcessId} isn't the Stream Studio this test started.");
        Process.Kill();
        _fixture.Log($"Ended Stream Studio (process {ProcessId}) like Task Manager does.");
    }

    public async Task WaitForExitAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(timeout);
        try
        {
            await Process.WaitForExitAsync(wait.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Stream Studio (process {ProcessId}) didn't exit within {timeout.TotalSeconds:0} s.\n{_fixture.AppLogTail(25)}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is { } browser)
        {
            _browser = null;
            _page = null;
            await Capped(browser.CloseAsync());
        }

        Process.Dispose();
    }

    private async Task PostAsync(uint message, nint wParam, nint lParam)
    {
        var line = await _fixture.Desktop.RunAsync(() =>
        {
            nint window = 0;
            var seen = new List<string>();
            foreach (var handle in _fixture.Desktop.Windows())
            {
                if (E2ENative.ProcessIdOf(handle) != ProcessId || E2ENative.HasOwner(handle)) continue;
                if (!string.Equals(E2ENative.Title(handle), MainWindowTitle, StringComparison.Ordinal)) continue;
                if (!E2ENative.ClassName(handle).StartsWith("HwndWrapper[", StringComparison.Ordinal)) continue;
                seen.Add(handle.ToString("X"));
                if (window == 0) window = handle;
            }

            if (window == 0) throw new InvalidOperationException($"Stream Studio (process {ProcessId}) has no main window.");
            if (!E2ENative.PostMessageW(window, message, wParam, lParam)) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Couldn't send the window message.");
            return $"Posted message 0x{message:X} to window {window:X} (candidates: {string.Join(", ", seen)}).";
        });

        // Logged here, not on the desktop thread, which has no test output.
        _fixture.Log(line);
    }

    private void ThrowIfExited(string what)
    {
        if (Process.HasExited)
        {
            throw new InvalidOperationException($"Stream Studio (process {ProcessId}) exited with code {Process.ExitCode} while the test waited for {what}.\n{_fixture.AppLogTail(25)}");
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
}
