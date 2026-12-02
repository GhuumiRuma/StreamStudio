using StreamStudio.Core.Storage;

namespace StreamStudio.Core.History;

/// <summary>A saved model (studio.json, settings.json) that can have recorded property changes put back or made again.</summary>
internal interface IPropertyStore
{
    /// <summary>Applies the changes (undo or redo) and saves. <paramref name="leftAlone"/> counts properties that had changed since and were skipped.</summary>
    /// <param name="refreshed">The changes with any list item taken out now swapped for the copy it has at this moment (see <see cref="PropertyChanges.Apply{T}(T, IReadOnlyList{PropertyChange}, bool, out int, out IReadOnlyList{PropertyChange})"/>).</param>
    void ReplayChanges(string area, IReadOnlyList<PropertyChange> changes, bool undo, out int leftAlone, out IReadOnlyList<PropertyChange> refreshed);
}

/// <summary>
/// What changed in one store by one action, property by property. Undo only sets a property back when it still holds the
/// value this change gave it, so progress that kept arriving since (Twitch goal totals, timer ticks) is never overwritten.
/// </summary>
internal sealed class PropertyEntry : HistoryEntry
{
    private readonly IPropertyStore _store;
    private readonly string _storeArea;
    private List<PropertyChange> _changes;

    public PropertyEntry(IPropertyStore store, string area, string description, IEnumerable<PropertyChange> changes)
        : base(description, area)
    {
        _store = store;
        _storeArea = area;
        _changes = changes.ToList();
    }

    public IReadOnlyList<PropertyChange> Changes => _changes;

    public override IReadOnlyCollection<string> Files =>
        PropertyChanges.StringValues(_changes).Where(MediaIds.IsValid).Distinct(StringComparer.Ordinal).ToArray();

    public override Task<HistoryStep> UndoAsync(CancellationToken cancellationToken) => Task.FromResult(Replay(undo: true));

    public override Task<HistoryStep> RedoAsync(CancellationToken cancellationToken) => Task.FromResult(Replay(undo: false));

    public override EntryMerge TryMerge(HistoryEntry newer)
    {
        if (newer is not PropertyEntry other || !ReferenceEquals(other._store, _store)) return EntryMerge.No;
        if (_changes.Any(c => c.Kind != PropertyChangeKind.Value) || other._changes.Any(c => c.Kind != PropertyChangeKind.Value)) return EntryMerge.No;

        var merged = new List<PropertyChange>(_changes);
        foreach (var change in other._changes)
        {
            var at = merged.FindIndex(c => c.Path.SequenceEqual(change.Path));
            if (at < 0)
            {
                merged.Add(change);
                continue;
            }

            var first = merged[at];
            var unchanged = first.HadBefore == change.HasAfter && (!first.HadBefore || System.Text.Json.Nodes.JsonNode.DeepEquals(first.Before, change.After));
            if (unchanged) merged.RemoveAt(at);
            else merged[at] = first with { After = change.After, HasAfter = change.HasAfter };
        }

        _changes = merged;
        return merged.Count == 0 ? EntryMerge.Cancelled : EntryMerge.Merged;
    }

    private HistoryStep Replay(bool undo)
    {
        _store.ReplayChanges(_storeArea, _changes, undo, out var leftAlone, out var refreshed);
        _changes = [.. refreshed];
        return leftAlone == 0
            ? HistoryStep.Done
            : new HistoryStep(HistoryOutcome.Applied, "Some things had changed again since, so they were left as they are.");
    }
}
