using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Undo;

/// <summary>What the undo bar shows: the newest offer that can still be undone.</summary>
public sealed record UndoOffer(Guid Id, string Message, DateTimeOffset ExpiresAt, int PendingCount)
{
    /// <summary>When the offer was made (Ctrl+Z undoes whichever is newer: this or the newest layout change).</summary>
    public DateTimeOffset OfferedAt { get; init; }
}

/// <summary>
/// "Deleted. Undo" for every delete in the app. The page removes the item straight away and calls
/// <see cref="Offer"/> with a way to put it back. Offers stack: the bar shows the newest, Undo (or Ctrl+Z)
/// restores the newest, and each offer expires on its own timer, after which <c>commit</c> runs
/// (for example, deleting the media file). Pending commits are dropped at shutdown on purpose: the media
/// cleanup at the next start removes any file that nothing uses any more.
/// </summary>
public interface IUndoService
{
    /// <summary>The newest pending offer, or null.</summary>
    UndoOffer? Current { get; }

    /// <summary>Raised on any thread when <see cref="Current"/> changes.</summary>
    event EventHandler? Changed;

    /// <param name="message">Plain words, e.g. "Deleted “Airhorn”".</param>
    /// <param name="undo">Puts the item back. Runs at most once, and never after <paramref name="commit"/>.</param>
    /// <param name="commit">Optional final step once undo is no longer possible.</param>
    /// <param name="window">How long Undo is offered (default 10 seconds).</param>
    void Offer(string message, Action undo, Action? commit = null, TimeSpan? window = null);

    /// <summary>Undoes the newest pending offer. Returns false when there is nothing to undo.</summary>
    bool UndoLatest();

    /// <summary>Hides the newest offer and commits it now.</summary>
    void Dismiss();
}

internal sealed class UndoService(TimeProvider timeProvider, ILogger<UndoService> logger) : IUndoService, IDisposable
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly List<Entry> _entries = [];
    private bool _disposed;

    public event EventHandler? Changed;

    public UndoOffer? Current
    {
        get
        {
            lock (_gate)
            {
                if (_entries.Count == 0) return null;
                var newest = _entries[^1];
                return new UndoOffer(newest.Id, newest.Message, newest.ExpiresAt, _entries.Count) { OfferedAt = newest.OfferedAt };
            }
        }
    }

    public void Offer(string message, Action undo, Action? commit = null, TimeSpan? window = null)
    {
        ArgumentNullException.ThrowIfNull(undo);
        var duration = window is { } w && w > TimeSpan.Zero ? w : DefaultWindow;
        var now = timeProvider.GetUtcNow();
        var entry = new Entry(Guid.NewGuid(), message, undo, commit, now + duration) { OfferedAt = now };
        lock (_gate)
        {
            if (_disposed) return;
            _entries.Add(entry);
            entry.Timer = timeProvider.CreateTimer(_ => Expire(entry), null, duration, Timeout.InfiniteTimeSpan);
        }

        RaiseChanged();
    }

    public bool UndoLatest()
    {
        Entry? entry;
        lock (_gate)
        {
            if (_entries.Count == 0) return false;
            entry = _entries[^1];
            _entries.RemoveAt(_entries.Count - 1);
            entry.Timer?.Dispose();
        }

        Run(entry.Undo, "undo");
        RaiseChanged();
        return true;
    }

    public void Dismiss()
    {
        Entry? entry;
        lock (_gate)
        {
            if (_entries.Count == 0) return;
            entry = _entries[^1];
            _entries.RemoveAt(_entries.Count - 1);
            entry.Timer?.Dispose();
        }

        if (entry.Commit is not null) Run(entry.Commit, "commit");
        RaiseChanged();
    }

    private void Expire(Entry entry)
    {
        lock (_gate)
        {
            if (!_entries.Remove(entry)) return;
            entry.Timer?.Dispose();
        }

        if (entry.Commit is not null) Run(entry.Commit, "commit");
        RaiseChanged();
    }

    private void Run(Action action, string what)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Undo {What} step failed.", what);
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "An undo listener failed.");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var entry in _entries) entry.Timer?.Dispose();
            _entries.Clear();
        }
    }

    private sealed class Entry(Guid id, string message, Action undo, Action? commit, DateTimeOffset expiresAt)
    {
        public Guid Id { get; } = id;
        public string Message { get; } = message;
        public Action Undo { get; } = undo;
        public Action? Commit { get; } = commit;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public DateTimeOffset OfferedAt { get; init; }
        public ITimer? Timer { get; set; }
    }
}
