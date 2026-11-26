using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Shell;

namespace StreamStudio.App.Shell;

/// <summary>What a <see cref="ReconcilingWindowHost{TWindow, TState}"/> needs from its window.</summary>
internal interface IHostedWindow
{
    /// <summary>She pressed its close button. It stays open until it's closed with <see cref="Close"/>.</summary>
    event EventHandler? CloseClicked;

    /// <summary>It has closed.</summary>
    event EventHandler? Closed;

    /// <summary>Shows it where she left it.</summary>
    void Open();

    void Close();
}

/// <summary>
/// Shows and hides a pop-out window as its controller asks. Calls can come from any thread and return straight away;
/// the window catches up on its own thread, always to the latest call, and calls that come while it's busy are caught
/// up with in one go. A window that goes away without being asked to is reported, after whatever was opening or closing
/// it has finished.
/// </summary>
/// <typeparam name="TWindow">The window, made afresh each time it opens.</typeparam>
/// <typeparam name="TState">What the window shows: whether it's open, and anything else it has (the chat window's lock).</typeparam>
internal abstract class ReconcilingWindowHost<TWindow, TState>(ILogger logger, string name) : IPopOutWindowHost<TState>, IDisposable
    where TWindow : class, IHostedWindow
    where TState : struct
{
    private TState _wanted;
    private bool _queued;
    private bool _disposed;

    // Only touched on the window's thread.
    private bool _reconciling;
    private bool _again;

    public event EventHandler? CloseRequested;

    public event EventHandler? ClosedUnexpectedly;

    /// <summary>The window while it's showing (also for checks). Only on its thread.</summary>
    internal TWindow? Window { get; private set; }

    /// <summary>Guards what any thread may change: the latest call, and a host's own window thread.</summary>
    protected object Gate { get; } = new();

    protected ILogger Logger { get; } = logger;

    /// <summary>True once <see cref="Dispose"/> has run. Read it inside <see cref="Gate"/>.</summary>
    protected bool IsDisposed => _disposed;

    /// <summary>
    /// Whether a call made on the window's thread catches the window up there and then. Otherwise it's always queued, so
    /// the window opens or closes only after the controller has let go of its lock.
    /// </summary>
    protected virtual bool CatchesUpAtOnce => true;

    public void Apply(TState state)
    {
        Dispatcher? dispatcher;
        var now = false;
        lock (Gate)
        {
            if (_disposed) return;
            _wanted = state;
            dispatcher = WindowDispatcher(opening: IsOpen(state));
            if (dispatcher is null || dispatcher.HasShutdownStarted) return;
            if (CatchesUpAtOnce && dispatcher.CheckAccess())
            {
                now = true;
            }
            else if (_queued)
            {
                return;
            }
            else
            {
                _queued = true;
            }
        }

        if (now)
        {
            Reconcile();
            return;
        }

        Post(dispatcher, () =>
        {
            lock (Gate) _queued = false;
            Reconcile();
        });
    }

    public void Dispose()
    {
        Dispatcher? dispatcher;
        lock (Gate)
        {
            if (_disposed) return;
            _disposed = true;
            dispatcher = WindowDispatcher(opening: false);
        }

        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            // The window's thread is gone or going, and the window with it: only let go of what came with it.
            Release();
            return;
        }

        if (CatchesUpAtOnce && dispatcher.CheckAccess())
        {
            Reconcile();
        }
        else
        {
            Post(dispatcher, Reconcile);
        }

        Disposed(dispatcher);
    }

    protected abstract bool IsOpen(TState state);

    /// <summary>Makes the window for <paramref name="state"/>, and anything it needs while it's open (let go of by <see cref="Release"/>).</summary>
    protected abstract TWindow Create(TState state);

    /// <summary>Shows the window just made, once its close button and closing are listened to.</summary>
    protected virtual void Show(TWindow window, TState state) => window.Open();

    /// <summary>Brings the open window up to <paramref name="state"/>.</summary>
    protected virtual void Update(TWindow window, TState state)
    {
    }

    /// <summary>Stops listening to the window, before it's closed or once it has gone.</summary>
    protected virtual void Forget(TWindow window)
    {
        window.CloseClicked -= OnCloseClicked;
        window.Closed -= OnWindowClosed;
    }

    /// <summary>Lets go of what came with the window (see <see cref="Create"/>), once it's closed or couldn't open.</summary>
    protected virtual void Release()
    {
    }

    /// <summary>
    /// The dispatcher of the window's thread, or null while there isn't one. Called inside <see cref="Gate"/>. The window
    /// lives on the app's UI thread unless a host has a thread of its own, which it can start when the window is wanted
    /// <paramref name="opening"/>.
    /// </summary>
    protected virtual Dispatcher? WindowDispatcher(bool opening) => Application.Current?.Dispatcher;

    /// <summary>Runs once <see cref="Dispose"/> has asked the window to close: a host with a thread of its own ends it here.</summary>
    protected virtual void Disposed(Dispatcher dispatcher)
    {
    }

    /// <summary>Opens, closes or updates the window until it matches the latest call. Only on the window's thread.</summary>
    protected void Reconcile()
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
                TState wanted;
                bool open;
                lock (Gate)
                {
                    wanted = _wanted;
                    open = IsOpen(wanted) && !_disposed;
                }

                if (open && Window is null)
                {
                    OpenWindow(wanted);
                }
                else if (!open && Window is not null)
                {
                    CloseWindow();
                }
                else if (Window is { } window)
                {
                    Update(window, wanted);
                }
            }
            while (_again);
        }
        finally
        {
            _reconciling = false;
        }
    }

    /// <summary>Queues work on the window's thread, unless that thread is stopping.</summary>
    protected void Post(Dispatcher dispatcher, Action action)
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
            Logger.LogDebug(ex, "Couldn't reach the {Window}'s thread", name);
        }
    }

    /// <param name="later">Raise it once whatever is running on the window's thread has finished, as when it's in the middle of opening it.</param>
    protected void RaiseClosedUnexpectedly(bool later)
    {
        if (later && Dispatcher.FromThread(Thread.CurrentThread) is { HasShutdownStarted: false } dispatcher)
        {
            _ = dispatcher.InvokeAsync(() => ClosedUnexpectedly?.Invoke(this, EventArgs.Empty), DispatcherPriority.Normal);
            return;
        }

        ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The window's own thread has stopped (normally only after <see cref="Dispose"/>): the window goes with it, and when
    /// it was open the controller hears it went without being asked to. The next call queues its work afresh.
    /// </summary>
    protected void WindowThreadStopped()
    {
        bool wasOpen;
        lock (Gate)
        {
            _queued = false;
            wasOpen = Window is not null && !_disposed;
        }

        if (Window is { } window)
        {
            Window = null;
            Forget(window);
            try
            {
                window.Close();
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Couldn't close the {Window} as its thread stopped", name);
            }
        }

        if (wasOpen)
        {
            ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OpenWindow(TState state)
    {
        TWindow? window = null;
        try
        {
            window = Create(state);
            window.CloseClicked += OnCloseClicked;
            window.Closed += OnWindowClosed;
            Window = window;
            Show(window, state);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Couldn't open the {Window}", name);
            Window = null;
            if (window is not null)
            {
                Forget(window);
                try
                {
                    window.Close();
                }
                catch (Exception closeError)
                {
                    Logger.LogDebug(closeError, "Couldn't tidy up the {Window} that didn't open", name);
                }
            }

            Release();

            // The controller is in the middle of opening it: tell it afterwards.
            RaiseClosedUnexpectedly(later: true);
        }
    }

    private void CloseWindow()
    {
        var window = Window;
        Window = null;
        if (window is null) return;

        // Quietly: the controller already knows it's closing, and this can run inside its Apply.
        Forget(window);
        try
        {
            window.Close();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Couldn't close the {Window}", name);
        }

        Release();
    }

    /// <summary>The window closed without being asked to here (Windows closed it, or Stream Studio is stopping).</summary>
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not TWindow window || !ReferenceEquals(window, Window)) return;
        Window = null;
        Forget(window);
        Release();
        Logger.LogInformation("The {Window} closed without being asked to.", name);
        RaiseClosedUnexpectedly(later: _reconciling);
    }

    private void OnCloseClicked(object? sender, EventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
