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
    : ICameraWindowHost, IDisposable
{
    private readonly object _gate = new();
    private readonly ILogger _logger = loggers.CreateLogger<CameraWindowHost>();

    // Asked for while its thread was starting, for once it has.
    private readonly List<Action<CameraPopOutWindow>> _early = [];
    private Dispatcher? _dispatcher;
    private Thread? _thread;
    private bool _wantOpen;
    private bool _queued;
    private bool _disposed;

    // Only touched on the window's thread.
    private bool _reconciling;
    private bool _again;
    private CameraPopOutWindow? _window;

    public event EventHandler? CloseRequested;

    public event EventHandler? ClosedUnexpectedly;

    public void Apply(bool open)
    {
        Dispatcher dispatcher;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _wantOpen = open;
            if (_dispatcher is null)
            {
                // Once its thread is going, it catches up to the latest call by itself.
                if (open && _thread is null)
                {
                    StartThread();
                }

                return;
            }

            if (_queued)
            {
                return;
            }

            _queued = true;
            dispatcher = _dispatcher;
        }

        Post(dispatcher, () =>
        {
            lock (_gate)
            {
                _queued = false;
            }

            Reconcile();
        });
    }

    public void ResizePicture(int width) => OnWindow(window => window.ResizePicture(width));

    public void BringToFront() => OnWindow(window => window.BringToFront());

    /// <summary>Does something to the open window, on its thread. Nothing happens when it's closed by then.</summary>
    private void OnWindow(Action<CameraPopOutWindow> action)
    {
        Dispatcher dispatcher;
        lock (_gate)
        {
            if (_disposed)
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
        if (_window is not { } window)
        {
            return;
        }

        try
        {
            action(window);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The camera window couldn't do what was asked");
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
            _logger.LogWarning(ex, "Couldn't start the camera window");

            // The controller is in the middle of opening it: tell it afterwards, away from its lock.
            ThreadPool.QueueUserWorkItem(_ => ClosedUnexpectedly?.Invoke(this, EventArgs.Empty));
        }
    }

    private void RunThread()
    {
        var wasOpen = false;
        try
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += OnUnhandledException;
            Action<CameraPopOutWindow>[] early;
            lock (_gate)
            {
                if (_disposed)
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
            _logger.LogWarning(ex, "The camera window's thread stopped");
        }
        finally
        {
            // Normally only after Dispose. Otherwise the next Apply starts a new thread.
            lock (_gate)
            {
                _dispatcher = null;
                _thread = null;
                _queued = false;
                _early.Clear();
                wasOpen = _window is not null && !_disposed;
            }

            if (_window is { } window)
            {
                _window = null;
                Forget(window);
                try
                {
                    window.Close();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Couldn't close the camera window as its thread stopped");
                }
            }
        }

        if (wasOpen)
        {
            ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Opens or closes the window until it matches the latest call.</summary>
    private void Reconcile()
    {
        if (_reconciling)
        {
            _again = true;
            return;
        }

        _reconciling = true;
        try
        {
            do
            {
                _again = false;
                bool open;
                lock (_gate)
                {
                    open = _wantOpen && !_disposed;
                }

                if (open && _window is null)
                {
                    OpenWindow();
                }
                else if (!open && _window is not null)
                {
                    CloseWindow();
                }
            }
            while (_again);
        }
        finally
        {
            _reconciling = false;
        }
    }

    private void OpenWindow()
    {
        CameraPopOutWindow? window = null;
        try
        {
            window = new CameraPopOutWindow(feed, settings, loggers.CreateLogger<CameraPopOutWindow>());
            window.CloseClicked += OnCloseClicked;
            window.Closed += OnWindowClosed;
            _window = window;
            window.Open();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't open the camera window");
            _window = null;
            if (window is not null)
            {
                Forget(window);
                try
                {
                    window.Close();
                }
                catch (Exception closeError)
                {
                    _logger.LogDebug(closeError, "Couldn't tidy up the camera window that didn't open");
                }
            }

            // Afterwards, so the controller hears it once this has finished.
            if (Dispatcher.FromThread(Thread.CurrentThread) is { } dispatcher)
            {
                Post(dispatcher, () => ClosedUnexpectedly?.Invoke(this, EventArgs.Empty));
            }
        }
    }

    private void CloseWindow()
    {
        var window = _window;
        _window = null;
        if (window is null)
        {
            return;
        }

        // Quietly: the controller already knows it's closing.
        Forget(window);
        try
        {
            window.Close();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't close the camera window");
        }
    }

    private void Forget(CameraPopOutWindow window)
    {
        window.CloseClicked -= OnCloseClicked;
        window.Closed -= OnWindowClosed;
    }

    /// <summary>The window went away without being asked to here (Windows closed it).</summary>
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not CameraPopOutWindow window || !ReferenceEquals(window, _window))
        {
            return;
        }

        _window = null;
        Forget(window);
        _logger.LogInformation("The camera window closed without being asked to.");
        ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);
    }

    private void OnCloseClicked(object? sender, EventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger.LogWarning(e.Exception, "Something went wrong in the camera window");
        e.Handled = true;
    }

    private void Post(Dispatcher dispatcher, Action action)
    {
        try
        {
            if (!dispatcher.HasShutdownStarted)
            {
                _ = dispatcher.InvokeAsync(action);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't reach the camera window's thread");
        }
    }

    /// <summary>Closes the window and ends its thread, without waiting for either.</summary>
    public void Dispose()
    {
        Dispatcher? dispatcher;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _wantOpen = false;
            _early.Clear();
            dispatcher = _dispatcher;
        }

        if (dispatcher is null)
        {
            return;
        }

        try
        {
            if (!dispatcher.HasShutdownStarted)
            {
                _ = dispatcher.InvokeAsync(Reconcile);
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't stop the camera window's thread");
        }
    }
}
