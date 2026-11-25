using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tests.Obs;
using StreamStudio.IntegrationTests.Engine;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end tests of the layout editor in the real, built app (see <see cref="StudioAppTestBase"/>), with the
/// mouse and the keyboard: dragging, snapping to the middle with its guide, Ctrl to drag without snapping, arrow-key
/// nudges, Ctrl+Z and Ctrl+Y, Ctrl+click to select more than one thing, lining things up, and TikTok's own picture,
/// with the built-in engine. Then the same editor against a pretend OBS 29.1.3 (websocket 5.2.3) and OBS 32.2.2 (5.7.4),
/// including front-to-back order and the TikTok area. Boxes are read back in canvas pixels from the page. And, opt-in
/// twice over, how smoothly dragging runs in a 2560x1440 window.
/// </summary>
public sealed class LayoutEditorE2ETests : StudioAppTestBase
{
    private const double Tolerance = 1.5;
    private const string TwitchLayerLabel = "Move and resize on the picture";
    private const string TikTokLayerLabel = "Move and resize on TikTok's picture";
    private const double DragRadius = 200;
    private const double MoveMs = 1000.0 / 120;
    private const int Drags = 3;

    /// <summary>How often the live picture's own counters start again (STATS_INTERVAL_MS in engine-preview.js).</summary>
    private const double PictureCountSeconds = 30;

    private static readonly Canvas Twitch = new(1920, 1080);
    private static readonly Canvas TikTok = new(1080, 1920);
    private static readonly TimeSpan DragTurn = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan IdleLength = TimeSpan.FromSeconds(10);

    /// <summary>A thing's box on the picture, by its name, in canvas pixels (the page draws boxes in % of the picture).</summary>
    private const string BoxScript = """
        ([name, width, height]) => {
            for (const el of document.querySelectorAll('.arrange-layer button.arrange-box')) {
                const label = el.getAttribute('aria-label') || '';
                if (!label.startsWith(name + ',')) continue;
                const part = value => parseFloat(value) / 100;
                return JSON.stringify({
                    id: Number(el.dataset.itemId),
                    x: part(el.style.left) * width,
                    y: part(el.style.top) * height,
                    width: part(el.style.width) * width,
                    height: part(el.style.height) * height,
                    pressed: el.getAttribute('aria-pressed') === 'true',
                    label,
                });
            }
            return '';
        }
        """;

    private const string ScrollLayerScript = """
        () => {
            const el = document.querySelector('.arrange-layer');
            if (!el) return false;
            el.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' });
            return true;
        }
        """;

    private const string LayerRectScript = """
        () => {
            const el = document.querySelector('.arrange-layer');
            if (!el) return '';
            const r = el.getBoundingClientRect();
            return JSON.stringify({ left: r.left, top: r.top, width: r.width, height: r.height, label: el.getAttribute('aria-label') || '' });
        }
        """;

    private const string LayerLabelScript = """
        label => document.querySelector('.arrange-layer')?.getAttribute('aria-label') === label
        """;

    private const string ToolStateScript = """
        text => {
            const panel = document.querySelector('section.arrange-tools');
            if (!panel) return 'missing';
            for (const el of panel.querySelectorAll('button')) {
                const label = el.getAttribute('aria-label') || (el.textContent || '').replace(/\s+/g, ' ').trim();
                if (label === text) return el.getAttribute('aria-disabled') === 'true' ? 'disabled' : 'enabled';
            }
            return 'missing';
        }
        """;

    private const string ClickToolScript = """
        text => {
            const panel = document.querySelector('section.arrange-tools');
            if (!panel) return false;
            for (const el of panel.querySelectorAll('button')) {
                const label = el.getAttribute('aria-label') || (el.textContent || '').replace(/\s+/g, ' ').trim();
                if (label !== text || el.getAttribute('aria-disabled') === 'true') continue;
                el.click();
                return true;
            }
            return false;
        }
        """;

    private const string ClickSwitchScript = """
        text => {
            for (const el of document.querySelectorAll('section.arrange-tools fluent-switch')) {
                if (!(el.textContent || '').replace(/\s+/g, ' ').trim().startsWith(text)) continue;
                el.click();
                return true;
            }
            return false;
        }
        """;

    private const string FocusBoxScript = """
        id => {
            const el = document.querySelector('.arrange-layer [data-item-id="' + id + '"]');
            if (!el) return false;
            el.focus();
            return document.activeElement === el;
        }
        """;

    /// <summary>Whether the page draws frames here: the guides and the frame times need requestAnimationFrame.</summary>
    private const string FramesRunScript = """
        () => new Promise(resolve => {
            let done = false;
            requestAnimationFrame(() => requestAnimationFrame(() => { done = true; resolve(true); }));
            setTimeout(() => { if (!done) resolve(false); }, 1500);
        })
        """;

    private const string MiddleGuideScript = """
        () => [...document.querySelectorAll('.arrange-layer .arrange-guides .arrange-guide.vertical')].some(el => Math.abs(parseFloat(el.style.left) - 50) < 0.2)
        """;

    private const string GuideCountScript = """
        () => document.querySelectorAll('.arrange-layer .arrange-guides .arrange-guide').length
        """;

    private const string GroupShownScript = """
        () => !!document.querySelector('.arrange-layer .arrange-group.is-shown')
        """;

    /// <summary>The first text in the picture card that says "OBS", seen or in a tooltip, or '' when nothing does.</summary>
    private const string SaysObsScript = """
        () => {
            const root = document.querySelector('.studio-picture');
            if (!root) return 'the picture card is missing';
            const texts = [root.innerText];
            for (const el of root.querySelectorAll('[title], [aria-label]')) texts.push(el.getAttribute('title') || '', el.getAttribute('aria-label') || '');
            return texts.find(t => /\bOBS\b/.test(t))?.slice(0, 200) || '';
        }
        """;

    /// <summary>obs-arrange.js's own numbers (the same module Blazor imported), for the newest editor on the page.</summary>
    private const string MetricsScript = """
        async () => {
            const editor = await import(new URL('./js/obs-arrange.js', document.baseURI).href);
            for (let id = 500; id > 0; id--) {
                const metrics = editor.getMetrics(id);
                if (metrics) return JSON.stringify(metrics);
            }
            return '';
        }
        """;

    /// <summary>The page's and the screen's sizes in page pixels, and how many screen pixels each one is.</summary>
    private const string PageSizeScript = """
        () => JSON.stringify({ width: innerWidth, height: innerHeight, ratio: devicePixelRatio, screenWidth: screen.width, screenHeight: screen.height })
        """;

    /// <summary>How many frames a second the page gets (the screen's refresh rate when nothing holds it back), or 0.</summary>
    private const string FrameRateScript = """
        () => new Promise(resolve => {
            let first = 0;
            let count = 0;
            const tick = now => {
                if (!first) first = now; else count++;
                if (now - first < 1000) requestAnimationFrame(tick); else resolve(count * 1000 / (now - first));
            };
            requestAnimationFrame(tick);
            setTimeout(() => resolve(0), 3000);
        })
        """;

