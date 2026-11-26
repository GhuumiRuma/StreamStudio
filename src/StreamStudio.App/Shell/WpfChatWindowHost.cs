using System.Windows;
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
/// asks, on the UI thread. Each time it opens, it gets its own view of the shared chat feed, which only listens: the
/// controller holds the lease.
/// </summary>
internal sealed class WpfChatWindowHost(
    IChatFeed feed,
    ISettingsService settings,
    IHotkeyService hotkeys,
    TimeProvider time,
    StreamStudio.Core.Recording.IStreamRecording recording,
    ILoggerFactory loggers,
    IEnumerable<IChannelPlatform> platforms)
    : ReconcilingWindowHost<GameChatWindow, ChatWindowState>(loggers.CreateLogger<WpfChatWindowHost>(), "chat window"), IChatWindowHost
{
    private readonly IChannelPlatform[] _platforms = [.. platforms];
    private volatile ChatWindowScreen? _screen;

    // Only touched on the UI thread.
    private ChatWindowFeed? _chat;
    private bool _watchingViewers;
    private string? _viewers;
    private bool _viewersShowing;

    public event EventHandler? LockRequested;

    public event EventHandler? ScreenChanged;

    public ChatWindowScreen? Screen => _screen;

    protected override bool IsOpen(ChatWindowState state) => state.Open;

    protected override GameChatWindow Create(ChatWindowState state)
    {
        _chat = new ChatWindowFeed(feed, time);
        return new GameChatWindow(_chat, settings, loggers.CreateLogger<GameChatWindow>(), state.Locked, LockHint());
    }

    protected override void Show(GameChatWindow window, ChatWindowState state)
    {
        window.LockClicked += OnLockClicked;
        window.ClipClicked += OnClipClicked;
        window.WhereChanged += OnWhereChanged;
        hotkeys.Changed += OnHotkeysChanged;
        WatchViewers(true);
        _viewers = ChannelWords.ChatWindowText(_platforms);
        window.SetViewers(_viewers);
        window.Open();
        NoteViewers(window);
    }

    protected override void Update(GameChatWindow window, ChatWindowState state) => window.SetLocked(state.Locked);

    protected override void Forget(GameChatWindow window)
    {
        base.Forget(window);
        window.LockClicked -= OnLockClicked;
        window.ClipClicked -= OnClipClicked;
        window.WhereChanged -= OnWhereChanged;
    }

    protected override void Release()
    {
        // Quietly: the controller already knows the window's gone.
        _screen = null;
        hotkeys.Changed -= OnHotkeysChanged;
        WatchViewers(false);
        _chat?.Dispose();
        _chat = null;
    }

    /// <summary>The window worked out which screen it's on (after opening, a drag, or a change of screens).</summary>
    private void OnWhereChanged(object? sender, EventArgs e)
    {
        if (sender is not GameChatWindow window || !ReferenceEquals(window, Window)) return;
        var where = window.Where;
        if (Equals(where, _screen)) return;
        _screen = where;
        ScreenChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void OnClipClicked(object? sender, EventArgs e)
    {
        if (sender is not GameChatWindow window) return;
        try
        {
            window.SetClipState(busy: true, "Saving...");
            string text;
            try
            {
                var result = await recording.ClipAsync();
                text = result.Success ? "Clip saved" : "No clip";
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Couldn't save a clip from the chat window");
                text = "No clip";
            }

            window.SetClipState(busy: false, text);
            await Task.Delay(3000);
            window.SetClipState(busy: false, null);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "The chat window's Clip button failed");
        }
    }

    private void OnLockClicked(object? sender, EventArgs e) => LockRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The shortcut changed (or another app took it): the toolbar's hint says how to lock it now.</summary>
    private void OnHotkeysChanged(object? sender, EventArgs e) => OnUiThread(UpdateLockHint);

    private void UpdateLockHint() => Window?.SetLockHint(LockHint());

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
    private void OnPlatformChanged(object? sender, EventArgs e) => OnUiThread(UpdateViewers);

    /// <summary>The window's small viewer line changes only when the words do.</summary>
    private void UpdateViewers()
    {
        if (Window is not { } window) return;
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
            Logger.LogInformation("The chat window shows the viewer count.");
        }
        else
        {
            Logger.LogInformation("The chat window stopped showing the viewer count.");
        }
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread: now when already on it, otherwise soon.</summary>
    private static void OnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _ = dispatcher.InvokeAsync(action);
        }
    }
}
