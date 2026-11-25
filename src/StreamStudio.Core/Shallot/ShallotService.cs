using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Shallot;

internal sealed class ShallotService : IShallotService, IPropertyStore, IDisposable
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly AppPaths _paths;
    private readonly TimeProvider _time;
    private readonly ILogger<ShallotService> _logger;
    private readonly IUndoHistory? _history;
    private ITimer? _timer;
    private ShallotState _current;
    private bool _dirty;
    private bool _disposed;

    public ShallotService(AppPaths paths, TimeProvider time, ILogger<ShallotService> logger, IUndoHistory? history = null)
    {
        _history = history;
        _paths = paths;
        _time = time;
        _logger = logger;
        var result = JsonFile.Load(paths.ShallotFile, ShallotState.CreateDefault, ShallotState.CurrentSchemaVersion, "ShallotStudio", logger);
        _current = Normalize(result.Value);
        LoadWarning = result.Warning;
    }

    public ShallotState Current
    {
        get { lock (_gate) return _current; }
    }

    public string? LoadWarning { get; }
    public event EventHandler? Changed;

    public ShallotState Update(Action<ShallotState> mutate) => Commit(mutate, record: false);

    public ShallotState Edit(Action<ShallotState> mutate) => Commit(mutate, record: true);

    void IPropertyStore.ReplayChanges(string area, IReadOnlyList<PropertyChange> changes,     bool undo, out int leftAlone, out IReadOnlyList<PropertyChange> refreshed)
    {
        // The take being recorded belongs to its story, so the rundown can't change under it.
        if (Current.RecordingRundownId is { } recording
            && changes.Any(c => c.Kind != PropertyChangeKind.Value || c.Path.Contains("#" + recording)))
        {
            throw new HistoryBlockedException(HistoryWords.StopTheRecordingFirst);
        }

        var skipped = 0;
        IReadOnlyList<PropertyChange> swapped = changes;
        Commit(state =>
        {
            var result = PropertyChanges.Apply(state, changes, undo, out skipped, out swapped);
            ShallotChanges.SelectAfterReplay(result, changes, undo);
            CopyInto(state, result);
        }, record: false);
        leftAlone = skipped;
        refreshed = swapped;
    }

    private ShallotState Commit(Action<ShallotState> mutate, bool record)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        ShallotState previous, next;
        var hold = _history?.HoldFiles();
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                previous = _current;
                next = StudioJson.DeepClone(_current);
                mutate(next);
                next = Normalize(next);
                _current = next;
                _dirty = true;
                ScheduleSaveLocked();
            }

            if (record && _history is { } history && history.WouldRecord(true))
            {
                var changes = PropertyChanges.Diff(previous, next, ShallotChanges.IsRecorded);
                if (changes.Count > 0)
                {
                    history.Record(new PropertyEntry(this, ShallotChanges.Area, ShallotChanges.Describe(next, changes), changes) { MergeKey = ShallotChanges.MergeKeyFor(changes) });
                }
            }
        }
        finally
        {
            hold?.Dispose();
        }

        using (_history?.SuppressGroup())
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return next;
    }

    private static void CopyInto(ShallotState target, ShallotState source)
    {
        target.SchemaVersion = source.SchemaVersion;
        target.BroadcastName = source.BroadcastName;
        target.Mode = source.Mode;
        target.Rundown = source.Rundown;
        target.SelectedRundownId = source.SelectedRundownId;
        target.OnAirRundownId = source.OnAirRundownId;
        target.RecordingRundownId = source.RecordingRundownId;
        target.RecordingFilePath = source.RecordingFilePath;
        target.TransitionName = source.TransitionName;
        target.TransitionDurationMs = source.TransitionDurationMs;
        target.Graphics = source.Graphics;
        target.Prompter = source.Prompter;
    }

    public async Task FlushAsync()
    {
        ShallotState snapshot;
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            if (!_dirty)
            {
                return;
            }

            snapshot = _current;
            _dirty = false;
        }

        await SaveSnapshotAsync(snapshot).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
        }

        try
        {
            FlushAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save ShallotStudio while closing Stream Studio.");
        }
    }

    internal static ShallotState Normalize(ShallotState state)
    {
        state ??= ShallotState.CreateDefault();
        state.SchemaVersion = Math.Max(1, state.SchemaVersion);
        if (!Enum.IsDefined(state.Mode)) state.Mode = ShallotMode.Record;
        state.BroadcastName = Clean(state.BroadcastName, "Today's broadcast", 100);
        state.Graphics ??= new ShallotGraphics();
        state.Prompter ??= new ShallotPrompter();
        state.Rundown ??= [];
        if (state.Rundown.Count > 100) state.Rundown = state.Rundown.Take(100).ToList();

        EnsureIds(state.Rundown);
        foreach (var item in state.Rundown)
        {
            if (!Enum.IsDefined(item.Kind)) item.Kind = ShallotSegmentKind.Report;
            item.Slug = Clean(item.Slug, "New story", 80);
            item.Headline = Clean(item.Headline, "Your headline", 180);
            item.Presenter = Clean(item.Presenter, "Anchor", 100);
            item.Role = Clean(item.Role, "Studio desk", 120);
            item.Location = CleanOptional(item.Location, 120);
            item.SceneName = CleanOptional(item.SceneName, 300);
            item.Script ??= "";
            if (item.Script.Length > 200_000) item.Script = item.Script[..200_000];
            item.RecordingPath = CleanOptional(item.RecordingPath, 2000);
            item.DurationSeconds = Math.Clamp(item.DurationSeconds <= 0 ? 60 : item.DurationSeconds, 5, 3600);
        }

        state.Graphics.NetworkBug = Clean(state.Graphics.NetworkBug, "SHALLOT", 40);
        state.Graphics.TickerLabel = Clean(state.Graphics.TickerLabel, "HEADLINES", 40);
        state.Graphics.TickerLines = (state.Graphics.TickerLines ?? [])
            .Select(line => Clean(line, "", 240))
            .Where(static line => line.Length > 0)
            .Take(24)
            .ToList();
        state.Graphics.TickerSpeed = double.IsFinite(state.Graphics.TickerSpeed)
            ? Math.Clamp(state.Graphics.TickerSpeed, 30, 320)
            : 120;
        state.Graphics.NetworkBugTextId = CleanId(state.Graphics.NetworkBugTextId);
        state.Graphics.LowerThirdTextId = CleanId(state.Graphics.LowerThirdTextId);
        state.Graphics.TickerTextId = CleanId(state.Graphics.TickerTextId);

        state.Prompter.FontSize = double.IsFinite(state.Prompter.FontSize)
            ? Math.Clamp(state.Prompter.FontSize, 28, 80)
            : 46;
        state.Prompter.ScrollSpeed = double.IsFinite(state.Prompter.ScrollSpeed)
            ? Math.Clamp(state.Prompter.ScrollSpeed, 12, 160)
            : 42;
        state.TransitionName = Clean(state.TransitionName, "Fade", 200);
        state.TransitionDurationMs = Math.Clamp(state.TransitionDurationMs, 50, 20_000);

        state.SelectedRundownId = ExistingId(state.SelectedRundownId, state.Rundown) ?? state.Rundown.FirstOrDefault()?.Id;
        state.OnAirRundownId = ExistingId(state.OnAirRundownId, state.Rundown);
        state.RecordingRundownId = ExistingId(state.RecordingRundownId, state.Rundown);
        state.RecordingFilePath = state.RecordingRundownId is null
            ? null
            : CleanOptional(state.RecordingFilePath, 2000);
        if (state.RecordingFilePath is null) state.RecordingRundownId = null;
        return state;
    }

    private static void EnsureIds(IEnumerable<ShallotRundownItem> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.Id) && seen.Add(item.Id)) continue;
            do
            {
                item.Id = StudioIds.New();
            }
            while (!seen.Add(item.Id));
        }
    }

    private static string? ExistingId(string? id, IReadOnlyCollection<ShallotRundownItem> items) =>
        id is not null && items.Any(item => item.Id == id) ? id : null;

    private static string Clean(string? value, string fallback, int maxLength)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0) text = fallback;
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static string? CleanOptional(string? value, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static string? CleanId(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void ScheduleSaveLocked()
    {
        _timer?.Dispose();
        _timer = _time.CreateTimer(static state => _ = ((ShallotService)state!).SaveDirtyAsync(), this, SaveDelay, Timeout.InfiniteTimeSpan);
    }

    private async Task SaveDirtyAsync()
    {
        ShallotState snapshot;
        lock (_gate)
        {
            if (!_dirty) return;
            snapshot = _current;
            _dirty = false;
            _timer?.Dispose();
            _timer = null;
        }

        await SaveSnapshotAsync(snapshot).ConfigureAwait(false);
    }

    private async Task<bool> SaveSnapshotAsync(ShallotState snapshot)
    {
        await _saveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (!ReferenceEquals(snapshot, _current)) return false;
            }

            JsonFile.Save(_paths.ShallotFile, snapshot);
            lock (_gate) return ReferenceEquals(snapshot, _current) && !_dirty;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save shallot.json. Stream Studio will try again after the next ShallotStudio change.");
            lock (_gate) _dirty = true;
            return false;
        }
        finally
        {
            _saveGate.Release();
        }
    }
}

internal sealed class ShallotFlushHostedService(ShallotService shallot) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => shallot.FlushAsync();
}
