using StreamStudio.Core.Chat;
using StreamStudio.Core.Common;

namespace StreamStudio.Core.Presentation.Chat;

/// <summary>
/// What the chat window over a game shows, kept up to date from the shared chat feed: Twitch messages and the
/// connection line. A burst of chat is drawn once (<see cref="ChatRedraw"/>), so the window stays light while she plays.
/// It only listens: the window's <see cref="IChatWindow"/> holds the lease that keeps chat coming.
/// </summary>
public sealed class ChatWindowFeed : IDisposable, INotifyChanged
{
    private readonly IChatFeed _feed;
    private readonly ChatRedraw _redraw;
    private readonly object _gate = new();
    private ChatWindowMessages _messages = ChatWindowMessages.Empty;
    private IReadOnlyList<ChatSourceStatus> _sources = [];
    private long _redraws;
    private bool _disposed;

    public ChatWindowFeed(IChatFeed feed, TimeProvider time, TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(time);
        _feed = feed;
        _redraw = new ChatRedraw(() => Refresh(raise: true), time, interval);
        feed.MessageReceived += OnMessageReceived;
        feed.MessageDeleted += OnMessageDeleted;
        feed.StateChanged += OnStateChanged;
        Refresh(raise: false);
    }

    /// <summary>The messages to draw, oldest first.</summary>
    public ChatWindowMessages Messages { get { lock (_gate) return _messages; } }

    /// <summary>The line to show when chat isn't coming in, or null.</summary>
    public string? Status { get { lock (_gate) return ChatWindowPresenter.Status(_sources, _messages.Shown.Count > 0); } }

    /// <summary>How many times <see cref="Changed"/> was raised: each one is one redraw.</summary>
    public long Redraws => Interlocked.Read(ref _redraws);

    /// <summary>Something to draw changed. Raised at most once per redraw interval, on a timer thread.</summary>
    public event EventHandler? Changed;

    /// <summary>She scrolled back to read: what shows holds still until <see cref="Follow"/>.</summary>
    public void Hold()
    {
        lock (_gate) _messages = _messages.Hold();
    }

    /// <summary>Back to the newest messages. True when that changed what shows.</summary>
    public bool Follow()
    {
        lock (_gate)
        {
            var next = _messages.Follow();
            if (ReferenceEquals(next, _messages)) return false;
            _messages = next;
            return true;
        }
    }

    /// <summary>Draws again soon (an emote picture arrived, say), together with any chat that comes in meanwhile.</summary>
    public void RequestRedraw() => _redraw.Request();

    private void OnMessageReceived(object? sender, ChatMessage message)
    {
        if (message.Platform == ChatPlatform.Twitch) _redraw.Request();
    }

    private void OnMessageDeleted(object? sender, ChatDeletion deletion)
    {
        if (deletion.Platform != ChatPlatform.Twitch) return;
        lock (_gate)
        {
            if (_disposed) return;
            _messages = _messages.Without(deletion);
        }

        _redraw.Request();
    }

    private void OnStateChanged(object? sender, EventArgs e) => _redraw.Request();

    private void Refresh(bool raise)
    {
        // Read and applied under one lock, so a removal can't land between the two and be undone by an older copy of
        // the chat. The feed raises its events after letting go of its own lock, so this can't deadlock with it.
        lock (_gate)
        {
            if (_disposed) return;
            _messages = _messages.With(_feed.Recent);
            _sources = _feed.Sources;
        }

        if (!raise) return;
        Interlocked.Increment(ref _redraws);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _feed.MessageReceived -= OnMessageReceived;
        _feed.MessageDeleted -= OnMessageDeleted;
        _feed.StateChanged -= OnStateChanged;
        _redraw.Dispose();
    }
}
