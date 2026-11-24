using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.App.Recording;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;

namespace StreamStudio.App.Shell;

/// <summary>
/// Shows the recorder window (<see cref="RecorderWindow"/>) for <see cref="SoundRecorder"/>. The recorder calls from any
/// thread; the window is only ever touched on the UI thread.
/// </summary>
internal sealed class WpfRecorderWindowHost(ILogger<WpfRecorderWindowHost> logger) : IRecorderWindowHost
{
    private readonly object _gate = new();
    private RecorderWindow? _window;

    /// <summary>The window while it's showing (for checks).</summary>
    internal RecorderWindow? Window
    {
        get { lock (_gate) return _window; }
    }

    public void Open(RecorderSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var dispatcher = UiDispatcher() ?? throw new InvalidOperationException("Stream Studio is closing, so the recorder can't open.");
        if (dispatcher.CheckAccess())
        {
            OpenOnUiThread(session);
            return;
        }

        // A failure goes back to the recorder that asked, not to the UI thread.
        Exception? failure = null;
        dispatcher.Invoke(() =>
        {
            try
            {
                OpenOnUiThread(session);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    // The window is taken from here as soon as this is called, so a recording started straight after can't have its
    // window closed by the end of the one before.
    public void Close()
    {
        RecorderWindow? window;
        lock (_gate)
        {
            window = _window;
            _window = null;
        }

        if (window is not null)
        {
            Post(window, static w => w.CloseForHost(), "close");
        }
    }

    public void BringToFront()
    {
        RecorderWindow? window;
        lock (_gate)
        {
            window = _window;
        }

        if (window is not null)
        {
            Post(window, static w => w.BringToFront(), "bring forward");
        }
    }

    private void OpenOnUiThread(RecorderSession session)
    {
        // There is only ever one. A window left over (it shouldn't be) goes before the new one comes.
        RecorderWindow? left;
        lock (_gate)
        {
            left = _window;
            _window = null;
        }

        if (left is not null)
        {
            logger.LogWarning("A recorder window was still open, so it was closed.");
            Forget(left);
            try
            {
                left.CloseForHost();
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Couldn't close the recorder window that was left open");
            }
        }

        var window = new RecorderWindow(session, logger);
        window.Closed += OnWindowClosed;
        lock (_gate) _window = window;
        try
        {
            window.Open();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't open the recorder window");
            lock (_gate)
            {
                if (ReferenceEquals(_window, window))
                {
                    _window = null;
                }
            }

            Forget(window);
            try
            {
                window.CloseForHost();
            }
            catch (Exception closeError)
            {
                logger.LogDebug(closeError, "Couldn't tidy up the recorder window that didn't open");
            }

            throw;
        }
    }

    private void Forget(RecorderWindow window) => window.Closed -= OnWindowClosed;

    // Windows closed it (the app is stopping), not the recorder; the window has already let the session go.
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not RecorderWindow window)
        {
            return;
        }

        Forget(window);
        lock (_gate)
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null;
            }
        }
    }

    private void Post(RecorderWindow window, Action<RecorderWindow> action, string what)
    {
        var dispatcher = UiDispatcher();
        if (dispatcher is null)
        {
            return;
        }

        // Always later, never on the spot: it can be asked from inside the window's own Closing event, where closing is refused.
        try
        {
            _ = dispatcher.InvokeAsync(
                () =>
                {
                    try
                    {
                        action(window);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Couldn't {Action} the recorder window", what);
                    }
                },
                DispatcherPriority.Normal);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogDebug(ex, "The app stopped before the recorder window could {Action}", what);
        }
    }

    private static Dispatcher? UiDispatcher()
    {
        var dispatcher = Application.Current?.Dispatcher;
        return dispatcher is null || dispatcher.HasShutdownStarted ? null : dispatcher;
    }
}
