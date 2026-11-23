namespace StreamStudio.Core.History;

/// <summary>
/// One edit of something in the video engine (a source's settings, an effect, a volume). Edits with the same
/// <see cref="HistoryEntry.MergeKey"/> made close together become one entry: it keeps the first undo and takes the newest redo.
/// </summary>
internal sealed class EngineEditEntry : HistoryEntry
{
    private readonly Func<CancellationToken, Task> _undo;
    private Func<CancellationToken, Task> _redo;

    public EngineEditEntry(string description, string area, Func<CancellationToken, Task> undo, Func<CancellationToken, Task> redo, string? mergeKey)
        : base(description, area)
    {
        _undo = undo;
        _redo = redo;
        MergeKey = mergeKey;
        UsesEngine = true;
    }

    public override async Task<HistoryStep> UndoAsync(CancellationToken cancellationToken)
    {
        await UndoFailures.RunAsync(() => _undo(cancellationToken), EngineChanges.GoneReason).ConfigureAwait(false);
        return HistoryStep.Done;
    }

    public override async Task<HistoryStep> RedoAsync(CancellationToken cancellationToken)
    {
        await UndoFailures.RunAsync(() => _redo(cancellationToken), EngineChanges.GoneReason).ConfigureAwait(false);
        return HistoryStep.Done;
    }

    public override EntryMerge TryMerge(HistoryEntry newer)
    {
        if (newer is not EngineEditEntry other || MergeKey is null || !string.Equals(MergeKey, other.MergeKey, StringComparison.Ordinal)) return EntryMerge.No;
        _redo = other._redo;
        return EntryMerge.Merged;
    }
}
