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
/// or redo). The picker only draws it. Every step redraws, and once the picker has gone its changes are dropped.
/// </summary>
public sealed class HeadphonesPickerModel : PageModel<HeadphonesPickerState>, IDisposable
{
    private readonly IEngineHeadphones _headphones;
    private readonly IEngineSupervisor _engine;
    private readonly IUndoHistory _history;
    private int _version;

    public HeadphonesPickerModel(IEngineHeadphones headphones, IEngineSupervisor engine, IUndoHistory history)
        : base(HeadphonesPickerState.Initial, ReferenceEqualityComparer.Instance)
    {
        _headphones = headphones;
        _engine = engine;
        _history = history;
        _headphones.Changed += OnHeadphonesChanged;
        _engine.StatusChanged += OnEngineChanged;
    }

    public async Task LoadAsync()
    {
        var version = 0;
        var started = UpdateWhileOpen(s =>
        {
            if (s.Saving)
            {
                return s;
            }

            version = ++_version;
            return s with { Loading = true, Problem = null, Note = null };
        });
        if (!started)
        {
            return;
        }

        try
        {
            var choice = await _headphones.GetAsync().ConfigureAwait(false);
            Apply(version, s => s with { Devices = choice.Devices, CurrentId = choice.CurrentId, CurrentName = choice.CurrentName });
        }
        catch (Exception ex)
        {
            Apply(version, s => s with { Problem = HeadphonesWords.NotFound + ObsErrors.Describe(ex, builtInEngine: true) });
        }
        finally
        {
            Apply(version, s => s with { Loading = false });
        }
    }

    public async Task PickAsync(string id)
    {
        string name = "", previous = "", previousName = "";
        var picked = UpdateWhileOpen(s =>
        {
            if (s.Saving || string.IsNullOrEmpty(id) || string.Equals(id, s.CurrentId, StringComparison.Ordinal))
            {
                return s;
            }

            name = s.Devices.FirstOrDefault(d => string.Equals(d.Value, id, StringComparison.Ordinal))?.Name ?? id;
            (previous, previousName) = (s.CurrentId, s.CurrentName);
            return s with { Saving = true, Problem = null, Note = null, CurrentId = id, CurrentName = name };
        });
        if (!picked)
        {
            return;
        }

        try
        {
            await _headphones.SetAsync(id, name).ConfigureAwait(false);
            _history.Record(new DelegateEntry(HistoryWords.ChoseHeadphones(name), HistoryAreas.Audio,
                _ => _headphones.SetAsync(previous, previousName), _ => _headphones.SetAsync(id, name)));
            var note = string.Equals(id, HeadphonesChoice.DefaultId, StringComparison.Ordinal)
                ? HeadphonesWords.PlaysThroughWindowsDefault
                : HeadphonesWords.PlaysThrough(name);
            UpdateWhileOpen(s => s with { Note = note });
        }
        catch (Exception ex)
        {
            UpdateWhileOpen(s => s with { CurrentId = previous, CurrentName = previousName, Problem = HeadphonesWords.CouldntSwitch(name) + ObsErrors.Describe(ex, builtInEngine: true) });
        }
        finally
        {
            UpdateWhileOpen(s => s with { Saving = false });
        }
    }

    public void Dispose()
    {
        Close();
        _headphones.Changed -= OnHeadphonesChanged;
        _engine.StatusChanged -= OnEngineChanged;
    }

    // Undo and redo switch the headphones without the picker: show them, and drop a note that is no longer true.
    private void OnHeadphonesChanged(object? sender, HeadphonesChangedEventArgs e) =>
        UpdateWhileOpen(s => s with { CurrentId = e.DeviceId, CurrentName = e.DeviceName, Note = null, Problem = null });

    // Asked while the engine was starting or restarting: ask again once it's back.
    private void OnEngineChanged(object? sender, EventArgs e)
    {
        var state = State;
        if (_engine.Status.IsRunning && state.Problem is not null && !state.Loading && !state.Saving)
        {
            _ = LoadAsync();
        }
    }

    // Only the newest load may change what the picker shows.
    private void Apply(int version, Func<HeadphonesPickerState, HeadphonesPickerState> change) =>
        UpdateWhileOpen(s => version == _version ? change(s) : s);
}