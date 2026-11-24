using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.App.Hosting;
using StreamStudio.App.Shell;
using StreamStudio.Core.Camera;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Sounds;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;

namespace StreamStudio.App;

public partial class App : Application
{
    /// <summary>Windows only waits about five seconds for an answer when it signs out, restarts or shuts down.</summary>
    private static readonly TimeSpan SignOutLimit = TimeSpan.FromSeconds(4.5);

    /// <summary>How long ReelForge gets to save before a quit goes ahead without it (it's stuck, if it hasn't answered).</summary>
    private static readonly TimeSpan EditorAnswerLimit = TimeSpan.FromSeconds(5);

    /// <summary>How long ReelForge's window gets to close when it's closed without saving.</summary>
    private static readonly TimeSpan EditorCloseLimit = TimeSpan.FromSeconds(1);

    /// <summary>After Stream Studio has closed, how long anything left (a stray thread, say) can keep it running.</summary>
    private static readonly TimeSpan LingerLimit = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The end-to-end tests' stand-in for a window that freezes while quitting (Windows has recorded freezes like that).
    /// Only a test copy, with a data folder of its own, ever looks at it.
    /// </summary>
    internal const string StuckQuitTestVariable = "STREAMSTUDIO_TEST_STUCK_QUIT";

    private readonly string[] _args;
    private readonly SingleInstanceSignals _signals;
    private readonly AppPaths _paths;
    private readonly CrashReportWriter _crashes;
    private readonly SessionMarker _marker;
    private readonly ToolDataMigrationResult? _toolsCheck;
    private readonly List<string> _quitSteps = [];
    private readonly ExitWatchdog _exitWatchdog;
    private WebApplication? _host;
    private ILogger<App>? _logger;
    private HelperProcesses? _helpers;
    private CancellationTokenSource? _watchCts;
    private WindowStallLog? _stallLog;
    private Task? _quit;
    private bool _quitting;
    private bool _signingOut;
    private bool _hostStopped;
    private bool _fatalStartup;
    private DateTimeOffset _lastUiExceptionDialog = DateTimeOffset.MinValue;

    public App() : this([], SingleInstanceSignals.Unnamed(), AppPaths.FromEnvironment()) { }

    internal App(string[] args, SingleInstanceSignals signals, AppPaths paths, ToolDataMigrationResult? toolsCheck = null)
    {
        _args = args;
        _signals = signals;
        _paths = paths;
        _crashes = CrashReportWriter.CreateStandalone(paths);
        _marker = new SessionMarker(paths);
        _toolsCheck = toolsCheck;
        _exitWatchdog = new ExitWatchdog(OnQuitStuck, ex => _logger?.LogWarning(ex, "The quit timer's last step failed."));
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    /// <summary>Set when the OBS that Stream Studio opened had to stay open. It's said once Stream Studio has closed.</summary>
    internal string? ObsLeftOpenMessage { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        SessionEnding += OnSessionEnding;

        try
        {
            _paths.EnsureCreated();
            _marker.Begin();
#if DEBUG
            if (Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_FAIL_STARTUP") == "1")
            {
                throw new InvalidOperationException("Test startup failure requested.");
            }
#endif
            _host = AppHost.Build(_args, _paths, _crashes);
            _logger = _host.Services.GetService<ILogger<App>>();
            AttachCrashReports(_host.Services);
            if (_logger is not null)
            {
                _stallLog = WindowStallLog.Start(Dispatcher, _logger);
            }

            if (_toolsCheck is not null && _host.Services.GetService<ILoggerFactory>() is { } loggerFactory)
            {
                ToolDataMigration.Log(_toolsCheck, loggerFactory.CreateLogger(typeof(ToolDataMigration)));
            }

            // First, close anything an earlier Stream Studio left running (after Task Manager ended it, say).
            _helpers = _host.Services.GetService<HelperProcesses>();
            await _host.StartAsync();
            if (_quitting)
            {
                // Windows started signing out while Stream Studio was opening.
                return;
            }

            if (!StreamStudio.App.MainWindow.IsWebView2RuntimeAvailable())
            {
                var missing = new WebViewRuntimeWindow();
                missing.Closed += (_, _) => _ = ShutdownGracefullyAsync();
                MainWindow = missing;
                missing.Show();
                WatchOtherCopies();
                return;
            }

            var window = new MainWindow(_host.Services);
            MainWindow = window;
            WatchOtherCopies();
            if (!_args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)))
            {
                window.Show();
            }

            RestoreChatWindow();
            RestoreSoundboardWindow();
            RestoreCameraWindow();
        }
        catch (Exception ex)
        {
            _fatalStartup = true;

            // Opening Stream Studio again now waits for this copy to close, instead of asking it for a window it doesn't have.
            TrySet(_signals.Closing);
            _logger?.LogCritical(ex, "Stream Studio could not start");
            ShowFatalStartupDialog(ex);
            await StopHostBestEffortAsync(TimeSpan.FromSeconds(1));
            Shutdown(-1);
        }
    }

