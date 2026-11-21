using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StreamStudio.Core;
using StreamStudio.Core.Presentation.Camera;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end test of the camera window (0.14.0), in the real, built app on the test's hidden desktop (see
/// <see cref="StudioAppTestBase"/>). The test's cameras are stood in for, so the window shows everything viewers see: a
/// green scene with a pink quarter in its top-left corner, which the test looks for in the window's own pixels, both as
/// the window draws itself and as window capture in OBS and TikTok LIVE Studio copies it (only noted, since Windows may
/// not copy windows on a desktop nobody is looking at). It checks popping the window out and closing it from the Camera
/// window page; that window capture can list and show it (a normal window with a title, not minimized, hidden or left
/// out of captures); where it opens; that it's black while it has nothing to show; that its picture is the right way
/// up, the right colours and fills it, with black bars only where the shapes differ; Bring to front; how hard Stream
/// Studio works while it shows the picture; the Small size; that it opens again where she left it; that it can't be
/// minimized; its X; and that it opens again at start where she left it when it was open as Stream Studio quit.
/// </summary>
public sealed class CameraWindowE2ETests : StudioAppTestBase
{
    private const string WindowClass = "StreamStudioCameraWindow";
    private const string MainWindowTitle = "Stream Studio";
    private const string SkipReason = "Set STREAMSTUDIO_INTEGRATION=1 to test the camera window in the real app.";

    /// <summary>The scene's colours, as color_source keeps them (0xAABBGGRR).</summary>
    private const long BackgroundColour = 0xFF40A020L;
    private const long CornerColour = 0xFF7828C8L;

    /// <summary>How far a pixel may be from the scene's colours, for the engine's colour rounding.</summary>
    private const int ColourSlack = 12;

    /// <summary>Pixels left out at the picture's edges, which may be blended with the black around it.</summary>
    private const int Margin = 4;

    /// <summary>Every 7th pixel each way is looked at.</summary>
    private const int Step = 7;

    private const int CanvasWidth = 1920;
    private const int CanvasHeight = 1080;

    /// <summary>A window whose picture area isn't 16:9 (640x370 at 100% scaling), so the picture has black bars.</summary>
    private const int SavedWidth = 656;
    private const int SavedHeight = 409;

    private const string StoppedDrawingLine = "The camera window closed; the video engine stopped drawing it.";
    private const string ShowedPattern = @"It showed (\d+) pictures";

    /// <summary>What the Camera window page says about the window.</summary>
    private const string StatusScript = """
        () => (document.querySelector('p.camera-status span:last-child')?.textContent || '').replace(/\s+/g, ' ').trim()
        """;

    /// <summary>Picks what the window shows, by its label.</summary>
    private const string PickScript = """
        label => {
            for (const choice of document.querySelectorAll('label.ss-check')) {
                const input = choice.querySelector('input[type=radio][name=camera-window-shows]');
                if (!input || (choice.textContent || '').replace(/\s+/g, ' ').trim() !== label) continue;
                input.click();
                return true;
            }
            return false;
        }
        """;

    private const string PickedScript = """
        label => [...document.querySelectorAll('label.ss-check')].some(choice => {
            const input = choice.querySelector('input[type=radio][name=camera-window-shows]');
            return !!input && input.checked && (choice.textContent || '').replace(/\s+/g, ' ').trim() === label;
        })
        """;

    private const string ButtonShownScript = """
        ([scope, text]) => {
            const root = scope ? document.querySelector(scope) : document;
            if (!root) return false;
            return [...root.querySelectorAll('fluent-button, button')].some(el => {
                if ((el.textContent || '').replace(/\s+/g, ' ').trim() !== text) return false;
                const box = el.getBoundingClientRect();
                return box.width > 0 && box.height > 0;
            });
        }
        """;

    /// <summary>The layout's “Something went wrong on this page.”</summary>
    private const string ErrorPageScript = "() => !!document.querySelector('section.page-error')";

    private static readonly Rgb Background = FromObs(BackgroundColour);
    private static readonly Rgb Corner = FromObs(CornerColour);

    protected override string RootPrefix => "ss0140-camera-window-e2e-";

    /// <summary>Each test copy of Stream Studio is closed within two and a half minutes of starting: a slower test is ended and fails.</summary>
    protected override TimeSpan? AppTimeLimit => TimeSpan.FromSeconds(150);

    [Fact(Timeout = 600000)]
    public async Task PopsOutEverythingViewersSeeForTikTokLiveStudio()
    {
        await RunAppAsync(SkipReason, () => Prepare(), PopOutAsync, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 600000)]
    public async Task OpensAgainWhereSheLeftItWhenItWasOpenAsStreamStudioQuit()
    {
        E2ENative.Box main = default;
        await RunAppAsync(SkipReason, () =>
        {
            main = E2ENative.InScreenPixels(E2ENative.MainScreen);
            Assert.True(main.Width > 0 && main.Height > 0, "Couldn't read the main screen.");
            Prepare(s =>
            {
                s.CameraWindow.Open = true;
                s.CameraWindow.WholePicture = true;
                s.CameraWindow.Placement = new WindowPlacement { Left = main.Left + 100, Top = main.Top + 100, Width = SavedWidth, Height = SavedHeight };
            });
        }, ct => OpensAgainAsync(main, ct), TestContext.Current.CancellationToken);
    }

