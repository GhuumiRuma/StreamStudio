using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Camera;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Settings;

namespace StreamStudio.App.Shell;

/// <summary>
/// Shows and hides the camera window (<see cref="CameraPopOutWindow"/>) as <see cref="CameraWindowController"/> asks.
/// The window has a thread of its own, started the first time it opens, so its picture keeps flowing however busy the
/// main window is. Calls come from any thread and only queue work there; the window always catches up to the latest
/// one. Nothing here waits for that thread.
/// </summary>
internal sealed class CameraWindowHost(IEngineFrameFeed feed, ISettingsService settings, ILoggerFactory loggers)
    : ReconcilingWindowHost<CameraPopOutWindow, bool>(loggers.CreateLogger<CameraWindowHost>(), "camera window"), ICameraWindowHost
{
    // Asked for while its thread was starting, for once it has.
    private readonly List<Action<CameraPopOutWindow>> _early = [];
    private Dispatcher? _dispatcher;
    private Thread? _thread;

    public void ResizePicture(int width) => OnWindow(window => window.ResizePicture(width));

    public void BringToFront() => OnWindow(window => window.BringToFront());

    // Calls come inside the controller's lock, and closing the window saves where it is: that never runs under the lock.
    protected override bool CatchesUpAtOnce => false;

    protected override bool IsOpen(bool state) => state;

    protected override CameraPopOutWindow Create(bool state) => new(feed, settings, loggers.CreateLogger<CameraPopOutWindow>());

    /// <summary>Starts the window's thread the first time it opens. Once that's going, it catches up to the latest call by itself.</summary>
    protected override Dispatcher? WindowDispatcher(bool opening)
    {
        if (opening && _dispatcher is null && _thread is null)
        {
            StartThread();
        }

        return _dispatcher;
    }

    /// <summary>Ends the window's thread once it has closed the window, without waiting for either.</summary>
    protected override void Disposed(Dispatcher dispatcher)
    {
        try
        {
            if (!dispatcher.HasShutdownStarted)
            {
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Couldn't stop the camera window's thread");
        }
    }

    /// <summary>Does something to the open window, on its thread. Nothing happens when it's closed by then.</summary>
    private void OnWindow(Action<CameraPopOutWindow> action)
    {
        Dispatcher dispatcher;
        lock (Gate)
        {
            if (IsDisposed)
            {
                return;
            }

            if (_dispatcher is null)
            {
                if (_thread is not null)
                {
                    _early.Add(action);
                }

                return;
            }

            dispatcher = _dispatcher;
        }

        Post(dispatcher, () => Run(action));
    }

    private void Run(Action<CameraPopOutWindow> action)
    {
        if (Window is not { } window)
        {
            return;
        }

        try
        {
            action(window);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "The camera window couldn't do what was asked");
        }
    }

    /// <summary>Starts the window's thread. Called inside the lock.</summary>
    private void StartThread()
    {
        var thread = new Thread(RunThread) { IsBackground = true, Name = "Camera window" };
        thread.SetApartmentState(ApartmentState.STA);
        try
        {
            thread.Start();
            _thread = thread;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Couldn't start the camera window");

            // The controller is in the middle of opening it: tell it afterwards, away from its lock.
            ThreadPool.QueueUserWorkItem(_ => RaiseClosedUnexpectedly(later: false));
        }
    }

    private void RunThread()
    {
        try
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += OnUnhandledException;
            Action<CameraPopOutWindow>[] early;
            lock (Gate)
            {
                if (IsDisposed)
                {
                    return;
                }

                _dispatcher = dispatcher;
                early = [.. _early];
                _early.Clear();
            }

            _ = dispatcher.InvokeAsync(Reconcile);
            foreach (var action in early)
            {
                _ = dispatcher.InvokeAsync(() => Run(action));
            }

            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "The camera window's thread stopped");
        }
        finally
        {
            // Normally only after Dispose. Otherwise the next Apply starts a new thread.
            lock (Gate)
            {
                _dispatcher = null;
                _thread = null;
                _early.Clear();
            }

            WindowThreadStopped();
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.LogWarning(e.Exception, "Something went wrong in the camera window");
        e.Handled = true;
    }
}
