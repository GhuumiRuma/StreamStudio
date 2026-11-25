using StreamStudio.Core.Engine;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>What the headphones picker shows.</summary>
public sealed record HeadphonesPickerState(
    IReadOnlyList<ObsListItem> Devices,
    string CurrentId,
    string CurrentName,
    bool Loading,
    bool Saving,
    string? Problem,
    string? Note)
{
    public static HeadphonesPickerState Initial { get; } = new([], "", "", true, false, null, null);
}

/// <summary>
/// The headphones picker's logic: list, pick, and follow the engine when the headphones change some other way (undo
/// or redo). The picker only draws it. <see cref="Changed"/> can arrive on any thread.
/// </summary>
public sealed class HeadphonesPickerModel : IDisposable
{
    private readonly IEngineHeadphones _headphones;
    private readonly IEngineSupervisor _engine;
    private readonly IUndoHistory _history;
    private readonly object _lock = new();
    private HeadphonesPickerState _state = HeadphonesPickerState.Initial;
    private int _version;
    private bool _disposed;

    public HeadphonesPickerModel(IEngineHeadphones headphones, IEngineSupervisor engine, IUndoHistory history)
    {
        _headphones = headphones;
        _engine = engine;
        _history = history;
        _headphones.Changed += OnHeadphonesChanged;
        _engine.StatusChanged += OnEngineChanged;
    }

    public event EventHandler? Changed;

    public HeadphonesPickerState State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    public async Task LoadAsync()
    {
        int version;
        lock (_lock)
        {
            if (_state.Saving || _disposed)
            {
                return;
            }

            version = ++_version;
            _state = _state with { Loading = true, Problem = null, Note = null };
        }

        Raise();
        try
        {
            var choice = await _headphones.GetAsync().ConfigureAwait(false);
            Apply(version, s => s with { Devices = choice.Devices, CurrentId = choice.CurrentId, CurrentName = choice.CurrentName });
        }
        catch (Exception ex)
        {
            Apply(version, s => s with { Problem = "Couldn't find your headphones. " + ObsErrors.Describe(ex, builtInEngine: true) });
        }
        finally
        {
            Apply(version, s => s with { Loading = false });
        }
    }

    public async Task PickAsync(string id)
    {
        string name, previous, previousName;
        lock (_lock)
        {
            if (_state.Saving || string.IsNullOrEmpty(id) || string.Equals(id, _state.CurrentId, StringComparison.Ordinal))
            {
                return;
            }

            name = _state.Devices.FirstOrDefault(d => string.Equals(d.Value, id, StringComparison.Ordinal))?.Name ?? id;
            (previous, previousName) = (_state.CurrentId, _state.CurrentName);
            _state = _state with { Saving = true, Problem = null, Note = null, CurrentId = id, CurrentName = name };
        }

        Raise();
        try
        {
            await _headphones.SetAsync(id, name).ConfigureAwait(false);
            _history.Record(new DelegateEntry(HistoryWords.ChoseHeadphones(name), "audio",
                _ => _headphones.SetAsync(previous, previousName), _ => _headphones.SetAsync(id, name)));
            var note = string.Equals(id, HeadphonesChoice.DefaultId, StringComparison.Ordinal)
                ? "Listening in now plays through whatever Windows uses for sound."
                : $"Listening in now plays through {name}.";
            Update(s => s with { Note = note });
        }
        catch (Exception ex)
        {
            Update(s => s with { CurrentId = previous, CurrentName = previousName, Problem = $"Couldn't switch to {name}. " + ObsErrors.Describe(ex, builtInEngine: true) });
        }
        finally
        {
            Update(s => s with { Saving = false });
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
        }

        _headphones.Changed -= OnHeadphonesChanged;
        _engine.StatusChanged -= OnEngineChanged;
    }

    // Undo and redo switch the headphones without the picker: show them, and drop a note that is no longer true.
    private void OnHeadphonesChanged(object? sender, HeadphonesChangedEventArgs e) =>
        Update(s => s with { CurrentId = e.DeviceId, CurrentName = e.DeviceName, Note = null, Problem = null });

    // Asked while the engine was starting or restarting: ask again once it's back.
    private void OnEngineChanged(object? sender, EventArgs e)
    {
        var state = State;
        if (_engine.Status.IsRunning && state.Problem is not null && !state.Loading && !state.Saving)
        {
            _ = LoadAsync();
        }
    }

    private void Apply(int version, Func<HeadphonesPickerState, HeadphonesPickerState> change)
    {
        lock (_lock)
        {
            if (version != _version || _disposed)
            {
                return;
            }

            _state = change(_state);
        }

        Raise();
    }

    private void Update(Func<HeadphonesPickerState, HeadphonesPickerState> change)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _state = change(_state);
        }

        Raise();
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
