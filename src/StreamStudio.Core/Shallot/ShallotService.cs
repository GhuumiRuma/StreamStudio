using Microsoft.Extensions.Logging;
using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Shallot;

/// <summary>shallot.json: a burst of changes is written once, half a second after the last one.</summary>
internal sealed class ShallotService : JsonStateStore<ShallotState>, IShallotService
{
    private readonly IOfflineRecording? _recorder;

    public ShallotService(AppPaths paths, TimeProvider time, ILogger<ShallotService> logger, IUndoHistory? history = null, IOfflineRecording? recorder = null)
        : base(new StateFile<ShallotState>(paths.ShallotFile, "News", ShallotState.CurrentSchemaVersion, ShallotState.CreateDefault, Normalize), SavePolicy.Debounced(time), logger, history)
    {
        _recorder = recorder;
        if (_recorder is not null)
        {
            _recorder.Changed += OnRecorderChanged;
            AttachFinishedTake();
        }
    }

    public event EventHandler<ShallotTakeSavedEventArgs>? TakeSaved;

    public override ShallotState Update(Action<ShallotState> mutate) => Commit(ShallotChanges.Area, mutate, StoreRecording.Never);

    public ShallotState Edit(Action<ShallotState> mutate) => Commit(ShallotChanges.Area, mutate, StoreRecording.AsStep);

    private void OnRecorderChanged(object? sender, EventArgs e)
    {
        try
        {
            AttachFinishedTake();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not attach a finished take to its story.");
        }
    }

    // A take belongs to its story whether or not ShallotStudio is open: once nothing is recording, a saved link
    // either gets its finished file attached, or is cleared when the file never appeared.
    private void AttachFinishedTake()
    {
        if (_recorder is not { } recorder) return;
        var status = recorder.Status;
        var state = Current;
        if (status.Active || state.RecordingRundownId is not { } id || state.RecordingFilePath is not { } path) return;

        var fileExists = File.Exists(path);
        var length = string.Equals(status.FilePath, path, StringComparison.Ordinal) ? status.Elapsed : TimeSpan.Zero;
        var slug = state.Rundown.FirstOrDefault(item => item.Id == id)?.Slug;
        var attached = false;
        Update(next =>
        {
            if (next.RecordingRundownId != id || next.RecordingFilePath != path) return;
            attached = fileExists && ShallotRecordingAssociation.TryReconcile(next, new OfflineRecordingStatus(StreamRecordingPhase.Idle, path), fileExists: true);
            if (!attached)
            {
                next.RecordingRundownId = null;
                next.RecordingFilePath = null;
            }
        });

        if (attached && slug is not null)
        {
            TakeSaved?.Invoke(this, new ShallotTakeSavedEventArgs(slug, length));
        }
    }

    protected override void CheckCanReplay(IReadOnlyList<PropertyChange> changes)
    {
        // While the recorder is busy, the rundown can't change under the take, and the story being recorded can't be edited.
        // The recorder decides, not the saved link: a link left behind by a take that ended elsewhere must never block undo.
        if (_recorder is { Status.Active: true })
        {
            var current = Current;
            var recording = current.RecordingRundownId ?? current.SelectedRundownId;
            if (changes.Any(c => c.Kind != PropertyChangeKind.Value || (recording is not null && c.Path.Contains("#" + recording))))
            {
                throw new HistoryBlockedException(HistoryWords.StopTheRecordingFirst);
            }
        }
    }

    protected override void AfterReplay(ShallotState state, IReadOnlyList<PropertyChange> changes, bool undo) =>
        ShallotChanges.SelectAfterReplay(state, changes, undo);

    protected override IReadOnlyList<PropertyChange> Diff(ShallotState before, ShallotState after) =>
        PropertyChanges.Diff(before, after, ShallotChanges.IsRecorded);

    // The words name a story and plain field names only: scripts and take paths never reach the history.
    protected override HistoryEntry CreateEntry(string area, ShallotState next, IReadOnlyList<PropertyChange> changes, string? description, string? mergeKey) =>
        new PropertyEntry(this, area, ShallotChanges.Describe(next, changes), changes) { MergeKey = ShallotChanges.MergeKeyFor(changes) };

    protected override void OnDisposing()
    {
        if (_recorder is not null) _recorder.Changed -= OnRecorderChanged;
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

        state.Graphics.NetworkBug = Clean(state.Graphics.NetworkBug, ShallotGraphics.DefaultNetworkBug, 40);
        state.Graphics.Slogan = Clean(state.Graphics.Slogan, "", 80);
        state.Graphics.TickerLabel = Clean(state.Graphics.TickerLabel, ShallotGraphics.DefaultTickerLabel, 40);
        state.Graphics.TickerLines = (state.Graphics.TickerLines ?? [])
            .Select(line => Clean(line, "", 240))
            .Where(static line => line.Length > 0)
            .Take(24)
            .ToList();
        state.Graphics.ApplyGlomerulusOnce();
        state.Graphics.TickerSpeed = double.IsFinite(state.Graphics.TickerSpeed)
            ? Math.Clamp(state.Graphics.TickerSpeed, 30, 320)
            : 120;
        state.Graphics.Theme = ShallotThemes.Get(state.Graphics.Theme).Id;
        state.Graphics.NetworkBugTextId = CleanId(state.Graphics.NetworkBugTextId);
        state.Graphics.LowerThirdTextId = CleanId(state.Graphics.LowerThirdTextId);
        state.Graphics.TickerTextId = CleanId(state.Graphics.TickerTextId);
        state.Graphics.NetworkBugStyledWith = ShallotThemes.Find(state.Graphics.NetworkBugStyledWith)?.Id;
        state.Graphics.LowerThirdStyledWith = ShallotThemes.Find(state.Graphics.LowerThirdStyledWith)?.Id;
        state.Graphics.TickerStyledWith = ShallotThemes.Find(state.Graphics.TickerStyledWith)?.Id;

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
}
