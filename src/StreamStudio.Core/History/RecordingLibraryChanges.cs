using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Presentation.Recording;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.History;

/// <summary>
/// Renaming, deleting and bringing in sounds in My recordings, each as one undoable change. A deleted sound goes to a
/// trash folder inside My recordings, so undo gets the very same file back. It is deleted for good only once its entry
/// has left the history, and anything left over is removed at the next start.
/// </summary>
public sealed class RecordingLibraryChanges(IRecordingLibrary library, IUndoHistory history)
{
    public const string Area = HistoryAreas.Recordings;

    /// <summary>Marks a recording id in an entry's <see cref="HistoryEntry.Files"/>: the trash file stays while any entry names it.</summary>
    public const string FilePrefix = "recording:";

    /// <summary>Renames a sound.</summary>
    public async Task<RecordingResult> RenameAsync(string id, string name)
    {
        var before = library.List().FirstOrDefault(r => r.Id == id)?.Name;
        var result = await library.RenameAsync(id, name).ConfigureAwait(false);
        if (!result.Ok || result.Recording is not { } after || before is null || before == after.Name) return result;
        history.Record(new DelegateEntry(HistoryWords.RenamedRecording(before, after.Name), Area,
            ct => RenameCoreAsync(id, before),
            ct => RenameCoreAsync(id, after.Name)));
        return result;
    }

    /// <summary>Deletes a sound by moving it to the trash. Undo puts it back.</summary>
    public async Task<RecordingResult> DeleteAsync(string id)
    {
        var result = await library.TrashAsync(id).ConfigureAwait(false);
        if (!result.Ok || result.Recording is not { } removed) return result;
        if (!library.IsTrashed(removed.Id)) return result;
        history.Record(new DelegateEntry(HistoryWords.DeletedRecording(removed.Name), Area,
            ct => PutBackAsync([removed]),
            ct => TrashCoreAsync([removed]),
            files: Names([removed]),
            left: () => Discard([removed])));
        return result;
    }

    /// <summary>Records bringing sounds in, once they have been added.</summary>
    public void RecordImport(ImportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var added = outcome.AddedRecordings;
        if (added.Count == 0) return;
        var description = added.Count == 1 ? HistoryWords.AddedRecording(added[0].Name) : HistoryWords.AddedRecordings(added.Count);
        history.Record(new DelegateEntry(description, Area,
            ct => TrashCoreAsync(added),
            ct => PutBackAsync(added),
            files: Names(added),
            left: () => Discard(added)));
    }

    private async Task RenameCoreAsync(string id, string name)
    {
        var result = await library.RenameAsync(id, name).ConfigureAwait(false);
        if (result.Problem is { } problem) throw Refusal(problem);
    }

    private async Task PutBackAsync(IReadOnlyList<SavedRecording> recordings)
    {
        foreach (var recording in recordings)
        {
            var result = await library.RestoreAsync(recording).ConfigureAwait(false);
            if (result.Problem is { } problem) throw Refusal(problem);
        }
    }

    private async Task TrashCoreAsync(IReadOnlyList<SavedRecording> recordings)
    {
        foreach (var recording in recordings)
        {
            var result = await library.TrashAsync(recording.Id).ConfigureAwait(false);
            if (result.Problem is RecordingProblem.NotFound && library.IsTrashed(recording.Id)) continue;
            if (result.Problem is { } problem) throw Refusal(problem);
        }
    }

    private void Discard(IReadOnlyList<SavedRecording> recordings)
    {
        foreach (var recording in recordings)
        {
            if (history.IsFileReferenced(FilePrefix + recording.Id)) continue;
            _ = library.DiscardTrashedAsync(recording.Id);
        }
    }

    private static string[] Names(IReadOnlyList<SavedRecording> recordings) => [.. recordings.Select(r => FilePrefix + r.Id)];

    private static Exception Refusal(RecordingProblem problem) =>
        problem is RecordingProblem.NotFound
            ? new HistoryCannotApplyException(RecordingsPickerPresenter.ProblemText(problem))
            : new HistoryBlockedException(RecordingsPickerPresenter.ProblemText(problem));
}