    /// <summary>The live picture's own counters (engine-preview.js), or '' when it isn't on the page.</summary>
    private const string PictureCountsScript = """
        () => globalThis.__ssPreviewStats ? JSON.stringify(globalThis.__ssPreviewStats()) : ''
        """;

    protected override string RootPrefix => "ss05-e2e-";

    [Fact(Timeout = 600000)]
    public Task ArrangesTwitchAndTikTokPicturesWithTheBuiltInEngine() => RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test the layout editor with the built-in engine.", () =>
    {
        WriteSettings();
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }, BuiltInAsync, TestContext.Current.CancellationToken);

    /// <summary>The Add a source, source Settings and My layouts windows draw what each click changed, at once (not one click late).</summary>
    [Fact(Timeout = 600000)]
    public Task WindowsDrawEachClickAtOnce() => RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test the layout editor with the built-in engine.", () =>
    {
        WriteSettings();
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }, async ct =>
    {
        const string TileReady = "title => [...document.querySelectorAll('button.add-source-tile[aria-disabled=\"false\"] .add-source-tile-title')].some(el => el.textContent.trim() === title)";
        const string ClickTile = "title => { for (const t of document.querySelectorAll('button.add-source-tile[aria-disabled=\"false\"]')) { if (t.querySelector('.add-source-tile-title')?.textContent.trim() === title) { t.click(); return true; } } return false; }";
        const string FormShown = "() => !!document.querySelector('form.add-source-form')";
        const string NoWindow = "() => !document.querySelector('button.studio-dialog-close')";

        async Task Click(string scope, string text, bool prefix = false) =>
            await WaitForAsync(ClickButtonScript, TimeSpan.FromSeconds(15), text, ct, new object?[] { scope.Length == 0 ? null : scope, text, prefix });

        async Task OpenAddAsync()
        {
            await WaitForAsync(NoWindow, TimeSpan.FromSeconds(15), "the last window to close", ct);
            await Click(".scene-items-add", "Add a source");
        }

        async Task CancelAsync()
        {
            await Page.EvaluateAsync("() => document.querySelector('button.studio-dialog-close')?.click()");
            await WaitForAsync(NoWindow, TimeSpan.FromSeconds(15), "the window to close", ct);
        }

        await OpenStudioAsync(ct);

        foreach (var tile in new[] { "Picture", "Video file", "Text", "Web page", "Stream Studio overlay" })
        {
            await OpenAddAsync();
            await WaitForAsync(TileReady, TimeSpan.FromSeconds(30), $"the “{tile}” choice", ct, tile);
            Assert.True(await Page.EvaluateAsync<bool>(ClickTile, tile), $"Couldn't pick “{tile}”.");
            await WaitForAsync(FormShown, TimeSpan.FromSeconds(5), $"the “{tile}” settings", ct);
            await CancelAsync();
        }

        // Camera: the name field has the keyboard once the form is up.
        await OpenAddAsync();
        await WaitForAsync(TileReady, TimeSpan.FromSeconds(30), "the “Camera” choice", ct, "Camera");
        Assert.True(await Page.EvaluateAsync<bool>(ClickTile, "Camera"), "Couldn't pick “Camera”.");
        await WaitForAsync("() => document.activeElement?.classList.contains('add-source') === true && !!document.querySelector('form.add-source-form')", TimeSpan.FromSeconds(10), "the Camera form to have the keyboard", ct);
        await CancelAsync();

        // A text source, end to end, then taken back with the header Undo.
        await OpenAddAsync();
        await WaitForAsync(TileReady, TimeSpan.FromSeconds(30), "the “Text” choice", ct, "Text");
        Assert.True(await Page.EvaluateAsync<bool>(ClickTile, "Text"));
        await WaitForAsync(FormShown, TimeSpan.FromSeconds(5), "the Text settings", ct);
        await Page.FillAsync("form.add-source-form input[id$='-name']", "Hello banner");
        await Page.FillAsync("form.add-source-form textarea", "Welcome, friends");
        await Click("", "Add it");
        await WaitForAsync(ItemShownScript, TimeSpan.FromSeconds(30), "the text source in the scene list", ct, "Hello banner");
        await WaitForAsync(NoWindow, TimeSpan.FromSeconds(15), "the window to close", ct);
        Assert.True(await Page.EvaluateAsync<bool>("() => { const b = document.querySelector('[data-testid=undo-button]'); if (!b || b.disabled) return false; b.click(); return true; }"), "Couldn't press Undo.");
        await WaitForAsync("name => ![...document.querySelectorAll('li.item span.item-name')].some(el => el.textContent.trim() === name)", TimeSpan.FromSeconds(30), "Undo to take the text out", ct, "Hello banner");

        // Source settings never flash a "not connected" or "not in" alert while loading.
        await Page.EvaluateAsync("() => { window.__badAlert = false; new MutationObserver(() => { for (const a of document.querySelectorAll('.ss-problem')) { const t = a.textContent || ''; if (t.includes(\"isn't connected\") || t.includes(\"isn't in\")) window.__badAlert = true; } }).observe(document.body, { childList: true, subtree: true, characterData: true }); }");
        Assert.True(await Page.EvaluateAsync<bool>(SelectItemScript, "Logo"));
        await WaitForAsync(ClickItemActionScript, TimeSpan.FromSeconds(15), "Settings on the logo", ct, new object?[] { "Logo", "Settings" });
        await WaitForAsync("() => !!document.querySelector('button.studio-dialog-close')", TimeSpan.FromSeconds(10), "the Settings window", ct);
        await Task.Delay(2000, ct);
        Assert.False(await Page.EvaluateAsync<bool>("() => window.__badAlert"), "Settings showed “isn't connected” or “isn't in” while it loaded.");
        await CancelAsync();

        // My layouts: after a change, Save opens the name window at once; Save and Rename close it.
        Assert.True(await Page.EvaluateAsync<bool>(SelectItemScript, "Logo"));
        await ClickToolAsync("Flip horizontally", ct);
        await Click("", "Save as a layout…", prefix: true);
        await WaitForAsync("() => !!document.querySelector('.name-dialog')", TimeSpan.FromSeconds(5), "the name window on the first click", ct);
        await Page.FillAsync(".name-dialog input", "Flipped logo");
        await Click("", "Save");
        await WaitForAsync("() => !document.querySelector('.name-dialog')", TimeSpan.FromSeconds(10), "the name window to close after Save", ct);
        await WaitForAsync("() => (document.querySelector('.arrange-message')?.textContent || '').includes('Saved “Flipped logo”')", TimeSpan.FromSeconds(10), "the saved message", ct);

        Assert.True(await Page.EvaluateAsync<bool>("() => { const b = document.querySelector('.arrange-saved-more'); if (!b) return false; b.click(); return true; }"), "Couldn't open the saved layout's menu.");
        await WaitForAsync("() => [...document.querySelectorAll('[role=menuitem]')].some(el => el.textContent.trim().startsWith('Rename'))", TimeSpan.FromSeconds(10), "the Rename choice", ct);
        Assert.True(await Page.EvaluateAsync<bool>("() => { for (const el of document.querySelectorAll('[role=menuitem]')) { if (el.textContent.trim().startsWith('Rename')) { el.click(); return true; } } return false; }"));
        await WaitForAsync("() => !!document.querySelector('.name-dialog')", TimeSpan.FromSeconds(5), "the rename window", ct);
        await Page.FillAsync(".name-dialog input", "Mirrored logo");
        await Click("", "Rename");
        await WaitForAsync("() => !document.querySelector('.name-dialog')", TimeSpan.FromSeconds(10), "the name window to close after Rename", ct);
    }, TestContext.Current.CancellationToken);

    [Theory(Timeout = 600000)]
    [InlineData(FakeObsServer.Obs29Version, FakeObsServer.WebSocket52Version)]
    [InlineData("32.2.2", "5.7.4")]
    public async Task ArrangesThePictureInOwnObs(string obsVersion, string webSocketVersion)
    {
        FakeObsServer? fake = null;
        try
        {
            await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to test the layout editor with OBS.", async _ =>
            {
                fake = await FakeObsServer.StartAsync(obsVersion: obsVersion, obsWebSocketVersion: webSocketVersion, configure: AddLogoAndSticker, port: NextPort());
                Log($"A pretend OBS {obsVersion} (websocket {webSocketVersion}) listens on port {fake.Port}.");
                WriteSettings(s =>
                {
                    s.VideoEngine = VideoEngineKind.OwnObs;
                    s.Obs.Port = fake.Port;
                    s.Obs.AutoConnect = true;
                    s.Obs.CloseObsOnQuit = false;
                });
            }, ct => OwnObsAsync(fake!, ct), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (fake is not null) await fake.DisposeAsync();
        }
    }

    /// <summary>
    /// Opt-in measurement (STREAMSTUDIO_INTEGRATION=1 and STREAMSTUDIO_PERF=1) of the app as she runs it: the built-in
    /// engine's live picture at 60 fps in a maximized 2560x1440 window. It sits still for 10 seconds, then drags the logo
    /// around a circle 3 times, and reports how evenly the page drew while dragging (obs-arrange.js's frame times), how
    /// often it told .NET, the live picture's frame rate, and the processor and graphics card use. It checks only that
    /// the drags worked; the numbers are for the README. It never starts while anyone on this PC is live, and adds its
    /// numbers to STREAMSTUDIO_PERF_OUT when that's set.
    /// </summary>
    [Fact(Timeout = 600000)]
    public async Task MeasuresDragSmoothnessAt1440p()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 and STREAMSTUDIO_PERF=1 to measure dragging in the layout editor.");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_PERF") == "1", "Set STREAMSTUDIO_PERF=1 to measure dragging in the layout editor.");
        var live = LayoutEditorPerfTests.LiveReason(null, 0);
        Assert.SkipWhen(live is not null, $"{live}, so the drag measurement waits.");
        var engineSettings = EngineSettingsJson.Replace("\"fpsNumerator\":30", "\"fpsNumerator\":60", StringComparison.Ordinal);
        Assert.Contains("\"fpsNumerator\":60", engineSettings, StringComparison.Ordinal);
        var report = new List<string>();
        try
        {
            await RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to measure dragging in the layout editor.", () =>
            {
                WriteSettings(s => s.Window = new WindowPlacement { Left = 0, Top = 0, Width = 2560, Height = 1440, Maximized = true });
                Directory.CreateDirectory(Paths.EngineDir);
                File.WriteAllText(Paths.EngineScenesFile, Collection().ToJsonString(Indented));
                File.WriteAllText(Paths.EngineSettingsFile, engineSettings);
            }, ct => MeasureDragAsync(report, ct), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (report.Count > 0 && Environment.GetEnvironmentVariable("STREAMSTUDIO_PERF_OUT") is { Length: > 0 } outFile)
            {
                await File.AppendAllLinesAsync(outFile, report, CancellationToken.None);
            }
        }
    }

    private async Task MeasureDragAsync(List<string> report, CancellationToken ct)
    {
        void Report(string line)
        {
            report.Add(line);
            Log(line);
        }

        await OpenStudioAsync(ct);
        await WaitQuietlyAsync("() => !!document.querySelector('canvas.live-picture-canvas.has-frame')", TimeSpan.FromSeconds(60), "the live picture", ct);
        var window = await PageSizeAsync();
        var maximized = window.Width * window.Ratio >= 2400;
        Log(string.Create(CultureInfo.InvariantCulture, $"The maximized window's page is {window.Width:0}x{window.Height:0} page pixels at {window.Ratio:0.##}x{(maximized ? string.Empty : ", so the page is made 2560x1440")}."));
        var session = maximized ? await FocusAsync() : await EmulateAsync(2560, 1440, ct);
        try
        {
            if (!await Page.EvaluateAsync<bool>(FramesRunScript))
            {
                Log("The page doesn't draw frames on the hidden desktop (requestAnimationFrame never ran), so there are no frame times to measure.");
                Assert.Skip("The page doesn't draw frames on the hidden desktop, so drag smoothness can't be measured there.");
            }

            var size = await PageSizeAsync();
            var refresh = await Page.EvaluateAsync<double>(FrameRateScript);
            Assert.True(await Page.EvaluateAsync<bool>(SelectItemScript, "Logo"), "Couldn't select the logo under “What's in this scene”.");
            await WaitForBoxAsync("Logo", Twitch, "the logo, selected on the picture", b => b.Pressed && Close(b.X, 400) && Close(b.Y, 620), ct);
            await WaitForEditorAsync(TwitchLayerLabel, ct);
            var layer = await LayerAsync(ct);
            await SettledAsync(ct);
            var picture = await PictureCountsAsync();

            Report(string.Create(CultureInfo.InvariantCulture, $"Dragging in the layout editor: the built-in engine, in the app as she runs it (on a hidden desktop), on a PC with {Environment.ProcessorCount} logical processors."));
            Report(string.Create(CultureInfo.InvariantCulture, $"Window: {(maximized ? "maximized" : "the page made 2560x1440")} on a {size.ScreenWidth:0}x{size.ScreenHeight:0} screen at {size.Ratio * 100:0} % scaling; the page is {size.Width:0}x{size.Height:0} ({size.Width * size.Ratio:0}x{size.Height * size.Ratio:0} screen pixels) and gets {refresh:0} frames a second; the picture editor is {layer.Width:0}x{layer.Height:0}."));
            Report(string.Create(CultureInfo.InvariantCulture, $"The engine draws 1920x1080 at 60 fps and shares a {picture?.Width ?? 0}x{picture?.Height ?? 0} live picture with the page. Not live, so nothing is encoded (editing while live is LayoutEditorPerfTests)."));
            Report(string.Create(CultureInfo.InvariantCulture, $"Scene: a locked background, a sticker and a 256x256 logo. The mouse takes the logo around a {DragRadius:0}-pixel circle in {DragTurn.TotalSeconds:0} seconds, {Drags} times, moving each time the page has taken the last move (at most {1000 / MoveMs:0} times a second); snapping is on."));

            // Both stretches fit in one of the live picture's 30-second counting windows, so its counts are exact.
            await WaitForFreshPictureCountsAsync(IdleLength + ((DragTurn + TimeSpan.FromSeconds(2)) * Drags), ct);
            var idle = await MeasureAppPhaseAsync("Sitting still", () => Task.Delay(IdleLength, ct));
            Report(idle.Describe());
            var drags = new List<DragTimes>();
            var dragging = await MeasureAppPhaseAsync("Dragging", async () =>
            {
                for (var i = 0; i < Drags; i++) drags.Add(await DragAroundAsync(layer, ct));
            });
            Report(dragging.Describe());
            for (var i = 0; i < drags.Count; i++) Report(drags[i].Describe(i + 1));

            foreach (var drag in drags)
            {
                Assert.True(drag.Frames > 0, "The page should have drawn frames while the logo was dragged.");
                Assert.True(drag.Commits > 0, "Dragging should have told .NET where the logo went.");
                Assert.True(drag.Away > DragRadius, string.Create(CultureInfo.InvariantCulture, $"Halfway round, the logo should have been about {2 * DragRadius:0} pixels above where it started, but it was {drag.Away:0} pixels away."));
            }
        }
        finally
        {
            await StopEmulatingAsync(session);
        }
    }

    private async Task BuiltInAsync(CancellationToken ct)
    {
        await OpenStudioAsync(ct);
        await WaitQuietlyAsync("() => !!document.querySelector('canvas.live-picture-canvas.has-frame')", TimeSpan.FromSeconds(60), "the live picture", ct);
        var emulation = await EmulateAsync(1600, 1000, ct);
        try
        {
            var frames = await Page.EvaluateAsync<bool>(FramesRunScript);
            Log(frames ? "The page draws frames here, so the guides are checked." : "The page doesn't draw frames here (requestAnimationFrame never ran), so the guides aren't checked.");

            // Twitch's picture: drag the logo near the middle, where it snaps, then Ctrl+Z, Ctrl+Y and Shift+→.
            Assert.True(await Page.EvaluateAsync<bool>(SelectItemScript, "Logo"), "Couldn't select the logo under “What's in this scene”.");
            var logo = await WaitForBoxAsync("Logo", Twitch, "the logo, selected on the picture", b => b.Pressed && Close(b.X, 400) && Close(b.Y, 620) && Close(b.Width, 256) && Close(b.Height, 256), ct);
            await WaitForEditorAsync(TwitchLayerLabel, ct);
            await CheckNoObsAsync("Twitch's picture");
            var layer = await LayerAsync(ct);
            var sawGuide = false;
            await DragAsync(layer.ToScreen(Twitch, logo.CenterX, logo.CenterY), layer.ToScreen(Twitch, 965, logo.CenterY), ctrl: false, async () =>
            {
                if (frames) sawGuide = await Page.EvaluateAsync<bool>(MiddleGuideScript);
            }, ct);
            if (frames) Assert.True(sawGuide, "While the logo snapped to the middle, a line should have shown the middle of the picture.");
            await WaitForBoxAsync("Logo", Twitch, "the logo to snap to the middle of the picture", b => Close(b.X, 832) && Close(b.Y, 620), ct);
            await LogMetricsAsync("After dragging the logo");
            await SettledAsync(ct);

            await Page.Keyboard.PressAsync("Control+KeyZ");
            await WaitForBoxAsync("Logo", Twitch, "Ctrl+Z to put the logo back", b => Close(b.X, 400) && Close(b.Y, 620), ct);
            await SettledAsync(ct);
            await Page.Keyboard.PressAsync("Control+KeyY");
            await WaitForBoxAsync("Logo", Twitch, "Ctrl+Y to move the logo again", b => Close(b.X, 832) && Close(b.Y, 620), ct);
            await SettledAsync(ct);

            Assert.True(await Page.EvaluateAsync<bool>(FocusBoxScript, logo.Id), "Couldn't put the keyboard on the logo.");
            await Page.Keyboard.PressAsync("Shift+ArrowRight");
            await WaitForBoxAsync("Logo", Twitch, "Shift+→ to move the logo 10 pixels", b => Close(b.X, 842) && Close(b.Y, 620), ct);
            await SettledAsync(ct);
            await Page.Keyboard.PressAsync("Control+KeyZ");
            await WaitForBoxAsync("Logo", Twitch, "Ctrl+Z to undo the nudge", b => Close(b.X, 832), ct);
            await SettledAsync(ct);

            // Ctrl+click the sticker to select both, then line up their left edges.
            var sticker = await WaitForBoxAsync("Sticker", Twitch, "the sticker", b => !b.Pressed && Close(b.X, 80) && Close(b.Y, 80), ct);
            layer = await LayerAsync(ct);
            var (stickerX, stickerY) = layer.ToScreen(Twitch, sticker.CenterX, sticker.CenterY);
            await Page.Keyboard.DownAsync("Control");
            try
            {
                await Page.Mouse.ClickAsync(stickerX, stickerY);
            }
            finally
            {
                await Page.Keyboard.UpAsync("Control");
            }

            await WaitForBoxAsync("Sticker", Twitch, "Ctrl+click to add the sticker to what's selected", b => b.Pressed, ct);
            await Task.Delay(500, ct);
            Assert.True((await BoxAsync("Logo", Twitch))?.Pressed, "The logo should still be selected after Ctrl+click on the sticker.");
            Assert.True((await BoxAsync("Sticker", Twitch))?.Pressed, "The sticker should stay selected after Ctrl+click.");
            Assert.True(await Page.EvaluateAsync<bool>(GroupShownScript), "A dashed outline should go around both.");
            await ClickToolAsync("Line up left edges", ct);
            await WaitForBoxAsync("Logo", Twitch, "the logo to line up with the sticker's left edge", b => Close(b.X, 80) && Close(b.Y, 620), ct);
            Assert.True(Close((await BoxAsync("Sticker", Twitch))?.X ?? double.NaN, 80), "The sticker was already furthest left, so it stays.");
            await SettledAsync(ct);
            await Page.Keyboard.PressAsync("Control+KeyZ");
            await WaitForBoxAsync("Logo", Twitch, "Ctrl+Z to undo lining up", b => Close(b.X, 832) && Close(b.Y, 620), ct);
            await SettledAsync(ct);

            // TikTok's picture: it starts as the middle of Twitch's. Drag with Ctrl held (no snapping), undo, redo, hide, show, match Twitch.
            Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-picture-choice", "TikTok", false }), "Couldn't switch to TikTok's picture.");
            await WaitForEditorAsync(TikTokLayerLabel, ct);
            var tiktok = await WaitForBoxAsync("Logo", TikTok, "the logo on TikTok's picture, where Twitch has it", b => Close(b.X, 312.44, 2) && Close(b.Y, 1102.22, 2) && Close(b.Width, 455.11, 2), ct);
            await CheckNoObsAsync("TikTok's picture");
            layer = await LayerAsync(ct);
            var middle = layer.ToScreen(TikTok, tiktok.CenterX, tiktok.CenterY);
            await Page.Mouse.ClickAsync(middle.X, middle.Y);
            await WaitForBoxAsync("Logo", TikTok, "a click to select only the logo", b => b.Pressed, ct);
            await WaitForAsync("() => !document.querySelector('.arrange-layer .arrange-group.is-shown')", TimeSpan.FromSeconds(10), "only the logo to be selected", ct);
            await SettledAsync(ct);
            var guides = -1;
            await DragAsync(middle, layer.ToScreen(TikTok, tiktok.CenterX + 12 - tiktok.X, tiktok.CenterY), ctrl: true, async () =>
            {
                if (frames) guides = await Page.EvaluateAsync<int>(GuideCountScript);
            }, ct);
            var moved = await WaitForBoxAsync("Logo", TikTok, "the logo near TikTok's left edge, not snapped to it (Ctrl was held)", b => b.X > 5 && b.X < 25 && Close(b.Y, 1102.22, 2), ct);
            if (frames) Assert.True(guides == 0, $"With Ctrl held nothing snaps, so no guide should show (saw {guides}).");
            await SettledAsync(ct);

            await Page.Keyboard.PressAsync("Control+KeyZ");
            await WaitForBoxAsync("Logo", TikTok, "Ctrl+Z on TikTok's picture", b => Close(b.X, 312.44, 2) && Close(b.Y, 1102.22, 2), ct);
            await SettledAsync(ct);
            await Page.Keyboard.PressAsync("Control+KeyY");
            await WaitForBoxAsync("Logo", TikTok, "Ctrl+Y on TikTok's picture", b => Close(b.X, moved.X) && Close(b.Y, moved.Y), ct);
            await SettledAsync(ct);

            await ClickToolAsync("Hide on TikTok", ct);
            await WaitForBoxAsync("Logo", TikTok, "the logo to be hidden on TikTok", b => b.Label.Contains(", hidden on TikTok", StringComparison.Ordinal), ct);
            await ClickToolAsync("Show on TikTok", ct);
            await WaitForBoxAsync("Logo", TikTok, "the logo to show on TikTok again", b => !b.Label.Contains("hidden", StringComparison.Ordinal), ct);
            await ClickToolAsync("Match Twitch", ct);
            await WaitForBoxAsync("Logo", TikTok, "“Match Twitch” to put the logo where Twitch has it", b => Close(b.X, 312.44, 2) && Close(b.Y, 1102.22, 2), ct);
            await SettledAsync(ct);

            // Twitch's picture didn't change.
            Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-picture-choice", "Twitch", false }), "Couldn't switch back to Twitch's picture.");
            await WaitForEditorAsync(TwitchLayerLabel, ct);
            await WaitForBoxAsync("Logo", Twitch, "the logo on Twitch's picture, where it was", b => Close(b.X, 832) && Close(b.Y, 620), ct);
            await LogMetricsAsync("At the end");
        }
        finally
        {
            await StopEmulatingAsync(emulation);
        }
    }

    private async Task OwnObsAsync(FakeObsServer fake, CancellationToken ct)
    {
        await OpenStudioAsync(ct);
        Assert.NotEmpty(fake.Identifies);
        var emulation = await EmulateAsync(1600, 1000, ct);
        try
        {
            var frames = await Page.EvaluateAsync<bool>(FramesRunScript);
            Log(frames ? "The page draws frames here, so the guides are checked." : "The page doesn't draw frames here (requestAnimationFrame never ran), so the guides aren't checked.");
            Assert.True(await Page.EvaluateAsync<bool>(SelectItemScript, "Logo"), "Couldn't select the logo under “What's in this scene”.");
            var logo = await WaitForBoxAsync("Logo", Twitch, "the logo, selected on the picture", b => b.Pressed && Close(b.X, 100) && Close(b.Y, 100) && Close(b.Width, 128) && Close(b.Height, 128), ct);
            await WaitForEditorAsync(TwitchLayerLabel, ct);
            Assert.False(await Page.EvaluateAsync<bool>("() => !!document.querySelector('.studio-picture-choice')"), "Only the built-in engine has a TikTok picture to arrange.");

            var layer = await LayerAsync(ct);
            var sawGuide = false;
            await DragAsync(layer.ToScreen(Twitch, logo.CenterX, logo.CenterY), layer.ToScreen(Twitch, 965, logo.CenterY), ctrl: false, async () =>
            {
                if (frames) sawGuide = await Page.EvaluateAsync<bool>(MiddleGuideScript);
            }, ct);
            if (frames) Assert.True(sawGuide, "While the logo snapped to the middle, a line should have shown the middle of the picture.");
            await WaitForBoxAsync("Logo", Twitch, "the logo to snap to the middle of the picture", b => Close(b.X, 896) && Close(b.Y, 100), ct);
            await WaitUntilAsync(() => Close(PositionX(fake, "Logo"), 896), "OBS to get the logo's new place", ct);
            Assert.Equal(ObsAlignment.TopLeft, Alignment(fake, "Logo"));
            await LogMetricsAsync("After dragging the logo");
            await SettledAsync(ct);

            await Page.Keyboard.PressAsync("Control+KeyZ");
            await WaitForBoxAsync("Logo", Twitch, "Ctrl+Z to put the logo back", b => Close(b.X, 100) && Close(b.Y, 100), ct);
            await WaitUntilAsync(() => Close(PositionX(fake, "Logo"), 100), "OBS to get the logo back", ct);
            await SettledAsync(ct);
            await Page.Keyboard.PressAsync("Control+KeyY");
            await WaitForBoxAsync("Logo", Twitch, "Ctrl+Y to move the logo again", b => Close(b.X, 896) && Close(b.Y, 100), ct);
            await WaitUntilAsync(() => Close(PositionX(fake, "Logo"), 896), "OBS to get the logo's place again", ct);
            await SettledAsync(ct);

            Assert.True(await Page.EvaluateAsync<bool>(FocusBoxScript, logo.Id), "Couldn't put the keyboard on the logo.");
            await Page.Keyboard.PressAsync("ArrowRight");
            await WaitForBoxAsync("Logo", Twitch, "→ to move the logo 1 pixel", b => Close(b.X, 897, 0.4) && Close(b.Y, 100), ct);
            await WaitUntilAsync(() => Close(PositionX(fake, "Logo"), 897, 0.4), "OBS to get the nudge", ct);
            await SettledAsync(ct);

            // Front to back: the logo starts at the back (OBS added the sticker after it).
            Assert.Equal(0, Index(fake, "Logo"));
            await ClickToolAsync("Bring to front", ct);
            await WaitUntilAsync(() => Index(fake, "Logo") == 1, "OBS to bring the logo to the front", ct);
            await WaitForToolAsync("Bring to front", "disabled", ct);
            await SettledAsync(ct);
            await Page.Keyboard.PressAsync("Control+KeyZ");
            await WaitUntilAsync(() => Index(fake, "Logo") == 0, "Ctrl+Z to send the logo back again", ct);
            await WaitForToolAsync("Send to back", "disabled", ct);
            await WaitForToolAsync("Bring to front", "enabled", ct);

            // Own OBS keeps the TikTok area: the dashed lines, and whether the logo is inside them.
            Assert.True(await Page.EvaluateAsync<bool>(ClickSwitchScript, "Show TikTok area"), "Couldn't turn on “Show TikTok area”.");
            await WaitForAsync("() => !!document.querySelector('.arrange-layer .arrange-safe-zone')", TimeSpan.FromSeconds(10), "the TikTok area on the picture", ct);
            await WaitForAsync("() => (document.querySelector('section.arrange-tools')?.innerText || '').includes('Inside the TikTok area')", TimeSpan.FromSeconds(10), "“Inside the TikTok area”", ct);
        }
        finally
        {
            await StopEmulatingAsync(emulation);
        }
    }

    private async Task OpenStudioAsync(CancellationToken ct)
    {
        await NavigateAsync("/studio");
        await WaitForAsync("() => !!document.querySelector('.studio-layout')", TimeSpan.FromSeconds(60), "the Studio page", ct);
        await WaitForAsync(ItemShownScript, TimeSpan.FromSeconds(90), "the scene to load", ct, "Logo");
        if (await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-overlay-offer", "Not now", false })) Log("Said “Not now” to the overlay offer.");
    }

    /// <summary>Waits until the editor is on this picture and its script has the boxes (it attaches after Blazor draws).</summary>
    private async Task WaitForEditorAsync(string label, CancellationToken ct)
    {
        await WaitForAsync(LayerLabelScript, TimeSpan.FromSeconds(30), $"“{label}”", ct, label);
        await WaitQuietlyAsync("async () => (await (" + MetricsScript + ")()) !== ''", TimeSpan.FromSeconds(10), "the editor's script", ct);
        await Task.Delay(500, ct);
    }

    /// <summary>Scrolls the picture into the middle of the window and says where it is on screen.</summary>
    private async Task<Layer> LayerAsync(CancellationToken ct)
    {
        Assert.True(await Page.EvaluateAsync<bool>(ScrollLayerScript), "The picture editor isn't on the page.");
        await Task.Delay(400, ct);
        var json = await Page.EvaluateAsync<string>(LayerRectScript);
        Assert.False(string.IsNullOrEmpty(json), "The picture editor isn't on the page.");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var layer = new Layer(root.GetProperty("left").GetDouble(), root.GetProperty("top").GetDouble(), root.GetProperty("width").GetDouble(), root.GetProperty("height").GetDouble());
        Log(string.Create(CultureInfo.InvariantCulture, $"The picture is at {layer.Left:0.#},{layer.Top:0.#}, {layer.Width:0.#}x{layer.Height:0.#} on screen ({root.GetProperty("label").GetString()})."));
        return layer;
    }

    /// <summary>
    /// Presses on <paramref name="from"/>, moves a little to start the drag, holds Ctrl if asked, moves to
    /// <paramref name="to"/> in steps, waits, runs <paramref name="whileHeld"/> with the button still down, and lets go.
    /// </summary>
    private async Task DragAsync((float X, float Y) from, (float X, float Y) to, bool ctrl, Func<Task>? whileHeld, CancellationToken ct)
    {
        await Page.Mouse.MoveAsync(from.X, from.Y);
        await Page.Mouse.DownAsync();
        var held = false;
        try
        {
            await Page.Mouse.MoveAsync(from.X + (to.X >= from.X ? 10 : -10), from.Y, new MouseMoveOptions { Steps = 2 });
            if (ctrl)
            {
                await Page.Keyboard.DownAsync("Control");
                held = true;
            }

            await Page.Mouse.MoveAsync(to.X, to.Y, new MouseMoveOptions { Steps = 12 });
            await Task.Delay(300, ct);
            if (whileHeld is not null) await whileHeld();
        }
        finally
        {
            await Page.Mouse.UpAsync();
            if (held) await Page.Keyboard.UpAsync("Control");
        }

        Log(string.Create(CultureInfo.InvariantCulture, $"Dragged from {from.X:0.#},{from.Y:0.#} to {to.X:0.#},{to.Y:0.#}{(ctrl ? " with Ctrl held" : string.Empty)}."));
    }

    private async Task<Box?> BoxAsync(string name, Canvas canvas)
    {
        var json = await Page.EvaluateAsync<string>(BoxScript, new object[] { name, canvas.Width, canvas.Height });
        if (string.IsNullOrEmpty(json)) return null;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new Box(
            root.GetProperty("id").GetInt32(),
            root.GetProperty("x").GetDouble(),
            root.GetProperty("y").GetDouble(),
            root.GetProperty("width").GetDouble(),
            root.GetProperty("height").GetDouble(),
            root.GetProperty("pressed").GetBoolean(),
            root.GetProperty("label").GetString() ?? string.Empty);
    }

    private async Task<Box> WaitForBoxAsync(string name, Canvas canvas, string what, Func<Box, bool> done, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        Box? last = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                last = await BoxAsync(name, canvas);
                if (last is not null && done(last))
                {
                    Log($"Saw {what}: {last}.");
                    return last;
                }
            }
            catch (PlaywrightException)
            {
            }

            if (watch.Elapsed > TimeSpan.FromSeconds(20))
            {
                throw new TimeoutException($"Timed out waiting for {what}. Last seen: {(last is null ? "no box" : last.ToString())}.\n{AppLogTail(15)}");
            }

            await Task.Delay(200, ct);
        }
    }

    private async Task ClickToolAsync(string text, CancellationToken ct)
    {
        await WaitForToolAsync(text, "enabled", ct);
        Assert.True(await Page.EvaluateAsync<bool>(ClickToolScript, text), $"Couldn't use “{text}”.");
        Log($"Used “{text}”.");
    }

    private Task WaitForToolAsync(string text, string state, CancellationToken ct) =>
        WaitForAsync("([text, state]) => (" + ToolStateScript + ")(text) === state", TimeSpan.FromSeconds(15), $"“{text}” to be {state}", ct, new object[] { text, state });

    private async Task CheckNoObsAsync(string where)
    {
        var says = await Page.EvaluateAsync<string>(SaysObsScript);
        Assert.True(says.Length == 0, $"With the built-in engine, nothing on {where} should say “OBS”, but this does: {says}");
    }

    /// <summary>Waits until .NET has heard back about every move (the editor holds no boxes), so the next key acts on the new place.</summary>
    private async Task SettledAsync(CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            var metrics = await MetricsAsync();
            if (metrics is null)
            {
                await Task.Delay(2000, ct);
                return;
            }

            if (metrics.Value.Held == 0 && !metrics.Value.Dragging) break;
            await Task.Delay(100, ct);
        }

        await Task.Delay(400, ct);
    }

    private async Task<(int Commits, bool Dragging, int Held, int Frames, double P50, double P95, double Max)?> MetricsAsync()
    {
        var json = await Page.EvaluateAsync<string>(MetricsScript);
        if (string.IsNullOrEmpty(json)) return null;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var frames = root.GetProperty("frames");
        return (root.GetProperty("commits").GetInt32(), root.GetProperty("dragging").GetBoolean(), root.GetProperty("held").GetInt32(),
            frames.GetProperty("count").GetInt32(), frames.GetProperty("p50").GetDouble(), frames.GetProperty("p95").GetDouble(), frames.GetProperty("max").GetDouble());
    }

    private async Task LogMetricsAsync(string when)
    {
        var metrics = await MetricsAsync();
        Log(metrics is not { } m
            ? $"{when}: the editor's numbers aren't available."
            : string.Create(CultureInfo.InvariantCulture, $"{when}: {m.Commits} updates sent to .NET so far; the last drag drew {m.Frames} frames, {m.P50:0.0} ms apart typically (95% within {m.P95:0.0} ms, slowest {m.Max:0.0} ms)."));
    }

    /// <summary>
    /// Takes the logo once around a circle that starts and ends where it is, the mouse moving every <see cref="MoveMs"/>,
    /// and reads the editor's numbers for that drag once .NET has caught up.
    /// </summary>
    private async Task<DragTimes> DragAroundAsync(Layer layer, CancellationToken ct)
    {
        var start = await BoxAsync("Logo", Twitch) ?? throw new InvalidOperationException("The logo isn't on the picture.");
        var before = await MetricsAsync() ?? throw new InvalidOperationException("The editor's numbers aren't available.");
        var from = layer.ToScreen(Twitch, start.CenterX, start.CenterY);
        var moves = 0;
        var away = 0.0;
        var turn = new Stopwatch();
        await Page.Mouse.MoveAsync(from.X, from.Y);
        await Page.Mouse.DownAsync();
        try
        {
            await Page.Mouse.MoveAsync(from.X + 10, from.Y, new MouseMoveOptions { Steps = 2 });
            using var resolution = LayoutEditorPerfTests.TimerResolution.Raise();
            var halfway = false;
            long tick = 0;
            turn.Start();
            while (turn.Elapsed < DragTurn)
            {
                var angle = 2 * Math.PI * turn.Elapsed.TotalSeconds / DragTurn.TotalSeconds;
                var (x, y) = layer.ToScreen(Twitch, start.CenterX + (DragRadius * Math.Sin(angle)), start.CenterY - (DragRadius * (1 - Math.Cos(angle))));
                await Page.Mouse.MoveAsync(x, y);
                moves++;
                if (!halfway && angle >= Math.PI)
                {
                    halfway = true;
                    if (await BoxAsync("Logo", Twitch) is { } box) away = Math.Abs(box.Y - start.Y);
                }

                var elapsed = turn.Elapsed.TotalMilliseconds;
                tick = Math.Max(tick + 1, (long)Math.Ceiling(elapsed / MoveMs));
                var wait = (tick * MoveMs) - elapsed;
                if (wait >= 1) await Task.Delay(TimeSpan.FromMilliseconds(wait), ct);
            }

            turn.Stop();
        }
        finally
        {
            await Page.Mouse.UpAsync();
        }

        await SettledAsync(ct);
        var after = await MetricsAsync() ?? throw new InvalidOperationException("The editor's numbers aren't available.");
        return new DragTimes(moves, turn.Elapsed.TotalSeconds, after.Commits - before.Commits, after.Frames, after.P50, after.P95, after.Max, away);
    }

    /// <summary>Stream Studio's processor time (all its processes), the whole graphics card, and the live picture's counts while <paramref name="body"/> runs.</summary>
    private async Task<Phase> MeasureAppPhaseAsync(string name, Func<Task> body)
    {
        var start = await PictureCountsAsync();
        var cpu = AppCpuTime;
        var watch = Stopwatch.StartNew();
        using var gpu = GameCaptureE2ETests.GpuSampler.Start();
        await body();
        var seconds = watch.Elapsed.TotalSeconds;
        var used = AppCpuTime - cpu;
        var (gpuAverage, gpuMax) = gpu.Stop();
        var end = await PictureCountsAsync();
        return new Phase(name, seconds, used.TotalSeconds / seconds, gpuAverage, gpuMax, start, end);
    }

    /// <summary>
    /// Waits (up to 40 seconds) until the live picture's counters, which start again every 30 seconds, have at least
    /// <paramref name="needed"/> to go, so a measurement never spans a restart.
    /// </summary>
    private async Task WaitForFreshPictureCountsAsync(TimeSpan needed, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(40))
        {
            if (await PictureCountsAsync() is not { } counts || counts.Seconds < PictureCountSeconds - needed.TotalSeconds) return;
            await Task.Delay(250, ct);
        }
    }

    private async Task<PictureCounts?> PictureCountsAsync()
    {
        var json = await Page.EvaluateAsync<string>(PictureCountsScript);
        if (string.IsNullOrEmpty(json)) return null;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new PictureCounts(
            Stopwatch.GetTimestamp(),
            root.GetProperty("drawn").GetInt64(),
            root.GetProperty("skipped").GetInt64(),
            root.GetProperty("torn").GetInt64(),
            root.GetProperty("seconds").GetDouble(),
            root.GetProperty("fps").GetDouble(),
            root.GetProperty("width").GetInt32(),
            root.GetProperty("height").GetInt32());
    }

    private async Task<PageSize> PageSizeAsync()
    {
        using var document = JsonDocument.Parse(await Page.EvaluateAsync<string>(PageSizeScript));
        var root = document.RootElement;
        return new PageSize(
            root.GetProperty("width").GetDouble(),
            root.GetProperty("height").GetDouble(),
            root.GetProperty("ratio").GetDouble(),
            root.GetProperty("screenWidth").GetDouble(),
            root.GetProperty("screenHeight").GetDouble());
    }

    /// <summary>Makes the page act as if it has focus, at the window's own size; <see cref="StudioAppTestBase.StopEmulatingAsync"/> undoes it.</summary>
    private async Task<ICDPSession> FocusAsync()
    {
        var session = await Page.Context.NewCDPSessionAsync(Page);
        await session.SendAsync("Emulation.setFocusEmulationEnabled", new Dictionary<string, object> { ["enabled"] = true });
        return session;
    }

    private static async Task WaitUntilAsync(Func<bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException($"Timed out waiting for {what}.");
            await Task.Delay(200, ct);
        }
    }

    private static bool Close(double actual, double expected, double tolerance = Tolerance) => Math.Abs(actual - expected) <= tolerance;

    private static string Whole(double? value) => value is { } v ? v.ToString("0", CultureInfo.InvariantCulture) : "?";

    private static FakeObsServer.FakeSceneItem Item(FakeObsServer fake, string name) => fake.Scenes[0].Items.First(i => i.SourceName == name);

    private static double PositionX(FakeObsServer fake, string name)
    {
        var x = double.NaN;
        fake.ChangeQuietly(() => x = double.Parse(Item(fake, name).Transform["positionX"]!.ToJsonString(), CultureInfo.InvariantCulture));
        return x;
    }

    private static int Alignment(FakeObsServer fake, string name)
    {
        var alignment = -1;
        fake.ChangeQuietly(() => alignment = int.Parse(Item(fake, name).Transform["alignment"]!.ToJsonString(), CultureInfo.InvariantCulture));
        return alignment;
    }

    private static int Index(FakeObsServer fake, string name)
    {
        var index = -1;
        fake.ChangeQuietly(() => index = Item(fake, name).Index);
        return index;
    }

    /// <summary>OBS's scene for the own-OBS test: a 128x128 logo at 100,100 at the back, and a sticker at 1500,700 in front of it.</summary>
    private void AddLogoAndSticker(FakeObsServer fake)
    {
        var file = Path.Combine(MediaFolder, "logo.png");
        foreach (var (name, x, y) in new[] { ("Logo", 100, 100), ("Sticker", 1500, 700) })
        {
            fake.AddInput(name, "image_source", new JsonObject { ["file"] = file }, fake.Scenes[0].Name);
            var transform = Item(fake, name).Transform;
            transform["positionX"] = x;
            transform["positionY"] = y;
            transform["sourceWidth"] = 128;
            transform["sourceHeight"] = 128;
        }
    }

    /// <summary>
    /// The built-in engine's scene: a locked background, a 128x128 sticker at 80,80 and the same picture as a 256x256
    /// logo at 400,620 in front (items are listed back to front).
    /// </summary>
    private JsonObject Collection()
    {
        static JsonObject SceneItem(string source, int id, double x, double y, double scale, bool locked = false) => new()
        {
            ["name"] = source,
            ["id"] = id,
            ["visible"] = true,
            ["locked"] = locked,
            ["pos"] = new JsonObject { ["x"] = x, ["y"] = y },
            ["scale"] = new JsonObject { ["x"] = scale, ["y"] = scale },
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

        var file = Path.Combine(MediaFolder, "logo.png");
        var scene = Source("scene", "scene", "Just chatting", new JsonObject
        {
            ["id_counter"] = 3,
            ["custom_size"] = false,
            ["items"] = new JsonArray(SceneItem("Background", 1, 0, 0, 1, locked: true), SceneItem("Sticker", 2, 80, 80, 1), SceneItem("Logo", 3, 400, 620, 2)),
        });
        return new JsonObject
        {
            ["name"] = "Stream Studio",
            ["current_scene"] = "Just chatting",
            ["current_program_scene"] = "Just chatting",
            ["current_transition"] = "Fade",
            ["transition_duration"] = 300,
            ["scene_order"] = new JsonArray(new JsonObject { ["name"] = "Just chatting" }),
            ["groups"] = new JsonArray(),
            ["sources"] = new JsonArray(
                Source("color_source", "color_source_v3", "Background", new JsonObject { ["color"] = 0xFF401C24L, ["width"] = 1920, ["height"] = 1080 }),
                Source("image_source", "image_source", "Sticker", new JsonObject { ["file"] = file }),
                Source("image_source", "image_source", "Logo", new JsonObject { ["file"] = file }),
                scene),
        };
    }

    private readonly record struct Canvas(int Width, int Height);

    /// <summary>Where the picture is on screen. Like obs-arrange.js, one scale (from the width) works for both directions.</summary>
    private readonly record struct Layer(double Left, double Top, double Width, double Height)
    {
        public (float X, float Y) ToScreen(Canvas canvas, double x, double y) =>
            ((float)(Left + x * Width / canvas.Width), (float)(Top + y * Width / canvas.Width));
    }

    private sealed record Box(int Id, double X, double Y, double Width, double Height, bool Pressed, string Label)
    {
        public double CenterX => X + Width / 2;

        public double CenterY => Y + Height / 2;

        public override string ToString() =>
            string.Create(CultureInfo.InvariantCulture, $"#{Id} at {X:0.##},{Y:0.##} {Width:0.##}x{Height:0.##}{(Pressed ? ", selected" : string.Empty)} ({Label})");
    }

    /// <summary>The page's and the screen's sizes in page pixels, and how many screen pixels each page pixel is.</summary>
    private sealed record PageSize(double Width, double Height, double Ratio, double ScreenWidth, double ScreenHeight);

    /// <summary>The live picture's counters at one moment (they count from the last restart, every 30 seconds).</summary>
    private sealed record PictureCounts(long At, long Drawn, long Skipped, long Torn, double Seconds, double Fps, int Width, int Height);

    /// <summary>One stretch of the measurement: Stream Studio's processor use (all its processes), the whole graphics card, and the live picture.</summary>
    private sealed record Phase(string Name, double Seconds, double Cores, double? GpuAverage, double? GpuMax, PictureCounts? Start, PictureCounts? End)
    {
        public string Describe()
        {
            string picture;
            if (Start is null || End is null)
            {
                picture = "the live picture's counters weren't available";
            }
            else if (End.Drawn >= Start.Drawn && End.Seconds >= Start.Seconds)
            {
                var seconds = Stopwatch.GetElapsedTime(Start.At, End.At).TotalSeconds;
                picture = string.Create(CultureInfo.InvariantCulture, $"the live picture drew {(End.Drawn - Start.Drawn) / seconds:0.0} fps ({End.Skipped - Start.Skipped} skipped, {End.Torn - Start.Torn} torn)");
            }
            else
            {
                picture = string.Create(CultureInfo.InvariantCulture, $"the live picture drew {End.Fps:0.0} fps (since its counters restarted)");
            }

            return string.Create(CultureInfo.InvariantCulture, $"{Name}, {Seconds:0.0} s: Stream Studio used {Cores * 100 / Environment.ProcessorCount:0.00} % of the PC ({Cores:0.00} of a core: page, engine and relay together); graphics card {Whole(GpuAverage)} % on average, {Whole(GpuMax)} % at most (the whole card); {picture}.");
        }
    }

    /// <summary>One drag: the mouse moves sent, and obs-arrange.js's numbers for it (frame times, and how often it told .NET).</summary>
    private sealed record DragTimes(int Moves, double Seconds, int Commits, int Frames, double P50, double P95, double Max, double Away)
    {
        public string Describe(int number) => string.Create(CultureInfo.InvariantCulture,
            $"Drag {number}: {Moves} mouse moves in {Seconds:0.0} s ({Moves / Seconds:0} a second); the page drew {Frames} frames, typically {P50:0.0} ms apart, 95% within {P95:0.0} ms, slowest {Max:0.0} ms; it told .NET {Commits} times ({Commits / Seconds:0.0} a second).");
    }
}
