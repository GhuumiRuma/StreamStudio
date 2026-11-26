using StreamStudio.Core.Common;

namespace StreamStudio.Core.History;

/// <summary>A line in "Recent changes". <see cref="UnavailableReason"/> is plain words when it can't be put back (greyed), else null.</summary>
public sealed record HistoryItem(Guid Id, string Description, string Area, DateTimeOffset At, string? UnavailableReason)
{
    public bool Available => UnavailableReason is null;
}

/// <summary>What an Undo, Redo or "Undo up to here" did.</summary>
public sealed record HistoryResult(bool Done, string? Description = null, IReadOnlyList<string>? Notes = null, string? Blocked = null, bool Failed = false,
    Guid? EntryId = null, bool AlreadyDone = false, int Count = 0, string? StoppedAt = null,
    IReadOnlyList<string>? Skipped = null)
{
    public static HistoryResult Nothing { get; } = new(false);

    /// <summary>Plain words to show for the notes (conflicts left alone), or null.</summary>
    public string? NoteText => Notes is { Count: > 0 } ? string.Join(" ", Notes) : null;
}

public sealed class FilesReleasedEventArgs(IReadOnlyCollection<string> files) : EventArgs
{
    public IReadOnlyCollection<string> Files { get; } = files;
}

/// <summary>An action in progress: every change made inside it joins one entry. Dispose to finish it.</summary>
public interface IActionGroup : IDisposable
{
    /// <summary>Plain words for the entry. Can be changed while the action runs.</summary>
    string Description { get; set; }

    /// <summary>Changes with the same key made close together become one entry.</summary>
    string? MergeKey { get; set; }
}

/// <summary>
/// The one history of everything she does: the only owner of order, merging (changes with the same key within 1.5 seconds
/// become one entry), the limit of 100 entries and clearing Redo. Actions, Undo, Redo and file clean-up run one at a time.
/// Live controls (switching scenes, playing sounds, showing stickers, timers, muting) never go through it.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when the lists or <see cref="IsBusy"/> change.
/// </summary>
public interface IUndoHistory : INotifyChanged
{
    /// <summary>What Undo would take back, newest first, including greyed entries.</summary>
    IReadOnlyList<HistoryItem> UndoItems { get; }

    /// <summary>What Redo would make again, newest first.</summary>
    IReadOnlyList<HistoryItem> RedoItems { get; }

    /// <summary>What the next Undo does, or null when there's nothing it can undo.</summary>
    HistoryItem? NextUndo { get; }

    /// <summary>What the next Redo does, or null.</summary>
    HistoryItem? NextRedo { get; }

    /// <summary>True while an action, Undo, Redo or clean-up is running or waiting, so controls can disable themselves.</summary>
    bool IsBusy { get; }

    /// <summary>True while Undo or Redo replays a change, in the flow that does it. Nothing is recorded then.</summary>
    bool IsReplaying { get; }

    /// <summary>Raised when entries left the history: the files they referred to may be deleted now (if nothing else uses them).</summary>
    event EventHandler<FilesReleasedEventArgs>? FilesReleased;

    /// <summary>
    /// Adds an entry (inside an action group it joins the group instead). Does nothing while replaying. A new entry
    /// clears Redo.
    /// </summary>
    void Record(HistoryEntry entry);

    /// <summary>True when a store change made now would be recorded: inside an action group, or when it has its own description.</summary>
    bool WouldRecord(bool hasDescription);

    /// <summary>Hides the current action group from the code that runs inside the scope (and from anything it starts). Dispose to restore.</summary>
    IDisposable SuppressGroup();

    /// <summary>Starts a group for the code that runs from here on in this flow. Dispose to finish.</summary>
    IActionGroup BeginGroup(string area, string description, string? mergeKey = null);

    /// <summary>Runs one action on its own, one change at a time, as one entry. Whatever it changed before a failure is kept as an entry.</summary>
    Task<T> RunActionAsync<T>(string area, string description, Func<CancellationToken, Task<T>> run, CancellationToken cancellationToken = default);

    /// <summary>Runs work one change at a time (after pending drags are flushed). Inside work already running here it just runs.</summary>
    Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default);

    Task<HistoryResult> UndoAsync(CancellationToken cancellationToken = default);

    Task<HistoryResult> RedoAsync(CancellationToken cancellationToken = default);

    /// <summary>Undoes the newest entry that matches (and then, if it can't be, older ones that match).</summary>
    Task<HistoryResult> UndoWhereAsync(Func<HistoryEntry, bool> match, CancellationToken cancellationToken = default);

    Task<HistoryResult> RedoWhereAsync(Func<HistoryEntry, bool> match, CancellationToken cancellationToken = default);

    /// <summary>Undoes one entry and everything newer. Stops where something can't be put back.</summary>
    Task<HistoryResult> UndoUpToAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>Undoes one specific entry (nothing else) if it is still in the list.</summary>
    Task<HistoryResult> UndoEntryAsync(Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>The newest entry that matches in the undo list, or null.</summary>
    HistoryEntry? FindUndo(Func<HistoryEntry, bool> match);

    HistoryEntry? FindRedo(Func<HistoryEntry, bool> match);

    bool ContainsUndo(Guid entryId);

    /// <summary>Something that sends changes in the background (a drag), which actions, Undo and Redo wait for first.</summary>
    IDisposable AddPendingFlush(Func<Task> flush);

    /// <summary>True while any entry (undo or redo) refers to the file.</summary>
    bool IsFileReferenced(string mediaId);

    /// <summary>Holds the file clean-up away until the returned handle is disposed (used around "publish the new state, then record it").</summary>
    IDisposable HoldFiles() => NoHold.Instance;

    /// <summary>Runs the clean-up's "is anything still using this file?" check and its deletes while no change is between published and recorded.</summary>
    Task<T> WithFilesSettledAsync<T>(Func<T> work, CancellationToken cancellationToken = default) => Task.FromResult(work());

    /// <summary>Hands files to the clean-up: each is deleted once nothing (saved state or history entry) refers to it, after the state is saved.</summary>
    void ReleaseFiles(IReadOnlyCollection<string> mediaIds);

    /// <summary>Takes entries out without undoing them (their change stays).</summary>
    void RemoveWhere(Func<HistoryEntry, bool> match);

    /// <summary>Marks the entries that need the video engine as no longer applicable (it was restarted, switched or imported over).</summary>
    void InvalidateEngineEntries();

    /// <summary>Empties both lists.</summary>
    void Clear();
}

internal sealed class NoHold : IDisposable
{
    public static readonly NoHold Instance = new();

    public void Dispose()
    {
    }
}