    /// <summary>Quits Stream Studio and closes everything it started.</summary>
    public Task ShutdownGracefullyAsync() => ShutdownGracefullyAsync(QuitReason.User);

    /// <summary>Quits Stream Studio and closes everything it started. Asking again while it's quitting does nothing new.</summary>
    /// <param name="beforeCleanup">Runs first, once the window has gone (ending the stream, for example).</param>
    internal Task ShutdownGracefullyAsync(QuitReason reason, Func<Task>? beforeCleanup = null)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (Dispatcher.HasShutdownStarted)
            {
                return Task.CompletedTask;
            }

            // The time limit counts from the request (the installer is already waiting), even if the window's thread is busy.
            _exitWatchdog.Arm(QuitPlan.For(reason).EndBy);
            return Dispatcher.InvokeAsync(() => ShutdownGracefullyAsync(reason, beforeCleanup)).Task.Unwrap();
        }

        if (reason == QuitReason.SignOut) _signingOut = true;
        if (_quitting)
        {
            if (reason == QuitReason.SignOut)
            {
                // Windows won't wait long, so the quit that's under way has to end sooner.
                _exitWatchdog.Arm(QuitPlan.For(QuitReason.SignOut).EndBy);
                if (_host?.Services.GetService<StreamStudio.App.Recording.IReelForgeEditor>() is { } editor)
                    _ = editor.CloseAsync(force: true);
            }

            return _quit ?? Task.CompletedTask;
        }

        _quitting = true;
        _quit = QuitAsync(reason, beforeCleanup);
        return _quit;
    }

    /// <summary>
    /// The editor is checked before a user-requested quit commits. Then Stream Studio stops everything it started;
    /// whatever of its own is still running after the plan's time limit is ended. OBS is never ended: it's only asked to close.
    /// If anything is still stuck at the plan's <see cref="QuitPlan.EndBy"/>, counted from when the quit was asked for
    /// (the editor's time included), Stream Studio ends itself.
    /// </summary>
    private async Task QuitAsync(QuitReason reason, Func<Task>? beforeCleanup)
    {
        var stopwatch = Stopwatch.StartNew();
        var plan = QuitPlan.For(reason);
        _logger?.LogInformation("Quitting ({Reason}): closing everything Stream Studio started.", reason);
        _exitWatchdog.Arm(plan.EndBy);
        if (!await EditorAllowsQuitAsync(reason))
        {
            _exitWatchdog.Disarm();
            _logger?.LogInformation("Stream Studio stayed open because ReelForge could not close safely.");
            _quitting = false;
            _quit = null;
            return;
        }

        if (_signingOut)
        {
            reason = QuitReason.SignOut;
            plan = QuitPlan.For(reason);
        }

        TrySet(_signals.Closing);
        _marker.End();
        _watchCts?.Cancel();
        HideWindowForQuit();
        _host?.Services.GetService<CloseQuestions>()?.CancelPending();
        await DisposeTrayIconAsync(CancellationToken.None);
        FreezeIfATestAsks();

        var cleanup = CleanUpAsync(plan, beforeCleanup);

        // Shorter when ReelForge took a while, so the last steps below still finish before the time limit.
        var cleanupWait = plan.CleanUpWait(_exitWatchdog.TimeLeft ?? plan.EndBy);
        if (await Task.WhenAny(cleanup, Task.Delay(cleanupWait)) != cleanup)
        {
            _logger?.LogWarning("Closing everything took longer than {Seconds} seconds, so Stream Studio stopped waiting.", Math.Round(cleanupWait.TotalSeconds, 1));
        }

        if (_helpers is { } helpers)
        {
            try
            {
                if (helpers.RunningCount > 0)
                {
                    helpers.EndAll();
                    await helpers.WaitUntilAllClosedAsync(TimeSpan.FromMilliseconds(500));
                }

                helpers.CompleteQuit();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Couldn't check that all of Stream Studio's helper programs have closed");
            }
        }

        _logger?.LogInformation("Shutdown cleanup completed in {ElapsedMilliseconds} ms ({Steps}).", stopwatch.ElapsedMilliseconds, QuitStepsSoFar());
        await FlushLogsBestEffortAsync(TimeSpan.FromMilliseconds(reason == QuitReason.SignOut ? 250 : 500));
        Shutdown();
    }

    /// <summary>
    /// ReelForge saves before Stream Studio quits, and can hold a quit she asked for: when it's still opening a recording,
    /// or its save failed. If it doesn't answer at all (its page is stuck), it's closed without saving rather than holding
    /// the quit up forever. Signing out never waits for it.
    /// </summary>
    private async Task<bool> EditorAllowsQuitAsync(QuitReason reason)
    {
        if (_host?.Services.GetService<StreamStudio.App.Recording.IReelForgeEditor>() is not { } editor)
        {
            return true;
        }

        var force = reason == QuitReason.SignOut;
        var limit = force ? EditorCloseLimit : EditorAnswerLimit;
        Task<bool> close;
        try
        {
            close = editor.CloseAsync(force);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "ReelForge could not save before Stream Studio quit");
            return _signingOut;
        }

        if (await Task.WhenAny(close, Task.Delay(limit)) == close)
        {
            try
            {
                return await close || _signingOut;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "ReelForge could not save before Stream Studio quit");
                return _signingOut;
            }
        }

        _ = close.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _logger?.LogWarning("ReelForge didn't answer within {Seconds} seconds, so it was closed without saving.", limit.TotalSeconds);
        if (!force)
        {
            try
            {
                await editor.CloseAsync(force: true).WaitAsync(EditorCloseLimit);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "ReelForge's window didn't close in time; it closes with Stream Studio");
            }
        }

        return true;
    }

    /// <summary>
    /// The quit's <see cref="QuitPlan.EndBy"/> passed and something is still stuck (on the exit watchdog's thread):
    /// Stream Studio ends itself, and its helper programs end with it. OBS isn't one of them.
    /// </summary>
    private void OnQuitStuck(TimeSpan limit)
    {
        try
        {
            var steps = QuitStepsSoFar();
            _logger?.LogWarning("Closing took longer than {Seconds} seconds (finished: {Steps}), so Stream Studio ended itself; its helper programs ended with it.", limit.TotalSeconds, steps.Length == 0 ? "none" : steps);
            FlushLogsBestEffortAsync(TimeSpan.FromMilliseconds(500)).Wait(TimeSpan.FromMilliseconds(750));
        }
        finally
        {
            ExitWatchdog.EndThisProcess(ExitWatchdog.StuckExitCode);
        }
    }

    /// <summary>Called once the window and everything Stream Studio started have closed: the quit finished in time.</summary>
    internal void QuitFinished()
    {
        _exitWatchdog.Dispose();
        _stallLog?.Dispose();
    }

    private static void FreezeIfATestAsks()
    {
        if (SingleInstanceSignals.IsTestCopy && Environment.GetEnvironmentVariable(StuckQuitTestVariable) == "1")
        {
            Thread.Sleep(Timeout.Infinite);
        }
    }

    /// <summary>
    /// The last thing before Stream Studio's Main returns: if anything (a stray thread, say) keeps the process running
    /// after that, it ends a few seconds later anyway, so no Stream Studio is ever left running without its window.
    /// </summary>
    internal void EndSoonIfStillRunning(int exitCode)
    {
        var last = new ExitWatchdog(_ =>
        {
            try
            {
                _logger?.LogWarning("Something kept Stream Studio running after it had closed, so it ended itself.");
                FlushLogsBestEffortAsync(TimeSpan.FromMilliseconds(250)).Wait(TimeSpan.FromMilliseconds(500));
            }
            finally
            {
                ExitWatchdog.EndThisProcess(exitCode);
            }
        });
        last.Arm(LingerLimit);
    }

    private async Task CleanUpAsync(QuitPlan plan, Func<Task>? beforeCleanup)
    {
        var step = Stopwatch.StartNew();
        if (beforeCleanup is not null)
        {
            try
            {
                await beforeCleanup();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Couldn't finish what had to happen before quitting");
            }

            QuitStepDone("ending the stream", step);
        }

        // All at once: the video engine ends any stream, saves the scenes and closes (its browser helpers with it), the
        // relay stops FFmpeg and MediaMTX, and the OBS that Stream Studio opened is asked to close.
        await Task.WhenAll(
            StopRelayBestEffortAsync(TimeSpan.FromSeconds(2)),
            StopEngineBestEffortAsync(plan.EngineWait),
            CloseOwnedObsAsync(plan));
        QuitStepDone("engine, relay and OBS", step);
        await ReleaseWebViewAsync(TimeSpan.FromMilliseconds(1500));
        QuitStepDone("window", step);
        await FlushStudioBestEffortAsync(TimeSpan.FromMilliseconds(500));
        QuitStepDone("saving", step);
        await StopHostForQuitAsync(TimeSpan.FromMilliseconds(1500));
        QuitStepDone("background services", step);
        if (_helpers is not null)
        {
            await _helpers.WaitUntilAllClosedAsync(TimeSpan.FromSeconds(2));
            QuitStepDone("helpers", step);
        }
    }

    // Each step's time goes into the "Shutdown cleanup completed" line, so a slow quit shows which step was slow.
    private void QuitStepDone(string name, Stopwatch step)
    {
        lock (_quitSteps)
        {
            _quitSteps.Add($"{name} {step.ElapsedMilliseconds} ms");
        }

        step.Restart();
    }

    // Read by the exit watchdog's thread too.
    private string QuitStepsSoFar()
    {
        lock (_quitSteps)
        {
            return string.Join(", ", _quitSteps);
        }
    }

    private void HideWindowForQuit()
    {
        CloseChatWindowForQuit();
        CloseSoundboardWindowForQuit();
        CloseCameraWindowForQuit();
        CloseMagicMirrorForQuit();
        CloseRecorderForQuit();
        StopRecordingPlaybackForQuit();
        try
        {
            if (MainWindow is StreamStudio.App.MainWindow main)
            {
                main.PrepareForQuit();
            }
            else
            {
                MainWindow?.Hide();
            }
        }
        catch (InvalidOperationException ex)
        {
            // The window had already closed (the "WebView2 is missing" window closes itself).
            _logger?.LogDebug(ex, "The window had already closed");
        }
    }

    /// <summary>The chat window over a game opens again, where she left it, if it was open when Stream Studio last closed.</summary>
    private void RestoreChatWindow()
    {
        try
        {
            _host?.Services.GetService<ChatWindowController>()?.RestoreAtStart();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't open the chat window again");
        }
    }

    /// <summary>The chat window goes with the main window, and is remembered as open for next time.</summary>
    private void CloseChatWindowForQuit()
    {
        try
        {
            _host?.Services.GetService<ChatWindowController>()?.CloseForQuit();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't close the chat window");
        }
    }

    /// <summary>The pop-out soundboard opens again, where she left it, if it was open when Stream Studio last closed.</summary>
    private void RestoreSoundboardWindow()
    {
        try
        {
            _host?.Services.GetService<SoundboardWindowController>()?.RestoreAtStart();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't open the soundboard window again");
        }
    }

    /// <summary>The pop-out soundboard goes with the main window, and is remembered as open for next time.</summary>
    private void CloseSoundboardWindowForQuit()
    {
        try
        {
            _host?.Services.GetService<SoundboardWindowController>()?.CloseForQuit();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't close the soundboard window");
        }
    }

    /// <summary>The camera window opens again, where she left it, if it was open when Stream Studio last closed.</summary>
    private void RestoreCameraWindow()
    {
        try
        {
            _host?.Services.GetService<CameraWindowController>()?.RestoreAtStart();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't open the camera window again");
        }
    }

    /// <summary>The camera window goes with the main window, and is remembered as open for next time.</summary>
    private void CloseCameraWindowForQuit()
    {
        try
        {
            _host?.Services.GetService<CameraWindowController>()?.CloseForQuit();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't close the camera window");
        }
    }

    /// <summary>The Magic Mirror closes with the main window, so it doesn't keep showing the camera while the engine stops.</summary>
    private void CloseMagicMirrorForQuit()
    {
        try
        {
            _host?.Services.GetService<IMagicMirrorWindow>()?.Close();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't close the Magic Mirror");
        }
    }

    /// <summary>The recorder closes with the main window; a recording that wasn't saved is let go.</summary>
    private void CloseRecorderForQuit()
    {
        try
        {
            _host?.Services.GetService<ISoundRecorder>()?.CloseForQuit();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't close the recorder");
        }
    }

    /// <summary>A recording being played from My recordings stops with the main window.</summary>
    private void StopRecordingPlaybackForQuit()
    {
        try
        {
            _host?.Services.GetService<IRecordingPlayer>()?.Stop();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Couldn't stop the recording that was playing ({Problem})", ex.GetType().Name);
        }
    }

    private async Task DisposeTrayIconAsync(CancellationToken cancellationToken)
    {
        try
        {
            var tray = _host?.Services.GetService<TrayIconService>();
            if (tray is not null)
            {
                await tray.StopAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Tray icon shutdown did not finish cleanly");
        }
    }

    private async Task ReleaseWebViewAsync(TimeSpan timeout)
    {
        if (MainWindow is not StreamStudio.App.MainWindow main)
        {
            return;
        }

        try
        {
            await main.ReleaseWebViewAsync().WaitAsync(timeout);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "The window's browser took too long to close");
        }
    }

    private async Task CloseOwnedObsAsync(QuitPlan plan)
    {
        if (!plan.CloseOwnedObs)
        {
            return;
        }

        var obs = _host?.Services.GetService<IObsProcess>();
        if (obs is null)
        {
            return;
        }

        try
        {
            var result = await obs.CloseOwnedForQuitAsync(plan.ObsWait).WaitAsync(plan.ObsWait + TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            if (result.Outcome == ObsQuitOutcome.LeftOpen && plan.SayWhyObsStayedOpen)
            {
                ObsLeftOpenMessage = result.Message;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Couldn't close the OBS that Stream Studio opened");
        }
    }

    private async Task FlushStudioBestEffortAsync(TimeSpan timeout)
    {
        var studio = _host?.Services.GetService<IStudioService>();
        if (studio is null)
        {
            return;
        }

        try
        {
            await studio.FlushAsync().WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Studio changes did not finish saving during shutdown");
        }
    }

    private async Task StopEngineBestEffortAsync(TimeSpan timeout)
    {
        var engine = _host?.Services.GetService<IEngineSupervisor>();
        if (engine is null)
        {
            return;
        }

        try
        {
            // ShutdownAsync ends a stuck engine itself after the timeout; the extra wait is only a safety net.
            await engine.ShutdownAsync(timeout).WaitAsync(timeout + TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "The video engine did not close cleanly");
        }
    }

    private async Task StopRelayBestEffortAsync(TimeSpan timeout)
    {
        var relay = _host?.Services.GetService<IRelayEngine>();
        if (relay is null)
        {
            return;
        }

        try
        {
            // Asked even when the relay looks stopped: it waits for a start that's under way, and MediaMTX stops too.
            using var cts = new CancellationTokenSource(timeout);
            await relay.StopAsync(cts.Token).WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Relay shutdown did not finish cleanly");
        }
    }

    private async Task StopHostBestEffortAsync(TimeSpan timeout)
    {
        if (_host is null || _hostStopped)
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(timeout);
            var stopTask = Task.Run(async () =>
            {
                await _host.StopAsync(cts.Token);
                await _host.DisposeAsync();
            });
            if (await Task.WhenAny(stopTask, Task.Delay(timeout)) == stopTask)
            {
                await stopTask;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Shutdown did not finish cleanly");
        }
        finally
        {
            _hostStopped = true;
        }
    }

    private async Task FlushLogsBestEffortAsync(TimeSpan timeout)
    {
        var logs = _host?.Services.GetService<ILogFlushService>();
        if (logs is null)
        {
            return;
        }

        try
        {
            await logs.FlushAsync(timeout).WaitAsync(timeout).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    /// <summary>
    /// Stops the background services. The host itself isn't disposed while quitting: the log and the list of helper
    /// programs are still needed, and Windows releases everything when the process ends.
    /// </summary>
    private async Task StopHostForQuitAsync(TimeSpan budget)
    {
        if (_host is null || _hostStopped)
        {
            return;
        }

        try
        {
            using var stopCts = new CancellationTokenSource(budget);
            var stopResult = await RunOnDedicatedThreadAsync(() => _host!.StopAsync(stopCts.Token), budget).ConfigureAwait(false);
            if (stopResult.Completed)
            {
                stopResult.ThrowIfFailed();
            }
            else
            {
                _logger?.LogWarning("Host stop took longer than {TimeoutMilliseconds} ms during shutdown.", budget.TotalMilliseconds);
                return;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Shutdown did not finish cleanly");
        }
        finally
        {
            _hostStopped = true;
        }
    }

    private static async Task<DedicatedThreadResult> RunOnDedicatedThreadAsync(Func<Task> action, TimeSpan timeout)
    {
        var completion = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action().GetAwaiter().GetResult();
                completion.TrySetResult(null);
            }
            catch (Exception ex)
            {
                completion.TrySetResult(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Stream Studio shutdown cleanup",
        };
        thread.Start();
        var timeoutTask = Task.Delay(timeout);
        if (await Task.WhenAny(completion.Task, timeoutTask).ConfigureAwait(false) == completion.Task)
        {
            return new DedicatedThreadResult(true, await completion.Task.ConfigureAwait(false));
        }

        return new DedicatedThreadResult(false, null);
    }

    private readonly record struct DedicatedThreadResult(bool Completed, Exception? Failure)
    {
        public void ThrowIfFailed()
        {
            if (Failure is not null)
            {
                throw Failure;
            }
        }
    }

    /// <summary>Listens for another copy of Stream Studio (asking to see the window) and for the installer (asking to quit).</summary>
    private void WatchOtherCopies()
    {
        if (_watchCts is not null)
        {
            return;
        }

        _watchCts = new CancellationTokenSource();
        var token = _watchCts.Token;
        new Thread(() => WatchOtherCopies(token)) { IsBackground = true, Name = "Stream Studio other copies" }.Start();
    }

    private void WatchOtherCopies(CancellationToken token)
    {
        List<WaitHandle> handles = [token.WaitHandle, _signals.Show, _signals.Quit, _signals.Uninstall];
        if (_signals.TrayQuit is { } trayQuit)
        {
            handles.Add(trayQuit);
        }

        var waitOn = handles.ToArray();
        while (true)
        {
            int signal;
            try
            {
                signal = WaitHandle.WaitAny(waitOn);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (signal == 0 || token.IsCancellationRequested)
            {
                return;
            }

            switch (signal)
            {
                case 1:
                    _ = Dispatcher.InvokeAsync(ShowForAnotherCopy);
                    break;
                case 2:
                    _logger?.LogInformation("An update is being installed, so Stream Studio is quitting.");
                    _ = ShutdownGracefullyAsync(QuitReason.Update);
                    break;
                case 3:
                    _logger?.LogInformation("Stream Studio is being uninstalled, so it's quitting.");
                    _ = ShutdownGracefullyAsync(QuitReason.Uninstall);
                    break;
                case 4:
                    // The end-to-end tests' stand-in for clicking Quit on the tray icon.
                    _ = Dispatcher.InvokeAsync(() => _host?.Services.GetService<IShellService>()?.RequestQuit());
                    break;
            }
        }
    }

    private void ShowForAnotherCopy()
    {
        if (_quitting)
        {
            // It can't show a window any more; the other copy waits for this one to finish closing and then opens.
            return;
        }

        _logger?.LogDebug("Another copy was started, so the window is being shown.");
        switch (MainWindow)
        {
            case IMainWindowController controller:
                controller.ShowAndActivate();
                break;
            case { } window:
                window.Show();
                window.Activate();
                break;
        }

        _logger?.LogDebug("The window was shown for another copy.");
        TrySet(_signals.Shown);
    }

    private static void TrySet(EventWaitHandle signal)
    {
        try
        {
            signal.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _watchCts?.Cancel();
        _marker.End();
        _stallLog?.Dispose();
        if (!_quitting && _host is not null && !_hostStopped)
        {
            try
            {
                var task = Task.Run(async () =>
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await _host.StopAsync(cts.Token);
                    await _host.DisposeAsync();
                });
                task.Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) { _logger?.LogWarning(ex, "Final shutdown cleanup did not finish cleanly"); }
        }
        base.OnExit(e);
    }

    private void AttachCrashReports(IServiceProvider services)
    {
        try
        {
            var settings = services.GetRequiredService<ISettingsService>();
            _crashes.Attach(
                services.GetRequiredService<ISecretMasker>(),
                services.GetRequiredService<ILogHistory>(),
                () => new CrashReportOptions(settings.Current.Problems.KeepReports, settings.Current.Problems.KeepDaysOrDefault));
            services.GetService<PreviousRunNotice>()?.Set(_marker.PreviousRunEndedUnexpectedly);
            if (_logger is not null)
            {
                AppEvents.AppStarted(_logger, System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown");
                if (_marker.PreviousRunEndedUnexpectedly) AppEvents.PreviousRunEndedUnexpectedly(_logger);
            }
            var retention = services.GetService<ILogRetention>();
            retention?.Apply(settings.Current.Problems.KeepDaysOrDefault);
            if (retention is not null) retention.Detailed = settings.Current.Problems.DetailedLog;
            var lastDays = settings.Current.Problems.KeepDaysOrDefault;
            settings.Changed += (_, _) =>
            {
                if (retention is not null) retention.Detailed = settings.Current.Problems.DetailedLog;
                var days = settings.Current.Problems.KeepDaysOrDefault;
                if (days == lastDays) return;
                lastDays = days;
                retention?.Apply(days);
                _crashes.Prune();
            };
            _crashes.SetContext("Video engine", settings.Current.UsesBuiltInEngine() ? "built in" : "own OBS");
            var crashes = _crashes;
            _ = Task.Run(() => { var cards = GraphicsCards.Read(); if (cards.Count > 0) crashes.SetContext("Graphics", string.Join("; ", cards)); });
            try { _crashes.SetContext("WebView2", Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()); }
            catch (Exception ex) { _logger?.LogDebug(ex, "Could not read the WebView2 version"); }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Problem reports will have fewer details this run");
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (IsPageTeardownError(e.Exception))
        {
            // Components disposed after a page reload can't reach their old JS objects. Nothing is broken.
            _logger?.LogDebug(e.Exception, "Ignored a JS clean-up error after the page reloaded");
            return;
        }
        _crashes.Write("window", e.Exception);

        _logger?.LogError(e.Exception, "Unhandled UI exception");

        // A test copy only logs it: a message box plays a Windows sound, which could be heard on a live stream.
        if (_fatalStartup || _quitting || SingleInstanceSignals.IsTestCopy)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - _lastUiExceptionDialog >= TimeSpan.FromSeconds(30))
        {
            _lastUiExceptionDialog = now;
            // Show it after this handler returns and owned by the main window, so the WebView isn't blocked mid-dispatch.
            Dispatcher.BeginInvoke(() =>
            {
                const string message = "Something went wrong, but Stream Studio can keep running. Try that action again.";
                if (MainWindow is { IsVisible: true } owner)
                {
                    MessageBox.Show(owner, message, "Stream Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    MessageBox.Show(message, "Stream Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            });
        }
    }

    internal static bool IsPageTeardownError(Exception exception)
    {
        switch (exception)
        {
            case System.Reflection.TargetInvocationException { InnerException: { } inner }:
                return IsPageTeardownError(inner);
            case AggregateException aggregate:
                var inners = aggregate.Flatten().InnerExceptions;
                return inners.Count > 0 && inners.All(IsPageTeardownError);
            case Microsoft.JSInterop.JSDisconnectedException:
                return true;
            case Microsoft.JSInterop.JSException js:
                return js.Message.Contains("does not exist (has it been disposed?)", StringComparison.Ordinal);
            default:
                return false;
        }
    }

    private void ShowFatalStartupDialog(Exception exception)
    {
        if (SingleInstanceSignals.IsTestCopy)
        {
            // A test copy only logs it: a message box plays a Windows sound, which could be heard on a live stream.
            return;
        }

        var message = $"Stream Studio couldn't start.\n\nLogs: {_paths.LogsDir}";
        MessageBox.Show(message, "Stream Studio couldn't start", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.DefaultDesktopOnly);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _logger?.LogError(e.Exception, "Unhandled background exception");
        _crashes.Write("background task", e.Exception);
        e.SetObserved();
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // The report first: a failing log provider can throw out of the log call and the report would never be written.
        _crashes.Write(CrashReportWriter.FatalSource, e.ExceptionObject as Exception);
        _logger?.LogCritical(e.ExceptionObject as Exception, "Fatal app exception");
    }

    /// <summary>
    /// Windows is signing out, restarting or shutting down. It only waits a few seconds for an answer, so Stream Studio
    /// closes everything here, quickly, before answering. OBS is left to Windows, which closes it too.
    /// </summary>
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Windows may end the process before OnExit runs; that is a normal way out, not a crash.
        _marker.End();
        _logger?.LogInformation("Windows is {What}, so Stream Studio is quitting.", e.ReasonSessionEnding == ReasonSessionEnding.Logoff ? "signing out" : "shutting down or restarting");
        var quit = ShutdownGracefullyAsync(QuitReason.SignOut);
        if (quit.IsCompleted)
        {
            return;
        }

        var frame = new DispatcherFrame();
        var limit = new DispatcherTimer(SignOutLimit, DispatcherPriority.Send, (_, _) => frame.Continue = false, Dispatcher);
        _ = quit.ContinueWith(_ => frame.Continue = false, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            Dispatcher.PushFrame(frame);
        }
        catch (InvalidOperationException ex)
        {
            _logger?.LogDebug(ex, "Couldn't wait for the clean-up while Windows signs out");
        }
        finally
        {
            limit.Stop();
        }
    }
}
