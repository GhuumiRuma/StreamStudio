namespace StreamStudio.Core.Presentation.Chat;

/// <summary>
/// Turns a burst of chat (a raid, a hype train) into at most one redraw per <see cref="Interval"/>, so a busy chat stays
/// light on the PC. The first request after a quiet moment waits one interval too, so a burst is drawn once.
/// </summary>
public sealed class ChatRedraw : IDisposable
{
    /// <summary>Chat in the app redraws at most four times a second.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(250);

    private readonly Action _redraw;
    private readonly object _gate = new();
    private readonly ITimer _timer;
    private bool _scheduled;
    private bool _disposed;

    public ChatRedraw(Action redraw, TimeProvider time, TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(redraw);
        ArgumentNullException.ThrowIfNull(time);
        _redraw = redraw;
        Interval = interval ?? DefaultInterval;
        _timer = time.CreateTimer(_ => Fire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public TimeSpan Interval { get; }

    /// <summary>Asks for a redraw; requests made before it happens share it.</summary>
    public void Request()
    {
        lock (_gate)
        {
            if (_disposed || _scheduled) return;
            _scheduled = true;
            _timer.Change(Interval, Timeout.InfiniteTimeSpan);
        }
    }

    private void Fire()
    {
        lock (_gate)
        {
            if (_disposed || !_scheduled) return;
            _scheduled = false;
        }

        _redraw();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _scheduled = false;
        }

        _timer.Dispose();
    }
}
