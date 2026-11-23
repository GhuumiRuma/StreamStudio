using Microsoft.Extensions.Logging;
using StreamStudio.Core.History;
using StreamStudio.Core.Logging;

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

    /// <summary>
    /// Same, for something that deleted files (<paramref name="files"/> are media ids). The change stays in the undo history after the bar
    /// goes away; the files are deleted only once nothing (state or history) refers to them, after the change is saved.
    /// </summary>
    void Offer(string message, Action undo, IReadOnlyCollection<string> files, TimeSpan? window = null) => Offer(message, undo, (Action?)null, window);

    /// <summary>
    /// Same, for a change made in the video engine or OBS: <paramref name="undo"/> is awaited as one step of the history, and
    /// the offer stops applying once the engine restarts, another scene collection loads, or something is imported.
    /// </summary>
    void OfferAsync(string message, Func<Task> undo, bool usesEngine = true, TimeSpan? window = null) =>
        Offer(message, () => undo().GetAwaiter().GetResult(), window: window);

    /// <summary>Undoes the newest pending offer. Returns false when there is nothing to undo.</summary>
    bool UndoLatest();

    /// <summary>Hides the newest offer and commits it now.</summary>
    void Dismiss();
}

internal sealed class UndoService : IUndoService, IDisposable
{
    private readonly TimeProvider timeProvider;
    private readonly ILogger<UndoService> logger;
    private readonly IUndoHistory? _history;

    private readonly ChangeFeedback? _feedback;

    public UndoService(TimeProvider timeProvider, ILogger<UndoService> logger, IUndoHistory? history = null, ChangeFeedback? feedback = null)
    {
        this.timeProvider = timeProvider;
        this.logger = logger;
        _history = history;
        _feedback = feedback;
        if (history is not null) history.Changed += OnHistoryChanged;
    }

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

    public void Offer(string message, Action undo, IReadOnlyCollection<string> files, TimeSpan? window = null) => OfferCore(message, Sync(undo), null, files, false, window);

    public void Offer(string message, Action undo, Action? commit = null, TimeSpan? window = null) => OfferCore(message, Sync(undo), commit, null, false, window);

    public void OfferAsync(string message, Func<Task> undo, bool usesEngine = true, TimeSpan? window = null) => OfferCore(message, undo, null, null, usesEngine, window);

    private static Func<Task> Sync(Action undo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        return () =>
        {
            undo();
            return Task.CompletedTask;
        };
    }

    private void OfferCore(string message, Func<Task> undo, Action? commit, IReadOnlyCollection<string>? files, bool usesEngine, TimeSpan? window)
    {
        ArgumentNullException.ThrowIfNull(undo);
        var duration = window is { } w && w > TimeSpan.Zero ? w : DefaultWindow;
        var now = timeProvider.GetUtcNow();
        var entry = new Entry(Guid.NewGuid(), message, undo, commit, now + duration) { OfferedAt = now };
        if (_history is not null)
        {
            var recorded = new DelegateEntry(message, "undo", _ => undo(), files: files) { UsesEngine = usesEngine };
            entry.HistoryId = recorded.Id;
            _history.Record(recorded);
        }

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

        if (_history is not null && entry.HistoryId is { } id)
        {
            // Through the change bar, so a failure says so with a Try again instead of vanishing.
            if (_feedback is not null) _feedback.StepEntryAsync(id, true).FireAndLog(logger, "undo");
            else _history.UndoEntryAsync(id).FireAndLog(logger, "undo");
        }
        else
        {
            try
            {
                var running = entry.Undo();
                if (!running.IsCompleted) running.FireAndLog(logger, "undo");
                else if (running.IsFaulted) logger.LogWarning(running.Exception?.GetBaseException(), "An undo failed.");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "An undo failed.");
            }
        }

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

        Commit(entry);
        RaiseChanged();
    }

    private void Commit(Entry entry)
    {
        if (entry.Commit is not null) Run(entry.Commit, "commit");

        // Until each area records its changes itself, an offer is only good while its bar is showing.
        if (_history is not null && entry.HistoryId is { } id) _history.RemoveWhere(e => e.Id == id);
    }

    private void Expire(Entry entry)
    {
        lock (_gate)
        {
            if (!_entries.Remove(entry)) return;
            entry.Timer?.Dispose();
        }

        Commit(entry);
        RaiseChanged();
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        var removed = false;
        lock (_gate)
        {
            foreach (var entry in _entries.ToArray())
            {
                if (entry.HistoryId is { } id && _history is not null && !_history.ContainsUndo(id))
                {
                    _entries.Remove(entry);
                    entry.Timer?.Dispose();
                    removed = true;
                }
            }
        }

        if (removed) RaiseChanged();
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
        if (_history is not null) _history.Changed -= OnHistoryChanged;
        lock (_gate)
        {
            _disposed = true;
            foreach (var entry in _entries) entry.Timer?.Dispose();
            _entries.Clear();
        }
    }

    private sealed class Entry(Guid id, string message, Func<Task> undo, Action? commit, DateTimeOffset expiresAt)
    {
        public Guid Id { get; } = id;
        public string Message { get; } = message;
        public Func<Task> Undo { get; } = undo;
        public Action? Commit { get; } = commit;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public DateTimeOffset OfferedAt { get; init; }
        public ITimer? Timer { get; set; }
        public Guid? HistoryId { get; set; }
    }
}
