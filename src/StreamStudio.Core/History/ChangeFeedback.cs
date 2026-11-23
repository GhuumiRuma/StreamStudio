using Microsoft.Extensions.Logging;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.History;

/// <summary>What the change bar shows: a quiet "what changed · Undo", or a plain failure with Try again.</summary>
public sealed record ChangeNotice(string Message, string? ActionLabel, Func<Task>? Action, bool IsFailure, DateTimeOffset ExpiresAt);

/// <summary>
/// Owns the change bar's message for every history entry (not only the old Undo offers) and runs the header Undo and Redo
/// buttons and Ctrl+Z / Ctrl+Y, so a failure always ends up in the same plain place with a Try again.
/// Entries that show their own bar (the old Undo offers, area "undo") are left to it.
/// </summary>
public sealed class ChangeFeedback : IDisposable
{
    private const string OfferArea = "undo";
    private static readonly TimeSpan ChangedFor = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan FailedFor = TimeSpan.FromSeconds(12);

    private readonly IUndoHistory _history;
    private readonly TimeProvider _time;
    private readonly ILogger<ChangeFeedback>? _log;
    private readonly object _gate = new();
    private readonly HashSet<Guid> _seen = [];
    private ChangeNotice? _notice;

    public ChangeFeedback(IUndoHistory history, TimeProvider time, ILogger<ChangeFeedback>? log = null)
    {
        _history = history;
        _time = time;
        _log = log;
        foreach (var item in history.UndoItems.Concat(history.RedoItems)) _seen.Add(item.Id);
        history.Changed += OnHistoryChanged;
    }

    public event EventHandler? Changed;

    /// <summary>The message to show now, or null once it has closed by itself.</summary>
    public ChangeNotice? Current
    {
        get
        {
            lock (_gate)
            {
                if (_notice is not null && _notice.ExpiresAt <= _time.GetUtcNow()) _notice = null;
                return _notice;
            }
        }
    }

    public void Dismiss()
    {
        lock (_gate)
        {
            if (_notice is null) return;
            _notice = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Undoes (or redoes) the next change. Plain words about conflicts or a block become a quiet note; a failure gets Try again.</summary>
    public async Task<bool> StepAsync(bool undo, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await (undo ? _history.UndoAsync(cancellationToken) : _history.RedoAsync(cancellationToken)).ConfigureAwait(false);
            if (result.NoteText is { } note) Show(new ChangeNotice(note, null, null, false, _time.GetUtcNow() + ChangedFor));
            else if (!result.Done && result.Blocked is { } reason) Show(new ChangeNotice(reason, null, null, false, _time.GetUtcNow() + ChangedFor));
            else if (result.Done) Dismiss();
            return result.Done;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "{Step} failed", undo ? "Undo" : "Redo");
            Show(new ChangeNotice(HistoryWords.CouldNot(undo, null), HistoryWords.TryAgain, () => StepAsync(undo), true, _time.GetUtcNow() + FailedFor));
            return false;
        }
    }

    public void Dispose() => _history.Changed -= OnHistoryChanged;

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        var items = _history.UndoItems;
        ChangeNotice? notice = null;
        lock (_gate)
        {
            if (_seen.Count > 1000) _seen.Clear();
            var fresh = items.Where(i => _seen.Add(i.Id)).ToList();
            foreach (var redo in _history.RedoItems) _seen.Add(redo.Id);
            if (fresh.Count == 0) return;
            var newest = fresh[0];
            if (newest.Area == OfferArea) return;
            notice = new ChangeNotice(HistoryWords.Changed(newest.Description), HistoryWords.UndoLabel, () => StepAsync(true), false, _time.GetUtcNow() + ChangedFor);
        }

        Show(notice);
    }

    private void Show(ChangeNotice notice)
    {
        lock (_gate) _notice = notice;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
