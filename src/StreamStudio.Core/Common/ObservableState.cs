namespace StreamStudio.Core.Common;

/// <summary>
/// A value that is replaced whole and says when it was. <see cref="Update(Func{T, T})"/> works out the next value from
/// the current one under one lock, so changes arriving on different threads can't undo each other: the read, the change
/// and the write are one step, never a read of <see cref="Current"/> followed by a separate write. A value the comparer
/// calls equal to the current one changes nothing. <see cref="Changed"/> is raised after the lock is let go, on the
/// thread that made the change.
/// </summary>
public sealed class ObservableState<T> : INotifyChanged
{
    private readonly object _gate;
    private readonly object _sender;
    private readonly IEqualityComparer<T> _comparer;
    private readonly Action<Exception>? _listenerFailed;
    private T _current;

    /// <param name="initial">The first value.</param>
    /// <param name="sender">Who listeners see raising <see cref="Changed"/>: the service or page model that owns the value.</param>
    /// <param name="comparer">When a new value counts as the same as the current one; the type's own equality by default.</param>
    /// <param name="listenerFailed">Gets a listener's exception instead of the code that made the change; null lets it through.</param>
    /// <param name="gate">The lock the value changes under, when its owner guards other fields with the same lock; its own by default.</param>
    public ObservableState(T initial, object sender, IEqualityComparer<T>? comparer = null, Action<Exception>? listenerFailed = null, object? gate = null)
    {
        ArgumentNullException.ThrowIfNull(sender);
        _current = initial;
        _sender = sender;
        _comparer = comparer ?? EqualityComparer<T>.Default;
        _listenerFailed = listenerFailed;
        _gate = gate ?? new object();
    }

    /// <summary>The value now.</summary>
    public T Current
    {
        get
        {
            lock (_gate) return _current;
        }
    }

    public event EventHandler? Changed;

    /// <summary>
    /// Replaces the value with what <paramref name="change"/> makes of it and, when that really changed it, raises
    /// <see cref="Changed"/> once the lock is let go. <paramref name="change"/> runs exactly once, under the lock, so it
    /// must not call out. Returns whether the value changed.
    /// </summary>
    public bool Update(Func<T, T> change) => Update(change, out _);

    /// <inheritdoc cref="Update(Func{T, T})"/>
    /// <param name="change">Makes the next value from the current one.</param>
    /// <param name="current">The value as this change left it.</param>
    public bool Update(Func<T, T> change, out T current)
    {
        ThrowIfLockHeld();
        var changed = UpdateQuietly(change, out current);
        if (changed) RaiseChanged();
        return changed;
    }

    /// <summary>
    /// Replaces the value like <see cref="Update(Func{T, T})"/> but doesn't raise <see cref="Changed"/>: the owner raises
    /// it later with <see cref="RaiseChanged"/>, after letting go of the lock, or not at all. Returns whether it changed.
    /// </summary>
    public bool UpdateQuietly(Func<T, T> change) => UpdateQuietly(change, out _);

    /// <inheritdoc cref="UpdateQuietly(Func{T, T})"/>
    /// <param name="change">Makes the next value from the current one.</param>
    /// <param name="current">The value as this change left it.</param>
    public bool UpdateQuietly(Func<T, T> change, out T current)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            var next = change(_current);
            var changed = !_comparer.Equals(_current, next);
            if (changed) _current = next;
            current = _current;
            return changed;
        }
    }

    /// <summary>Raises <see cref="Changed"/> for a change made another way. Never call it while holding the lock.</summary>
    public void RaiseChanged()
    {
        ThrowIfLockHeld();
        if (_listenerFailed is { } failed)
        {
            SafeEvents.Raise(Changed, _sender, failed);
        }
        else
        {
            Changed?.Invoke(_sender, EventArgs.Empty);
        }
    }

    // Listeners may take their own locks or call back in, so raising inside the lock could deadlock.
    private void ThrowIfLockHeld()
    {
        if (Monitor.IsEntered(_gate)) throw new InvalidOperationException("Changed is raised after the lock is let go, so a change that raises it can't be made while holding the lock.");
    }
}
