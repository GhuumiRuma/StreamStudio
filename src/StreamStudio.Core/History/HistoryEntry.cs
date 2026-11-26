namespace StreamStudio.Core.History;

/// <summary>How a step of Undo or Redo went for one entry.</summary>
public enum HistoryOutcome
{
    /// <summary>It changed something she can see.</summary>
    Applied,

    /// <summary>Something else already put things the way this step wants. The entry moves across and the next one is tried.</summary>
    AlreadyDone,

    /// <summary>It can't be done any more (what it changed is gone). The entry stays in the list, greyed, with the reason.</summary>
    CannotApply,
}

/// <summary>What an entry did when it was undone or redone. <see cref="Note"/> is plain words to show her, or null.</summary>
public sealed record HistoryStep(HistoryOutcome Outcome, string? Note = null)
{
    public static HistoryStep Done { get; } = new(HistoryOutcome.Applied);

    public static HistoryStep Already { get; } = new(HistoryOutcome.AlreadyDone);

    public static HistoryStep Cannot(string reason) => new(HistoryOutcome.CannotApply, reason);
}

/// <summary>The result of merging a newer entry into the newest one.</summary>
public enum EntryMerge
{
    /// <summary>They stay two entries.</summary>
    No,

    /// <summary>The newer entry was folded in.</summary>
    Merged,

    /// <summary>Together they change nothing, so the older entry goes away too.</summary>
    Cancelled,
}

/// <summary>
/// One thing she did that can be undone and redone. The history owns the order, merging and the limit; an entry only knows
/// how to put its own change back and make it again. Entries that touch the video engine are stamped with the engine
/// session they were made in, and grey out once that session is over.
/// </summary>
public abstract class HistoryEntry
{
    protected HistoryEntry(string description, string area)
    {
        Description = description;
        Area = area;
    }

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Plain words, such as "Moved “Webcam”".</summary>
    public string Description { get; protected set; }

    /// <summary>Where it happened, such as "layout" or "soundboards".</summary>
    public string Area { get; }

    public DateTimeOffset At { get; internal set; }

    /// <summary>Changes with the same key made close together become one entry (for example, arrow-key nudges).</summary>
    public string? MergeKey { get; internal set; }

    /// <summary>True when undoing or redoing it needs the video engine as it was when she made the change.</summary>
    public virtual bool UsesEngine { get; init; }

    internal void Rename(string description) => Description = description;

    internal long? EngineSession { get; set; }

    /// <summary>A reason it can't apply, found while trying.</summary>
    internal string? Stuck { get; set; }

    /// <summary>Media files (ids) this entry would need again. A file is only deleted once no entry refers to it.</summary>
    public virtual IReadOnlyCollection<string> Files => [];

    /// <summary>False when there's no way to make the change again after undoing it. It then leaves the history when undone.</summary>
    public virtual bool CanRedo => true;

    /// <summary>A plain reason this can't be undone (or redone) right now, or null.</summary>
    public virtual string? CannotApply(bool undo) => null;

    /// <summary>A plain reason this can't be undone (or redone) right now, though it might later (for example, a scene on stream), or null.</summary>
    public virtual string? Blocker(bool undo) => null;

    public abstract Task<HistoryStep> UndoAsync(CancellationToken cancellationToken);

    public abstract Task<HistoryStep> RedoAsync(CancellationToken cancellationToken);

    public virtual EntryMerge TryMerge(HistoryEntry newer) => EntryMerge.No;

    /// <summary>
    /// The entry has left the history. <paramref name="undone"/> is true when it left because it was undone (its change is
    /// gone), false when it was pushed out or its redo was cleared.
    /// </summary>
    public virtual void Left(bool undone)
    {
    }
}

/// <summary>Thrown by an undo or redo step that can't be done, with the plain words to show why. The entry is greyed, not lost.</summary>
public sealed class HistoryCannotApplyException(string plainReason, Exception? inner = null) : Exception(plainReason, inner)
{
}

/// <summary>A passing refusal with a plain reason (for example, viewers are seeing the scene): nothing is greyed, and she can try again.</summary>
public sealed class HistoryBlockedException(string plainReason, Exception? inner = null) : Exception(plainReason, inner)
{
}

