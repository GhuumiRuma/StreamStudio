using System.Diagnostics;
using System.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Camera;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Sounds;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Studio;

namespace StreamStudio.App.Shell;

/// <summary>
/// The work of closing Stream Studio, and of reopening the pop-out windows at the start: each step is best effort,
/// logged, and timed, so one stuck step never holds up the others. <see cref="App"/> decides when it all happens.
/// </summary>
internal sealed class QuitCoordinator(Func<Window?> mainWindow)
{
    private readonly Func<Window?> _mainWindow = mainWindow;
    private readonly List<string> _quitSteps = [];

    public WebApplication? Host { get; set; }

    public ILogger? Logger { get; set; }

    public HelperProcesses? Helpers { get; set; }

    /// <summary>True once the host's services have been stopped, so nothing stops them twice.</summary>
    public bool HostStopped { get; private set; }

    /// <summary>Set when the OBS that Stream Studio opened had to stay open. It's said once Stream Studio has closed.</summary>
    public string? ObsLeftOpenMessage { get; private set; }

    public async Task CleanUpAsync(QuitPlan plan, Func<Task>? beforeCleanup)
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
                Logger?.LogWarning(ex, "Couldn't finish what had to happen before quitting");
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
        if (Helpers is not null)
        {
            await Helpers.WaitUntilAllClosedAsync(TimeSpan.FromSeconds(2));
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
    public string QuitStepsSoFar()
    {
        lock (_quitSteps)
        {
            return string.Join(", ", _quitSteps);
        }
    }

    public void HideWindowForQuit()
    {
        CloseChatWindowForQuit();
        CloseSoundboardWindowForQuit();
        CloseCameraWindowForQuit();
        CloseMagicMirrorForQuit();
        CloseRecorderForQuit();
        StopRecordingPlaybackForQuit();
        try
        {
            if (_mainWindow() is StreamStudio.App.MainWindow main)
            {
                main.PrepareForQuit();
            }
            else
            {
                _mainWindow()?.Hide();
            }
        }
        catch (InvalidOperationException ex)
        {
            // The window had already closed (the "WebView2 is missing" window closes itself).
            Logger?.LogDebug(ex, "The window had already closed");
        }
    }

    /// <summary>The chat window over a game opens again, where she left it, if it was open when Stream Studio last closed.</summary>
    public void RestoreChatWindow()
    {
        try
        {
            Host?.Services.GetService<ChatWindowController>()?.RestoreAtStart();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Couldn't open the chat window again");
        }
    }

    /// <summary>The chat window goes with the main window, and is remembered as open for next time.</summary>
    public void CloseChatWindowForQuit()
    {
        try
        {
            Host?.Services.GetService<ChatWindowController>()?.CloseForQuit();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Couldn't close the chat window");
        }
    }

    /// <summary>The pop-out soundboard opens again, where she left it, if it was open when Stream Studio last closed.</summary>
    public void RestoreSoundboardWindow()
    {
        try
        {
            Host?.Services.GetService<SoundboardWindowController>()?.RestoreAtStart();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Couldn't open the soundboard window again");
        }
    }

    /// <summary>The pop-out soundboard goes with the main window, and is remembered as open for next time.</summary>
    public void CloseSoundboardWindowForQuit()
    {
        try
        {
            Host?.Services.GetService<SoundboardWindowController>()?.CloseForQuit();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Couldn't close the soundboard window");
        }
    }

    /// <summary>The camera window opens again, where she left it, if it was open when Stream Studio last closed.</summary>
    public void RestoreCameraWindow()
    {
        try
        {
            Host?.Services.GetService<CameraWindowController>()?.RestoreAtStart();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Couldn't open the camera window again");
        }
    }

    /// <summary>The camera window goes with the main window, and is remembered as open for next time.</summary>
    public void CloseCameraWindowForQuit()
    {
        try
        {
            Host?.Services.GetService<CameraWindowController>()?.CloseForQuit();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Couldn't close the camera window");
        }
    }

    /// <summary>The Magic Mirror closes with the main window, so it doesn't keep showing the camera while the engine stops.</summary>
    public void CloseMagicMirrorForQuit()
    {
        try
        {
            Host?.Services.GetService<IMagicMirrorWindow>()?.Close();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Couldn't close the Magic Mirror");
        }
    }

    /// <summary>The recorder closes with the main window; a recording that wasn't saved is let go.</summary>
    public void CloseRecorderForQuit()
    {
        try
        {
            Host?.Services.GetService<ISoundRecorder>()?.CloseForQuit();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Couldn't close the recorder");
        }
    }

    /// <summary>A recording being played from My recordings stops with the main window.</summary>
    public void StopRecordingPlaybackForQuit()
    {
        try
        {
            Host?.Services.GetService<IRecordingPlayer>()?.Stop();
        }
        catch (Exception ex)
        {
            Logger?.LogWarning("Couldn't stop the recording that was playing ({Problem})", ex.GetType().Name);
        }
    }

    public async Task DisposeTrayIconAsync(CancellationToken cancellationToken)
    {
        try
        {
            var tray = Host?.Services.GetService<TrayIconService>();
            if (tray is not null)
            {
                await tray.StopAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Tray icon shutdown did not finish cleanly");
        }
    }

    public async Task ReleaseWebViewAsync(TimeSpan timeout)
    {
        if (_mainWindow() is not StreamStudio.App.MainWindow main)
        {
            return;
        }

        try
        {
            await main.ReleaseWebViewAsync().WaitAsync(timeout);
        }
        catch (Exception ex)
        {
            Logger?.LogDebug(ex, "The window's browser took too long to close");
        }
    }

    public async Task CloseOwnedObsAsync(QuitPlan plan)
    {
        if (!plan.CloseOwnedObs)
        {
            return;
        }

        var obs = Host?.Services.GetService<IObsProcess>();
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
            Logger?.LogWarning(ex, "Couldn't close the OBS that Stream Studio opened");
        }
    }

    public async Task FlushStudioBestEffortAsync(TimeSpan timeout)
    {
        var studio = Host?.Services.GetService<IStudioService>();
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
            Logger?.LogWarning(ex, "Studio changes did not finish saving during shutdown");
        }
    }

