using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.App.Shell.Windows;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Sounds;
using StreamStudio.Core.Studio;

namespace StreamStudio.App.Shell;

/// <summary>
/// Shows and hides the pop-out soundboard (<see cref="GameSoundboardWindow"/>) as <see cref="SoundboardWindowController"/>
/// asks. Calls can come from any thread; the window always catches up on the UI thread to the latest one. Each time it
/// opens, it gets its own <see cref="SoundboardWindowModel"/>, which stops listening when it closes.
/// </summary>
internal sealed class WpfSoundboardWindowHost(
    IStudioStateProvider studio,
    IStudioEvents events,
    ISettingsService settings,
    ISoundKeys keys,
    TimeProvider time,
    ILoggerFactory loggers)
    : ISoundboardWindowHost, IDisposable
{
    private readonly object _gate = new();
    private readonly ILogger _logger = loggers.CreateLogger<WpfSoundboardWindowHost>();
    private bool _wantOpen;
    private bool _queued;
    private bool _disposed;

    // Only touched on the UI thread.
    private bool _reconciling;
    private bool _again;
    private GameSoundboardWindow? _window;
    private SoundboardWindowModel? _model;

    public event EventHandler? CloseRequested;

    public event EventHandler? ClosedUnexpectedly;

    /// <summary>The window while it's showing (for checks).</summary>
    internal GameSoundboardWindow? Window => _window;

    public void Apply(bool open)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _wantOpen = open;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess())
        {
            Reconcile();
            return;
        }

        lock (_gate)
        {
            if (_queued) return;
            _queued = true;
        }

        _ = dispatcher.InvokeAsync(() =>
        {
            lock (_gate) _queued = false;
            Reconcile();
        });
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
                lock (_gate) open = _wantOpen && !_disposed;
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
        SoundboardWindowModel? model = null;
        GameSoundboardWindow? window = null;
        try
        {
            model = new SoundboardWindowModel(studio, events, settings, keys, time, loggers.CreateLogger<SoundboardWindowModel>());
            window = new GameSoundboardWindow(model, settings, loggers.CreateLogger<GameSoundboardWindow>());
            window.CloseClicked += OnCloseClicked;
            window.Closed += OnWindowClosed;
            _window = window;
            _model = model;
            window.Open();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't open the soundboard window");
            _window = null;
            _model = null;
            if (window is not null)
            {
                Forget(window);
                try
                {
                    window.Close();
                }
                catch (Exception closeError)
                {
                    _logger.LogDebug(closeError, "Couldn't tidy up the soundboard window that didn't open");
                }
            }

            model?.Dispose();

            // The controller is in the middle of opening it: tell it afterwards.
            RaiseClosedUnexpectedly(later: true);
        }
    }

    private void CloseWindow()
    {
        var window = _window;
        var model = _model;
        _window = null;
        _model = null;

        // Quietly: the controller already knows it's closing, and this can run inside its Apply.
        if (window is not null)
        {
            Forget(window);
            try
            {
                window.Close();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't close the soundboard window");
            }
        }

        model?.Dispose();
    }

    private void Forget(GameSoundboardWindow window)
    {
        window.CloseClicked -= OnCloseClicked;
        window.Closed -= OnWindowClosed;
    }

    /// <summary>The window closed without being asked to here (Windows closed it, or Stream Studio is stopping).</summary>
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not GameSoundboardWindow window || !ReferenceEquals(window, _window)) return;
        var model = _model;
        _window = null;
        _model = null;
        Forget(window);
        model?.Dispose();
        _logger.LogInformation("The soundboard window closed without being asked to.");
        RaiseClosedUnexpectedly(later: _reconciling);
    }

    private void RaiseClosedUnexpectedly(bool later)
    {
        if (!later)
        {
            ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);
            return;
        }

        _ = dispatcher.InvokeAsync(() => ClosedUnexpectedly?.Invoke(this, EventArgs.Empty), DispatcherPriority.Normal);
    }

    private void OnCloseClicked(object? sender, EventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _wantOpen = false;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            // The UI thread is gone or going: the window goes with it, so only stop listening.
            _model?.Dispose();
            return;
        }

        if (dispatcher.CheckAccess())
        {
            Reconcile();
        }
        else
        {
            _ = dispatcher.InvokeAsync(Reconcile);
        }
    }
}
