using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Layouts;

/// <summary>Which picture a layout is for: the normal one (Twitch) or TikTok's own tall one (built-in engine only).</summary>
public enum LayoutPicture
{
    Main,
    TikTok,
}

/// <summary>One scene's layout in one picture. Undo and Redo keep their steps per target.</summary>
public readonly record struct LayoutTarget(string SceneName, LayoutPicture Picture = LayoutPicture.Main);

/// <summary>Where one item was, or went, in a layout step. The source name guards against an item id being reused.</summary>
public sealed record LayoutItemState(int Id, string SourceName, ObsTransform Transform)
{
    /// <summary>
    /// TikTok only: the item has no place of its own in TikTok's picture and follows the normal picture (TikTok shows
    /// the middle of it). <see cref="Transform"/> then doesn't matter.
    /// </summary>
    public bool FollowsMain { get; init; }
}

/// <summary>
/// One change to a scene's layout that Undo and Redo step over: the items it moved, before and after, and the
/// front-to-back order before and after when it changed (item ids, bottom first).
/// </summary>
public sealed record LayoutStep(string SceneName, string Description, IReadOnlyList<LayoutItemState> Before, IReadOnlyList<LayoutItemState> After)
{
    public IReadOnlyList<int>? OrderBefore { get; init; }

    public IReadOnlyList<int>? OrderAfter { get; init; }

    /// <summary>The picture the step changed. TikTok steps never change the order (TikTok follows the normal picture's).</summary>
    public LayoutPicture Picture { get; init; }

    public LayoutTarget Target => new(SceneName, Picture);

    /// <summary>
    /// A step for items that moved from where <paramref name="before"/> had them to <paramref name="after"/>. In
    /// TikTok's picture, <paramref name="following"/> are the items that followed the normal picture before.
    /// </summary>
    public static LayoutStep Moved(string sceneName, string description, IEnumerable<ObsSceneItem> before, IEnumerable<ObsItemTransform> after, IReadOnlySet<int>? following = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var was = new Dictionary<int, ObsSceneItem>();
        foreach (var item in before)
        {
            if (item is not null) was[item.Id] = item;
        }

        var befores = new List<LayoutItemState>();
        var afters = new List<LayoutItemState>();
        foreach (var moved in after.Where(t => t?.Transform is not null).GroupBy(t => t.Id).Select(g => g.Last()))
        {
            if (!was.TryGetValue(moved.Id, out var item)) continue;
            befores.Add(new LayoutItemState(item.Id, item.SourceName, item.Transform) { FollowsMain = following?.Contains(item.Id) == true });
            afters.Add(new LayoutItemState(item.Id, item.SourceName, moved.Transform));
        }

        return new LayoutStep(sceneName, description, befores, afters);
    }
}

/// <summary>A layout change for <see cref="ILayoutHistory.ChangeAsync"/>: new places and/or a new front-to-back order.</summary>
public sealed record LayoutChange(string SceneName, string Description)
{
    /// <summary>New places for items. Items that aren't in the scene are skipped.</summary>
    public IReadOnlyList<ObsItemTransform> Transforms { get; init; } = [];

    /// <summary>A new front-to-back order (item ids, bottom first), or null to leave the order alone. Not for TikTok.</summary>
    public IReadOnlyList<int>? BottomFirst { get; init; }

    /// <summary>Changes with the same key made close together become one step (for example, arrow-key nudges).</summary>
    public string? MergeKey { get; init; }

    /// <summary>The picture to change.</summary>
    public LayoutPicture Picture { get; init; }

    /// <summary>TikTok only: items that go back to following the normal picture ("Match Twitch").</summary>
    public IReadOnlyList<int> MatchMain { get; init; } = [];

    public LayoutTarget Target => new(SceneName, Picture);
}

/// <summary>The step that Undo or Redo would take next, and when it was made.</summary>
public sealed record LayoutStepInfo(string Description, DateTimeOffset At);

