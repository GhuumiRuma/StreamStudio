using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Chat;

/// <summary>
/// The chat window she can put over a game (0.9.0): Twitch chat in a small window that stays on top. Locked, clicks
/// and the mouse wheel go straight through it to the game. Unlocked, she can move, resize and scroll it.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when it opens, closes, locks or unlocks, or moves to
/// another screen.
/// </summary>
public interface IChatWindow : INotifyChanged
{
    /// <summary>The window is showing.</summary>
    bool IsOpen { get; }

    /// <summary>Clicks go through it. While it's closed, this is how it was left.</summary>
    bool IsLocked { get; }

    /// <summary>
    /// The screen the open window is on, and whether Windows keeps it out of screen captures. Null while it's closed,
    /// and for a moment after it opens.
    /// </summary>
    ChatWindowScreen? Screen { get; }

    /// <summary>Pops it out, unlocked so she can put it where she wants. Nothing happens if it's already open.</summary>
    void Open();

    /// <summary>Closes it. It stays closed the next time Stream Studio starts.</summary>
    void Close();

    /// <summary>
    /// The shortcut (Ctrl+Alt+C): locks or unlocks it while it's open. Nothing happens while it's closed: it only shows
    /// when she pops it out (and the shortcut is only registered while it's open).
    /// </summary>
    void ToggleLock();

    /// <summary>Locks or unlocks it while it's open. Nothing happens while it's closed.</summary>
    void SetLocked(bool locked);
}

/// <summary>The window itself, drawn by the app.</summary>
public interface IChatWindowHost
{
    /// <summary>
    /// Makes the window match: showing or not, locked or not. It can be called on any thread and returns straight
    /// away; the window catches up on its own thread, always to the latest call.
    /// </summary>
    void Apply(bool open, bool locked);

    /// <summary>She closed it with its own close button.</summary>
    event EventHandler? CloseRequested;

    /// <summary>She pressed its Lock button.</summary>
    event EventHandler? LockRequested;

    /// <summary>
    /// The window went away without being asked to (Windows closed it, say). It isn't remembered as closed, so it comes
    /// back next time, the same as after Stream Studio quits.
    /// </summary>
    event EventHandler? ClosedUnexpectedly;

    /// <summary>The screen the window is on once it's showing, and whether it's kept out of captures. Null while it's closed.</summary>
    ChatWindowScreen? Screen { get; }

    /// <summary><see cref="Screen"/> changed. Raised on the window's thread, never from inside <see cref="Apply"/>.</summary>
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
/// coming over the same Twitch connection the chat panel uses, even with the panel folded or the main window hidden.
/// </summary>
public sealed class ChatWindowController : IChatWindow, IDisposable
{
    private readonly IChatFeed _feed;
    private readonly ISettingsService _settings;
    private readonly IChatWindowHost _host;
    private readonly ILogger<ChatWindowController> _logger;
    private readonly object _gate = new();
    private readonly object _rememberGate = new();
    private bool _open;
    private bool _locked;
    private bool _stopped;
    private IDisposable? _lease;

    public ChatWindowController(IChatFeed feed, ISettingsService settings, IChatWindowHost host, ILogger<ChatWindowController> logger)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(logger);
        _feed = feed;
        _settings = settings;
        _host = host;
        _logger = logger;
        _locked = settings.Current.ChatWindow.Locked;
        host.CloseRequested += OnCloseRequested;
        host.LockRequested += OnLockRequested;
        host.ClosedUnexpectedly += OnClosedUnexpectedly;
        host.ScreenChanged += OnScreenChanged;
    }

    public bool IsOpen { get { lock (_gate) return _open; } }

    public bool IsLocked { get { lock (_gate) return _locked; } }

    public ChatWindowScreen? Screen { get { lock (_gate) return _open ? _host.Screen : null; } }

    /// <summary>True while a <see cref="IChatFeed.Watch"/> lease is held (for tests).</summary>
    internal bool Watching { get { lock (_gate) return _lease is not null; } }

