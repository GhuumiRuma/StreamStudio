using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Presentation.Tools;

/// <summary>
/// What a list of studio things knows about their kind: where they're kept, what they're called and the history's words
/// for them. The optional hooks are where kinds differ (see <see cref="StudioItemKinds"/>).
/// </summary>
public sealed class StudioItemKind<T>
    where T : class, IStudioItem
{
    /// <summary>The part of the studio (<see cref="StudioAreas"/>) a change to one of them is.</summary>
    public required string Area { get; init; }

    /// <summary>Changes to the same field of the same thing in a row become one undo step: "{Key}:{id}:{field}".</summary>
    public required string Key { get; init; }

    /// <summary>The lists they're kept in: one for most kinds, one per soundboard for sounds. New ones go in the first.</summary>
    public required Func<StudioState, IEnumerable<List<T>>> Lists { get; init; }

    public required Func<T, string> Name { get; init; }

    /// <summary>What the history calls one that isn't there any more.</summary>
    public required string Fallback { get; init; }

    /// <summary>The history's words for a change that doesn't bring its own.</summary>
    public string? Changed { get; init; }

    public required string Copied { get; init; }

    /// <summary>Finishes a copy of an original: its name, and what a copy doesn't keep (it starts hidden, stopped, without a shortcut).</summary>
    public required Action<T, T> FinishCopy { get; init; }

    /// <summary>A copy goes right after its original rather than at the end.</summary>
    public bool CopyNextToOriginal { get; init; }

    /// <summary>The place one moves to from <c>index</c> by <c>delta</c>, or -1 when it can't. By default the one next to it.</summary>
    public Func<IReadOnlyList<T>, int, int, int>? Neighbour { get; init; }

    /// <summary>Whether one is on stream now. A delete takes it off first, outside the history, so undoing the delete never puts it back on stream.</summary>
    public Func<StudioState, T, bool>? OnStream { get; init; }

    public Action<StudioState, T>? TakeOffStream { get; init; }

    /// <summary>The area a delete is when it changes more than its own list.</summary>
    public string? DeleteArea { get; init; }

    /// <summary>What a delete also does, in the same step: what pointed at the deleted one lets go of it.</summary>
    public Action<StudioState, T>? Unlink { get; init; }

    /// <summary>Deleting any of them, not only the picked one, unpicks: the page edits one at a time.</summary>
    public bool AnyDeleteUnpicks { get; init; }

    /// <summary>Their kind on the stage, for things that sit there, and the words for moving one with the Position buttons.</summary>
    public StageItemKind? Stage { get; init; }

    public string? Moved { get; init; }
}

