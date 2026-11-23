using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end checks that every way of quitting Stream Studio closes everything it started, and nothing else.
/// They run the real, built app on a hidden desktop with its own data folder, profile folders and ports, so the
/// installed Stream Studio, her OBS and Streamlabs are never touched. Set STREAMSTUDIO_INTEGRATION=1 and the three
/// tool zips (STREAMSTUDIO_TEST_MEDIAMTX_ZIP, _FFMPEG_ZIP, _OBS_ZIP) to run them.
/// </summary>
public sealed partial class QuitPathsIntegrationTests(QuitPathsFixture fixture) : IClassFixture<QuitPathsFixture>
{
    private static readonly TimeSpan ExitBudget = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LeftoverBudget = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HideBudget = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ScenesTimeout = TimeSpan.FromSeconds(90);
    private static readonly string LivePath = "app/" + QuitPathsFixture.TwitchKey;

    // App.StuckQuitTestVariable: a test copy's stand-in for a window that freezes while quitting.
    private const string StuckQuitVariable = "STREAMSTUDIO_TEST_STUCK_QUIT";

    private const string ScenesReady = "() => document.querySelectorAll('li.scene-tile').length >= 2";
    private const string GoLiveButton = "fluent-button.go-live-button:not([disabled])";
    // Going live asks first; this presses the question's own "Go live" button (inside the dialog, never the page's).
    private const string PressConfirmScript = "() => { for (const d of document.querySelectorAll('fluent-dialog, [role=dialog], [role=alertdialog], dialog')) { for (const b of d.querySelectorAll('fluent-button, button')) { if ((b.textContent || '').trim() === 'Go live' && !b.hasAttribute('disabled')) { b.click(); return true; } } } return false; }";
    private const string StopStreamingShown = "() => [...document.querySelectorAll('fluent-button')].some(b => (b.textContent || '').includes('Stop streaming'))";
    private const string RememberTicked = "() => document.querySelector('.close-choice label.ss-check input[type=checkbox]')?.checked === true";
    private const string NoQuestion = "() => !document.querySelector('.close-choice')";
    private const string QuestionShown = "k => !!document.querySelector('.close-choice[data-close-choice=\"' + k + '\"]')";
    private const string HasFocus = "id => !!document.activeElement?.closest('#' + id)";

    private const string ClickScene = """
        name => {
            const tile = [...document.querySelectorAll('li.scene-tile')].find(li => li.querySelector('.scene-tile-name')?.textContent?.trim() === name);
            const button = tile?.querySelector('button.scene-tile-main');
            if (!button) return false;
            button.click();
            return true;
        }
        """;

    private const string SceneOnAir = """
        name => {
            const tile = [...document.querySelectorAll('li.scene-tile')].find(li => li.querySelector('.scene-tile-name')?.textContent?.trim() === name);
            return tile?.querySelector('button.scene-tile-main')?.getAttribute('aria-pressed') === 'true';
        }
        """;

    private string _obsZip = string.Empty;

    private string OwnedObsMarker => Path.Combine(fixture.Paths.RuntimeDir, FileObsOwnership.FileName);

    [Fact(Timeout = 300000)]
    public async Task The_first_X_after_the_update_asks_once_and_Quit_closes_everything()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("first-x-question", null, ct, legacyCloseToTray: true);
        var before = fixture.ReadLogs();
        await using (var app = await LaunchAsync(waitForScenes: true, ct))
        {
            // "Be right back" goes on air, so the saved scenes show the engine saved them as it shut down.
            await PickSceneAsync(app, QuitPathsFixture.BrbScene, ct);
            await app.CloseWithXAsync();
            await WaitForQuestionAsync(app, "first", ct);
            Assert.True(await app.EvalAsync<bool>(RememberTicked), "\"Remember my choice\" should be ticked.");
            await WaitForFocusAsync(app, "close-choice-quit", ct);
            await app.ScreenshotAsync("x-choice-first.png", ct);
            var since = Stopwatch.StartNew();
            await app.ClickAsync("#close-choice-quit");
            await ExpectQuitAsync(app, "X, first time: Quit Stream Studio", since, null, ct);
        }

        var after = fixture.ReadLogs();
        Assert.Equal("Quit", fixture.SavedCloseWindow());
        Assert.Contains("The window's X now quits Stream Studio.", after);
        fixture.AssertCleanQuit(before, after, "User");
        QuitPathsFixture.AssertEngineClean(before, after);
        fixture.AssertScenesSaved(QuitPathsFixture.BrbScene);
        fixture.AssertBystandersUntouched();

        // Remembered: from now on the X quits straight away.
        before = after;
        await using (var again = await LaunchAsync(waitForScenes: true, ct))
        {
            var since = Stopwatch.StartNew();
            await again.CloseWithXAsync();
            await ExpectQuitAsync(again, "X set to Quit", since, null, ct);
        }

