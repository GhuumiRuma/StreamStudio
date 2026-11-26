using Microsoft.Extensions.Logging;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.History;

internal sealed class UndoHistory : IUndoHistory, IDisposable
{
    public const int MaxEntries = 100;
    public static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(1.5);
    private const string StaleReason = "The video engine was restarted since then, so this can't be put back.";

    private readonly object _lock = new();
    private readonly List<HistoryEntry> _undo = [];
    private readonly List<HistoryEntry> _redo = [];
    private readonly List<Func<Task>> _flushes = [];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AsyncLocal<bool> _holding = new();
    private readonly AsyncLocal<bool> _replaying = new();
    private readonly AsyncLocal<Group?> _group = new();
    private readonly TimeProvider _time;
    private readonly ILogger<UndoHistory> _logger;
    private readonly Func<long> _engineSession;
    private long _version;
    private int _busy;

    public UndoHistory(TimeProvider time, ILogger<UndoHistory> logger, Func<long>? engineSession = null)
    {
        _time = time;
        _logger = logger;
        _engineSession = engineSession ?? (() => 0);
    }

    public event EventHandler? Changed;

    public event EventHandler<FilesReleasedEventArgs>? FilesReleased;

    public bool IsBusy => Volatile.Read(ref _busy) > 0;

    public bool IsReplaying => _replaying.Value;

    public IReadOnlyList<HistoryItem> UndoItems
    {
        get { lock (_lock) return _undo.AsEnumerable().Reverse().Select(e => Item(e, undo: true)).ToArray(); }
    }

    public IReadOnlyList<HistoryItem> RedoItems
    {
        get { lock (_lock) return _redo.AsEnumerable().Reverse().Select(e => Item(e, undo: false)).ToArray(); }
    }

    public HistoryItem? NextUndo => UndoItems.FirstOrDefault(i => i.Available);

    public HistoryItem? NextRedo => RedoItems.FirstOrDefault(i => i.Available);

    public bool WouldRecord(bool hasDescription) => !_replaying.Value && (_group.Value is { IsDone: false } || hasDescription);

    public void Record(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_replaying.Value) return;
        if (_group.Value is { IsDone: false } group)
        {
            group.Entries.Add(entry);
            return;
        }

