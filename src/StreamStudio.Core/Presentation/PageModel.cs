using StreamStudio.Core.Common;

namespace StreamStudio.Core.Presentation;

/// <summary>
/// The base of a page model: the state a page draws (<see cref="State"/>), changed whole under the model's one lock
/// (<see cref="Gate"/>), and <see cref="Changed"/>, raised when the page should draw again. A page copies
/// <see cref="State"/> once at the start of each render and draws that copy. Changes can come from any thread; once the
/// model is closed, nothing is raised any more.
/// </summary>
public abstract class PageModel<TState> : INotifyChanged
    where TState : class
{
    private readonly ObservableState<TState> _state;
    private bool _closed;

    /// <param name="initial">What the page draws first.</param>
    /// <param name="comparer">
    /// When a new state counts as the same as the current one, so the page isn't asked to draw again. By default records
    /// compare their values; <see cref="ReferenceEqualityComparer"/> asks again after every change that makes a new state.
    /// </param>
    protected PageModel(TState initial, IEqualityComparer<TState>? comparer = null)
    {
        _state = new ObservableState<TState>(initial, this, comparer, gate: Gate);
    }

    /// <summary>What the page draws now. A snapshot: it never changes after it's read.</summary>
    public TState State => _state.Current;

    /// <summary>Raised when the page should draw again. Can arrive on any thread.</summary>
    public event EventHandler? Changed
    {
        add => _state.Changed += value;
        remove => _state.Changed -= value;
    }

    /// <summary>The model's one lock: <see cref="State"/> changes under it, and the model guards its own fields with it too.</summary>
    protected object Gate { get; } = new();

    /// <summary>True once <see cref="Close"/> has run: the page has gone, and nothing is raised any more.</summary>
    protected bool IsClosed
    {
        get
        {
            lock (Gate) return _closed;
        }
    }

    /// <summary>
    /// Replaces the state with what <paramref name="change"/> makes of it, under <see cref="Gate"/>, and asks the page to
    /// draw again when that changed it. <paramref name="change"/> runs exactly once (even after the model is closed) and
    /// may read and set the model's fields, but must not call out. Returns whether the state changed.
    /// </summary>
    protected bool Update(Func<TState, TState> change) => Update(change, out _);

    /// <inheritdoc cref="Update(Func{TState, TState})"/>
    /// <param name="change">Makes the next state from the current one.</param>
    /// <param name="state">The state as this change left it.</param>
    protected bool Update(Func<TState, TState> change, out TState state)
    {
        var changed = _state.UpdateQuietly(change, out state);
        if (changed) RaiseChanged();
        return changed;
    }

    /// <summary>Like <see cref="Update(Func{TState, TState})"/>, but once the model is closed the change is dropped.</summary>
    protected bool UpdateWhileOpen(Func<TState, TState> change) => Update(state => _closed ? state : change(state));

    /// <summary>Replaces the state without asking the page to draw again. It can be called while holding <see cref="Gate"/>.</summary>
    protected bool UpdateQuietly(Func<TState, TState> change) => _state.UpdateQuietly(change);

    /// <summary>Asks the page to draw again (something it reads live changed), unless the model is closed. Never while holding <see cref="Gate"/>.</summary>
    protected void RaiseChanged()
    {
        if (!IsClosed) _state.RaiseChanged();
    }

    /// <summary>Closes the model when its page goes: nothing is raised after this. False when it was closed already.</summary>
    protected bool Close()
    {
        lock (Gate)
        {
            if (_closed) return false;
            _closed = true;
            return true;
        }
    }
}
