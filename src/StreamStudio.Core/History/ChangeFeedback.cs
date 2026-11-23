using Microsoft.Extensions.Logging;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.History;

/// <summary>
/// What the change bar shows: a quiet "what changed · Undo", or a plain failure with Try again.
/// A notice that offers a change is tied to its entry (<see cref="EntryId"/>) and goes away when that entry can no longer be used.
/// </summary>
public sealed record ChangeNotice(string Message, string? ActionLabel, Func<Task>? Action, bool IsFailure, DateTimeOffset ExpiresAt, Guid? EntryId = null, bool ForUndo = true);

/// <summary>
/// Owns the change bar's message for every history entry (not only the old Undo offers) and runs the header Undo and Redo
/// buttons and Ctrl+Z / Ctrl+Y, so a failure always ends up in the same plain place with a Try again.
/// Entries that show their own bar (the old Undo offers, area "undo") are left to it, but run through here.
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
    private DateTimeOffset? _heldSince;
    private int _running;

    public ChangeFeedback(IUndoHistory history, TimeProvider time, ILogger<ChangeFeedback>? log = null)
    {
        _history = history;
        _time = time;
        _log = log;
        foreach (var item in history.UndoItems.Concat(history.RedoItems)) _seen.Add(item.Id);
        history.Changed += OnHistoryChanged;
    }

    public event EventHandler? Changed;

    /// <summary>The message to show now, or null once it has closed by itself or its change is no longer there.</summary>
    public ChangeNotice? Current
    {
        get
        {
            lock (_gate)
            {
                // While a step runs, the note it was started from stays, so the bar element (and the pointer on it) is not replaced by nothing.
                if (_notice is not null && ((_heldSince is null && _notice.ExpiresAt <= _time.GetUtcNow()) || (_running == 0 && !StillOffers(_notice)))) CloseNotice();
                return _notice;
            }
        }
    }

    /// <summary>
    /// Pauses the countdown while she points at the bar or has focus inside it, and gives back the time she spent there
    /// when she moves away, so it never closes under her pointer (WCAG 2.2.1).
    /// </summary>
    public void Hold(bool held)
    {
        lock (_gate)
        {
            if (held)
            {
                // A late "pointer entered" for a bar that has just gone must not hold the next one.
                if (_notice is not null) _heldSince ??= _time.GetUtcNow();
                return;
            }

            if (_heldSince is not { } since) return;
            _heldSince = null;
            if (_notice is not null) _notice = _notice with { ExpiresAt = _notice.ExpiresAt + (_time.GetUtcNow() - since) };
        }
    }

    /// <summary>
    /// The bar is no longer on the page, so no "pointer left" will ever come for it. A note that replaces another in
    /// place keeps the hold, because the pointer or focus is still on the same bar.
    /// </summary>
    public void ReleaseHold()
    {
        lock (_gate)
        {
            // Between a step closing its note and showing the follow-up, the bar is still the one under her pointer.
            if (_running == 0) _heldSince = null;
        }
    }

    public void Dismiss()
    {
        lock (_gate)
        {
            if (_notice is null) return;
            CloseNotice();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Undoes (or redoes) the next change, and only that one.</summary>
    public Task<bool> StepAsync(bool undo, CancellationToken cancellationToken = default) =>
        RunAsync(undo, null, ct => undo ? _history.UndoAsync(ct) : _history.RedoAsync(ct), cancellationToken);

    /// <summary>Undoes (or redoes) exactly the change a notice or the list names.</summary>
    public Task<bool> StepEntryAsync(Guid entryId, bool undo, CancellationToken cancellationToken = default) =>
        RunAsync(undo, entryId, ct => undo ? _history.UndoEntryAsync(entryId, ct) : _history.RedoWhereAsync(e => e.Id == entryId, ct), cancellationToken);

    /// <summary>Undoes everything newer than the change, and the change itself, stopping at the first one that can't be.</summary>
    public Task<bool> UndoUpToAsync(Guid entryId, CancellationToken cancellationToken = default) =>
        RunAsync(true, null, ct => _history.UndoUpToAsync(entryId, ct), cancellationToken, upTo: entryId);

    private async Task<bool> RunAsync(bool undo, Guid? entryId, Func<CancellationToken, Task<HistoryResult>> run, CancellationToken cancellationToken, Guid? upTo = null)
    {
        lock (_gate) _running++;
        try
        {
            return await RunCoreAsync(undo, entryId, run, cancellationToken, upTo).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate) _running--;
            // Whatever the step ended with, let the bar draw again: a note that is no longer offered goes now.
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<bool> RunCoreAsync(bool undo, Guid? entryId, Func<CancellationToken, Task<HistoryResult>> run, CancellationToken cancellationToken, Guid? upTo)
    {
        Retry? retry = upTo is { } up ? () => UndoUpToAsync(up) : entryId is { } id ? () => StepEntryAsync(id, undo) : () => StepAsync(undo);
        try
        {
            var result = await run(cancellationToken).ConfigureAwait(false);
            if (result.Failed)
            {
                // Try again goes back to the same change, never to a different one.
                if (upTo is null && result.EntryId is { } failedId) retry = () => StepEntryAsync(failedId, undo);
                var reason = result.StoppedAt is null ? null : HistoryWords.StoppedAt(result.StoppedAt, HistoryWords.CouldNotPutBack, result.Count);
                Show(new ChangeNotice(reason ?? HistoryWords.CouldNot(undo, result.Blocked == HistoryWords.CouldNotPutBack ? null : result.Blocked), HistoryWords.TryAgain, () => retry!(), true, _time.GetUtcNow() + FailedFor, result.EntryId, undo));
            }
            else if (result.AlreadyDone)
            {
                Show(new ChangeNotice(HistoryWords.AlreadyBack(result.Description ?? ""), null, null, false, _time.GetUtcNow() + ChangedFor));
            }
            else if (result is { StoppedAt: not null } || (!result.Done && upTo is not null && result.Blocked is not null))
            {
                Show(new ChangeNotice(HistoryWords.StoppedAt(result.StoppedAt ?? result.Description, result.Blocked, result.Count), null, null, false, _time.GetUtcNow() + ChangedFor));
            }
            else if (!result.Done)
            {
                // An old-style offer that can't apply any more has nothing left to offer.
                if (result.Blocked is not null)
                {
                    var gone = _history.UndoItems.Concat(_history.RedoItems).Where(i => i.Area == OfferArea && !i.Available).Select(i => i.Id).ToHashSet();
                    if (gone.Count > 0) _history.RemoveWhere(e => gone.Contains(e.Id));
                }

                if (result.Blocked is null && result.Skipped is { Count: > 0 } left) Show(new ChangeNotice(HistoryWords.Skipped(left), null, null, false, _time.GetUtcNow() + ChangedFor));
                if (result.Blocked is { } reason) Show(new ChangeNotice(HistoryWords.CannotBecause(undo, result.Description, reason), null, null, false, _time.GetUtcNow() + ChangedFor));
            }
            else
            {
                var description = result.Description ?? "";
                var next = (undo ? _history.RedoItems : _history.UndoItems).FirstOrDefault(i => i.Description == description);
                var message = upTo is not null && result.Count > 1 ? HistoryWords.UndoneMany(result.Count) : HistoryWords.Stepped(undo, description);
                if (result.NoteText is { } note) message += " " + note;
                if (result.Skipped is { Count: > 0 } left) message += " " + HistoryWords.Skipped(left);
                if (upTo is not null || next is null) Show(new ChangeNotice(message, null, null, false, _time.GetUtcNow() + ChangedFor));
                else
                {
                    var nextId = next.Id;
                    Show(new ChangeNotice(message, undo ? HistoryWords.RedoLabel : HistoryWords.UndoLabel, () => StepEntryAsync(nextId, !undo), false, _time.GetUtcNow() + ChangedFor, nextId, !undo));
                }
            }

            return result.Done;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "{Step} failed", undo ? "Undo" : "Redo");
            Show(new ChangeNotice(HistoryWords.CouldNot(undo, null), HistoryWords.TryAgain, () => retry!(), true, _time.GetUtcNow() + FailedFor));
            return false;
        }
    }

    private delegate Task<bool> Retry();

    public void Dispose() => _history.Changed -= OnHistoryChanged;

    private bool StillOffers(ChangeNotice notice)
    {
        if (notice.EntryId is not { } id) return true;
        var item = (notice.ForUndo ? _history.UndoItems : _history.RedoItems).FirstOrDefault(i => i.Id == id);
        return item is { Available: true };
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        var items = _history.UndoItems;
        ChangeNotice? notice = null;
        var changed = false;
        lock (_gate)
        {
            if (_seen.Count > 1000) _seen.Clear();
            var fresh = items.Where(i => _seen.Add(i.Id)).ToList();
            foreach (var redo in _history.RedoItems) _seen.Add(redo.Id);
            if (_notice is not null && _running == 0 && !StillOffers(_notice))
            {
                CloseNotice();
                changed = true;
            }

            if (fresh.Count > 0 && fresh[0].Area != OfferArea)
            {
                var newest = fresh[0];
                notice = new ChangeNotice(HistoryWords.Changed(newest.Description), HistoryWords.UndoLabel, () => StepEntryAsync(newest.Id, true), false, _time.GetUtcNow() + ChangedFor, newest.Id, true);
            }
        }

        if (notice is not null) Show(notice);
        else if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CloseNotice() => _notice = null;

    private void Show(ChangeNotice notice)
    {
        lock (_gate)
        {
            _notice = notice;
            if (_heldSince is not null) _heldSince = _time.GetUtcNow();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