    public async Task StopEngineBestEffortAsync(TimeSpan timeout)
    {
        var engine = Host?.Services.GetService<IEngineSupervisor>();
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
            Logger?.LogWarning(ex, "The video engine did not close cleanly");
        }
    }

    public async Task StopRelayBestEffortAsync(TimeSpan timeout)
    {
        var relay = Host?.Services.GetService<IRelayEngine>();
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
            Logger?.LogWarning(ex, "Relay shutdown did not finish cleanly");
        }
    }

    public async Task StopHostBestEffortAsync(TimeSpan timeout)
    {
        if (Host is null || HostStopped)
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(timeout);
            var stopTask = Task.Run(async () =>
            {
                await Host.StopAsync(cts.Token);
                await Host.DisposeAsync();
            });
            if (await Task.WhenAny(stopTask, Task.Delay(timeout)) == stopTask)
            {
                await stopTask;
            }
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Shutdown did not finish cleanly");
        }
        finally
        {
            HostStopped = true;
        }
    }

    public async Task FlushLogsBestEffortAsync(TimeSpan timeout)
    {
        var logs = Host?.Services.GetService<ILogFlushService>();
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
    public async Task StopHostForQuitAsync(TimeSpan budget)
    {
        if (Host is null || HostStopped)
        {
            return;
        }

        try
        {
            using var stopCts = new CancellationTokenSource(budget);
            var stopResult = await RunOnDedicatedThreadAsync(() => Host!.StopAsync(stopCts.Token), budget).ConfigureAwait(false);
            if (stopResult.Completed)
            {
                stopResult.ThrowIfFailed();
            }
            else
            {
                Logger?.LogWarning("Host stop took longer than {TimeoutMilliseconds} ms during shutdown.", budget.TotalMilliseconds);
                return;
            }
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Shutdown did not finish cleanly");
        }
        finally
        {
            HostStopped = true;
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
}