        after = fixture.ReadLogs();
        fixture.AssertCleanQuit(before, after, "User");
        QuitPathsFixture.AssertEngineClean(before, after);
        fixture.AssertBystandersUntouched();
    }

    [Fact(Timeout = 300000)]
    public async Task The_X_can_keep_it_in_the_tray_and_the_tray_Quit_closes_everything()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("x-tray-then-tray-quit", s => s.CloseWindow = CloseWindowAction.Ask, ct);
        var before = fixture.ReadLogs();
        await using (var app = await LaunchAsync(waitForScenes: true, ct))
        {
            await app.CloseWithXAsync();
            await WaitForQuestionAsync(app, "first", ct);
            await app.ClickAsync("#close-choice-tray");
            await app.WaitForHiddenAsync(TimeSpan.FromSeconds(10), ct);
            await WaitUntilAsync(() => fixture.SavedCloseWindow() == "Tray", TimeSpan.FromSeconds(10), "the tray choice to be saved", ct);
            Assert.Contains("keeps Stream Studio running in the tray", fixture.ReadLogs());
            await Task.Delay(1500, ct);
            Assert.False(app.HasExited, "Stream Studio should keep running in the tray.");
            Assert.Equal(QuitPathsFixture.Count(before, "Quitting ("), QuitPathsFixture.Count(fixture.ReadLogs(), "Quitting ("));

            var since = Stopwatch.StartNew();
            await app.QuitFromTrayAsync(ct);
            await ExpectQuitAsync(app, "X → keep it in the tray, then the tray's Quit", since, null, ct);
        }

        var after = fixture.ReadLogs();
        fixture.AssertCleanQuit(before, after, "User");
        QuitPathsFixture.AssertEngineClean(before, after);
        fixture.AssertBystandersUntouched();
    }

    [Fact(Timeout = 300000)]
    public async Task The_taskbar_Close_window_while_live_asks_then_ends_the_stream_and_closes_everything()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("taskbar-close-live", null, ct);
        var before = fixture.ReadLogs();
        await using (var app = await LaunchAsync(waitForScenes: true, ct))
        {
            await GoLiveAsync(app, ct);
            await app.CloseFromTaskbarAsync();
            await WaitForQuestionAsync(app, "live", ct);
            var since = Stopwatch.StartNew();
            await app.ClickAsync("#close-choice-quit");
            await ExpectQuitAsync(app, "Taskbar's Close window (WM_CLOSE) while live: End stream and quit", since, null, ct);
        }

        var after = fixture.ReadLogs();
        fixture.AssertCleanQuit(before, after, "User");
        QuitPathsFixture.AssertEngineClean(before, after);
        await WaitUntilAsync(() => !SinkLiveAsync(CancellationToken.None).GetAwaiter().GetResult(), TimeSpan.FromSeconds(10), "the stream to end", ct);
        fixture.AssertBystandersUntouched();
        await FinishWithRelaunchAsync("After the taskbar's Close window", ct);
    }

    [Fact(Timeout = 300000)]
    public async Task Alt_F4_quits_and_closes_everything()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("alt-f4", null, ct);
        var before = fixture.ReadLogs();
        await using (var app = await LaunchAsync(waitForScenes: true, ct))
        {
            var since = Stopwatch.StartNew();
            await app.PressAltF4Async();
            await ExpectQuitAsync(app, "Alt+F4", since, null, ct);
        }

        var after = fixture.ReadLogs();
        fixture.AssertCleanQuit(before, after, "User");
        QuitPathsFixture.AssertEngineClean(before, after);
        fixture.AssertBystandersUntouched();
        await FinishWithRelaunchAsync("After Alt+F4", ct);
    }

    [Fact(Timeout = 300000)]
    public async Task Signing_out_of_Windows_while_live_closes_everything_in_time()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        // Even with the X set to keep it in the tray, signing out or shutting down quits.
        await fixture.ResetCaseAsync("sign-out-live", s => s.CloseWindow = CloseWindowAction.Tray, ct);
        var before = fixture.ReadLogs();
        await using (var app = await LaunchAsync(waitForScenes: true, ct))
        {
            await GoLiveAsync(app, ct);
            var since = Stopwatch.StartNew();
            var windows = await app.EndSessionAsync();
            fixture.Log($"Sent Windows' sign-out messages to {windows} of Stream Studio's windows; that took {since.ElapsedMilliseconds} ms.");
            await ExpectQuitAsync(app, "Signing out of Windows while live", since, null, ct, exitBudget: TimeSpan.FromSeconds(10), windowHidesAtOnce: false);
        }

        var after = fixture.ReadLogs();
        Assert.Contains("Windows is signing out, so Stream Studio is quitting.", after);
        fixture.AssertCleanQuit(before, after, "SignOut");
        QuitPathsFixture.AssertEngineClean(before, after);
        fixture.AssertBystandersUntouched();
        await FinishWithRelaunchAsync("After signing out", ct);
    }

    [Fact(Timeout = 300000)]
    public async Task Update_and_restart_while_live_closes_everything_so_the_files_can_be_replaced()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("update-live", null, ct);
        var before = fixture.ReadLogs();
        await using (var app = await LaunchAsync(waitForScenes: true, ct))
        {
            await GoLiveAsync(app, ct);
            var since = Stopwatch.StartNew();
            // What Velopack runs on the old version before it replaces the files.
            var hook = await AppUnderTest.RunUpdateHookAsync(fixture, TimeSpan.FromSeconds(30), ct);
            fixture.Log($"Velopack's before-update step exited with code {hook} after {since.ElapsedMilliseconds} ms.");
            Assert.Equal(0, hook);
            await ExpectQuitAsync(app, "Update and restart while live", since, null, ct);
        }

        var after = fixture.ReadLogs();
        Assert.Contains("An update is being installed, so Stream Studio is quitting.", after);
        fixture.AssertCleanQuit(before, after, "Update");
        QuitPathsFixture.AssertEngineClean(before, after);
        foreach (var folder in new[] { fixture.AppDir, fixture.Paths.ToolsDir, fixture.Paths.WebViewDataDir })
        {
            await AssertFolderCanBeReplacedAsync(folder, ct);
        }

        fixture.AssertBystandersUntouched();
        await FinishWithRelaunchAsync("After the update", ct);
    }

    [Fact(Timeout = 300000)]
    public async Task A_quit_that_gets_stuck_still_ends_Stream_Studio_and_everything_it_started_in_time()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("stuck-quit", null, ct);
        var before = fixture.ReadLogs();
        await using (var app = await LaunchAsync(waitForScenes: true, ct, environment: new Dictionary<string, string> { [StuckQuitVariable] = "1" }))
        {
            // The window freezes as soon as the quit begins, before anything is closed: the engine, MediaMTX and the
            // browser helpers are all still running. Stream Studio has to end itself, and them with it.
            var since = Stopwatch.StartNew();
            var askedAt = DateTime.Now;
            await app.QuitFromTrayAsync(ct);
            await ExpectQuitAsync(app, "A quit that got stuck", since, null, ct, exitCode: ExitWatchdog.StuckExitCode);
            Assert.True(app.Process.ExitTime - askedAt >= QuitPlan.For(QuitReason.User).EndBy, "It only ends itself once the quit has had all its time.");
        }

        var after = fixture.ReadLogs();
        Assert.Contains("The window hasn't answered for", after);
        Assert.Contains("Closing took longer than 10 seconds (finished: none), so Stream Studio ended itself", after);
        fixture.AssertBystandersUntouched();
        await FinishWithRelaunchAsync("After a stuck quit", ct);
    }

    [Fact(Timeout = 300000)]
    public async Task After_Task_Manager_ends_it_the_next_start_closes_only_its_own_leftovers()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("end-task-and-sweep", null, ct);
        ProcessIdentity ended;
        var since = Stopwatch.StartNew();
        await using (var app = await LaunchAsync(waitForScenes: true, ct))
        {
            since.Restart();
            app.Kill();
            await app.WaitForExitAsync(TimeSpan.FromSeconds(10), ct);
            ended = app.Identity;
        }

        // Its kill-on-close job ends the engine, MediaMTX and FFmpeg at once, and WebView2 notices and closes.
        await fixture.AssertNothingLeftAsync("After Task Manager's End task", LeftoverBudget, since, null, ct);

        // Leftovers an earlier Stream Studio could have recorded. A is one of its FFmpegs. B is the same program, but
        // started at another time (Windows reused the process number). The Streamlabs stand-ins match exactly, but
        // they're outside Stream Studio's folders. Only A may be ended.
        var ffmpegFolder = Path.GetDirectoryName(fixture.FfmpegPath)!;
        var a = fixture.StartInfra(fixture.FfmpegPath, PortableObs.DecoyArguments, ffmpegFolder, E2ENative.CreateNoWindow);
        var b = fixture.StartInfra(fixture.FfmpegPath, PortableObs.DecoyArguments, ffmpegFolder, E2ENative.CreateNoWindow);
        try
        {
            var helpers = new List<MarkedProcess>
            {
                MarkedProcess.From("ffmpeg", a.Identity),
                new("ffmpeg", b.Identity.ProcessId, b.Identity.StartTimeUtc.AddSeconds(1), b.Identity.ExecutablePath),
            };
            helpers.AddRange(fixture.StreamlabsDecoys.Select(decoy => MarkedProcess.From("ffmpeg", decoy)));
            fixture.WriteHelperMarker(new HelperMarker(MarkedProcess.From("app", ended), helpers));

            var before = fixture.ReadLogs();
            await using (var next = await LaunchAsync(waitForScenes: true, ct))
            {
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wait.CancelAfter(TimeSpan.FromSeconds(30));
                    await a.Process.WaitForExitAsync(wait.Token);
                }

                var logs = fixture.ReadLogs();
                Assert.Contains($"(process {a.Identity.ProcessId}) that an earlier Stream Studio left running", logs);
                const string unclean = "The last run did not end cleanly.";
                Assert.True(System.Text.RegularExpressions.Regex.Count(logs, unclean) > System.Text.RegularExpressions.Regex.Count(before, unclean), "After End task, the next start should log that the last run did not end cleanly.");
                Assert.DoesNotContain($"(process {b.Identity.ProcessId}) that an earlier Stream Studio left running", logs);
                Assert.False(b.Process.HasExited, "A program that only shares a process number with an old leftover must not be ended.");
                fixture.AssertBystandersUntouched();
                fixture.Log($"The start-up sweep ended leftover A (process {a.Identity.ProcessId}) and left B and the Streamlabs stand-ins alone.");
                EndOwn(b);

                var quit = Stopwatch.StartNew();
                await next.QuitFromTrayAsync(ct);
                await ExpectQuitAsync(next, "After End task: the next start works, and its tray Quit", quit, null, ct);
            }

            fixture.AssertCleanQuit(before, fixture.ReadLogs(), "User");
        }
        finally
        {
            EndOwn(a);
            EndOwn(b);
        }
    }

    [Fact(Timeout = 300000)]
    public async Task Opening_it_again_while_it_is_still_closing_waits_and_then_opens()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("relaunch-during-quit", null, ct);
        var before = fixture.ReadLogs();
        await using (var first = await LaunchAsync(waitForScenes: true, ct))
        {
            var since = Stopwatch.StartNew();
            await first.QuitFromTrayAsync(ct);
            await WaitUntilAsync(
                () => QuitPathsFixture.Count(fixture.ReadLogs(), "Quitting (User)") > QuitPathsFixture.Count(before, "Quitting (User)"),
                TimeSpan.FromSeconds(10),
                "the first copy to start quitting",
                ct);
            await using var second = AppUnderTest.Start(fixture);
            await first.WaitForExitAsync(ExitBudget, ct);
            var overlap = first.Process.ExitTime.ToUniversalTime() - second.Identity.StartTimeUtc;
            fixture.Log($"Relaunch during quit: the second copy started {overlap.TotalMilliseconds:0} ms before the first had finished closing; the first exited {since.ElapsedMilliseconds} ms after its Quit.");
            Assert.True(overlap > TimeSpan.Zero, "The second copy should start while the first is still closing.");

            await second.WaitForWindowAsync(TimeSpan.FromSeconds(60), ct);
            await second.ConnectAsync(LaunchTimeout, ct);
            await second.WaitForAsync(ScenesReady, ScenesTimeout, "the scenes in the copy opened during the quit", ct);
            fixture.AssertCleanQuit(before, fixture.ReadLogs(), "User");

            var middle = fixture.ReadLogs();
            var quit = Stopwatch.StartNew();
            await second.QuitFromTrayAsync(ct);
            await ExpectQuitAsync(second, "The copy opened during the quit: tray Quit", quit, null, ct);
            fixture.AssertCleanQuit(middle, fixture.ReadLogs(), "User");
        }

        fixture.AssertBystandersUntouched();
    }

    [Fact(Timeout = 300000)]
    public async Task The_X_while_live_offers_end_and_quit_keep_streaming_or_cancel()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("live-x-question", null, ct);
        var before = fixture.ReadLogs();
        await using (var app = await LaunchAsync(waitForScenes: true, ct))
        {
            await GoLiveAsync(app, ct);

            // Keep streaming in the tray: the window goes, the stream doesn't.
            await app.CloseWithXAsync();
            await WaitForQuestionAsync(app, "live", ct);
            await WaitForFocusAsync(app, "close-choice-tray", ct);
            await app.ScreenshotAsync("x-choice-live.png", ct);
            await app.ClickAsync("#close-choice-tray");
            await app.WaitForHiddenAsync(TimeSpan.FromSeconds(10), ct);
            await Task.Delay(1500, ct);
            Assert.True(await SinkLiveAsync(ct), "The stream should keep going while Stream Studio is in the tray.");
            Assert.Equal("Quit", fixture.SavedCloseWindow());

            // Opening Stream Studio again brings its window back.
            await using (var again = AppUnderTest.Start(fixture))
            {
                await again.WaitForExitAsync(TimeSpan.FromSeconds(30), ct);
                Assert.Equal(0, again.Process.ExitCode);
            }

            await app.WaitForWindowAsync(TimeSpan.FromSeconds(15), ct);
            var shown = Stopwatch.StartNew();
            while (await app.FindWindowAsync(visibleOnly: true) == 0)
            {
                Assert.True(shown.Elapsed < TimeSpan.FromSeconds(15), "The window should be back on screen.");
                await Task.Delay(100, ct);
            }

            fixture.Log($"The window was on screen {shown.ElapsedMilliseconds} ms after the second copy handed over.");

            // Cancel: nothing changes.
            await app.CloseWithXAsync();
            await WaitForQuestionAsync(app, "live", ct);
            await app.ClickAsync("#close-choice-cancel");
            await app.WaitForAsync(NoQuestion, TimeSpan.FromSeconds(10), "the question to go away", ct);
            await Task.Delay(1000, ct);
            Assert.NotEqual(0, await app.FindWindowAsync(visibleOnly: true));
            Assert.True(await SinkLiveAsync(ct), "Cancel should keep the stream going.");

            // End stream and quit.
            await app.CloseWithXAsync();
            await WaitForQuestionAsync(app, "live", ct);
            var since = Stopwatch.StartNew();
            await app.ClickAsync("#close-choice-quit");
            await ExpectQuitAsync(app, "X while live: End stream and quit", since, null, ct);
        }

        var after = fixture.ReadLogs();
        Assert.Equal(1, QuitPathsFixture.Count(after, "Quitting (") - QuitPathsFixture.Count(before, "Quitting ("));
        fixture.AssertCleanQuit(before, after, "User");
        QuitPathsFixture.AssertEngineClean(before, after);
        fixture.AssertBystandersUntouched();
    }

    [Fact(Timeout = 300000)]
    public async Task Settings_App_has_the_close_window_choice()
    {
        var ct = TestContext.Current.CancellationToken;
        await ReadyAsync(ct);
        await fixture.ResetCaseAsync("settings-built-in", null, ct);
        var before = fixture.ReadLogs();
        await using (var app = await LaunchAsync(waitForScenes: true, ct))
        {
            await app.NavigateToSettingsAsync(ct);
            Assert.Equal("Quit", await app.EvalAsync<string>("() => document.querySelector('#close-window').value"));
            Assert.False(await app.EvalAsync<bool>("() => !!document.querySelector('#close-obs-on-quit')"), "The OBS row is only for people who use their own OBS.");
            await app.ScreenshotAsync("settings-app-builtin.png", ct, scrollTo: "#close-window");
            await app.EvalAsync<bool>("() => { const s = document.querySelector('#close-window'); s.value = 'Tray'; s.dispatchEvent(new Event('change', { bubbles: true })); return true; }");
            await WaitUntilAsync(() => fixture.SavedCloseWindow() == "Tray", TimeSpan.FromSeconds(10), "the new choice to be saved", ct);

            var since = Stopwatch.StartNew();
            await app.QuitFromTrayAsync(ct);
            await ExpectQuitAsync(app, "Tray Quit from Settings", since, null, ct);
        }

        fixture.AssertCleanQuit(before, fixture.ReadLogs(), "User");
        fixture.AssertBystandersUntouched();
    }

    [Fact(Timeout = 400000)]
    public async Task Own_OBS_mode_quitting_closes_the_OBS_Stream_Studio_opened_and_nothing_else()
    {
        var ct = TestContext.Current.CancellationToken;
        await OwnObsReadyAsync(ct);
        await using var fake = await FakeObsServer.StartAsync(port: TestPorts.Next());
        await ResetOwnObsCaseAsync("own-obs-closes", fake, ct);
        var before = fixture.ReadLogs();
        var (app, obs, identity) = await LaunchWithOwnObsAsync(fake, ct);
        using (obs)
        {
            await using (app)
            {
                Assert.True(File.Exists(OwnedObsMarker), "Stream Studio should remember the OBS it opened.");
                await app.NavigateToSettingsAsync(ct);
                await app.WaitForAsync("() => document.querySelector('#close-obs-on-quit')?.checked === true", TimeSpan.FromSeconds(10), "\"Close OBS when I quit\" (on by default)", ct);
                await app.ScreenshotAsync("settings-app-own-obs.png", ct, scrollTo: "#close-obs-on-quit");
                var since = Stopwatch.StartNew();
                await app.QuitFromTrayAsync(ct);
                await ExpectQuitAsync(app, "Own OBS: tray Quit closes the OBS Stream Studio opened", since, null, ct);
            }

            Assert.True(obs.HasExited, "The OBS that Stream Studio opened should have closed.");
            Assert.Equal(0, obs.ExitCode);
        }

        var after = fixture.ReadLogs();
        Assert.Contains($"Asked the OBS that Stream Studio opened (process {identity.ProcessId}) to close.", after);
        Assert.Contains($"The OBS that Stream Studio opened (process {identity.ProcessId}) has closed.", after);
        Assert.Contains("Number of memory leaks: 0", PortableObs.NewestLog(fixture.ObsFolder) ?? string.Empty);
        Assert.False(File.Exists(OwnedObsMarker), "Once its OBS has closed, Stream Studio forgets it.");
        fixture.AssertCleanQuit(before, after, "User");
        fixture.AssertBystandersUntouched();
    }

    [Theory(Timeout = 400000)]
    [InlineData("streaming")]
    [InlineData("recording")]
    public async Task Own_OBS_mode_leaves_a_busy_OBS_open_and_says_why(string busy)
    {
        var ct = TestContext.Current.CancellationToken;
        await OwnObsReadyAsync(ct);
        await using var fake = await FakeObsServer.StartAsync(port: TestPorts.Next());
        await ResetOwnObsCaseAsync("own-obs-" + busy, fake, ct);
        var before = fixture.ReadLogs();
        var (app, obs, identity) = await LaunchWithOwnObsAsync(fake, ct);
        using (obs)
        {
            try
            {
                await using (app)
                {
                    if (busy == "streaming") fake.Streaming = true;
                    else fake.Recording = true;
                    var since = Stopwatch.StartNew();
                    await app.QuitFromTrayAsync(ct);
                    await ExpectQuitAsync(app, $"Own OBS: quitting while OBS is {busy}", since, new HashSet<int> { identity.ProcessId }, ct);
                }

                Assert.False(obs.HasExited, $"An OBS that's {busy} must be left open.");
                var after = fixture.ReadLogs();
                Assert.Contains($"OBS is still {busy}, so Stream Studio left it open.", after);
                Assert.Contains("Left the OBS that Stream Studio opened running:", after);
                Assert.DoesNotContain($"Asked the OBS that Stream Studio opened (process {identity.ProcessId}) to close.", after);
                Assert.True(File.Exists(OwnedObsMarker), "Stream Studio still owns the OBS it left open, so a later quit can close it.");
                fixture.AssertCleanQuit(before, after, "User");
                fixture.AssertBystandersUntouched();
            }
            finally
            {
                await fixture.CloseObsAsync(obs, identity, TimeSpan.FromSeconds(20), ct);
            }
        }
    }

    [Fact(Timeout = 400000)]
    public async Task Own_OBS_mode_leaves_OBS_open_while_it_waits_for_an_answer()
    {
        var ct = TestContext.Current.CancellationToken;
        await OwnObsReadyAsync(ct);
        await using var fake = await FakeObsServer.StartAsync(port: TestPorts.Next());
        await ResetOwnObsCaseAsync("own-obs-dialog", fake, ct);
        var before = fixture.ReadLogs();
        var (app, obs, identity) = await LaunchWithOwnObsAsync(fake, ct);
        using (obs)
        {
            try
            {
                await using (app)
                {
                    // While a dialog waits for an answer, Qt disables OBS's main window, and OBS ignores being asked to close.
                    var window = await fixture.WaitForObsWindowAsync(identity.ProcessId, TimeSpan.FromSeconds(30), ct);
                    Assert.True(await fixture.Desktop.RunAsync(() =>
                    {
                        E2ENative.EnableWindow(window, false);
                        return !E2ENative.IsWindowEnabled(window);
                    }), "Couldn't make OBS look busy with a dialog.");
                    var since = Stopwatch.StartNew();
                    await app.QuitFromTrayAsync(ct);
                    await ExpectQuitAsync(app, "Own OBS: quitting while OBS waits for an answer", since, new HashSet<int> { identity.ProcessId }, ct);
                }

                Assert.False(obs.HasExited, "An OBS that waits for an answer must be left open.");
                var after = fixture.ReadLogs();
                Assert.Contains($"OBS (process {identity.ProcessId}) can't close while", after);
                Assert.Contains("Left the OBS that Stream Studio opened running:", after);
                Assert.DoesNotContain($"Asked the OBS that Stream Studio opened (process {identity.ProcessId}) to close.", after);
                fixture.AssertCleanQuit(before, after, "User");
                fixture.AssertBystandersUntouched();
            }
            finally
            {
                await fixture.CloseObsAsync(obs, identity, TimeSpan.FromSeconds(20), ct);
            }
        }
    }

    [Fact(Timeout = 400000)]
    public async Task Own_OBS_mode_leaves_OBS_open_when_Settings_say_so()
    {
        var ct = TestContext.Current.CancellationToken;
        await OwnObsReadyAsync(ct);
        await using var fake = await FakeObsServer.StartAsync(port: TestPorts.Next());
        await ResetOwnObsCaseAsync("own-obs-setting-off", fake, ct, s => s.Obs.CloseObsOnQuit = false);
        var before = fixture.ReadLogs();
        var (app, obs, identity) = await LaunchWithOwnObsAsync(fake, ct);
        using (obs)
        {
            try
            {
                await using (app)
                {
                    await app.NavigateToSettingsAsync(ct);
                    await app.WaitForAsync("() => document.querySelector('#close-obs-on-quit')?.checked === false", TimeSpan.FromSeconds(10), "\"Close OBS when I quit\" to be off", ct);
                    var since = Stopwatch.StartNew();
                    await app.QuitFromTrayAsync(ct);
                    await ExpectQuitAsync(app, "Own OBS, set to leave OBS open: tray Quit", since, new HashSet<int> { identity.ProcessId }, ct);
                }

                Assert.False(obs.HasExited, "With the setting off, OBS stays open.");
                var after = fixture.ReadLogs();
                Assert.Contains("Left OBS open when quitting, as Settings say.", after);
                Assert.DoesNotContain("Asked the OBS that Stream Studio opened", after);
                fixture.AssertCleanQuit(before, after, "User");
                fixture.AssertBystandersUntouched();
            }
            finally
            {
                await fixture.CloseObsAsync(obs, identity, TimeSpan.FromSeconds(20), ct);
            }
        }
    }

    [Fact(Timeout = 400000)]
    public async Task Own_OBS_mode_after_Task_Manager_ends_it_the_next_start_still_closes_the_OBS_it_opened()
    {
        var ct = TestContext.Current.CancellationToken;
        await OwnObsReadyAsync(ct);
        await using var fake = await FakeObsServer.StartAsync(port: TestPorts.Next());
        await ResetOwnObsCaseAsync("own-obs-end-task", fake, ct);
        var (app, obs, identity) = await LaunchWithOwnObsAsync(fake, ct);
        using (obs)
        {
            try
            {
                await using (app)
                {
                    app.Kill();
                    await app.WaitForExitAsync(TimeSpan.FromSeconds(10), ct);
                }

                // Its helpers end with it. OBS isn't one of them: Stream Studio never ends OBS by force.
                await fixture.WaitForAppJobAsync(ids => ids.All(id => id == identity.ProcessId), TimeSpan.FromSeconds(20), "everything but OBS to end", ct);
                Assert.False(obs.HasExited, "Ending Stream Studio in Task Manager must not end OBS.");
                Assert.True(File.Exists(OwnedObsMarker), "The note of which OBS Stream Studio opened should survive the crash.");

                var before = fixture.ReadLogs();
                var identifies = fake.Identifies.Count;
                await using (var next = await LaunchAsync(waitForScenes: false, ct))
                {
                    await WaitUntilAsync(() => fake.Identifies.Count > identifies, TimeSpan.FromSeconds(30), "the next start to connect to OBS", ct);
                    await Task.Delay(2000, ct);
                    Assert.Equal(StartedObs().Matches(before).Count, StartedObs().Matches(fixture.ReadLogs()).Count);
                    var since = Stopwatch.StartNew();
                    await next.QuitFromTrayAsync(ct);
                    await ExpectQuitAsync(next, "Own OBS after End task: the next start's tray Quit", since, null, ct);
                }

                Assert.True(obs.HasExited, "The next start should close the OBS the earlier one opened.");
                Assert.Equal(0, obs.ExitCode);
                var after = fixture.ReadLogs();
                Assert.Contains($"Asked the OBS that Stream Studio opened (process {identity.ProcessId}) to close.", after);
                fixture.AssertCleanQuit(before, after, "User");
                fixture.AssertBystandersUntouched();
            }
            finally
            {
                await fixture.CloseObsAsync(obs, identity, TimeSpan.FromSeconds(20), ct);
            }
        }
    }

    [Fact(Timeout = 400000)]
    public async Task Own_OBS_mode_never_closes_an_OBS_it_did_not_open()
    {
        var ct = TestContext.Current.CancellationToken;
        await OwnObsReadyAsync(ct);
        await using var fake = await FakeObsServer.StartAsync(port: TestPorts.Next());
        await ResetOwnObsCaseAsync("own-obs-already-open", fake, ct);

        // She opened OBS herself before Stream Studio: the same OBS that Stream Studio is set up to use.
        var hers = fixture.StartInfra(fixture.ObsExe, PortableObs.Arguments, Path.GetDirectoryName(fixture.ObsExe)!, 0);
        try
        {
            await fixture.WaitForObsWindowAsync(hers.Identity.ProcessId, TimeSpan.FromSeconds(120), ct);
            var before = fixture.ReadLogs();
            await using (var app = await LaunchAsync(waitForScenes: false, ct))
            {
                await WaitUntilAsync(() => fake.Identifies.Count > 0, TimeSpan.FromSeconds(30), "Stream Studio to connect to OBS", ct);
                await Task.Delay(3000, ct);
                var since = Stopwatch.StartNew();
                await app.QuitFromTrayAsync(ct);
                await ExpectQuitAsync(app, "Own OBS that she opened herself: tray Quit", since, new HashSet<int> { hers.Identity.ProcessId }, ct);
            }

            var after = fixture.ReadLogs();
            Assert.Equal(StartedObs().Matches(before).Count, StartedObs().Matches(after).Count);
            Assert.DoesNotContain("Asked the OBS that Stream Studio opened", after);
            Assert.False(hers.Process.HasExited, "An OBS she opened herself must stay open.");
            var now = Win32ProcessInspector.Instance.Identify(hers.Identity.ProcessId);
            Assert.True(now is not null && now.IsSameProcessAs(hers.Identity), "Her OBS should be the same, untouched process.");
            Assert.False(File.Exists(OwnedObsMarker), "Stream Studio didn't open this OBS, so it mustn't claim it.");
            fixture.AssertCleanQuit(before, after, "User");
            fixture.AssertBystandersUntouched();
        }
        finally
        {
            await fixture.CloseObsAsync(hers.Process, hers.Identity, TimeSpan.FromSeconds(20), ct);
        }
    }

    private async Task ReadyAsync(CancellationToken ct)
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1",
            "Set STREAMSTUDIO_INTEGRATION=1 to run the quit-path tests. They run the real app on a hidden desktop with its own data folder.");
        var mediaMtx = RequiredFile("STREAMSTUDIO_TEST_MEDIAMTX_ZIP");
        var ffmpeg = RequiredFile("STREAMSTUDIO_TEST_FFMPEG_ZIP");
        _obsZip = RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP");
        await fixture.EnsureReadyAsync(mediaMtx, ffmpeg, _obsZip, ct);
    }

    private async Task OwnObsReadyAsync(CancellationToken ct)
    {
        await ReadyAsync(ct);
        await fixture.EnsureHerObsAsync(_obsZip, ct);
    }

    private static string RequiredFile(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(path), $"Set {variable} to the pinned zip to run the quit-path tests.");
        Assert.True(File.Exists(path), $"{variable} points to {path}, which doesn't exist.");
        return path!;
    }

    private async Task<AppUnderTest> LaunchAsync(bool waitForScenes, CancellationToken ct, string? arguments = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var app = AppUnderTest.Start(fixture, arguments, environment);
        try
        {
            await app.WaitForWindowAsync(LaunchTimeout, ct);
            await app.ConnectAsync(LaunchTimeout, ct);
            if (waitForScenes) await app.WaitForAsync(ScenesReady, ScenesTimeout, "the built-in engine's scenes", ct);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private async Task GoLiveAsync(AppUnderTest app, CancellationToken ct)
    {
        await app.WaitForAsync($"() => !!document.querySelector('{GoLiveButton}')", TimeSpan.FromSeconds(60), "Go live to be ready", ct);
        var watch = Stopwatch.StartNew();
        await app.ClickAsync(GoLiveButton);
        await app.WaitForAsync(PressConfirmScript, TimeSpan.FromSeconds(30), "the Go live question", ct);
        while (!await SinkLiveAsync(ct))
        {
            if (app.HasExited) throw new InvalidOperationException($"Stream Studio exited while going live.\n{fixture.AppLogTail(25)}");
            if (watch.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException($"The stream didn't reach the stand-in for Twitch within 60 s.\n{fixture.AppLogTail(25)}");
            await Task.Delay(500, ct);
        }

        await app.WaitForAsync(StopStreamingShown, TimeSpan.FromSeconds(30), "the Stop streaming button", ct);
        fixture.Log($"Live: the stream reached the stand-in for Twitch ({watch.ElapsedMilliseconds} ms).");
    }

    private async Task<bool> SinkLiveAsync(CancellationToken ct)
    {
        try
        {
            return await fixture.SinkPathAvailableAsync(LivePath, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async Task WaitForQuestionAsync(AppUnderTest app, string kind, CancellationToken ct)
    {
        try
        {
            await app.WaitForAsync(QuestionShown, TimeSpan.FromSeconds(15), $"the \"{kind}\" close question", ct, kind);
        }
        catch (TimeoutException)
        {
            // What the window looked like when the question never came.
            try { await app.ScreenshotAsync($"no-{kind}-question.png", ct); } catch (Exception) { }
            throw;
        }
    }

    private static Task WaitForFocusAsync(AppUnderTest app, string id, CancellationToken ct) =>
        app.WaitForAsync(HasFocus, TimeSpan.FromSeconds(5), $"#{id} to have the focus", ct, id);

    private static async Task PickSceneAsync(AppUnderTest app, string scene, CancellationToken ct)
    {
        Assert.True(await app.EvalAsync<bool>(ClickScene, scene), $"There's no \"{scene}\" scene to pick.");
        await app.WaitForAsync(SceneOnAir, TimeSpan.FromSeconds(15), $"\"{scene}\" to be on air", ct, scene);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > timeout) throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0} s waiting for {what}.");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>
    /// The quit that began at <paramref name="since"/>: the window leaves the screen at once, Stream Studio exits within
    /// the budget (with <paramref name="exitCode"/>), and nothing it started is still running (except
    /// <paramref name="allowed"/>, an OBS it left open).
    /// </summary>
    private async Task ExpectQuitAsync(AppUnderTest app, string what, Stopwatch since, IReadOnlySet<int>? allowed, CancellationToken ct, TimeSpan? exitBudget = null, bool windowHidesAtOnce = true, int exitCode = 0)
    {
        while (!app.HasExited && since.Elapsed < TimeSpan.FromSeconds(5) && await app.FindWindowAsync(visibleOnly: true) != 0)
        {
            await Task.Delay(50, ct);
        }

        var hiddenAfter = since.Elapsed;
        var remaining = (exitBudget ?? ExitBudget) - since.Elapsed;
        await app.WaitForExitAsync(remaining > TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1), ct);
        fixture.Log($"{what}: the window left the screen after {hiddenAfter.TotalMilliseconds:0} ms; Stream Studio exited (code {app.Process.ExitCode}) after {since.ElapsedMilliseconds} ms.");
        await fixture.AssertNothingLeftAsync(what, LeftoverBudget, since, allowed, ct);
        Assert.Equal(exitCode, app.Process.ExitCode);
        if (windowHidesAtOnce) Assert.True(hiddenAfter <= HideBudget, $"{what}: the window stayed on screen for {hiddenAfter.TotalMilliseconds:0} ms after quitting.");
    }

    /// <summary>The next start after a quit works normally, and quitting it from the tray closes everything too.</summary>
    private async Task FinishWithRelaunchAsync(string what, CancellationToken ct)
    {
        var before = fixture.ReadLogs();
        await using (var next = await LaunchAsync(waitForScenes: true, ct))
        {
            var since = Stopwatch.StartNew();
            await next.QuitFromTrayAsync(ct);
            await ExpectQuitAsync(next, what + ": the next start works, and its tray Quit", since, null, ct);
        }

        fixture.AssertCleanQuit(before, fixture.ReadLogs(), "User");
        fixture.AssertBystandersUntouched();
    }

    private async Task AssertFolderCanBeReplacedAsync(string folder, CancellationToken ct)
    {
        if (!Directory.Exists(folder)) return;
        var moved = folder.TrimEnd(Path.DirectorySeparatorChar) + "-update-check";
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.Move(folder, moved);
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(5)) Assert.Fail($"{folder} is still in use after quitting, so an update couldn't replace it: {ex.Message}");
                await Task.Delay(250, ct);
            }
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(moved, folder);
                break;
            }
            catch (Exception ex) when (attempt < 40 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(250, ct);
            }
        }

        fixture.Log($"Nothing holds {folder}, so an update could replace it.");
    }

    private Task ResetOwnObsCaseAsync(string name, FakeObsServer fake, CancellationToken ct, Action<AppSettings>? more = null) =>
        fixture.ResetCaseAsync(name, s =>
        {
            s.VideoEngine = VideoEngineKind.OwnObs;
            s.Obs.Port = fake.Port;
            s.Obs.AutoConnect = true;
            s.Obs.LaunchObsOnStart = true;
            s.Obs.ObsPath = fixture.ObsFolder;
            more?.Invoke(s);
        }, ct);

    /// <summary>Starts Stream Studio in own-OBS mode and waits until it has opened OBS and connected to it.</summary>
    private async Task<(AppUnderTest App, Process Obs, ProcessIdentity Identity)> LaunchWithOwnObsAsync(FakeObsServer fake, CancellationToken ct)
    {
        var before = fixture.ReadLogs();
        var app = await LaunchAsync(waitForScenes: false, ct);
        try
        {
            var (obs, identity) = await WaitForStartedObsAsync(app, before, ct);
            await fixture.WaitForObsWindowAsync(identity.ProcessId, TimeSpan.FromSeconds(120), ct);
            await WaitUntilAsync(() => fake.Identifies.Count > 0, TimeSpan.FromSeconds(30), "Stream Studio to connect to OBS", ct);
            return (app, obs, identity);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private async Task<(Process Process, ProcessIdentity Identity)> WaitForStartedObsAsync(AppUnderTest app, string before, CancellationToken ct)
    {
        var already = StartedObs().Matches(before).Count;
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var match = StartedObs().Matches(fixture.ReadLogs()).Skip(already).FirstOrDefault();
            if (match is not null)
            {
                var processId = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var process = Process.GetProcessById(processId);
                _ = process.SafeHandle;
                var identity = Win32ProcessInspector.Instance.Identify(processId) ?? throw new InvalidOperationException($"OBS (process {processId}) has gone already.");
                Assert.True(ProcessIdentity.IsUnder(identity.ExecutablePath, fixture.ObsFolder), $"Stream Studio started {identity.ExecutablePath}, not the OBS in {fixture.ObsFolder}.");
                fixture.Log($"Stream Studio opened OBS (process {processId}).");
                return (process, identity);
            }

            if (app.HasExited) throw new InvalidOperationException($"Stream Studio exited before it opened OBS.\n{fixture.AppLogTail(25)}");
            if (watch.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException($"Stream Studio didn't open OBS within 60 s.\n{fixture.AppLogTail(25)}");
            await Task.Delay(200, ct);
        }
    }

    private static void EndOwn((Process Process, ProcessIdentity Identity) helper)
    {
        if (helper.Process.HasExited) return;
        var now = Win32ProcessInspector.Instance.Identify(helper.Identity.ProcessId);
        if (now is not null && now.IsSameProcessAs(helper.Identity)) helper.Process.Kill();
        helper.Process.WaitForExit(5000);
    }

    [GeneratedRegex(@"Started OBS \(process (\d+)\)\.")]
    private static partial Regex StartedObs();
}