/// <summary>
/// Undo and redo for every layout change (moving, resizing, turning, flipping, cropping, lining up and the
/// front-to-back order), kept per scene and picture for as long as the video engine stays connected. Thread-safe.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when what Undo or Redo would do changes.
/// </summary>
public interface ILayoutHistory : INotifyChanged
{
    /// <summary>The scene the editor shows, which Ctrl+Z and Ctrl+Y act on. Null when no editor is open.</summary>
    string? ActiveScene { get; set; }

    /// <summary>The picture the editor shows (the normal one unless she's arranging TikTok's).</summary>
    LayoutPicture ActivePicture { get; set; }

    /// <summary>The next Undo in a scene's normal picture.</summary>
    LayoutStepInfo? PeekUndo(string? sceneName);

    /// <summary>The next Redo in a scene's normal picture.</summary>
    LayoutStepInfo? PeekRedo(string? sceneName);

    LayoutStepInfo? PeekUndo(LayoutTarget target);

    LayoutStepInfo? PeekRedo(LayoutTarget target);

    /// <summary>
    /// Makes the change and records it as one step. Returns false when it changes nothing. A failure is thrown; the parts
    /// that did happen can still be undone.
    /// </summary>
    Task<bool> ChangeAsync(LayoutChange change, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a change made some other way (a drag sends its own moves). Record it when the last move is sent, before
    /// it lands: Undo first waits for anything registered with <see cref="AddPendingFlush"/>.
    /// </summary>
    void Record(LayoutStep step, string? mergeKey = null);

    /// <summary>Puts the scene's normal picture back the way it was before its newest step. False when there's nothing to undo.</summary>
    Task<bool> UndoAsync(string sceneName, CancellationToken cancellationToken = default);

    /// <summary>Makes the newest undone step in the scene's normal picture again. False when there's nothing to redo.</summary>
    Task<bool> RedoAsync(string sceneName, CancellationToken cancellationToken = default);

    Task<bool> UndoAsync(LayoutTarget target, CancellationToken cancellationToken = default);

    Task<bool> RedoAsync(LayoutTarget target, CancellationToken cancellationToken = default);

    /// <summary>Something that sends moves in the background (a drag), which Undo, Redo and changes wait for first.</summary>
    IDisposable AddPendingFlush(Func<Task> flush);

    void Clear();
}

internal sealed class LayoutHistory : ILayoutHistory, IDisposable
{
    public const int MaxSteps = UndoHistory.MaxEntries;
    public static readonly TimeSpan MergeWindow = UndoHistory.MergeWindow;

    private readonly object _gate = new();
    private readonly Dictionary<LayoutTarget, Dictionary<int, string>?> _names = [];
    private readonly HashSet<LayoutEntry> _live = [];
    private readonly IUndoHistory _history;
    private readonly UndoHistory? _ownHistory;
    private readonly IObsStudio _studio;
    private readonly ILogger<LayoutHistory> _logger;
    private readonly ITikTokLayout? _tiktok;
    private readonly EngineMap? _map;
    private HashSet<string> _sourceNames = new(StringComparer.Ordinal);

    // The scenes renames were last followed in; null to check every scene again at the next studio change.
    private IReadOnlyList<ObsScene>? _namesSeenIn;
    private volatile string? _activeScene;
    private volatile LayoutPicture _activePicture;

    /// <summary>
    /// Layout steps are entries in the one global <paramref name="history"/>, which owns their order, merging and limit.
    /// Without one, the layout keeps a private history (so it works on its own).
    /// </summary>
    public LayoutHistory(IObsStudio studio, TimeProvider time, ILogger<LayoutHistory> logger, ITikTokLayout? tiktok = null, IUndoHistory? history = null, EngineMap? map = null)
    {
        _map = map;
        _studio = studio;
        _logger = logger;
        _tiktok = tiktok;
        if (history is null)
        {
            _ownHistory = new UndoHistory(time, Microsoft.Extensions.Logging.Abstractions.NullLogger<UndoHistory>.Instance, () => studio.SessionGeneration);
            history = _ownHistory;
        }

        _history = history;
        _history.Changed += OnHistoryChanged;
        _sourceNames = SourceNames(studio.State);
        _studio.StateChanged += OnStudioChanged;
    }

