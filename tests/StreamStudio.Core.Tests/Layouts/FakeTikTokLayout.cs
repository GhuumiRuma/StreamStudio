using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Layouts;

/// <summary>
/// TikTok's picture kept in memory over the normal picture of an <see cref="IObsStudio"/>, the way the built-in engine
/// keeps it: an item with no place of its own follows the normal picture, and hidden items are hidden on TikTok only.
/// </summary>
internal sealed class FakeTikTokLayout(IObsStudio studio) : ITikTokLayout
{
    private readonly object _sync = new();
    private readonly Dictionary<(string Scene, int Id), (ObsTransform? Place, bool Shown)> _items = [];
    private readonly List<(string Scene, TikTokItemChange[] Changes)> _applied = [];
    private Exception? _failNextApply;

    public string? Editing { get; private set; }

    public TikTokLayoutView? View => Editing is null ? null : Read(Editing);

    public string? Problem => null;

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public event EventHandler? Changed;

    public (string Scene, TikTokItemChange[] Changes)[] Applied
    {
        get { lock (_sync) return [.. _applied]; }
    }

    /// <summary>The next <see cref="ApplyAsync"/> fails with this, and changes nothing.</summary>
    public void FailNextApply(Exception failure) => Volatile.Write(ref _failNextApply, failure);

    public Task EditAsync(string? sceneName, CancellationToken cancellationToken = default)
    {
        Editing = sceneName;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task<TikTokLayoutView?> GetAsync(string sceneName, CancellationToken cancellationToken = default) => Task.FromResult(Read(sceneName));

    public Task ApplyAsync(string sceneName, IReadOnlyList<TikTokItemChange> changes, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _failNextApply, null) is { } failure)
        {
            return Task.FromException(failure);
        }

        var main = studio.State.FindScene(sceneName);
        if (main is null)
        {
            return Task.FromException(new InvalidOperationException("That scene isn't there any more."));
        }

        if (changes.Any(c => main.Items.All(i => i.Id != c.Id)))
        {
            return Task.FromException(new InvalidOperationException("That isn't in the scene any more. It may have just been removed."));
        }

        lock (_sync)
        {
            _applied.Add((sceneName, [.. changes]));
            foreach (var change in changes)
            {
                var (place, shown) = Get(sceneName, change.Id);
                if (change.Reset) place = null;
                if (change.Shown is bool show) shown = show;
                if (change.Transform is { } transform) place = transform;
                _items[(sceneName, change.Id)] = (place, shown);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    /// <summary>The item's own place in TikTok's picture, or null when it follows the normal picture.</summary>
    public ObsTransform? PlaceOf(string sceneName, int id)
    {
        lock (_sync) return Get(sceneName, id).Place;
    }

    /// <summary>Changes TikTok's picture the way something else would (another window, or the engine itself).</summary>
    public void SetQuietly(string sceneName, int id, ObsTransform? place, bool shown = true)
    {
        lock (_sync) _items[(sceneName, id)] = (place, shown);
    }

    public TikTokLayoutView? Read(string sceneName)
    {
        var main = studio.State.FindScene(sceneName);
        if (main is null)
        {
            return null;
        }

        lock (_sync)
        {
            var hidden = new HashSet<int>();
            var following = new HashSet<int>();
            var items = new List<ObsSceneItem>();
            foreach (var item in main.Items)
            {
                var (place, shown) = Get(sceneName, item.Id);
                if (place is null) following.Add(item.Id);
                if (!shown) hidden.Add(item.Id);
                items.Add(item with { Transform = place ?? item.Transform, Enabled = item.Enabled && shown });
            }

            return new TikTokLayoutView(sceneName, ObsVerticalLayout.CanvasWidth, ObsVerticalLayout.CanvasHeight, false, main with { Items = items }, hidden, following);
        }
    }

    private (ObsTransform? Place, bool Shown) Get(string sceneName, int id) =>
        _items.TryGetValue((sceneName, id), out var arrangement) ? arrangement : (null, true);
}
