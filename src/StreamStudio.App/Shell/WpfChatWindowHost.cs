using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using StreamStudio.App.Shell.Windows;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Platforms;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Presentation.Platforms;
using StreamStudio.Core.Settings;

namespace StreamStudio.App.Shell;

/// <summary>
/// Shows and hides the chat window over a game (<see cref="GameChatWindow"/>) as <see cref="ChatWindowController"/>
/// asks. Calls can come from any thread; the window always catches up on the UI thread to the latest one. Each time
/// it opens, it gets its own view of the shared chat feed, which only listens: the controller holds the lease.
/// </summary>
internal sealed class WpfChatWindowHost(
    IChatFeed feed,
    ISettingsService settings,
    IHotkeyService hotkeys,
    TimeProvider time,
    StreamStudio.Core.Recording.IStreamRecording recording,
    ILoggerFactory loggers,
    IEnumerable<IChannelPlatform> platforms)
    : IChatWindowHost, IDisposable
{
    private readonly object _gate = new();
    private readonly ILogger _logger = loggers.CreateLogger<WpfChatWindowHost>();
    private readonly IChannelPlatform[] _platforms = [.. platforms];
    private bool _wantOpen;
    private bool _wantLocked = true;
    private bool _queued;
    private bool _disposed;
    private volatile ChatWindowScreen? _screen;

    // Only touched on the UI thread.
    private bool _reconciling;
    private bool _again;
    private GameChatWindow? _window;
    private ChatWindowFeed? _chat;
    private bool _watchingViewers;
    private string? _viewers;
    private bool _viewersShowing;

    public event EventHandler? CloseRequested;

    public event EventHandler? LockRequested;

    public event EventHandler? ClosedUnexpectedly;

    public event EventHandler? ScreenChanged;

    public ChatWindowScreen? Screen => _screen;

    /// <summary>The window while it's showing (for checks).</summary>
    internal GameChatWindow? Window => _window;

    public void Apply(bool open, bool locked)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _wantOpen = open;
            _wantLocked = locked;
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

    /// <summary>Opens, closes, locks or unlocks the window until it matches the latest call.</summary>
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
                bool open, locked;
                lock (_gate)
                {
                    open = _wantOpen && !_disposed;
                    locked = _wantLocked;
                }

                if (open && _window is null)
                {
                    OpenWindow(locked);
                }
                else if (!open && _window is not null)
                {
                    CloseWindow();
                }
                else
                {
                    _window?.SetLocked(locked);
                }
            }
            while (_again);
        }
        finally
        {
            _reconciling = false;
        }
    }

    private void OpenWindow(bool locked)
    {
        ChatWindowFeed? chat = null;
        GameChatWindow? window = null;
        try
        {
            chat = new ChatWindowFeed(feed, time);
            window = new GameChatWindow(chat, settings, loggers.CreateLogger<GameChatWindow>(), locked, LockHint());
            window.CloseClicked += OnCloseClicked;
            window.LockClicked += OnLockClicked;
            window.ClipClicked += OnClipClicked;
            window.WhereChanged += OnWhereChanged;
            window.Closed += OnWindowClosed;
            _window = window;
            _chat = chat;
            hotkeys.Changed += OnHotkeysChanged;
            WatchViewers(true);
            _viewers = ChannelWords.ChatWindowText(_platforms);
            window.SetViewers(_viewers);
            window.Open();
            NoteViewers(window);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't open the chat window");
            _window = null;
            _chat = null;
            _screen = null;
            hotkeys.Changed -= OnHotkeysChanged;
            WatchViewers(false);
            if (window is not null)
            {
                Forget(window);
                try
                {
                    window.Close();
                }
                catch (Exception closeError)
                {
                    _logger.LogDebug(closeError, "Couldn't tidy up the chat window that didn't open");
                }
            }

            chat?.Dispose();

            // The controller is in the middle of opening it: tell it afterwards.
            RaiseClosedUnexpectedly(later: true);
        }
    }

    private void CloseWindow()
    {
        var window = _window;
        var chat = _chat;
        _window = null;
        _chat = null;

        // Quietly: the controller already knows it's closing, and this can run inside its Apply.
        _screen = null;
        hotkeys.Changed -= OnHotkeysChanged;
        WatchViewers(false);
        if (window is not null)
        {
            Forget(window);
            try
            {
                window.Close();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't close the chat window");
            }
        }

        chat?.Dispose();
    }

    private void Forget(GameChatWindow window)
    {
        window.CloseClicked -= OnCloseClicked;
        window.LockClicked -= OnLockClicked;
        window.ClipClicked -= OnClipClicked;
        window.WhereChanged -= OnWhereChanged;
        window.Closed -= OnWindowClosed;
    }

    /// <summary>The window worked out which screen it's on (after opening, a drag, or a change of screens).</summary>
    private void OnWhereChanged(object? sender, EventArgs e)
    {
        if (sender is not GameChatWindow window || !ReferenceEquals(window, _window)) return;
        var where = window.Where;
        if (Equals(where, _screen)) return;
        _screen = where;
        ScreenChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The window closed without being asked to here (Windows closed it, or Stream Studio is stopping).</summary>
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not GameChatWindow window || !ReferenceEquals(window, _window)) return;
        var chat = _chat;
        _window = null;
        _chat = null;
        _screen = null;
        hotkeys.Changed -= OnHotkeysChanged;
        WatchViewers(false);
        Forget(window);
        chat?.Dispose();
        _logger.LogInformation("The chat window closed without being asked to.");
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

    private async void OnClipClicked(object? sender, EventArgs e)
    {
        if (sender is not GameChatWindow window) return;
        window.SetClipState(busy: true, "Saving...");
        string text;
        try
        {
            var result = await recording.ClipAsync();
            text = result.Success ? "Clip saved" : "No clip";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't save a clip from the chat window");
            text = "No clip";
        }

        window.SetClipState(busy: false, text);
        await Task.Delay(3000);
        window.SetClipState(busy: false, null);
    }

    private void OnLockClicked(object? sender, EventArgs e) => LockRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The shortcut changed (or another app took it): the toolbar's hint says how to lock it now.</summary>
    private void OnHotkeysChanged(object? sender, EventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess())
        {
            UpdateLockHint();
        }
        else
        {
            _ = dispatcher.InvokeAsync(UpdateLockHint);
        }
    }

    private void UpdateLockHint() => _window?.SetLockHint(LockHint());

    private string LockHint() => ChatWindowPresenter.LockHint(settings.Current.Hotkeys.ChatWindow, hotkeys.Current);

    /// <summary>Listens for her viewer count only while the window is showing (on the UI thread).</summary>
    private void WatchViewers(bool on)
    {
        if (!on) _viewersShowing = false;
        if (on == _watchingViewers) return;
        _watchingViewers = on;
        foreach (var platform in _platforms)
        {
            if (on)
            {
                platform.Changed += OnPlatformChanged;
            }
            else
            {
                platform.Changed -= OnPlatformChanged;
            }
        }
    }

    /// <summary>Her viewer count or connection changed (on any thread).</summary>
    private void OnPlatformChanged(object? sender, EventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess())
        {
            UpdateViewers();
        }
        else
        {
            _ = dispatcher.InvokeAsync(UpdateViewers);
        }
    }

    /// <summary>The window's small viewer line changes only when the words do.</summary>
    private void UpdateViewers()
    {
        if (_window is not { } window) return;
        var text = ChannelWords.ChatWindowText(_platforms);
        if (string.Equals(text, _viewers, StringComparison.Ordinal)) return;
        _viewers = text;
        window.SetViewers(text);
        NoteViewers(window);
    }

    /// <summary>Logs when the viewer line appears or goes (never the number), so checks can see it without reading the window.</summary>
    private void NoteViewers(GameChatWindow window)
    {
        var showing = window.ViewersShown is not null;
        if (showing == _viewersShowing) return;
        _viewersShowing = showing;
        if (showing)
        {
            _logger.LogInformation("The chat window shows the viewer count.");
        }
        else
        {
            _logger.LogInformation("The chat window stopped showing the viewer count.");
        }
    }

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
            // The UI thread is gone or going: the window goes with it, so only stop listening to chat.
            hotkeys.Changed -= OnHotkeysChanged;
            foreach (var platform in _platforms) platform.Changed -= OnPlatformChanged;
            _chat?.Dispose();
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