/// <summary>An entry made of plain delegates, for areas that have not moved to property-level history yet.</summary>
public sealed class DelegateEntry : HistoryEntry
{
    private readonly Func<CancellationToken, Task> _undo;
    private readonly Func<CancellationToken, Task>? _redo;
    private readonly Action? _left;
    private readonly Func<bool, string?>? _blocker;
    private readonly IReadOnlyCollection<string> _files;

    public DelegateEntry(string description, string area, Func<CancellationToken, Task> undo, Func<CancellationToken, Task>? redo = null, IReadOnlyCollection<string>? files = null, Action? left = null, Func<bool, string?>? blocker = null)
        : base(description, area)
    {
        ArgumentNullException.ThrowIfNull(undo);
        _blocker = blocker;
        _undo = undo;
        _redo = redo;
        _files = files ?? [];
        _left = left;
    }

    public override IReadOnlyCollection<string> Files => _files;

    public override bool CanRedo => _redo is not null;

    public override string? Blocker(bool undo) => _blocker?.Invoke(undo);

    public override async Task<HistoryStep> UndoAsync(CancellationToken cancellationToken)
    {
        await _undo(cancellationToken).ConfigureAwait(false);
        return HistoryStep.Done;
    }

    public override async Task<HistoryStep> RedoAsync(CancellationToken cancellationToken)
    {
        if (_redo is null) return HistoryStep.Cannot("This can't be done again.");
        await _redo(cancellationToken).ConfigureAwait(false);
        return HistoryStep.Done;
    }

    public override void Left(bool undone) => _left?.Invoke();
}

/// <summary>Everything one action changed, as one entry: undone newest first, redone oldest first.</summary>
public sealed class GroupEntry : HistoryEntry
{
    private readonly IReadOnlyList<HistoryEntry> _children;

    public GroupEntry(string description, string area, IReadOnlyList<HistoryEntry> children)
        : base(description, area)
    {
        ArgumentNullException.ThrowIfNull(children);
        _children = children;
    }

    public IReadOnlyList<HistoryEntry> Children => _children;

    public override bool UsesEngine
    {
        get => _children.Any(c => c.UsesEngine);
        init { }
    }

    public override IReadOnlyCollection<string> Files => _children.SelectMany(c => c.Files).Distinct(StringComparer.Ordinal).ToArray();

    public override bool CanRedo => _children.All(c => c.CanRedo);

    public override string? CannotApply(bool undo)
    {
        var reasons = _children.Select(c => c.CannotApply(undo)).ToArray();
        return reasons.Length > 0 && reasons.All(r => r is not null) ? reasons[0] : null;
    }

    public override string? Blocker(bool undo) => _children.Select(c => c.Blocker(undo)).FirstOrDefault(r => r is not null);

    public override Task<HistoryStep> UndoAsync(CancellationToken cancellationToken) => RunAsync(_children.Reverse(), undo: true, cancellationToken);

    public override Task<HistoryStep> RedoAsync(CancellationToken cancellationToken) => RunAsync(_children, undo: false, cancellationToken);

    private static async Task<HistoryStep> RunAsync(IEnumerable<HistoryEntry> children, bool undo, CancellationToken cancellationToken)
    {
        // Every part has to be able to go ahead before any part runs, so a refusal never leaves the action half done.
        foreach (var part in children)
        {
            if (part.CannotApply(undo) is null && part.Blocker(undo) is { } blocked) throw new HistoryBlockedException(blocked);
        }

        var applied = 0;
        var cannot = 0;
        var notes = new List<string>();
        foreach (var child in children)
        {
            var step = child.CannotApply(undo) is { } reason
                ? HistoryStep.Cannot(reason)
                : await (undo ? child.UndoAsync(cancellationToken) : child.RedoAsync(cancellationToken)).ConfigureAwait(false);
            switch (step.Outcome)
            {
                case HistoryOutcome.Applied: applied++; break;
                case HistoryOutcome.AlreadyDone: break;
                default: cannot++; break;
            }

            if (step.Note is not null && !notes.Contains(step.Note)) notes.Add(step.Note);
        }

        if (applied == 0 && cannot > 0) return HistoryStep.Cannot(notes.FirstOrDefault() ?? "What this changed isn't there any more.");
        if (applied == 0) return HistoryStep.Already;
        if (cannot > 0) notes.Add("Part of this couldn't be put back.");
        return new HistoryStep(HistoryOutcome.Applied, notes.Count == 0 ? null : string.Join(" ", notes));
    }

    public override void Left(bool undone)
    {
        foreach (var child in _children) child.Left(undone);
    }
}