    public event EventHandler? Changed;

    public void Open() => Change((open, _) => open ? null : (true, false));

    public void Close() => Change((open, locked) => open ? (false, locked) : null);

    public void ToggleLock() => Change((open, locked) => open ? (true, !locked) : null);

    public void SetLocked(bool locked) => Change((open, current) => open && current != locked ? (true, locked) : null);

    /// <summary>
    /// At start: when the window was open as Stream Studio last closed, it opens again where she left it, locked or not
    /// as it was. When she had closed it, it stays closed.
    /// </summary>
    public void RestoreAtStart()
    {
        var saved = _settings.Current.ChatWindow;
        if (saved.Open)
        {
            Change((open, _) => open ? null : (true, saved.Locked), remember: false);
        }
    }

    /// <summary>
    /// Stream Studio is quitting: the window goes with it straight away, and chat isn't watched for it any more. It's
    /// still remembered as open, so it comes back next time.
    /// </summary>
    public void CloseForQuit()
    {
        bool wasOpen;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            wasOpen = _open;
            _open = false;
            ReleaseLease();
            if (wasOpen) _host.Apply(false, _locked);
        }

        if (wasOpen)
        {
            _logger.LogInformation("Chat window closed because Stream Studio is quitting. It opens again next time.");
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Moves to the state <paramref name="next"/> picks from (open, locked), or stays put when it returns null. The window
    /// is told inside the lock, so it always ends up in the last state; it only queues the work when called off its thread.
    /// </summary>
    private void Change(Func<bool, bool, (bool Open, bool Locked)?> next, bool remember = true)
    {
        string what;
        lock (_gate)
        {
            if (_stopped || next(_open, _locked) is not { } target) return;
            if (target.Open == _open && target.Locked == _locked) return;
            what = !target.Open ? "closed"
                : !_open ? (target.Locked ? "opened (locked)" : "opened (unlocked)")
                : (target.Locked ? "locked" : "unlocked");
            if (target.Open && _lease is null)
            {
                try
                {
                    _lease = _feed.Watch();
                }
                catch (ObjectDisposedException)
                {
                    // Stream Studio is shutting down: there's no chat to show any more.
                    return;
                }
            }
            else if (!target.Open)
            {
                ReleaseLease();
            }

            _open = target.Open;
            _locked = target.Locked;
            _host.Apply(_open, _locked);
        }

        if (remember) Remember();
        _logger.LogInformation("Chat window {Change}.", what);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Saves whether it's open and locked. One save at a time, each with the latest state, so an older one never wins.</summary>
    private void Remember()
    {
        try
        {
            lock (_rememberGate)
            {
                bool open, locked;
                lock (_gate)
                {
                    if (_stopped) return;
                    open = _open;
                    locked = _locked;
                }

                var saved = _settings.Current.ChatWindow;
                if (saved.Open == open && saved.Locked == locked) return;
                _settings.Update(s =>
                {
                    s.ChatWindow.Open = open;
                    s.ChatWindow.Locked = locked;
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't remember the chat window's state");
        }
    }

    private void ReleaseLease()
    {
        _lease?.Dispose();
        _lease = null;
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void OnLockRequested(object? sender, EventArgs e) => SetLocked(true);

    private void OnClosedUnexpectedly(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_stopped || !_open) return;
            _open = false;
            ReleaseLease();
            _host.Apply(false, _locked);
        }

        _logger.LogInformation("Chat window was closed by Windows. It opens again next time Stream Studio starts.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnScreenChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_stopped || !_open) return;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _host.CloseRequested -= OnCloseRequested;
        _host.LockRequested -= OnLockRequested;
        _host.ClosedUnexpectedly -= OnClosedUnexpectedly;
        _host.ScreenChanged -= OnScreenChanged;
        lock (_gate)
        {
            _stopped = true;
            ReleaseLease();
        }
    }
}
