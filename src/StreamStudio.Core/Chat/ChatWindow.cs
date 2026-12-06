using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Chat;

/// <summary>
/// The chat window she can put over a game (0.9.0): combined chat in a small window that stays on top. It pops out
/// unlocked, so she can put it where she wants. Locked, clicks and the mouse wheel go straight through it to the game.
/// Unlocked, she can move, resize and scroll it. <see cref="INotifyChanged.Changed"/> is raised on any thread when it
/// opens, closes, locks or unlocks, or moves to another screen.
/// </summary>
public interface IChatWindow : IPopOutWindow
{
    /// <summary>Clicks go through it. While it's closed, this is how it was left.</summary>
    bool IsLocked { get; }

    /// <summary>
    /// The screen the open window is on, and whether Windows keeps it out of screen captures. Null while it's closed,
    /// and for a moment after it opens.
    /// </summary>
    ChatWindowScreen? Screen { get; }

    /// <summary>
    /// The shortcut (Ctrl+Alt+C): locks or unlocks it while it's open. Nothing happens while it's closed: it only shows
    /// when she pops it out (and the shortcut is only registered while it's open).
    /// </summary>
    void ToggleLock();

    /// <summary>Locks or unlocks it while it's open. Nothing happens while it's closed.</summary>
    void SetLocked(bool locked);
}

/// <summary>The chat window: whether it's showing, and whether clicks go through it.</summary>
public readonly record struct ChatWindowState(bool Open, bool Locked);

/// <summary>The window itself, drawn by the app.</summary>
public interface IChatWindowHost : IPopOutWindowHost<ChatWindowState>
{
    /// <summary>She pressed its Lock button.</summary>
    event EventHandler? LockRequested;

    /// <summary>The screen the window is on once it's showing, and whether it's kept out of captures. Null while it's closed.</summary>
    ChatWindowScreen? Screen { get; }

    /// <summary><see cref="Screen"/> changed. Raised on the window's thread, never from inside <see cref="IPopOutWindowHost{TState}.Apply"/>.</summary>
    event EventHandler? ScreenChanged;
}

/// <summary>
/// Where the open chat window is, for the note about viewers seeing it.
/// </summary>
/// <param name="KeptOut">Windows keeps the window out of screen captures, so no display capture can show it.</param>
/// <param name="ScreenIds">
/// The names Windows gives the screen it's on: the screen's device path, then its short name (like \\.\DISPLAY1).
/// OBS's display capture saves its screen as one of these. Empty when Windows couldn't say.
/// </param>
public sealed record ChatWindowScreen(bool KeptOut, IReadOnlyList<string> ScreenIds)
{
    public bool Equals(ChatWindowScreen? other) =>
        other is not null && KeptOut == other.KeptOut && ScreenIds.SequenceEqual(other.ScreenIds, StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(KeptOut);
        foreach (var id in ScreenIds) hash.Add(id, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }
}

/// <summary>
/// What the chat window does, apart from drawing it. It opens and closes, locks and unlocks, and remembers whether it
/// was open and locked for next time. While it's open it holds one <see cref="IChatFeed.Watch"/> lease, so chat keeps
/// coming over the same platform connections the chat panel uses, even with the panel folded or the main window hidden.
/// </summary>
public sealed class ChatWindowController : PopOutWindowController<ChatWindowState>, IChatWindow
{
    private readonly IChatFeed _feed;
    private readonly IChatWindowHost _host;
    private IDisposable? _lease;

    public ChatWindowController(IChatFeed feed, ISettingsService settings, IChatWindowHost host, ILogger<ChatWindowController> logger)
        : base(settings, host, logger, "chat window", StartState(settings))
    {
        ArgumentNullException.ThrowIfNull(feed);
        _feed = feed;
        _host = host;
        host.LockRequested += OnLockRequested;
        host.ScreenChanged += OnScreenChanged;
    }

    public bool IsLocked => State.Locked;

    public ChatWindowScreen? Screen
    {
        get
        {
            lock (Gate) return State.Open ? _host.Screen : null;
        }
    }

    /// <summary>True while a <see cref="IChatFeed.Watch"/> lease is held (for tests).</summary>
    internal bool Watching
    {
        get
        {
            lock (Gate) return _lease is not null;
        }
    }

    public void ToggleLock() => Change(state => state.Open ? state with { Locked = !state.Locked } : null);

    public void SetLocked(bool locked) => Change(state => state.Open && state.Locked != locked ? state with { Locked = locked } : null);

    protected override bool IsOpenIn(ChatWindowState state) => state.Open;

    protected override ChatWindowState Opened(ChatWindowState state) => new(Open: true, Locked: false);

    protected override ChatWindowState Closed(ChatWindowState state) => state with { Open = false };

    protected override ChatWindowState Saved(AppSettings settings) => new(settings.ChatWindow.Open, settings.ChatWindow.Locked);

    protected override void Save(AppSettings settings, ChatWindowState state)
    {
        settings.ChatWindow.Open = state.Open;
        settings.ChatWindow.Locked = state.Locked;
    }

    protected override string Describe(ChatWindowState from, ChatWindowState to) =>
        !to.Open ? "closed"
        : !from.Open ? (to.Locked ? "opened (locked)" : "opened (unlocked)")
        : (to.Locked ? "locked" : "unlocked");

    protected override bool TryHold()
    {
        try
        {
            _lease = _feed.Watch();
            return true;
        }
        catch (ObjectDisposedException)
        {
            // Stream Studio is shutting down: there's no chat to show any more.
            return false;
        }
    }

    protected override void Release()
    {
        _lease?.Dispose();
        _lease = null;
    }

    protected override void RememberFailed(Exception exception) => Logger.LogWarning(exception, "Couldn't remember the chat window's state");

    protected override void OnDisposing()
    {
        _host.LockRequested -= OnLockRequested;
        _host.ScreenChanged -= OnScreenChanged;
    }

    /// <summary>Closed, locked or not as she left it.</summary>
    private static ChatWindowState StartState(ISettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new(Open: false, settings.Current.ChatWindow.Locked);
    }

    private void OnLockRequested(object? sender, EventArgs e) => SetLocked(true);

    private void OnScreenChanged(object? sender, EventArgs e)
    {
        if (IsShowing) RaiseChanged();
    }
}
