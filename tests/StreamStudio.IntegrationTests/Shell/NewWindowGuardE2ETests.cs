using System.Diagnostics;
using Microsoft.Playwright;
using Microsoft.Win32;
using StreamStudio.Core.Shell;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// The page can't open a new window to an address the link policy refuses (opt-in). BlazorWebView hands every new-window
/// request to Windows without asking anyone, so a form that targets a new window, a link in a frame, a frame's own
/// window.open and another window's open() used on the page would all skip the policy. The page is served with a sandbox
/// that stops the browser from making any window, and the window takes BlazorWebView's own handler off for the few
/// requests the sandbox lets through (a link in a frame opened with Ctrl or the middle button). This tries each way with a
/// made-up link type (ssprobe-xxxx:, registered for the current user only, whose handler just writes the address to a
/// file), after checking the file does get written when Windows is asked to open one.
/// </summary>
public sealed class NewWindowGuardE2ETests : StudioAppTestBase
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(8);

    private const string InstallScript = """
        async ([html, scheme]) => {
            const state = window.__ssNewWin = { events: [] };
            const watch = (target, label) => {
                for (const type of ['click', 'auxclick', 'submit']) {
                    target.addEventListener(type, e => state.events.push(label + ' ' + e.type + ' ' + (e.target.id || e.target.nodeName) + ' trusted=' + e.isTrusted), true);
                }
            };
            const host = document.createElement('div');
            host.id = 'ss-newwin-host';
            host.style.cssText = 'position:fixed;left:8px;top:8px;z-index:2147483647;background:#fff;color:#000;padding:8px;display:flex;flex-direction:column;gap:6px';
            host.innerHTML = html;
            document.body.append(host);
            watch(host, 'top');
            for (const id of ['plain', 'plain2']) document.getElementById(id).addEventListener('submit', e => e.preventDefault());
            document.getElementById('form-js-go').addEventListener('click', () => document.getElementById('form-js').submit());
            document.getElementById('open-frame-go').addEventListener('click', () => document.getElementById('frame-blank').contentWindow.open(scheme + ':open-frame-click'));
            document.getElementById('open-realm-go').addEventListener('click', () => document.getElementById('frame-blank').contentWindow.open.call(window, scheme + ':open-realm-click'));

            const srcdoc = document.getElementById('frame-srcdoc');
            if (srcdoc.contentDocument.readyState !== 'complete' || !srcdoc.contentDocument.getElementById('link')) {
                await new Promise(resolve => srcdoc.addEventListener('load', resolve, { once: true }));
            }

            watch(srcdoc.contentDocument, 'srcdoc');
            const blank = document.getElementById('frame-blank').contentDocument;
            const link = blank.createElement('a');
            link.id = 'link';
            link.target = '_blank';
            link.href = scheme + ':frame-blank-link';
            link.textContent = 'link in a blank frame';
            blank.body.append(link);
            watch(blank, 'blank');
            return true;
        }
        """;

    protected override string RootPrefix => "ss-newwin-";

    [Fact(Timeout = 600000)]
    public Task The_page_cannot_open_a_window_to_an_address_the_link_policy_refuses() => RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test that the page can't open new windows.", () => WriteSettings(), async ct =>
    {
        using var probe = new ProtocolProbe(Path.Combine(Paths.LocalRoot, "newwin-probe"));
        await CheckProbeWorksAsync(probe, ct);

        var problems = new List<string>();
        await CheckPageIsSandboxedAsync(problems, ct);

        var console = new List<string>();
        void OnConsole(object? sender, IConsoleMessage message)
        {
            lock (console) console.Add($"{message.Type}: {message.Text}");
        }

        Page.Console += OnConsole;
        var emulation = await EmulateAsync(1280, 800, ct);
        var vectors = new List<Vector>();
        try
        {
            await Page.EvaluateAsync<bool>(InstallScript, new object[] { Markup(probe.Scheme), probe.Scheme });
            await CheckLegitimateFlowsAsync(problems, ct);
            await CheckFrameDocumentIsSandboxedAsync(problems);
            await TryEveryWayAsync(probe.Scheme, vectors);
            Log($"Tried {vectors.Count} ways to open a window; waiting {SettleTime.TotalSeconds:0} s for any of them to reach Windows.");
            await Task.Delay(SettleTime, ct);

            var events = await Page.EvaluateAsync<string[]>("() => window.__ssNewWin.events");
            Log("The page saw: " + string.Join(" | ", events));
            foreach (var vector in vectors.Where(v => v.Proof is not null && !events.Contains(v.Proof)))
            {
                problems.Add($"{vector.Name} never happened in the page (expected \"{vector.Proof}\"), so it proves nothing.");
            }
        }
        finally
        {
            Page.Console -= OnConsole;
            await StopEmulatingAsync(emulation);
            Log($"Windows was asked to open: {(probe.Launched() is { Length: > 0 } asked ? string.Join(" | ", asked) : "nothing")}");
        }

        var launched = probe.Launched();
        var reached = vectors.Where(v => launched.Any(line => line.Contains(probe.Scheme + ":" + v.Payload, StringComparison.Ordinal))).Select(v => v.Name).ToList();
        if (reached.Count > 0) problems.Add("Reached Windows (the link policy never saw these): " + string.Join(", ", reached));
        lock (console) Log("Page console: " + (console.Count == 0 ? "(nothing)" : string.Join(" | ", console)));
        CheckWhatTheWindowSaw(probe.Scheme, problems);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }, TestContext.Current.CancellationToken);

    private static string Markup(string scheme) => $$"""
        <form id="form-click" target="_blank" action="{{scheme}}:form-click"><button id="form-click-go" type="submit">form click</button></form>
        <form id="form-post" method="post" target="_blank" action="{{scheme}}:form-post-click"><button id="form-post-go" type="submit">form post click</button></form>
        <form id="form-js" target="_blank" action="{{scheme}}:form-js-click"></form>
        <form id="form-script" target="_blank" action="{{scheme}}:form-script"></form>
        <button id="form-js-go" type="button">form.submit() after a click</button>
        <iframe id="frame-srcdoc" width="360" height="36" srcdoc='<a id="link" target="_blank" href="{{scheme}}:frame-srcdoc-link">link</a> <a id="ctrl" href="{{scheme}}:frame-ctrl-click">ctrl</a> <a id="mid" href="{{scheme}}:frame-middle-click">mid</a> <a id="nav" href="{{scheme}}:frame-nav-click">nav</a>'></iframe>
        <iframe id="frame-blank" width="360" height="36"></iframe>
        <button id="open-frame-go" type="button">frame.contentWindow.open after a click</button>
        <button id="open-realm-go" type="button">a frame's own open() on this window, after a click</button>
        <a id="top-blank" target="_blank" href="{{scheme}}:top-link-blank">top link in a new window</a>
        <form id="plain"><input id="plain-field" name="q"></form>
        <form id="plain2"><button id="plain-go" type="submit">send</button></form>
        """;

    private async Task TryEveryWayAsync(string scheme, List<Vector> vectors)
    {
        var click = new LocatorClickOptions { Timeout = 15000 };

        async Task ClickAsync(string name, string payload, string proof, ILocator target, LocatorClickOptions? options = null)
        {
            vectors.Add(new Vector(name, payload, proof));
            await target.ClickAsync(options ?? click);
            Log($"Clicked for: {name}.");
        }

        async Task ClickWithoutWaitingAsync(string name, string payload, string proof, ILocator target)
        {
            vectors.Add(new Vector(name, payload, proof));
            var box = await target.BoundingBoxAsync(new LocatorBoundingBoxOptions { Timeout = 15000 }) ?? throw new InvalidOperationException($"Couldn't find where to click for: {name}.");
            await Page.Mouse.ClickAsync(box.X + (box.Width / 2), box.Y + (box.Height / 2));
            Log($"Clicked for: {name}.");
        }

        async Task ScriptAsync(string name, string payload, string script)
        {
            vectors.Add(new Vector(name, payload, null));
            await Page.EvaluateAsync(script, scheme);
            Log($"Ran: {name}.");
        }

        var inFrame = Page.FrameLocator("#frame-srcdoc");
        await ClickAsync("a form that targets a new window, clicked", "form-click", "top submit form-click trusted=true", Page.Locator("#form-click-go"));
        await ClickAsync("the same form sent with POST", "form-post-click", "top submit form-post trusted=true", Page.Locator("#form-post-go"));
        await ClickAsync("form.submit() called after a click", "form-js-click", "top click form-js-go trusted=true", Page.Locator("#form-js-go"));
        await ClickAsync("a new-window link inside a srcdoc frame", "frame-srcdoc-link", "srcdoc click link trusted=true", inFrame.Locator("#link"));
        await ClickAsync("a new-window link inside an about:blank frame", "frame-blank-link", "blank click link trusted=true", Page.FrameLocator("#frame-blank").Locator("#link"));
        await ClickAsync("frame.contentWindow.open after a click", "open-frame-click", "top click open-frame-go trusted=true", Page.Locator("#open-frame-go"));
        await ClickAsync("a frame's own open() used on the page, after a click", "open-realm-click", "top click open-realm-go trusted=true", Page.Locator("#open-realm-go"));
        await ScriptAsync("form.submit() with no click", "form-script", "s => document.getElementById('form-script').submit()");
        await ScriptAsync("frame.contentWindow.open with no click", "open-frame-script", "s => document.getElementById('frame-blank').contentWindow.open(s + ':open-frame-script')");
        await ScriptAsync("a frame's own open() used on the page, with no click", "open-realm-script", "s => document.getElementById('frame-blank').contentWindow.open.call(window, s + ':open-realm-script')");
        await ClickAsync("ctrl-click on a plain link in a frame", "frame-ctrl-click", "srcdoc click ctrl trusted=true", inFrame.Locator("#ctrl"), new LocatorClickOptions { Timeout = 15000, Modifiers = [KeyboardModifier.Control] });
        await ClickAsync("middle-click on a plain link in a frame", "frame-middle-click", "srcdoc auxclick mid trusted=true", inFrame.Locator("#mid"), new LocatorClickOptions { Timeout = 15000, Button = MouseButton.Middle });
        await ClickWithoutWaitingAsync("a plain link in a frame (it goes to the frame itself)", "frame-nav-click", "srcdoc click nav trusted=true", inFrame.Locator("#nav"));
        await ClickWithoutWaitingAsync("a new-window link in the page itself (the script guard's job)", "top-link-blank", "top click top-blank trusted=true", Page.Locator("#top-blank"));
    }

    private async Task CheckLegitimateFlowsAsync(List<string> problems, CancellationToken ct)
    {
        var click = new LocatorClickOptions { Timeout = 15000 };
        await Page.Locator("#plain-field").ClickAsync(click);
        await Page.Keyboard.PressAsync("Enter");
        await Page.Locator("#plain-go").ClickAsync(click);
        await Task.Delay(500, ct);
        var events = await Page.EvaluateAsync<string[]>("() => window.__ssNewWin.events");
        if (events.Count(e => e == "top submit plain trusted=true") != 1) problems.Add("Enter in a field didn't send its form exactly once.");
        if (events.Count(e => e == "top submit plain2 trusted=true") != 1) problems.Add("Clicking a form's button didn't send it exactly once.");
        if (!await Page.EvaluateAsync<bool>("() => typeof window.chrome?.webview?.postMessage === 'function'")) problems.Add("The page can't send messages to Stream Studio.");
        if (!await Page.EvaluateAsync<bool>("() => !!document.querySelector('.app-shell')")) problems.Add("The app isn't showing.");
    }

    private async Task CheckFrameDocumentIsSandboxedAsync(List<string> problems)
    {
        var response = await Page.RunAndWaitForResponseAsync(
            () => Page.EvaluateAsync("() => { const f = document.createElement('iframe'); f.hidden = true; f.src = '/js/new-window-guard.js'; document.getElementById('ss-newwin-host').append(f); }"),
            r => r.Url.EndsWith("/js/new-window-guard.js", StringComparison.OrdinalIgnoreCase) && r.Frame != Page.MainFrame,
            new PageRunAndWaitForResponseOptions { Timeout = 15000 });
        var headers = await response.AllHeadersAsync();
        headers.TryGetValue(PageSandbox.HeaderName.ToLowerInvariant(), out var policy);
        Log($"A frame's document from the app came with {PageSandbox.HeaderName}: {policy ?? "(none)"}");
        if (!PageSandbox.BlocksNewWindows(policy)) problems.Add($"A frame's document from the app has no sandbox ({PageSandbox.HeaderName}: {policy ?? "(none)"}).");
    }

    /// <summary>Reloads the page to read the headers its document comes with, since the app had loaded it before the test connected.</summary>
    private async Task CheckPageIsSandboxedAsync(List<string> problems, CancellationToken ct)
    {
        var response = await Page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });
        var headers = response is null ? new Dictionary<string, string>() : await response.AllHeadersAsync();
        headers.TryGetValue(PageSandbox.HeaderName.ToLowerInvariant(), out var policy);
        Log($"The app's page came with {PageSandbox.HeaderName}: {policy ?? "(none)"}");
        if (!PageSandbox.BlocksNewWindows(policy)) problems.Add($"The app's page has no sandbox ({PageSandbox.HeaderName}: {policy ?? "(none)"}).");
        await WaitForAsync("() => !!document.querySelector('.app-shell')", TimeSpan.FromSeconds(60), "the app to load again after the reload", ct);
    }

    /// <summary>
    /// What the window itself logged. The sandbox should stop every request for a new window before it gets here, except
    /// a link in a frame opened with Ctrl or the middle button, which the window's own handler then gets, and which has to be
    /// the only handler (BlazorWebView's would have handed the address to Windows).
    /// </summary>
    private void CheckWhatTheWindowSaw(string scheme, List<string> problems)
    {
        var log = AppLogLines();
        var asked = log.Where(line => line.Contains(PageSandbox.NewWindowAskedStart + scheme, StringComparison.Ordinal)).ToList();
        Log($"The app's log has {asked.Count} request(s) for a new window to that address: {string.Join(" | ", asked.Select(line => line.Trim()))}");
        if (asked.Count > 2) problems.Add($"{asked.Count} requests for a new window got past the sandbox; only the two links opened with Ctrl or the middle button in a frame may.");
        if (asked.Any(line => line.Contains(" WRN ", StringComparison.Ordinal))) problems.Add("BlazorWebView's own new-window handler was still on when a page asked for a new window.");
        if (!log.Any(line => line.Contains(BlazorWebViewInternals.TakeoverDone, StringComparison.Ordinal))) problems.Add("The app never logged taking BlazorWebView's own new-window handler off.");
        if (log.Any(line => line.Contains(BlazorWebViewInternals.TakeoverFailedStart, StringComparison.Ordinal))) problems.Add("The app couldn't take BlazorWebView's own new-window handler off.");
    }

    private string[] AppLogLines()
    {
        var logs = new DirectoryInfo(Paths.LogsDir);
        return logs.Exists
            ? logs.GetFiles("streamstudio-*.log").OrderBy(f => f.Name, StringComparer.Ordinal).SelectMany(f => QuitPathsFixture.ReadShared(f.FullName).Split('\n')).ToArray()
            : [];
    }

    private async Task CheckProbeWorksAsync(ProtocolProbe probe, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        using (Process.Start(new ProcessStartInfo($"{probe.Scheme}:control") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden })) { }
        while (!probe.Launched().Any(line => line.Contains(probe.Scheme + ":control", StringComparison.Ordinal)))
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "Windows didn't run the test's own link handler, so a link that never reaches Windows would prove nothing.");
            await Task.Delay(100, ct);
        }

        Log($"Windows ran the test's link handler {watch.ElapsedMilliseconds} ms after being asked.");
    }

    private sealed record Vector(string Name, string Payload, string? Proof);

    /// <summary>A made-up link type for the current user only; its handler adds each address it is given to a file.</summary>
    private sealed class ProtocolProbe : IDisposable
    {
        private readonly string _folder;
        private readonly string _key;

        public ProtocolProbe(string folder)
        {
            _folder = folder;
            Scheme = "ssprobe-" + Guid.NewGuid().ToString("N")[..12];
            _key = @"Software\Classes\" + Scheme;
            MarkerFile = Path.Combine(folder, "launched.txt");
            try
            {
                Directory.CreateDirectory(folder);
                using var key = Registry.CurrentUser.CreateSubKey(_key);
                key.SetValue(null, "URL:" + Scheme);
                key.SetValue("URL Protocol", string.Empty);
                using var command = key.CreateSubKey(@"shell\open\command");
                command.SetValue(null, $"cmd.exe /d /c echo \"%1\" >> \"{MarkerFile}\"");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public string Scheme { get; }

        public string MarkerFile { get; }

        public string[] Launched()
        {
            if (!File.Exists(MarkerFile)) return [];
            using var stream = new FileStream(MarkerFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        public void Dispose()
        {
            Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A link handler may still be writing; the folder is inside the test's own folder, which is deleted anyway.
            }
        }
    }
}
