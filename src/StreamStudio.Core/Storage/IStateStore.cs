namespace StreamStudio.Core.Storage;

/// <summary>
/// The read side of one saved state. <see cref="Current"/> is an immutable snapshot: every change publishes a new
/// instance, so readers on any thread may serialize it safely but must never modify it.
/// </summary>
public interface IStateSource<out TState>
    where TState : class
{
    TState Current { get; }
}

/// <summary>
/// One saved state, kept whole (settings, the studio, ShallotStudio). <see cref="Update"/> applies a change to a copy of
/// <see cref="IStateSource{TState}.Current"/>, saves it, publishes the copy as the new snapshot and then raises
/// <see cref="Changed"/>. Thread-safe.
/// </summary>
public interface IStateStore<TState> : IStateSource<TState>
    where TState : class
{
    /// <summary>Plain-language problem found while loading (e.g. the file was corrupt and defaults were used), or null.</summary>
    string? LoadWarning { get; }

    /// <summary>Raised after <see cref="IStateSource{TState}.Current"/> has been replaced.</summary>
    event EventHandler? Changed;

    /// <summary>Applies <paramref name="mutate"/> to a copy, saves it and publishes it. Returns the new snapshot.</summary>
    TState Update(Action<TState> mutate);
}