    public string? ActiveScene
    {
        get => _activeScene;
        set => _activeScene = value;
    }

    public LayoutPicture ActivePicture
    {
        get => _activePicture;
        set => _activePicture = value;
    }

    public event EventHandler? Changed;

    public LayoutStepInfo? PeekUndo(string? sceneName) => sceneName is null ? null : Peek(new LayoutTarget(sceneName), undo: true);

    public LayoutStepInfo? PeekRedo(string? sceneName) => sceneName is null ? null : Peek(new LayoutTarget(sceneName), undo: false);

    public LayoutStepInfo? PeekUndo(LayoutTarget target) => Peek(target, undo: true);

    public LayoutStepInfo? PeekRedo(LayoutTarget target) => Peek(target, undo: false);

    public Task<bool> ChangeAsync(LayoutChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        return _history.RunAsync(async ct =>
        {
            if (change.Picture == LayoutPicture.TikTok)
            {
                return await ChangeTikTokAsync(change, ct).ConfigureAwait(false);
            }

            var scene = _studio.State.FindScene(change.SceneName) ?? throw new InvalidOperationException("That scene isn't in OBS any more.");
            var items = scene.Items.ToDictionary(i => i.Id);
            var moves = (change.Transforms ?? [])
                .Where(t => t?.Transform is not null && items.ContainsKey(t.Id))
                .GroupBy(t => t.Id)
                .Select(g => g.Last())
                .Where(t => !ObsLayoutMath.SamePlace(items[t.Id].Transform, t.Transform))
                .ToArray();
            IReadOnlyList<int>? orderBefore = null;
            IReadOnlyList<int>? orderAfter = null;
            if (change.BottomFirst is { } wanted)
            {
                var current = BottomFirst(scene);
                var reordered = Reordered(current, wanted);
                if (!reordered.SequenceEqual(current))
                {
                    orderBefore = current;
                    orderAfter = reordered;
                }
            }

            if (moves.Length == 0 && orderAfter is null) return false;

            Record(LayoutStep.Moved(change.SceneName, change.Description, moves.Select(m => items[m.Id]), moves) with { OrderBefore = orderBefore, OrderAfter = orderAfter }, change.MergeKey);
            if (moves.Length > 0)
            {
                await _studio.SetTransformsAsync(change.SceneName, moves, ct).ConfigureAwait(false);
            }

            if (orderAfter is not null)
            {
                await _studio.SetItemOrderAsync(change.SceneName, orderAfter, ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
    }

    /// <summary>A change to a scene's TikTok picture. Call it inside the history's one-at-a-time queue.</summary>
    private async Task<bool> ChangeTikTokAsync(LayoutChange change, CancellationToken cancellationToken)
    {
        var tiktok = TikTok;
        var view = await tiktok.GetAsync(change.SceneName, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("That scene isn't there any more.");
        var items = view.Scene.Items.ToDictionary(i => i.Id);
        var moves = (change.Transforms ?? [])
            .Where(t => t?.Transform is not null && items.ContainsKey(t.Id))
            .GroupBy(t => t.Id)
            .Select(g => g.Last())
            .Where(t => !ObsLayoutMath.SamePlace(items[t.Id].Transform, t.Transform))
            .ToArray();
        var moved = moves.Select(m => m.Id).ToHashSet();
        var matched = (change.MatchMain ?? [])
            .Distinct()
            .Where(id => items.ContainsKey(id) && !view.Following.Contains(id) && !moved.Contains(id))
            .ToArray();
        if (moves.Length == 0 && matched.Length == 0) return false;

        var before = moves.Select(m => m.Id).Concat(matched)
            .Select(id => new LayoutItemState(id, items[id].SourceName, items[id].Transform) { FollowsMain = view.Following.Contains(id) })
            .ToArray();
        var after = moves.Select(m => new LayoutItemState(m.Id, items[m.Id].SourceName, m.Transform))
            .Concat(matched.Select(id => new LayoutItemState(id, items[id].SourceName, items[id].Transform) { FollowsMain = true }))
            .ToArray();
        Record(new LayoutStep(change.SceneName, change.Description, before, after) { Picture = LayoutPicture.TikTok }, change.MergeKey);

        var changes = moves.Select(m => new TikTokItemChange(m.Id) { Transform = m.Transform })
            .Concat(matched.Select(id => new TikTokItemChange(id) { Reset = true }))
            .ToArray();
        await tiktok.ApplyAsync(change.SceneName, changes, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private ITikTokLayout TikTok => _tiktok ?? throw new InvalidOperationException("Arranging TikTok's picture needs the built-in video engine.");

    public void Record(LayoutStep step, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (string.IsNullOrEmpty(step.SceneName) || _history.IsReplaying) return;
        var clean = Clean(step);
        if (clean is null) return;

        var entry = new LayoutEntry(this, clean) { MergeKey = mergeKey is null ? null : $"layout:{step.SceneName}:{step.Picture}:{mergeKey}" };
        Bind(entry, clean);
        lock (_gate)
        {
            if (!_names.ContainsKey(step.Target))
            {
                _names[step.Target] = NamesIn(_studio.State.FindScene(step.SceneName));

                // The next studio change checks every scene again, as it would for a scene that has gone.
                _namesSeenIn = null;
            }

            _live.Add(entry);
        }

        _history.Record(entry);
    }

    public Task<bool> UndoAsync(string sceneName, CancellationToken cancellationToken = default) => StepAsync(new LayoutTarget(sceneName), undo: true, cancellationToken);

    public Task<bool> RedoAsync(string sceneName, CancellationToken cancellationToken = default) => StepAsync(new LayoutTarget(sceneName), undo: false, cancellationToken);

    public Task<bool> UndoAsync(LayoutTarget target, CancellationToken cancellationToken = default) => StepAsync(target, undo: true, cancellationToken);

    public Task<bool> RedoAsync(LayoutTarget target, CancellationToken cancellationToken = default) => StepAsync(target, undo: false, cancellationToken);

    public IDisposable AddPendingFlush(Func<Task> flush) => _history.AddPendingFlush(flush);

    public void Clear()
    {
        lock (_gate)
        {
            _names.Clear();
        }

        _history.RemoveWhere(e => e is LayoutEntry le && ReferenceEquals(le.Owner, this));
    }

    public void Dispose()
    {
        _studio.StateChanged -= OnStudioChanged;
        _history.Changed -= OnHistoryChanged;
        _ownHistory?.Dispose();
    }

    /// <summary>
    /// The order libobs ends up with when <paramref name="wanted"/> is applied to <paramref name="current"/> (both
    /// bottom first): the listed items take the listed items' places, in the listed order, and the others stay put.
    /// </summary>
    internal static IReadOnlyList<int> Reordered(IReadOnlyList<int> current, IReadOnlyList<int> wanted)
    {
        var order = current.ToList();
        foreach (var (id, index) in ObsArrange.IndexMoves(current, wanted))
        {
            order.Remove(id);
            order.Insert(Math.Clamp(index, 0, order.Count), id);
        }

        return order;
    }

    internal static IReadOnlyList<int> BottomFirst(ObsScene scene) => scene.Items.OrderBy(i => i.Index).Select(i => i.Id).ToArray();

    private static HashSet<string> SourceNames(ObsStudioState state) =>
        state.Scenes.SelectMany(s => s.Items).Select(i => i.SourceName).ToHashSet(StringComparer.Ordinal);

    private static Dictionary<int, string>? NamesIn(ObsScene? scene)
    {
        if (scene is null) return null;
        var names = new Dictionary<int, string>();
        foreach (var item in scene.Items) names[item.Id] = item.SourceName;
        return names;
    }

    private bool Matches(HistoryEntry entry, LayoutTarget target) =>
        entry is LayoutEntry { Scene.Removed: false } le && le.Step.Picture == target.Picture && string.Equals(le.Scene.Name, target.SceneName, StringComparison.Ordinal)
        || entry is LayoutEntry { Scene: null } plain && plain.Step.Picture == target.Picture && string.Equals(plain.Step.SceneName, target.SceneName, StringComparison.Ordinal);

    /// <summary>
    /// Ties a step to the scene and items it is about, so it follows renames and put-backs and never lands on a different
    /// scene or item that took the name or number.
    /// </summary>
    private void Bind(LayoutEntry entry, LayoutStep step)
    {
        if (_map is null) return;
        var scene = _map.Scene(step.SceneName);
        var state = _studio.State.FindScene(step.SceneName);
        var names = step.Before.Concat(step.After).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First().SourceName);
        var ids = step.Before.Concat(step.After).Select(i => i.Id)
            .Concat(step.OrderBefore ?? []).Concat(step.OrderAfter ?? []).Distinct();
        var items = new Dictionary<int, ItemRef>();
        foreach (var id in ids)
        {
            var name = names.GetValueOrDefault(id) ?? state?.Items.FirstOrDefault(i => i.Id == id)?.SourceName;
            if (name is not null) items[id] = _map.Item(scene, id, _map.Source(name));
        }

        entry.Scene = scene;
        entry.Items = items;
    }

    /// <summary>The step as things are now: ids and source names follow the references; items that can never be found again are left out.</summary>
    private static LayoutStep Followed(LayoutStep step, LayoutEntry entry)
    {
        IReadOnlyList<LayoutItemState> Items(IReadOnlyList<LayoutItemState> list) => list
            .Where(i => !entry.Items.TryGetValue(i.Id, out var r) || (!r.Gone && r.Id > 0))
            .Select(i => entry.Items.TryGetValue(i.Id, out var r) ? i with { Id = r.Id, SourceName = r.Source.Name } : i)
            .ToArray();
        IReadOnlyList<int>? Order(IReadOnlyList<int>? list) => list?
            .Where(id => !entry.Items.TryGetValue(id, out var r) || (!r.Gone && r.Id > 0))
            .Select(id => entry.Items.TryGetValue(id, out var r) ? r.Id : id)
            .ToArray();
        return step with { Before = Items(step.Before), After = Items(step.After), OrderBefore = Order(step.OrderBefore), OrderAfter = Order(step.OrderAfter) };
    }

    private async Task<bool> StepAsync(LayoutTarget target, bool undo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target.SceneName);
        var result = await (undo ? _history.UndoWhereAsync(e => Matches(e, target), cancellationToken) : _history.RedoWhereAsync(e => Matches(e, target), cancellationToken)).ConfigureAwait(false);
        return result.Done;
    }

    /// <summary>Puts a step's items back (<paramref name="undo"/>) or makes the change again. Runs inside the history's queue.</summary>
    private async Task<HistoryStep> ReplayAsync(LayoutEntry entry, bool undo, CancellationToken cancellationToken)
    {
        var step = entry.Step;
        var target = new LayoutTarget(entry.Scene?.Name ?? step.SceneName, step.Picture);
        if (entry.Scene is { } scene)
        {
            if (scene.Removed) return HistoryStep.Cannot("That scene isn't there any more.");
            step = Followed(step, entry);
        }

        var plan = target.Picture == LayoutPicture.TikTok
            ? await PlanTikTokAsync(target.SceneName, undo ? step.Before : step.After, cancellationToken).ConfigureAwait(false)
            : Plan(target.SceneName, undo ? step.Before : step.After, undo ? step.OrderBefore : step.OrderAfter);
        if (plan.NothingApplies) return HistoryStep.Cannot("Those things aren't in the scene any more.");

        // Something else already put them there: step over it, so every press of Undo changes something she can see.
        if (plan.AlreadyThere) return HistoryStep.Already;

        if (plan.TikTok.Count > 0)
        {
            await TikTok.ApplyAsync(target.SceneName, plan.TikTok, cancellationToken).ConfigureAwait(false);
        }

        if (plan.Transforms.Count > 0)
        {
            await _studio.SetTransformsAsync(target.SceneName, plan.Transforms, cancellationToken).ConfigureAwait(false);
        }

        if (plan.Order is not null)
        {
            await _studio.SetItemOrderAsync(target.SceneName, plan.Order, cancellationToken).ConfigureAwait(false);
        }

        return HistoryStep.Done;
    }

    private StepPlan Plan(string sceneName, IReadOnlyList<LayoutItemState> targets, IReadOnlyList<int>? order)
    {
        var scene = _studio.State.FindScene(sceneName);
        if (scene is null) return StepPlan.Nothing;
        var items = scene.Items.ToDictionary(i => i.Id);
        var matching = targets.Where(t => items.TryGetValue(t.Id, out var item) && string.Equals(item.SourceName, t.SourceName, StringComparison.Ordinal)).ToArray();
        var present = order?.Where(items.ContainsKey).ToArray();
        var orderApplies = present is { Length: > 1 };
        if (matching.Length == 0 && !orderApplies) return StepPlan.Nothing;

        var transforms = matching
            .Where(t => !ObsLayoutMath.SamePlace(items[t.Id].Transform, t.Transform))
            .Select(t => new ObsItemTransform(t.Id, t.Transform))
            .ToArray();
        var reorder = orderApplies && ObsArrange.IndexMoves(BottomFirst(scene), present!).Count > 0 ? present : null;
        return new StepPlan(transforms, reorder, [], false, transforms.Length == 0 && reorder is null);
    }

    /// <summary>What it takes to put a scene's TikTok picture back to <paramref name="targets"/>.</summary>
    private async Task<StepPlan> PlanTikTokAsync(string sceneName, IReadOnlyList<LayoutItemState> targets, CancellationToken cancellationToken)
    {
        var view = await TikTok.GetAsync(sceneName, cancellationToken).ConfigureAwait(false);
        if (view is null) return StepPlan.Nothing;
        var items = view.Scene.Items.ToDictionary(i => i.Id);
        var matching = targets.Where(t => items.TryGetValue(t.Id, out var item) && string.Equals(item.SourceName, t.SourceName, StringComparison.Ordinal)).ToArray();
        if (matching.Length == 0) return StepPlan.Nothing;

        var changes = new List<TikTokItemChange>();
        foreach (var target in matching)
        {
            var following = view.Following.Contains(target.Id);
            if (target.FollowsMain)
            {
                if (!following) changes.Add(new TikTokItemChange(target.Id) { Reset = true });
            }
            else if (following || !ObsLayoutMath.SamePlace(items[target.Id].Transform, target.Transform))
            {
                changes.Add(new TikTokItemChange(target.Id) { Transform = target.Transform });
            }
        }

        return new StepPlan([], null, changes, false, changes.Count == 0);
    }

    private LayoutStepInfo? Peek(LayoutTarget target, bool undo)
    {
        if (target.SceneName is null) return null;
        var entry = undo ? _history.FindUndo(e => Matches(e, target) && e.Stuck is null) : _history.FindRedo(e => Matches(e, target) && e.Stuck is null);
        return entry is LayoutEntry le ? new LayoutStepInfo(le.Step.Description, le.At) : null;
    }

    private void OnHistoryChanged(object? sender, EventArgs e) => RaiseChanged();

    private void OnStudioChanged(object? sender, EventArgs e)
    {
        var state = _studio.State;
        var gone = new List<LayoutTarget>();
        var clear = false;
        lock (_gate)
        {
            if (!state.Connected)
            {
                // A new connection (or the other video engine) numbers items afresh, so old steps mean nothing.
                clear = _names.Count > 0 || _live.Count > 0;
                _names.Clear();
                _sourceNames = new HashSet<string>(StringComparer.Ordinal);
                _namesSeenIn = null;
            }
            else if (!state.Loading && state.Scenes.Count > 0)
            {
                // Most changes (a move, a scene switch) keep every item's id and name, so there's no rename to follow.
                if (_namesSeenIn is null || !SameNames(_namesSeenIn, state.Scenes))
                {
                    var sourceNames = SourceNames(state);
                    foreach (var target in _names.Keys.ToArray())
                    {
                        if (state.FindScene(target.SceneName) is { } scene)
                        {
                            // TikTok's picture has the same items as the normal one.
                            FollowRenames(target, scene, _sourceNames, sourceNames);
                            continue;
                        }

                        _names.Remove(target);
                        gone.Add(target);
                    }

                    _sourceNames = sourceNames;
                    _namesSeenIn = state.Scenes;
                }
            }
        }

        if (clear) _history.RemoveWhere(x => x is LayoutEntry le && ReferenceEquals(le.Owner, this));
        // With the engine map, a deleted scene's steps stay: undoing the delete brings the scene back and they apply again.
        else if (gone.Count > 0 && _map is null) _history.RemoveWhere(x => x is LayoutEntry le && ReferenceEquals(le.Owner, this) && gone.Contains(le.Step.Target));
    }

    /// <summary>
    /// Keeps the steps pointing at a source she renamed. It only counts as a rename when the old name is gone
    /// everywhere and the new one is new, so a scene that was emptied and filled again (reusing item numbers) doesn't
    /// get undone onto the wrong things. Call inside the lock.
    /// </summary>
    private void FollowRenames(LayoutTarget target, ObsScene scene, IReadOnlySet<string> namesBefore, IReadOnlySet<string> namesNow)
    {
        var now = NamesIn(scene)!;
        if (_names.TryGetValue(target, out var before) && before is not null)
        {
            foreach (var (id, oldName) in before)
            {
                if (!now.TryGetValue(id, out var newName) || string.Equals(oldName, newName, StringComparison.Ordinal)) continue;
                if (namesNow.Contains(oldName) || namesBefore.Contains(newName)) continue;
                foreach (var entry in _live.Where(l => l.Step.Target == target))
                {
                    entry.Step = entry.Step with { Before = Renamed(entry.Step.Before, id, oldName, newName), After = Renamed(entry.Step.After, id, oldName, newName) };
                    // A rename made outside Stream Studio moves the references too, or later steps would put the old name back.
                    if (_map is not null && entry.Items.TryGetValue(id, out var item) && string.Equals(item.Source.Name, oldName, StringComparison.Ordinal))
                    {
                        _map.RenameSource(item.Source, newName);
                    }
                }
            }
        }

        _names[target] = now;
    }

    private static IReadOnlyList<LayoutItemState> Renamed(IReadOnlyList<LayoutItemState> items, int id, string oldName, string newName) =>
        items.Select(i => i.Id == id && string.Equals(i.SourceName, oldName, StringComparison.Ordinal) ? i with { SourceName = newName } : i).ToArray();

    /// <summary>True when both scene lists have the same scenes with the same items (ids and names), in the same order.</summary>
    private static bool SameNames(IReadOnlyList<ObsScene> before, IReadOnlyList<ObsScene> now)
    {
        if (ReferenceEquals(before, now)) return true;
        if (before.Count != now.Count) return false;
        for (var s = 0; s < now.Count; s++)
        {
            var was = before[s];
            var scene = now[s];
            if (ReferenceEquals(was, scene)) continue;
            if (!string.Equals(was.Name, scene.Name, StringComparison.Ordinal) || was.Items.Count != scene.Items.Count) return false;
            if (ReferenceEquals(was.Items, scene.Items)) continue;
            for (var i = 0; i < scene.Items.Count; i++)
            {
                if (was.Items[i].Id != scene.Items[i].Id || !string.Equals(was.Items[i].SourceName, scene.Items[i].SourceName, StringComparison.Ordinal)) return false;
            }
        }

        return true;
    }

    /// <summary>The step without the items it didn't really move, or null when it changes nothing at all.</summary>
    private static LayoutStep? Clean(LayoutStep step)
    {
        var before = (step.Before ?? []).Where(b => b?.Transform is not null).GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.First());
        var keptBefore = new List<LayoutItemState>();
        var keptAfter = new List<LayoutItemState>();
        foreach (var after in (step.After ?? []).Where(a => a?.Transform is not null).GroupBy(a => a.Id).Select(g => g.Last()))
        {
            if (!before.TryGetValue(after.Id, out var was) || SameState(was, after)) continue;
            keptBefore.Add(was);
            keptAfter.Add(after);
        }

        var orderChanged = step.OrderBefore is { } ob && step.OrderAfter is { } oa && !ob.SequenceEqual(oa);
        if (keptAfter.Count == 0 && !orderChanged) return null;
        return step with
        {
            Before = keptBefore,
            After = keptAfter,
            OrderBefore = orderChanged ? step.OrderBefore : null,
            OrderAfter = orderChanged ? step.OrderAfter : null,
        };
    }

    /// <summary>True when an item is in the same place in both: both follow the normal picture, or neither does and they match.</summary>
    private static bool SameState(LayoutItemState a, LayoutItemState b) =>
        a.FollowsMain == b.FollowsMain && (a.FollowsMain || ObsLayoutMath.SamePlace(a.Transform, b.Transform));

    /// <summary>One step for two in a row: where things were before the first, and where they went after the second.</summary>
    private static LayoutStep Merge(LayoutStep older, LayoutStep newer)
    {
        var before = older.Before.ToList();
        var known = before.Select(b => b.Id).ToHashSet();
        foreach (var item in newer.Before ?? [])
        {
            if (item is not null && known.Add(item.Id)) before.Add(item);
        }

        var after = (newer.After ?? []).Where(n => n is not null).ToList();
        var moved = after.Select(a => a.Id).ToHashSet();
        after.AddRange(older.After.Where(o => !moved.Contains(o.Id)));
        return new LayoutStep(older.SceneName, newer.Description, before, after)
        {
            OrderBefore = older.OrderBefore ?? newer.OrderBefore,
            OrderAfter = newer.OrderAfter ?? older.OrderAfter,
            Picture = older.Picture,
        };
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A layout history listener failed.");
        }
    }

    private void Forget(LayoutEntry entry)
    {
        lock (_gate) _live.Remove(entry);
    }

    private sealed record StepPlan(IReadOnlyList<ObsItemTransform> Transforms, IReadOnlyList<int>? Order, IReadOnlyList<TikTokItemChange> TikTok, bool NothingApplies, bool AlreadyThere)
    {
        public static StepPlan Nothing { get; } = new([], null, [], true, false);
    }

    /// <summary>One layout step as an entry in the global history. The history decides its place, merging and limit.</summary>
    private sealed class LayoutEntry : HistoryEntry
    {
        private readonly LayoutHistory _owner;

        public LayoutEntry(LayoutHistory owner, LayoutStep step)
            : base(step.Description, HistoryAreas.Layout)
        {
            _owner = owner;
            Step = step;
        }

        public LayoutHistory Owner => _owner;

        public LayoutStep Step { get; set; }

        public SceneRef? Scene { get; set; }

        public Dictionary<int, ItemRef> Items { get; set; } = [];

        public override bool UsesEngine => true;

        public override Task<HistoryStep> UndoAsync(CancellationToken cancellationToken) => _owner.ReplayAsync(this, undo: true, cancellationToken);

        public override Task<HistoryStep> RedoAsync(CancellationToken cancellationToken) => _owner.ReplayAsync(this, undo: false, cancellationToken);

        public override EntryMerge TryMerge(HistoryEntry newer)
        {
            if (newer is not LayoutEntry other || !ReferenceEquals(other._owner, _owner) || other.Step.Target != Step.Target) return EntryMerge.No;
            var merged = Clean(Merge(Step, other.Step));
            if (merged is null) return EntryMerge.Cancelled;
            Step = merged;
            foreach (var (id, item) in other.Items) Items.TryAdd(id, item);
            Rename(merged.Description);
            return EntryMerge.Merged;
        }

        public override void Left(bool undone) => _owner.Forget(this);
    }
}