    private async Task PopOutAsync(CancellationToken ct)
    {
        var desktop = Desktop;

        // The Camera window page, below Studio. The test's scene has no camera, so the page says so.
        await NavigateAsync("/camera-window");
        await WaitForStatusAsync(CameraWindowPresenter.NoCamera, TimeSpan.FromSeconds(45), ct);
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the “Pop out camera window” button", ct, new object?[] { ".camera-actions", CameraWindowPresenter.PopOutLabel });
        Assert.Empty(await CameraWindowsAsync());

        // Pop out.
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".camera-actions", CameraWindowPresenter.PopOutLabel, false }), "Couldn't press “Pop out camera window”.");
        var handle = await WaitForCameraWindowAsync(TimeSpan.FromSeconds(20), ct);
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the “Close camera window” button", ct, new object?[] { ".camera-actions", CameraWindowPresenter.CloseLabel });
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the “Bring to front” button", ct, new object?[] { ".camera-actions", CameraWindowPresenter.BringToFrontLabel });
        var opened = await ReadCameraWindowAsync(handle);
        Log($"The camera window opened: {opened}.");
        AssertCapturable(opened);
        Assert.True(opened.Screen.Contains(opened.Box), $"The camera window ({opened.Box}) should be all on its screen ({opened.Screen}).");
        Assert.Equal(opened.Main, opened.Screen);
        var spot = DefaultSpot(opened);
        Assert.True(
            Near(opened.Box.Left, spot.Left) && Near(opened.Box.Top, spot.Top) && Near(opened.Box.Width, spot.Width) && Near(opened.Box.Height, spot.Height),
            $"The camera window ({opened.Box}) should open in the middle of the main screen, {spot.Width}x{spot.Height} at ({spot.Left},{spot.Top}).");
        await WaitForSettingsAsync(s => s.CameraWindow.Open, "the camera window to be remembered as open", ct);
        await WaitForLogAsync(text => text.Contains("Shared the camera window's memory with the video engine.", StringComparison.Ordinal), "the camera window's memory to be shared with the video engine", ct);

        // Black, since there's no camera to show yet.
        var dark = await ReadPictureAsync(handle, E2ENative.PictureWay.Print);
        Assert.True(dark.Pixels is not null, "Couldn't get the camera window's picture.");
        SaveShot("camera-window-black", dark);
        Assert.True(BlackShare(dark) >= 0.99, $"With nothing to show, the camera window should be black, but only {BlackShare(dark):P1} of it is.");
        var darkCopy = await ReadPictureAsync(handle, E2ENative.PictureWay.Copy);
        Log(darkCopy.Pixels is null
            ? "With nothing to show, the camera window is black; Windows couldn't copy it as window capture does on the hidden desktop."
            : $"With nothing to show, the camera window is black; copied as window capture does, {BlackShare(darkCopy):P1} of it is.");

        // Everything viewers see.
        Assert.True(await Page.EvaluateAsync<bool>(PickScript, CameraWindowPresenter.WholePictureLabel), $"Couldn't pick “{CameraWindowPresenter.WholePictureLabel}”.");
        await WaitForStatusAsync(CameraWindowPresenter.ShowingWholePicture, TimeSpan.FromSeconds(30), ct);
        await WaitForAsync(PickedScript, TimeSpan.FromSeconds(10), $"“{CameraWindowPresenter.WholePictureLabel}” to be picked", ct, CameraWindowPresenter.WholePictureLabel);
        await WaitForSettingsAsync(s => s.CameraWindow.WholePicture, "the camera window to be remembered as showing everything viewers see", ct);
        await WaitForLogAsync(text => text.Contains("The camera window shows everything viewers see now.", StringComparison.Ordinal), "the log to say the camera window shows everything viewers see", ct);
        var whole = await WaitForSceneAsync(handle, "camera-window-whole-picture", ct);
        Log($"The camera window shows everything viewers see: {whole}.");

        await BringsToFrontAsync(handle, ct);

        // Stream Studio is still busy starting up for a few seconds; let that pass so the picture is what's measured.
        await Task.Delay(TimeSpan.FromSeconds(5), ct);
        var usage = await MeasureAsync(TimeSpan.FromSeconds(5), ct);
        Log($"Showing everything viewers see at {whole.Width}x{whole.Height}, Stream Studio's own process used {usage}.");
        Assert.True(usage.CorePercent < 50, $"Showing the picture should be light work, but Stream Studio used {usage}.");

        // Small: a 640-pixel-wide picture, in the same spot.
        var before = await ReadCameraWindowAsync(handle);
        var small = CameraWindowPresenter.Sizes[0];
        var smallHeight = small.Width * 9 / 16.0;
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".camera-sizes", small.Label, false }), $"Couldn't press “{small.Label}”.");
        var resized = await WaitForWindowAsync(handle, w => Near(w.ClientWidth, small.Width) && Near(w.ClientHeight, smallHeight), $"a {small.Width}x{smallHeight} picture area", ct);
        Log($"“{small.Label}” made the camera window {resized}.");
        Assert.True(
            Math.Abs(resized.Box.CentreX - before.Box.CentreX) <= 2 && Math.Abs(resized.Box.CentreY - before.Box.CentreY) <= 2,
            $"“{small.Label}” should keep the camera window's middle where it was ({before.Box} became {resized.Box}).");
        await WaitForSettingsAsync(
            s => s.CameraWindow.Placement is { } p && Near(resized.Box.Left, p.Left) && Near(resized.Box.Top, p.Top) && Near(resized.Box.Width, p.Width) && Near(resized.Box.Height, p.Height),
            "the camera window's new size to be remembered", ct);
        var shownSmall = await WaitForSceneAsync(handle, "camera-window-small", ct);
        Log($"At “{small.Label}”, it shows: {shownSmall}.");

        // The page closes it.
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".camera-actions", CameraWindowPresenter.CloseLabel, false }), "Couldn't press “Close camera window”.");
        await WaitForNoCameraWindowAsync(ct);
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the “Pop out camera window” button again", ct, new object?[] { ".camera-actions", CameraWindowPresenter.PopOutLabel });
        var closed = await WaitForSettingsAsync(s => !s.CameraWindow.Open, "the camera window to be remembered as closed", ct);
        await WaitForStatusAsync(CameraWindowPresenter.Closed, TimeSpan.FromSeconds(10), ct);
        var saved = closed.CameraWindow.Placement ?? throw new InvalidOperationException("The camera window's spot should be remembered.");
        Log("The Camera window page closed the camera window.");

        // Popped out again, it's where she left it, still showing everything viewers see.
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".camera-actions", CameraWindowPresenter.PopOutLabel, false }), "Couldn't press “Pop out camera window” again.");
        handle = await WaitForCameraWindowAsync(TimeSpan.FromSeconds(20), ct);
        var again = await ReadCameraWindowAsync(handle);
        Log($"The camera window opened again: {again}.");
        AssertCapturable(again);
        Assert.True(
            Near(again.Box.Left, saved.Left) && Near(again.Box.Top, saved.Top) && Near(again.Box.Width, saved.Width) && Near(again.Box.Height, saved.Height),
            $"The camera window ({again.Box}) should open again where she left it, {saved.Width}x{saved.Height} at ({saved.Left},{saved.Top}).");
        await WaitForStatusAsync(CameraWindowPresenter.ShowingWholePicture, TimeSpan.FromSeconds(30), ct);
        await WaitForAsync(PickedScript, TimeSpan.FromSeconds(10), $"“{CameraWindowPresenter.WholePictureLabel}” to be picked", ct, CameraWindowPresenter.WholePictureLabel);
        var shownAgain = await WaitForSceneAsync(handle, "camera-window-again", ct);
        Log($"Opened again, it shows: {shownAgain}.");

        // Minimized, window capture would show nothing, so it doesn't minimize.
        Assert.True(await desktop.RunAsync(() => E2ENative.PostMessageW(handle, E2ENative.WmSysCommand, E2ENative.ScMinimize, 0)), "Couldn't ask the camera window to minimize.");
        await Task.Delay(500, ct);
        var unminimized = await ReadCameraWindowAsync(handle);
        Assert.False(unminimized.Minimized, "The camera window shouldn't minimize: window capture shows nothing then.");
        Assert.True(unminimized.Visible, "The camera window should still be showing.");
        Log("Asked to minimize, the camera window stayed as it was.");

        // Its X closes it, and it's remembered as closed.
        Assert.True(await desktop.RunAsync(() => E2ENative.PostMessageW(handle, E2ENative.WmSysCommand, E2ENative.ScClose, 0)), "Couldn't press the camera window's X.");
        await WaitForNoCameraWindowAsync(ct);
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(10), "the “Pop out camera window” button after the X", ct, new object?[] { ".camera-actions", CameraWindowPresenter.PopOutLabel });
        await WaitForSettingsAsync(s => !s.CameraWindow.Open, "the camera window to be remembered as closed after its X", ct);
        Log("The camera window's X closed it.");

        // The log says what it did, and nothing went wrong.
        var log = await WaitForLogAsync(
            text => Regex.Count(text, ShowedPattern) >= 2 && Regex.Count(text, Regex.Escape(StoppedDrawingLine)) >= 2,
            "the camera window's last lines in the log", ct);
        Assert.Equal(2, Regex.Count(log, Regex.Escape("Camera window opened.")));
        var showed = Regex.Matches(log, ShowedPattern).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(2, showed.Length);
        Assert.True(showed[0] >= 10, $"The first camera window should have shown many pictures, not {showed[0]}.");
        Assert.True(showed[1] >= 1, "The second camera window should have shown pictures.");
        Assert.DoesNotContain("closed by Windows", log, StringComparison.Ordinal);
        Assert.DoesNotContain("without being asked", log, StringComparison.Ordinal);
        Assert.Empty(Problems(log));
        foreach (var line in FeedLines(log))
        {
            Log($"The video engine says: {line}");
        }

        Log($"The camera windows showed {showed[0]} and {showed[1]} pictures.");
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), "“Something went wrong on this page.” is showing.\n" + AppLogTail(15));
        Assert.Empty(PageErrors());
        Log($"Stream Studio and everything it started used {AppCpuTime.TotalSeconds:0.0} s of processor time in all.");
        LogRunTime();
    }

    private async Task OpensAgainAsync(E2ENative.Box main, CancellationToken ct)
    {
        // It was open, showing everything viewers see, when Stream Studio last quit: it opens again at start, where she left it.
        var handle = await WaitForCameraWindowAsync(TimeSpan.FromSeconds(60), ct);
        var window = await ReadCameraWindowAsync(handle);
        Log($"The camera window opened at start: {window}.");
        AssertCapturable(window);
        Assert.True(
            Near(window.Box.Left, main.Left + 100) && Near(window.Box.Top, main.Top + 100) && Near(window.Box.Width, SavedWidth) && Near(window.Box.Height, SavedHeight),
            $"The camera window ({window.Box}) should open where she left it, {SavedWidth}x{SavedHeight} at ({main.Left + 100},{main.Top + 100}).");

        // The page knows it's open and what it shows.
        await NavigateAsync("/camera-window");
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(30), "the “Close camera window” button", ct, new object?[] { ".camera-actions", CameraWindowPresenter.CloseLabel });
        await WaitForStatusAsync(CameraWindowPresenter.ShowingWholePicture, TimeSpan.FromSeconds(45), ct);
        await WaitForAsync(PickedScript, TimeSpan.FromSeconds(10), $"“{CameraWindowPresenter.WholePictureLabel}” to be picked", ct, CameraWindowPresenter.WholePictureLabel);
        Assert.Equal(handle, Assert.Single(await CameraWindowsAsync()));

        // Its picture area isn't 16:9, so the picture has black bars where the shapes differ.
        var shown = await WaitForSceneAsync(handle, "camera-window-at-start", ct);
        Log($"At start, it shows: {shown}.");

        // Her X quits Stream Studio: the camera window goes too, and is remembered as open for next time.
        LogRunTime();
        await CloseAppAsync(TimeSpan.FromSeconds(30), ct);
        var settings = ReadSettings();
        Assert.True(settings.CameraWindow.Open, "The camera window was open when Stream Studio quit, so it should open again next time.");
        Assert.True(settings.CameraWindow.WholePicture, "The camera window should still show everything viewers see next time.");
        var log = AppLogText();
        Assert.Contains("Camera window opened.", log, StringComparison.Ordinal);
        Assert.Contains("Camera window closed because Stream Studio is quitting. It opens again next time.", log, StringComparison.Ordinal);
        Assert.DoesNotContain("closed by Windows", log, StringComparison.Ordinal);
        Assert.DoesNotContain("without being asked", log, StringComparison.Ordinal);
        Assert.Empty(Problems(log));
        Assert.Empty(PageErrors());
        foreach (var line in FeedLines(log))
        {
            Log($"The video engine says: {line}");
        }

        Log("Stream Studio quit; the camera window went with it and is remembered as open.");
    }

    /// <summary>
    /// Bring to front: with Stream Studio's main window moved over the camera window's middle and in front, as when she
    /// clicks the main window, the button puts the camera window back in front. Only checked when Windows lets the test
    /// put the main window in front on the hidden desktop.
    /// </summary>
    private async Task BringsToFrontAsync(nint handle, CancellationToken ct)
    {
        var desktop = Desktop;
        var main = await MainWindowAsync();
        if (main == 0)
        {
            Log("Couldn't find Stream Studio's main window, so Bring to front wasn't checked.");
            return;
        }

        var box = (await ReadCameraWindowAsync(handle)).Box;
        Task<nint> AtMiddleAsync() => desktop.RunAsync(() => E2ENative.InScreenPixels(() => E2ENative.RootOf(E2ENative.WindowAt(box.CentreX, box.CentreY))));
        async Task<bool> AtMiddleSoonAsync(nint window, TimeSpan wait)
        {
            var watch = Stopwatch.StartNew();
            while (await AtMiddleAsync() != window)
            {
                if (watch.Elapsed >= wait)
                {
                    return false;
                }

                await Task.Delay(100, ct);
            }

            return true;
        }

        var (moved, mainBox) = await desktop.RunAsync(() => E2ENative.InScreenPixels(() =>
        {
            var now = E2ENative.WindowBox(main);
            return (E2ENative.MoveWindow(main, box.CentreX - (now.Width / 2), box.CentreY - (now.Height / 2)), E2ENative.WindowBox(main));
        }));

        // Windows ignores a plain "put in front" unless the window's app is allowed to come to the front, which Stream
        // Studio isn't on the hidden desktop; being always on top for a moment still lifts the main window.
        var lifted = await desktop.RunAsync(() => E2ENative.LiftToFront(main));
        if (!await AtMiddleSoonAsync(main, TimeSpan.FromSeconds(3)))
        {
            var atMiddle = await AtMiddleAsync();
            var (order, owners) = await desktop.RunAsync(() => (desktop.Windows().ToList(), E2ENative.InputOwnersOf(main)));
            Log($"With the main window ({mainBox}) {(moved ? "moved over the camera window" : "not moved: Windows said no")} and lifted in front ({(lifted ? "Windows said yes" : "Windows said no")}), a click on the camera window's middle ({box.CentreX},{box.CentreY}) still went to {Named(atMiddle)}, so Bring to front wasn't checked. From the front, the camera window is number {order.IndexOf(handle) + 1} and the main window number {order.IndexOf(main) + 1} of {order.Count}; the foreground window is {Named(owners.Foreground)} and the main window's thread has {Named(owners.Active)} active.");
            return;
        }

        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".camera-actions", CameraWindowPresenter.BringToFrontLabel, false }), "Couldn't press “Bring to front”.");
        Assert.True(
            await AtMiddleSoonAsync(handle, TimeSpan.FromSeconds(5)),
            $"“Bring to front” should put the camera window in front of the main window, but a click on its middle goes to {Named(await AtMiddleAsync())}.\n{AppLogTail(15)}");
        Log($"With the main window ({mainBox}) lifted in front over the camera window's middle, “Bring to front” put the camera window back in front.");

        string Named(nint window) => window == 0 ? "nothing" : window == handle ? "the camera window" : window == main ? "the main window" : $"“{E2ENative.Title(window)}” ({E2ENative.ClassName(window)})";
    }

    /// <summary>Writes the test's settings and a scene that shows which way up the picture is.</summary>
    private void Prepare(Action<AppSettings>? more = null)
    {
        WriteSettings(more);
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }

    /// <summary>
    /// The engine's scene: green, with a pink quarter in its top-left corner, so a picture that's upside down, mirrored,
    /// cut off or squashed shows. It has no camera.
    /// </summary>
    private static JsonObject Collection() => new()
    {
        ["name"] = "Stream Studio",
        ["current_scene"] = "Just chatting",
        ["current_program_scene"] = "Just chatting",
        ["current_transition"] = "Fade",
        ["transition_duration"] = 300,
        ["scene_order"] = new JsonArray(new JsonObject { ["name"] = "Just chatting" }),
        ["groups"] = new JsonArray(),
        ["sources"] = new JsonArray(
            ColourSource("Background", BackgroundColour, CanvasWidth, CanvasHeight),
            ColourSource("Corner", CornerColour, CanvasWidth / 2, CanvasHeight / 2),
            new JsonObject
            {
                ["id"] = "scene",
                ["versioned_id"] = "scene",
                ["name"] = "Just chatting",
                ["enabled"] = true,
                ["settings"] = new JsonObject
                {
                    ["id_counter"] = 2,
                    ["custom_size"] = false,
                    ["items"] = new JsonArray(SceneItem("Background", 1, locked: true), SceneItem("Corner", 2, locked: false)),
                },
            }),
    };

    private static JsonObject ColourSource(string name, long colour, int width, int height) => new()
    {
        ["id"] = "color_source",
        ["versioned_id"] = "color_source_v3",
        ["name"] = name,
        ["enabled"] = true,
        ["settings"] = new JsonObject { ["color"] = colour, ["width"] = width, ["height"] = height },
    };

    /// <summary>A scene item in the top-left corner at its own size. Items are listed bottom first.</summary>
    private static JsonObject SceneItem(string name, int id, bool locked) => new()
    {
        ["name"] = name,
        ["id"] = id,
        ["visible"] = true,
        ["locked"] = locked,
        ["pos"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
        ["scale"] = new JsonObject { ["x"] = 1.0, ["y"] = 1.0 },
        ["rot"] = 0.0,
        ["align"] = 5,
        ["bounds_type"] = 0,
        ["bounds_align"] = 0,
        ["bounds"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
    };

    /// <summary>
    /// What window capture in OBS and TikTok LIVE Studio needs to list and show a window: showing, not minimized, not
    /// hidden by the app, a window of its own (not a child or a tool window) with a picture area, and not left out of
    /// captures. And what she needs: its title to pick it by, a title bar to drag, an X and edges to size it, but no
    /// minimize button, and it never stays on top of her game.
    /// </summary>
    private static void AssertCapturable(WindowFacts window)
    {
        Assert.Equal(CameraWindowPresenter.WindowTitle, window.Title);
        Assert.True(window.Visible, "The camera window should be showing.");
        Assert.False(window.Minimized, "The camera window shouldn't be minimized: window capture shows nothing then.");
        Assert.True(window.ClientWidth > 0 && window.ClientHeight > 0, "The camera window should have a picture area.");
        Assert.True((window.Style & E2ENative.WsChild) == 0, "The camera window should be a window of its own.");
        Assert.True((window.Style & E2ENative.WsCaption) == E2ENative.WsCaption, "The camera window should have a title bar to drag it by.");
        Assert.True((window.Style & E2ENative.WsSysMenu) != 0, "The camera window should have an X.");
        Assert.True((window.Style & E2ENative.WsThickFrame) != 0, "The camera window should have edges to size it by.");
        Assert.True((window.Style & E2ENative.WsMinimizeBox) == 0, "The camera window shouldn't have a minimize button: window capture shows nothing while it's minimized.");
        Assert.True((window.Style & E2ENative.WsMaximizeBox) == 0, "The camera window shouldn't have a maximize button.");
        Assert.True((window.ExStyle & E2ENative.WsExToolWindow) == 0, "Window capture doesn't list tool windows.");
        Assert.True((window.ExStyle & E2ENative.WsExTopmost) == 0, "The camera window shouldn't stay on top of her game.");
        Assert.True((window.ExStyle & E2ENative.WsExNoActivate) == 0, "The camera window should be a normal window she can click.");
        Assert.True((window.ExStyle & E2ENative.WsExLayered) == 0, "The camera window shouldn't be see-through.");
        Assert.True((window.ExStyle & E2ENative.WsExTransparent) == 0, "The camera window should take clicks.");
        Assert.False(window.Owned, "The camera window shouldn't belong to the main window, so either can be in front.");
        Assert.True(window.Cloaked is not { } cloaked || (cloaked & E2ENative.CloakedByApp) == 0, "Stream Studio shouldn't hide the camera window.");
        Assert.True(window.Affinity != E2ENative.WdaExcludeFromCapture, "The camera window shouldn't be left out of screen captures.");
    }

    /// <summary>Where it opens when she never moved it: the middle of the main screen, with a 16:9 picture sized for its scaling.</summary>
    private static WindowPlacement DefaultSpot(WindowFacts window) => WindowPlacementMath.CameraWindow(
        null,
        [new ScreenBounds(window.Main.Left, window.Main.Top, window.Main.Width, window.Main.Height)],
        window.Dpi > 0 ? window.Dpi / 96.0 : 1,
        window.Box.Width - window.ClientWidth,
        window.Box.Height - window.ClientHeight);

    private static bool Near(int value, double wanted) => Math.Abs(value - wanted) <= 2;

    /// <summary>
    /// Waits up to 15 s for the window to show the test's scene, and saves what it showed. It's looked at as the window
    /// draws itself and as window capture copies it; either will do, since Windows may not copy windows on the hidden desktop.
    /// </summary>
    private async Task<SceneShown> WaitForSceneAsync(nint handle, string name, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var drawn = await ReadPictureAsync(handle, E2ENative.PictureWay.Print);
            var copied = await ReadPictureAsync(handle, E2ENative.PictureWay.Copy);
            var drawnCheck = CheckScene(drawn);
            var copiedCheck = CheckScene(copied);
            var done = drawnCheck.Shown || copiedCheck.Shown;
            if (done || watch.Elapsed > TimeSpan.FromSeconds(15))
            {
                SaveShot(name + "-drawn", drawn);
                SaveShot(name + "-copied", copied);
                var shown = new SceneShown(drawn.Width, drawn.Height, drawnCheck, copiedCheck);
                Assert.True(done, $"The camera window should show the scene within 15 s, but it shows {shown}.\n{AppLogTail(20)}");
                return shown;
            }

            await Task.Delay(250, ct);
        }
    }

    /// <summary>
    /// Whether <paramref name="picture"/> is the test's scene: the right way up, the right colours, filling the part of
    /// the window a 16:9 picture fits, and black around it. Says what it saw.
    /// </summary>
    private static SceneCheck CheckScene(Picture picture)
    {
        if (picture.Pixels is null)
        {
            return new(false, "nothing (Windows couldn't get it)");
        }

        var box = WindowPlacementMath.CameraPictureBox(CanvasWidth, CanvasHeight, picture.Width, picture.Height);
        if (box.Width <= Margin * 4 || box.Height <= Margin * 4)
        {
            return new(false, $"a picture area of only {picture.Width}x{picture.Height}");
        }

        int corner = 0, background = 0, samples = 0;
        for (var y = box.Top + Margin; y < box.Bottom - Margin; y += Step)
        {
            for (var x = box.Left + Margin; x < box.Right - Margin; x += Step)
            {
                var colour = picture.At(x, y);
                samples++;
                if (colour.IsLike(Corner))
                {
                    corner++;
                }
                else if (colour.IsLike(Background))
                {
                    background++;
                }
            }
        }

        Rgb Quarter(double across, double down) => picture.At(box.Left + (int)(box.Width * across), box.Top + (int)(box.Height * down));
        string Named(Rgb colour) => colour.IsLike(Corner) ? $"pink {colour}" : colour.IsLike(Background) ? $"green {colour}" : colour.ToString();
        var (topLeft, topRight, bottomLeft, bottomRight) = (Quarter(0.25, 0.25), Quarter(0.75, 0.25), Quarter(0.25, 0.75), Quarter(0.75, 0.75));
        var rightWayUp = topLeft.IsLike(Corner) && topRight.IsLike(Background) && bottomLeft.IsLike(Background) && bottomRight.IsLike(Background);
        var hint = rightWayUp ? string.Empty
            : bottomLeft.IsLike(Corner) ? " (upside down)"
            : topRight.IsLike(Corner) ? " (mirrored)"
            : bottomRight.IsLike(Corner) ? " (upside down and mirrored)"
            : string.Empty;

        // The black bars where the window's shape differs from the picture's. The 2 pixels next to the picture may be blended.
        int bars = 0, black = 0;
        for (var y = 0; y < picture.Height; y += 2)
        {
            for (var x = 0; x < picture.Width; x += 2)
            {
                if (x >= box.Left - 2 && x < box.Right + 2 && y >= box.Top - 2 && y < box.Bottom + 2)
                {
                    continue;
                }

                bars++;
                if (picture.At(x, y).IsBlack)
                {
                    black++;
                }
            }
        }

        var cornerShare = (double)corner / samples;
        var backgroundShare = (double)background / samples;
        var barsBlack = bars == 0 || (double)black / bars >= 0.99;
        var shown = rightWayUp
            && cornerShare is >= 0.23 and <= 0.27
            && backgroundShare is >= 0.73 and <= 0.77
            && cornerShare + backgroundShare >= 0.97
            && barsBlack;
        var description = string.Create(
            CultureInfo.InvariantCulture,
            $"{picture.Width}x{picture.Height} with the picture {box.Width}x{box.Height} at ({box.Left},{box.Top}): {cornerShare:P1} pink, {backgroundShare:P1} green; quarters {Named(topLeft)}, {Named(topRight)}, {Named(bottomLeft)}, {Named(bottomRight)}{hint}; {(bars == 0 ? "no bars" : $"bars {(double)black / bars:P1} black")}");
        return new(shown, description);
    }

    private static double BlackShare(Picture picture)
    {
        if (picture.Pixels is null || picture.Width <= 0 || picture.Height <= 0)
        {
            return 0;
        }

        int all = 0, black = 0;
        for (var y = 0; y < picture.Height; y += 2)
        {
            for (var x = 0; x < picture.Width; x += 2)
            {
                all++;
                if (picture.At(x, y).IsBlack)
                {
                    black++;
                }
            }
        }

        return (double)black / all;
    }

    /// <summary>Saves a picture of the window's inside with the test's other pictures.</summary>
    private void SaveShot(string name, Picture picture)
    {
        if (picture.Pixels is not { } bgra)
        {
            return;
        }

        var rgba = new byte[bgra.Length];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            rgba[i] = bgra[i + 2];
            rgba[i + 1] = bgra[i + 1];
            rgba[i + 2] = bgra[i];
            rgba[i + 3] = 255;
        }

        SavePicture(name, picture.Width, picture.Height, rgba);
    }

    /// <summary>The window's inside, as <paramref name="way"/> gets it.</summary>
    private Task<Picture> ReadPictureAsync(nint handle, E2ENative.PictureWay way)
    {
        var desktop = Desktop;
        return desktop.RunAsync(() => E2ENative.InScreenPixels(() =>
        {
            var pixels = E2ENative.ClientPixels(handle, way, out var width, out var height);
            return new Picture(pixels, width, height);
        }));
    }

    /// <summary>
    /// How much of one processor core Stream Studio's own process (not its page, the engine or the relay) used over
    /// <paramref name="duration"/>, and its memory at the end.
    /// </summary>
    private async Task<Usage> MeasureAsync(TimeSpan duration, CancellationToken ct)
    {
        using var app = Process.GetProcessById(AppProcessId);
        app.Refresh();
        var before = app.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        await Task.Delay(duration, ct);
        app.Refresh();
        var used = app.TotalProcessorTime - before;
        return new Usage(used.TotalMilliseconds / watch.Elapsed.TotalMilliseconds * 100, app.WorkingSet64, app.PrivateMemorySize64);
    }

    /// <summary>How long the test's copy of Stream Studio has been running (it's ended at <see cref="AppTimeLimit"/>).</summary>
    private void LogRunTime()
    {
        using var app = Process.GetProcessById(AppProcessId);
        Log($"Stream Studio has been running for {(DateTime.Now - app.StartTime).TotalSeconds:0.0} s.");
    }

    /// <summary>The app's camera windows showing on the hidden desktop (there should never be more than one).</summary>
    private Task<nint[]> CameraWindowsAsync()
    {
        var desktop = Desktop;
        var processId = AppProcessId;
        return desktop.RunAsync(() => desktop.Windows()
            .Where(handle => E2ENative.ProcessIdOf(handle) == processId
                && E2ENative.IsWindowVisible(handle)
                && string.Equals(E2ENative.ClassName(handle), WindowClass, StringComparison.Ordinal))
            .ToArray());
    }

    /// <summary>Stream Studio's main window, or 0.</summary>
    private Task<nint> MainWindowAsync()
    {
        var desktop = Desktop;
        var processId = AppProcessId;
        return desktop.RunAsync(() => desktop.Windows()
            .FirstOrDefault(handle => E2ENative.ProcessIdOf(handle) == processId
                && E2ENative.IsWindowVisible(handle)
                && !E2ENative.HasOwner(handle)
                && string.Equals(E2ENative.Title(handle), MainWindowTitle, StringComparison.Ordinal)
                && E2ENative.ClassName(handle).StartsWith("HwndWrapper[", StringComparison.Ordinal)));
    }

    private async Task<nint> WaitForCameraWindowAsync(TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var windows = await CameraWindowsAsync();
            Assert.True(windows.Length <= 1, $"{windows.Length} camera windows are showing; there should only ever be one.");
            if (windows.Length == 1) return windows[0];
            if (watch.Elapsed > timeout) throw new TimeoutException($"The camera window didn't show within {timeout.TotalSeconds:0} s.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    private async Task WaitForNoCameraWindowAsync(CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while ((await CameraWindowsAsync()).Length > 0)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException($"The camera window didn't close.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>Waits up to 5 s for the window to be as <paramref name="done"/> wants.</summary>
    private async Task<WindowFacts> WaitForWindowAsync(nint handle, Func<WindowFacts, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var window = await ReadCameraWindowAsync(handle);
            if (done(window)) return window;
            if (watch.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException($"Timed out waiting for {what}: the camera window is {window}.\n{AppLogTail(15)}");
            await Task.Delay(100, ct);
        }
    }

    /// <summary>How the window is set up and where it is, in screen pixels.</summary>
    private Task<WindowFacts> ReadCameraWindowAsync(nint handle)
    {
        var desktop = Desktop;
        return desktop.RunAsync(() => E2ENative.InScreenPixels(() =>
        {
            var (width, height) = E2ENative.ClientSize(handle);
            return new WindowFacts(
                E2ENative.Title(handle),
                E2ENative.Style(handle),
                E2ENative.ExStyle(handle),
                E2ENative.HasOwner(handle),
                E2ENative.IsMinimized(handle),
                E2ENative.IsWindowVisible(handle),
                E2ENative.Cloaked(handle),
                E2ENative.DisplayAffinity(handle),
                E2ENative.WindowBox(handle),
                width,
                height,
                E2ENative.ScreenOf(handle),
                E2ENative.MainScreen(),
                E2ENative.ScreenDpiOf(handle));
        }));
    }

    private async Task WaitForStatusAsync(string text, TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var now = string.Empty;
        while (true)
        {
            try
            {
                now = await Page.EvaluateAsync<string>(StatusScript);
                if (string.Equals(now, text, StringComparison.Ordinal)) return;
            }
            catch (Microsoft.Playwright.PlaywrightException)
            {
                // The page is still loading.
            }

            if (watch.Elapsed > timeout) throw new TimeoutException($"The Camera window page should say “{text}” within {timeout.TotalSeconds:0} s, but it says “{now}”.\n{AppLogTail(20)}");
            await Task.Delay(250, ct);
        }
    }

    private AppSettings ReadSettings()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return JsonSerializer.Deserialize<AppSettings>(QuitPathsFixture.ReadShared(Paths.SettingsFile), StudioJson.File)
                    ?? throw new InvalidDataException("settings.json is empty.");
            }
            catch (Exception ex) when (attempt < 30 && ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Stream Studio is saving it right now.
                Thread.Sleep(100);
            }
        }
    }

    private async Task<AppSettings> WaitForSettingsAsync(Func<AppSettings, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var settings = ReadSettings();
            if (done(settings)) return settings;
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException($"Timed out waiting for {what}.\n{AppLogTail(15)}");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>Everything in the app's and the engine's logs.</summary>
    private string AppLogText()
    {
        var logs = new DirectoryInfo(Paths.LogsDir);
        return logs.Exists
            ? string.Join('\n', logs.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => QuitPathsFixture.ReadShared(f.FullName)))
            : string.Empty;
    }

    private async Task<string> WaitForLogAsync(Func<string, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var text = AppLogText();
            if (done(text)) return text;
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException($"Timed out waiting for {what}.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>Warnings and errors about the camera window, from the app and the engine.</summary>
    private static string[] Problems(string log) => log.Split('\n')
        .Where(line => (line.Contains(" WRN ", StringComparison.Ordinal) || line.Contains(" ERR ", StringComparison.Ordinal))
            && (line.Contains("amera window", StringComparison.Ordinal) || line.Contains("camera-window", StringComparison.Ordinal)))
        .Select(line => line.Trim())
        .ToArray();

    /// <summary>The engine's lines about drawing the camera window.</summary>
    private static IEnumerable<string> FeedLines(string log) => log.Split('\n')
        .Select(line => line.Trim())
        .Where(line => line.Contains("Camera window feed ", StringComparison.Ordinal));

    /// <summary>Errors that pages caught, from the app's log (each shows “Something went wrong on this page.”).</summary>
    private string[] PageErrors() => AppLogText().Split('\n')
        .Where(line => line.Contains(" ERR ", StringComparison.Ordinal) && line.Contains("ErrorBoundary", StringComparison.Ordinal))
        .Select(line => line.Trim())
        .ToArray();

    private static Rgb FromObs(long abgr) => new((int)(abgr & 0xFF), (int)((abgr >> 8) & 0xFF), (int)((abgr >> 16) & 0xFF));

    private readonly record struct Rgb(int R, int G, int B)
    {
        public bool IsBlack => R <= 10 && G <= 10 && B <= 10;

        public bool IsLike(Rgb other) =>
            Math.Abs(R - other.R) <= ColourSlack && Math.Abs(G - other.G) <= ColourSlack && Math.Abs(B - other.B) <= ColourSlack;

        public override string ToString() => $"RGB({R},{G},{B})";
    }

    /// <summary>A window's inside as top-down BGRA pixels, or null pixels when Windows couldn't get it.</summary>
    private sealed record Picture(byte[]? Pixels, int Width, int Height)
    {
        public Rgb At(int x, int y)
        {
            var i = ((y * Width) + x) * 4;
            return new Rgb(Pixels![i + 2], Pixels[i + 1], Pixels[i]);
        }
    }

    private sealed record SceneCheck(bool Shown, string Description);

    private sealed record SceneShown(int Width, int Height, SceneCheck Drawn, SceneCheck Copied)
    {
        public override string ToString() =>
            $"drawn by itself, {Drawn.Description}{(Drawn.Shown ? string.Empty : " (not the scene)")}; copied as window capture does, {Copied.Description}{(Copied.Shown ? string.Empty : " (not the scene)")}";
    }

    private sealed record Usage(double CorePercent, long WorkingSet, long PrivateBytes)
    {
        public override string ToString() => string.Create(
            CultureInfo.InvariantCulture,
            $"{CorePercent:0.00}% of one processor core ({CorePercent / Environment.ProcessorCount:0.000}% of the whole PC), {WorkingSet / 1048576.0:0} MB of memory ({PrivateBytes / 1048576.0:0} MB its own)");
    }

    private sealed record WindowFacts(
        string Title,
        long Style,
        long ExStyle,
        bool Owned,
        bool Minimized,
        bool Visible,
        uint? Cloaked,
        uint? Affinity,
        E2ENative.Box Box,
        int ClientWidth,
        int ClientHeight,
        E2ENative.Box Screen,
        E2ENative.Box Main,
        uint Dpi)
    {
        public override string ToString() =>
            $"“{Title}”, {Box} with a {ClientWidth}x{ClientHeight} picture area, on a {Screen.Width}x{Screen.Height} screen at {Dpi} dpi; style 0x{Style:X8}, extended style 0x{ExStyle:X8}, cloaked {(Cloaked is { } c ? $"0x{c:X}" : "unknown")}, display affinity {(Affinity is { } a ? $"0x{a:X}" : "unknown")}";
    }
}