        Push(entry);
    }

    public IDisposable SuppressGroup()
    {
        var saved = _group.Value;
        if (saved is null) return NoScope.Instance;
        _group.Value = null;
        return new GroupRestore(this, saved);
    }

    public IActionGroup BeginGroup(string area, string description, string? mergeKey = null)
    {
        var group = new Group(this, area, description) { MergeKey = mergeKey };
        _group.Value = group;
        return group;
    }

    public Task<T> RunActionAsync<T>(string area, string description, Func<CancellationToken, Task<T>> run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        return RunAsync(async ct =>
        {
            using var group = BeginGroup(area, description);
            return await run(ct).ConfigureAwait(false);
        }, cancellationToken);
    }

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_holding.Value) return await work(cancellationToken).ConfigureAwait(false);

        SetBusy(+1);
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            _holding.Value = true;
            try
            {
                await FlushPendingAsync().ConfigureAwait(false);
                return await work(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _holding.Value = false;
                _gate.Release();
            }
        }
        finally
        {
            SetBusy(-1);
        }
    }

    public Task<HistoryResult> UndoAsync(CancellationToken cancellationToken = default) => StepAsync(undo: true, null, cancellationToken);

    public Task<HistoryResult> RedoAsync(CancellationToken cancellationToken = default) => StepAsync(undo: false, null, cancellationToken);

    public Task<HistoryResult> UndoWhereAsync(Func<HistoryEntry, bool> match, CancellationToken cancellationToken = default) => StepAsync(undo: true, match, cancellationToken);

    public Task<HistoryResult> RedoWhereAsync(Func<HistoryEntry, bool> match, CancellationToken cancellationToken = default) => StepAsync(undo: false, match, cancellationToken);

    public Task<HistoryResult> UndoEntryAsync(Guid entryId, CancellationToken cancellationToken = default) => StepAsync(undo: true, e => e.Id == entryId, cancellationToken);

    public Task<HistoryResult> UndoUpToAsync(Guid entryId, CancellationToken cancellationToken = default) =>
        RunAsync(async ct =>
        {
            // Only the target and what is newer than it, as they stand now: nothing older is ever touched.
            List<Guid> ids;
            lock (_lock)
            {
                var at = _undo.FindIndex(e => e.Id == entryId);
                if (at < 0) return HistoryResult.Nothing;
                ids = _undo.Skip(at).Select(e => e.Id).Reverse().ToList();
            }

            var notes = new List<string>();
            var skipped = new List<string>();
            var count = 0;
            string? last = null;
            foreach (var id in ids)
            {
                HistoryEntry? entry;
                string? reason = null;
                lock (_lock)
                {
                    entry = _undo.FirstOrDefault(e => e.Id == id);
                    if (entry is not null) reason = ReasonLocked(entry, undo: true);
                }

                if (entry is null) continue;
                // A change that can no longer apply is left as it is, the way the header skips it.
                if (reason is not null)
                {
                    skipped.Add(HistoryWords.SkippedOne(entry.Description, reason));
                    continue;
                }

                var result = await StepAsync(undo: true, e => e.Id == id, ct).ConfigureAwait(false);
                if (result.Failed || (!result.Done && !result.AlreadyDone)) return new HistoryResult(count > 0, last, notes, result.Blocked, result.Failed, id, false, count, entry.Description, skipped);
                if (!result.Done) continue;
                count++;
                last = result.Description;
                if (result.Notes is not null) notes.AddRange(result.Notes.Where(n => !notes.Contains(n)));
            }

            return new HistoryResult(count > 0, last, notes, null, false, null, false, count, null, skipped);
        }, cancellationToken);
    public HistoryEntry? FindUndo(Func<HistoryEntry, bool> match)
    {
        lock (_lock) return _undo.LastOrDefault(match);
    }

    public HistoryEntry? FindRedo(Func<HistoryEntry, bool> match)
    {
        lock (_lock) return _redo.LastOrDefault(match);
    }

    public bool ContainsUndo(Guid entryId)
    {
        lock (_lock) return _undo.Any(e => e.Id == entryId);
    }

    public IDisposable AddPendingFlush(Func<Task> flush)
    {
        ArgumentNullException.ThrowIfNull(flush);
        lock (_lock) _flushes.Add(flush);
        return new FlushRegistration(this, flush);
    }

    // Exclusive on purpose: a save's "publish, then record" and the clean-up's check-then-delete must never overlap.
    private readonly object _fileLock = new();
    private int _fileHolds;

    public IDisposable HoldFiles()
    {
        lock (_fileLock) _fileHolds++;
        return new FileHold(this);
    }

    public async Task<T> WithFilesSettledAsync<T>(Func<T> work, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            // Never carries on while a change is between published and recorded, however long that takes.
            lock (_fileLock)
            {
                if (_fileHolds == 0) return work();
            }

            await Task.Delay(5, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class FileHold(UndoHistory owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                lock (owner._fileLock) owner._fileHolds--;
            }
        }
    }
    public bool IsFileReferenced(string mediaId)
    {
        lock (_lock) return _undo.Concat(_redo).Any(e => e.Files.Contains(mediaId, StringComparer.Ordinal));
    }

    public void ReleaseFiles(IReadOnlyCollection<string> mediaIds)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);
        if (mediaIds.Count == 0) return;
        try
        {
            FilesReleased?.Invoke(this, new FilesReleasedEventArgs(mediaIds));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "File clean-up after a change could not start.");
        }
    }

    public void RemoveWhere(Func<HistoryEntry, bool> match)
    {
        List<HistoryEntry> removed;
        lock (_lock)
        {
            removed = _undo.Where(match).Concat(_redo.Where(match)).ToList();
            if (removed.Count == 0) return;
            _undo.RemoveAll(e => removed.Contains(e));
            _redo.RemoveAll(e => removed.Contains(e));
        }

        Leave(removed, undone: false);
        RaiseChanged();
    }

    /// <summary>Tells listeners (the header, the change bar) when the engine session changed, so changes that went stale show as greyed at once.</summary>
    public void EngineSessionMayHaveChanged()
    {
        var now = _engineSession();
        if (Interlocked.Exchange(ref _lastEngineSession, now) != now) RaiseChanged();
    }

    private long _lastEngineSession;

    public void InvalidateEngineEntries()
    {
        lock (_lock)
        {
            foreach (var entry in _undo.Concat(_redo).Where(e => e.UsesEngine)) entry.EngineSession = -1;
        }

        RaiseChanged();
    }

    public void Clear()
    {
        List<HistoryEntry> removed;
        lock (_lock)
        {
            removed = _undo.Concat(_redo).ToList();
            if (removed.Count == 0) return;
            _undo.Clear();
            _redo.Clear();
            _version++;
        }

        Leave(removed, undone: false);
        RaiseChanged();
    }

    public void Dispose() => _gate.Dispose();

    private void Push(HistoryEntry entry)
    {
        var now = _time.GetUtcNow();
        entry.At = now;
        AppEvents.ChangeRecorded(_logger, entry.Area);
        if (entry.UsesEngine) entry.EngineSession = _engineSession();
        var left = new List<HistoryEntry>();
        lock (_lock)
        {
            var merge = EntryMerge.No;
            if (entry.MergeKey is not null && _undo.Count > 0 && _undo[^1] is { } top
                && string.Equals(top.MergeKey, entry.MergeKey, StringComparison.Ordinal) && now - top.At <= MergeWindow)
            {
                merge = top.TryMerge(entry);
                if (merge == EntryMerge.Merged)
                {
                    top.At = now;
                }
                else if (merge == EntryMerge.Cancelled)
                {
                    _undo.RemoveAt(_undo.Count - 1);
                    left.Add(top);
                }
            }

            if (merge == EntryMerge.No)
            {
                _undo.Add(entry);
                while (_undo.Count > MaxEntries)
                {
                    left.Add(_undo[0]);
                    _undo.RemoveAt(0);
                }
            }
            else
            {
                left.Add(entry);
            }

            left.AddRange(_redo);
            _redo.Clear();
            _version++;
        }

        Leave(left, undone: false);
        RaiseChanged();
    }

    private async Task<HistoryResult> StepAsync(bool undo, Func<HistoryEntry, bool>? match, CancellationToken cancellationToken) =>
        await RunAsync(async ct =>
        {
            var notes = new List<string>();
            string? blocked = null;
            _replaying.Value = true;
            try
            {
                while (true)
                {
                    HistoryEntry? entry = null;
                    long version;
                    lock (_lock)
                    {
                        var list = undo ? _undo : _redo;
                        for (var i = list.Count - 1; i >= 0; i--)
                        {
                            var candidate = list[i];
                            if (match is not null && !match(candidate)) continue;
                            if (ReasonLocked(candidate, undo) is { } reason)
                            {
                                blocked ??= reason;
                                continue;
                            }

                            entry = candidate;
                            break;
                        }

                        version = _version;
                    }

                    if (entry is null) return new HistoryResult(false, null, notes, blocked);

                    HistoryStep step;
                    try
                    {
                        step = await (undo ? entry.UndoAsync(ct) : entry.RedoAsync(ct)).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (HistoryCannotApplyException ex)
                    {
                        step = HistoryStep.Cannot(ex.Message);
                    }
                    catch (HistoryBlockedException ex)
                    {
                        AppEvents.ChangeRefused(_logger, undo ? "Undo" : "Redo", entry.Area, "blocked");
                        return new HistoryResult(false, entry.Description, notes, ex.Message, Failed: true, EntryId: entry.Id);
                    }
                    catch (Exception ex)
                    {
                        // A passing failure (a timeout, a dropped connection) leaves the change available so she can try again.
                        _logger.LogWarning(ex, "A step in the history failed.");
                        AppEvents.ChangeRefused(_logger, undo ? "Undo" : "Redo", entry.Area, "failed");
                        return new HistoryResult(false, entry.Description, notes, blocked ?? HistoryWords.CouldNotPutBack, Failed: true, EntryId: entry.Id);
                    }

                    if (step.Outcome == HistoryOutcome.CannotApply)
                    {
                        // A lasting reason: grey it, say why, and change nothing else in this press.
                        lock (_lock) entry.Stuck = step.Note ?? "What this changed isn't there any more.";
                        AppEvents.ChangeRefused(_logger, undo ? "Undo" : "Redo", entry.Area, "greyed");
                        RaiseChanged();
                        return new HistoryResult(false, entry.Description, notes, entry.Stuck, EntryId: entry.Id);
                    }

                    var leftForGood = false;
                    lock (_lock)
                    {
                        var stillThere = (undo ? _undo : _redo).Remove(entry);
                        entry.Stuck = null;

                        // A step that's been undone or redone never swallows the next nudge.
                        entry.MergeKey = null;
                        if (_undo.Count > 0) _undo[^1].MergeKey = null;
                        if (undo)
                        {
                            if (entry.CanRedo && _version == version && stillThere) _redo.Add(entry);
                            else leftForGood = true;
                        }
                        else if (stillThere)
                        {
                            _undo.Add(entry);
                        }
                        else
                        {
                            leftForGood = true;
                        }
                    }

                    if (leftForGood) Leave([entry], undone: true);
                    if (step.Outcome != HistoryOutcome.AlreadyDone)
                    {
                        if (undo) AppEvents.Undone(_logger, entry.Area);
                        else AppEvents.Redone(_logger, entry.Area);
                    }

                    RaiseChanged();
                    if (step.Outcome == HistoryOutcome.AlreadyDone) return new HistoryResult(false, entry.Description, notes, blocked, EntryId: entry.Id, AlreadyDone: true);
                    if (step.Note is not null) notes.Add(step.Note);
                    return new HistoryResult(true, entry.Description, notes, blocked, EntryId: entry.Id, Count: 1);
                }
            }
            finally
            {
                _replaying.Value = false;
            }
        }, cancellationToken).ConfigureAwait(false);

    private string? ReasonLocked(HistoryEntry entry, bool undo)
    {
        if (entry.Stuck is not null) return entry.Stuck;
        if (entry.UsesEngine && entry.EngineSession != _engineSession()) return StaleReason;
        return entry.CannotApply(undo);
    }

    private HistoryItem Item(HistoryEntry entry, bool undo) => new(entry.Id, entry.Description, entry.Area, entry.At, ReasonLocked(entry, undo));

    private async Task FlushPendingAsync()
    {
        Func<Task>[] flushes;
        lock (_lock) flushes = [.. _flushes];
        foreach (var flush in flushes)
        {
            try
            {
                await flush().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Something that was still sending changes did not finish before the next change.");
            }
        }
    }

    private void Leave(IEnumerable<HistoryEntry> entries, bool undone)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            try
            {
                entry.Left(undone);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "An entry could not finish leaving the history.");
            }

            foreach (var file in entry.Files) files.Add(file);
        }

        // A merge or a trimmed entry may leave files the history still needs: nothing to clean up for those.
        files.RemoveWhere(IsFileReferenced);
        if (files.Count == 0) return;
        try
        {
            FilesReleased?.Invoke(this, new FilesReleasedEventArgs(files));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "File clean-up after a change could not start.");
        }
    }

    private void SetBusy(int delta)
    {
        Interlocked.Add(ref _busy, delta);
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A history listener failed.");
        }
    }

    private void Complete(Group group)
    {
        if (ReferenceEquals(_group.Value, group)) _group.Value = null;
        if (group.Entries.Count == 0) return;
        if (group.Entries.Count == 1)
        {
            var only = group.Entries[0];
            if (!string.IsNullOrWhiteSpace(group.Description)) only.Rename(group.Description);
            Push(only);
            return;
        }

        Push(new GroupEntry(group.Description, group.Area, [.. group.Entries]) { MergeKey = group.MergeKey });
    }

    private sealed class Group(UndoHistory owner, string area, string description) : IActionGroup
    {
        private bool _done;

        public bool IsDone => _done;

        public string Area { get; } = area;

        public string Description { get; set; } = description;

        public string? MergeKey { get; set; }

        public List<HistoryEntry> Entries { get; } = [];

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            owner.Complete(this);
        }
    }

    private sealed class GroupRestore(UndoHistory owner, Group saved) : IDisposable
    {
        public void Dispose() => owner._group.Value = saved;
    }

    private sealed class NoScope : IDisposable
    {
        public static readonly NoScope Instance = new();

        public void Dispose()
        {
        }
    }

    private sealed class FlushRegistration(UndoHistory owner, Func<Task> flush) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._lock) owner._flushes.Remove(flush);
        }
    }
}
