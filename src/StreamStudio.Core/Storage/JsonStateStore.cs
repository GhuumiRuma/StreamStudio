using Microsoft.Extensions.Logging;
using StreamStudio.Core.History;

namespace StreamStudio.Core.Storage;

/// <summary>
/// Where a <see cref="JsonStateStore{TState}"/> keeps its state and how a state is made. <see cref="Name"/> is the plain
/// name its load warnings and logs use ("settings", "studio"); <see cref="Normalize"/> makes a loaded or changed state safe to use.
/// </summary>
internal sealed record StateFile<TState>(string Path, string Name, int SchemaVersion, Func<TState> CreateDefault, Func<TState, TState> Normalize);

/// <summary>When a change to a <see cref="JsonStateStore{TState}"/> goes into the undo history.</summary>
internal enum StoreRecording
{
    /// <summary>Never: live controls and bookkeeping, and undo and redo themselves.</summary>
    Never,

    /// <summary>As its own step when it comes with words, otherwise only as part of a running action.</summary>
    WhenDescribed,

    /// <summary>Always as its own step (the store finds the words), or as part of a running action.</summary>
    AsStep,
}

/// <summary>
/// One state kept whole in a JSON file (settings.json, studio.json, shallot.json). It is loaded once, with
/// <see cref="JsonFile"/>'s backup and damaged-file recovery. Every change is made to a deep copy, made safe by the file's
/// normalize rule and published in one swap, so <see cref="Current"/> is never changed in place. The
/// <see cref="SavePolicy"/> says when the file is written. Changes can be recorded in the undo history, which puts them
/// back or makes them again through <see cref="IPropertyStore"/>.
/// </summary>
internal abstract class JsonStateStore<TState> : IStateStore<TState>, IPropertyStore, IFlushableStore, IDisposable
    where TState : class
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly StateFile<TState> _file;
    private readonly TimeProvider? _saveClock;
    private readonly IUndoHistory? _history;
    private ITimer? _timer;
    private TState _current;

    // Not yet on disk: waiting for the save timer, or (when saved straight away) the last write failed.
    private bool _dirty;

    // Saves that took the change (so it is no longer dirty) but haven't finished writing it.
    private int _savesInFlight;
    private bool _disposed;

    protected JsonStateStore(StateFile<TState> file, SavePolicy saving, ILogger logger, IUndoHistory? history)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(saving);
        ArgumentNullException.ThrowIfNull(logger);
        _file = file;
        _saveClock = saving.Time;
        _history = history;
        Logger = logger;
        var result = JsonFile.Load(file.Path, file.CreateDefault, file.SchemaVersion, file.Name, logger);
        _current = file.Normalize(result.Value);
        LoadWarning = result.Warning;
    }

    public TState Current => Volatile.Read(ref _current);

    public string? LoadWarning { get; }

    public event EventHandler? Changed;

    protected ILogger Logger { get; }

    private string FileName => Path.GetFileName(_file.Path);

    public abstract TState Update(Action<TState> mutate);

    /// <summary>Writes what's waiting now, and waits for any save already writing, so quitting can't finish first.</summary>
    public async Task FlushAsync()
    {
        if (_saveClock is null)
        {
            lock (_gate)
            {
                if (_dirty) WriteLocked(_current);
            }

            return;
        }

        TState? snapshot = null;
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            if (_dirty)
            {
                snapshot = _current;
                _dirty = false;
                _savesInFlight++;
            }
        }

        if (snapshot is null)
        {
            // A save may have taken the change and still be writing (or about to); wait for every one so quitting cannot finish first.
            do
            {
                await _saveGate.WaitAsync().ConfigureAwait(false);
                _saveGate.Release();
                lock (_gate) if (_savesInFlight == 0) return;
                await Task.Delay(1).ConfigureAwait(false);
            }
            while (true);
        }

        await SaveSnapshotAsync(snapshot).ConfigureAwait(false);
    }

    /// <summary>Writes the current state now and reports whether it is saved.</summary>
    public async Task<bool> FlushAndConfirmAsync()
    {
        if (_saveClock is null)
        {
            lock (_gate)
            {
                if (_dirty) WriteLocked(_current);
                return !_dirty;
            }
        }

        TState snapshot;
        lock (_gate)
        {
            // After dispose nothing may be written: the answer is "not saved", so callers keep what they would have removed.
            if (_disposed) return false;
            _timer?.Dispose();
            _timer = null;
            snapshot = _current;
            _dirty = false;
            _savesInFlight++;
        }

        return await SaveSnapshotAsync(snapshot).ConfigureAwait(false);
    }

    /// <summary>
    /// Stops the save timer and writes what's waiting before it returns. After this a debounced store refuses changes,
    /// because nothing would write them; a store that saves each change straight away keeps working.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }

        OnDisposing();
        if (_saveClock is null) return;
        try
        {
            FlushAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not save {File} while closing Stream Studio.", FileName);
        }
    }

    void IPropertyStore.ReplayChanges(string area, IReadOnlyList<PropertyChange> changes, bool undo, out int leftAlone, out IReadOnlyList<PropertyChange> refreshed)
    {
        CheckCanReplay(changes);
        var skipped = 0;
        IReadOnlyList<PropertyChange> swapped = changes;
        CommitCore(area, state =>
        {
            var result = PropertyChanges.Apply(state, changes, undo, out skipped, out swapped);
            AfterReplay(result, changes, undo);
            return result;
        }, StoreRecording.Never, null, null);
        leftAlone = skipped;
        refreshed = swapped;
    }

    /// <summary>
    /// Applies <paramref name="mutate"/> to a deep copy of the current state, makes the copy safe and publishes it, saves
    /// it as the <see cref="SavePolicy"/> says, records it in the undo history as <paramref name="recording"/> says (under
    /// <paramref name="area"/>), and then tells listeners. Returns the new state.
    /// </summary>
    protected TState Commit(string area, Action<TState> mutate, StoreRecording recording, string? description = null, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        return CommitCore(area, state =>
        {
            mutate(state);
            return state;
        }, recording, description, mergeKey);
    }

    /// <summary>Throws a <see cref="HistoryBlockedException"/> when undo or redo can't put these changes back right now.</summary>
    protected virtual void CheckCanReplay(IReadOnlyList<PropertyChange> changes)
    {
    }

    /// <summary>Adjusts the state that undo or redo made, before it is made safe and published.</summary>
    protected virtual void AfterReplay(TState state, IReadOnlyList<PropertyChange> changes, bool undo)
    {
    }

    /// <summary>What changed, as the undo history keeps it: every property, unless a store leaves some out.</summary>
    protected virtual IReadOnlyList<PropertyChange> Diff(TState before, TState after) => PropertyChanges.Diff(before, after);

    /// <summary>The undo step for a recorded change: by default under the words and merge key the change came with.</summary>
    protected virtual HistoryEntry CreateEntry(string area, TState next, IReadOnlyList<PropertyChange> changes, string? description, string? mergeKey) =>
        new PropertyEntry(this, area, description ?? "", changes) { MergeKey = mergeKey };

    /// <summary>Tells listeners the state was replaced; <paramref name="area"/> is the part that changed.</summary>
    protected virtual void OnChanged(string area) => RaiseChanged(EventArgs.Empty);

    protected void RaiseChanged(EventArgs args) => Changed?.Invoke(this, args);

    /// <summary>Runs once when the store is disposed, before its last write.</summary>
    protected virtual void OnDisposing()
    {
    }

    private TState CommitCore(string area, Func<TState, TState> transform, StoreRecording recording, string? description, string? mergeKey)
    {
        TState previous, next;

        // Between publishing the new state and recording it, a file the change dropped belongs to neither: keep the clean-up away.
        var hold = _history?.HoldFiles();
        try
        {
            lock (_gate)
            {
                if (_saveClock is not null) ObjectDisposedException.ThrowIf(_disposed, this);
                previous = _current;
                next = _file.Normalize(transform(StudioJson.DeepClone(previous)));
                Volatile.Write(ref _current, next);
                if (_saveClock is null)
                {
                    WriteLocked(next);
                }
                else
                {
                    _dirty = true;
                    ScheduleSaveLocked(_saveClock);
                }
            }

            if (_history is { } history && WouldRecord(history, recording, description))
            {
                var changes = Diff(previous, next);
                if (changes.Count > 0) history.Record(CreateEntry(area, next, changes, description, mergeKey));
            }
        }
        finally
        {
            hold?.Dispose();
        }

        // Listeners run outside the action group: what they start, and the changes they make, are not part of it.
        using (_history?.SuppressGroup())
        {
            OnChanged(area);
        }

        return next;
    }

    private static bool WouldRecord(IUndoHistory history, StoreRecording recording, string? description) => recording switch
    {
        StoreRecording.WhenDescribed => history.WouldRecord(description is not null),
        StoreRecording.AsStep => history.WouldRecord(true),
        _ => false,
    };

    private void WriteLocked(TState state)
    {
        try
        {
            JsonFile.Save(_file.Path, state);
            _dirty = false;
        }
        catch (Exception ex)
        {
            _dirty = true;
            Logger.LogError(ex, "Could not save {File}. Stream Studio will try again after the next {Name} change.", FileName, _file.Name);
        }
    }

    private void ScheduleSaveLocked(TimeProvider clock)
    {
        _timer?.Dispose();
        _timer = clock.CreateTimer(static state => _ = ((JsonStateStore<TState>)state!).SaveDirtyAsync(), this, SavePolicy.Delay, Timeout.InfiniteTimeSpan);
    }

    private async Task SaveDirtyAsync()
    {
        TState snapshot;
        lock (_gate)
        {
            if (!_dirty) return;
            snapshot = _current;
            _dirty = false;
            _savesInFlight++;
            _timer?.Dispose();
            _timer = null;
        }

        await SaveSnapshotAsync(snapshot).ConfigureAwait(false);
    }

    private async Task<bool> SaveSnapshotAsync(TState snapshot)
    {
        await _saveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (!ReferenceEquals(snapshot, _current)) return false;
            }

            JsonFile.Save(_file.Path, snapshot);
            lock (_gate) return ReferenceEquals(snapshot, _current) && !_dirty;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not save {File}. Stream Studio will try again after the next {Name} change.", FileName, _file.Name);
            lock (_gate) _dirty = true;
            return false;
        }
        finally
        {
            lock (_gate) _savesInFlight--;
            _saveGate.Release();
        }
    }
}
