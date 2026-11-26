using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Storage;

/// <summary>
/// A saved state kept in memory and changed the way the real stores change theirs: each update works on a copy, publishes
/// it and then raises Changed. It counts the updates, remembers the words each came with, and can fail like a full disk.
/// The overlay and integration tests share this file, so it only uses Core's public types.
/// </summary>
internal class InMemoryStateStore<TState> : IStateStore<TState>
    where TState : class
{
    private readonly object _gate = new();
    private readonly List<string?> _descriptions = [];
    private readonly Func<TState, TState> _normalize;
    private TState _current;
    private int _updates;

    /// <param name="normalize">Run on each changed copy, as the real store makes a state safe. The first state is kept as it is.</param>
    public InMemoryStateStore(TState initial, Func<TState, TState>? normalize = null)
    {
        ArgumentNullException.ThrowIfNull(initial);
        _current = initial;
        _normalize = normalize ?? (static state => state);
    }

    public TState Current => Volatile.Read(ref _current);

    public string? LoadWarning { get; init; }

    /// <summary>How many updates were kept.</summary>
    public int Updates => Volatile.Read(ref _updates);

    /// <summary>The words each kept update came with, oldest first (null for none).</summary>
    public IReadOnlyList<string?> Descriptions
    {
        get
        {
            lock (_gate) return [.. _descriptions];
        }
    }

    /// <summary>While true, every update throws as a full disk would, and nothing changes.</summary>
    public bool Fail { get; set; }

    public virtual bool HasListeners => Changed is not null;

    public event EventHandler? Changed;

    public virtual TState Update(Action<TState> mutate) => Commit(mutate, EventArgs.Empty, null);

    /// <summary>Raises Changed without a new state, as when a test changed the current one in place.</summary>
    public void RaiseChanged() => OnChanged(Current, EventArgs.Empty);

    protected TState Commit(Action<TState> mutate, EventArgs args, string? description)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        if (Fail) throw new IOException("The disk is full.");
        TState next;
        lock (_gate)
        {
            next = StudioJson.DeepClone(_current);
            mutate(next);
            next = _normalize(next);
            Volatile.Write(ref _current, next);
            _descriptions.Add(description);
        }

        Interlocked.Increment(ref _updates);
        OnChanged(next, args);
        return next;
    }

    /// <summary>Runs on the changing thread once a change is kept: raises Changed.</summary>
    protected virtual void OnChanged(TState next, EventArgs args) => Changed?.Invoke(this, args);
}

/// <summary>Settings kept in memory (see <see cref="InMemoryStateStore{TState}"/>).</summary>
internal class InMemorySettings(AppSettings? initial = null) : InMemoryStateStore<AppSettings>(initial ?? new AppSettings()), ISettingsService
{
    public override AppSettings Update(Action<AppSettings> mutate) => Update(mutate, null);

    public AppSettings Update(Action<AppSettings> mutate, string? description, string? mergeKey = null) => Commit(mutate, EventArgs.Empty, description);
}

/// <summary>The studio kept in memory (see <see cref="InMemoryStateStore{TState}"/>): Changed says which area changed.</summary>
internal class InMemoryStudio(StudioState? initial = null, Func<StudioState, StudioState>? normalize = null)
    : InMemoryStateStore<StudioState>(initial ?? StudioState.CreateDefault(), normalize), IStudioService
{
    public new event EventHandler<StudioChangedEventArgs>? Changed;

    /// <summary>What <see cref="FlushAndConfirmAsync"/> answers.</summary>
    public bool SaveSucceeds { get; set; }

    public override bool HasListeners => Changed is not null || base.HasListeners;

    public override StudioState Update(Action<StudioState> mutate) => Update(StudioAreas.All, mutate);

    public StudioState Update(string area, Action<StudioState> mutate) => Update(area, mutate, null);

    public StudioState Update(string area, Action<StudioState> mutate, string? description, string? mergeKey = null) =>
        Commit(mutate, new StudioChangedEventArgs(area), description);

    /// <summary>Raises Changed for <paramref name="area"/> without a new state, as when a test changed the current one in place.</summary>
    public void RaiseChanged(string area) => OnChanged(Current, new StudioChangedEventArgs(area));

    public virtual Task<bool> FlushAndConfirmAsync() => Task.FromResult(SaveSucceeds);

    protected override void OnChanged(StudioState next, EventArgs args)
    {
        if (args is StudioChangedEventArgs studio) Changed?.Invoke(this, studio);
        base.OnChanged(next, args);
    }
}