/// <summary>
/// One list of things on a studio page (goals, timers, texts, stickers, screens, sounds): adding, picking, changing,
/// copying, moving and deleting them, each one change she can undo. It changes the studio through
/// <see cref="IStudioService"/>, so the page draws again from the studio's Changed event.
/// </summary>
public class StudioItemList<T>(IStudioService studio, StudioItemKind<T> kind)
    where T : class, IStudioItem
{
    public StudioItemKind<T> Kind { get; } = kind ?? throw new ArgumentNullException(nameof(kind));

    /// <summary>The one she picked, or null.</summary>
    public string? SelectedId { get; set; }

    /// <summary>The picked one as the studio has it now, or null.</summary>
    public T? SelectedItem => SelectedId is { } id ? Find(id) : null;

    protected IStudioService Studio { get; } = studio ?? throw new ArgumentNullException(nameof(studio));

    public bool IsSelected(string id) => SelectedId == id;

    public T? Find(string id) => Find(Studio.Current, id);

    /// <summary>Adds what <paramref name="create"/> makes from the studio and picks it.</summary>
    public void Add(Func<StudioState, T> create, string description)
    {
        ArgumentNullException.ThrowIfNull(create);
        Studio.Update(Kind.Area, state =>
        {
            var item = create(state);
            OnAdding(state, item);
            Kind.Lists(state).First().Add(item);
            SelectedId = item.Id;
        }, description);
    }

    /// <summary>Changes one of them. Changes to the same <paramref name="field"/> in a row become one undo step.</summary>
    public void Update(string id, Action<T> change, string? description = null, string? field = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        Studio.Update(Kind.Area, state =>
        {
            if (Find(state, id) is { } item) change(item);
        }, description ?? Kind.Changed, field is null ? null : $"{Kind.Key}:{id}:{field}");
    }

    /// <summary>Adds a copy and picks it.</summary>
    public void Duplicate(string id)
    {
        T? copy = null;
        Studio.Update(Kind.Area, state =>
        {
            if (!TryLocate(state, id, out var list, out var index)) return;
            var original = list[index];
            copy = StudioJson.DeepClone(original);
            copy.Id = StudioIds.New();
            OnCopying(state, copy, original);
            Kind.FinishCopy(copy, original);
            if (Kind.CopyNextToOriginal) list.Insert(index + 1, copy);
            else list.Add(copy);
        }, Kind.Copied);
        if (copy is not null) SelectedId = copy.Id;
    }

    public bool CanMove(string id, int delta) => TryLocate(Studio.Current, id, out var list, out var index) && NeighbourOf(list, index, delta) >= 0;

    /// <summary>Moves one up (<paramref name="delta"/> -1) or down (+1) its list.</summary>
    public void Move(string id, int delta)
    {
        var name = Find(id) is { } item ? Kind.Name(item) : Kind.Fallback;
        Studio.Update(Kind.Area, state =>
        {
            if (!TryLocate(state, id, out var list, out var from)) return;
            var to = NeighbourOf(list, from, delta);
            if (to >= 0) (list[from], list[to]) = (list[to], list[from]);
        }, HistoryWords.Moved(name, delta < 0));
    }

    /// <summary>Deletes one so Undo can put it back. False when it isn't there.</summary>
    public bool Delete(string id)
    {
        var before = Studio.Current;
        if (Find(before, id) is not { } item) return false;
        if (Kind.OnStream?.Invoke(before, item) == true && Kind.TakeOffStream is { } takeOff)
        {
            Studio.Update(Kind.Area, state =>
            {
                if (Find(state, id) is { } shown) takeOff(state, shown);
            });
        }

        Studio.Update(Kind.DeleteArea ?? Kind.Area, state =>
        {
            if (Find(state, id) is not { } gone) return;
            foreach (var list in Kind.Lists(state)) list.RemoveAll(x => x.Id == id);
            Kind.Unlink?.Invoke(state, gone);
        }, HistoryWords.Deleted(Kind.Name(item)));
        if (Kind.AnyDeleteUnpicks || SelectedId == id) SelectedId = null;
        return true;
    }

    /// <summary>Runs a command from an item's menu (<c>ItemMenu</c>): "duplicate", "delete", "moveUp" or "moveDown".</summary>
    public void Command(string id, string command)
    {
        switch (command)
        {
            case "duplicate": Duplicate(id); break;
            case "delete": Delete(id); break;
            case "moveUp": Move(id, -1); break;
            case "moveDown": Move(id, 1); break;
        }
    }

    /// <summary>Gets a new one ready just before it's added.</summary>
    protected virtual void OnAdding(StudioState state, T item)
    {
    }

    /// <summary>Gets a copy ready, before its kind finishes it.</summary>
    protected virtual void OnCopying(StudioState state, T copy, T original)
    {
    }

    protected T? Find(StudioState state, string id) => TryLocate(state, id, out var list, out var index) ? list[index] : null;

    private bool TryLocate(StudioState state, string id, out List<T> list, out int index)
    {
        foreach (var candidate in Kind.Lists(state))
        {
            index = candidate.FindIndex(x => x.Id == id);
            if (index >= 0)
            {
                list = candidate;
                return true;
            }
        }

        list = [];
        index = -1;
        return false;
    }

    private int NeighbourOf(List<T> list, int index, int delta)
    {
        if (Kind.Neighbour is { } neighbour) return neighbour(list, index, delta);
        var target = index + delta;
        return target >= 0 && target < list.Count ? target : -1;
    }
}

/// <summary>
/// A <see cref="StudioItemList{T}"/> of things on the stage (goals, timers, texts, stickers): new ones and copies go in
/// front of everything, copies on a free spot, the Position buttons move them, and the stage editor picks them.
/// </summary>
public sealed class StageItemList<T> : StudioItemList<T>
    where T : class, IStageItem
{
    public StageItemList(IStudioService studio, StudioItemKind<T> kind)
        : base(studio, kind)
    {
        Stage = kind.Stage ?? throw new ArgumentException("Things on the stage need their stage kind.", nameof(kind));
    }

    public StageItemKind Stage { get; }

    /// <summary>The stage editor's pick: one of this list's things, or null.</summary>
    public StageItemRef? Selected
    {
        get => SelectedId is { } id ? new StageItemRef(Stage, id) : null;
        set => SelectedId = value?.Id;
    }

    /// <summary>The boxes a copy shouldn't land on. Texts only count the scene she's working on.</summary>
    public Func<StudioState, T, IEnumerable<LayoutBox>> Occupied { get; set; } = static (state, _) => state.OccupiedBoxes();

    /// <summary>Moves one to a preset position (the Position buttons).</summary>
    public void Place(string id, StagePosition position) => Studio.Update(Kind.Area, state =>
    {
        if (Find(state, id) is { } item) StageItems.SetBox(state, new StageItemRef(Stage, id), StagePlacement.Place(item.Box, position));
    }, Kind.Moved, $"box:{Stage}:{id}");

    /// <summary>Delete pressed in the stage editor.</summary>
    public Task DeleteFromStage(StageItemRef item)
    {
        if (item.Kind == Stage) Delete(item.Id);
        return Task.CompletedTask;
    }

    protected override void OnAdding(StudioState state, T item) => item.Box.Z = StageItems.NextZ(state);

    protected override void OnCopying(StudioState state, T copy, T original)
    {
        copy.Box = LayoutBox.FreeSpotInSafeZone(original.Box.Width, original.Box.Height, original.Box.Y, Occupied(state, copy));
        copy.Box.Z = StageItems.NextZ(state);
    }
}
