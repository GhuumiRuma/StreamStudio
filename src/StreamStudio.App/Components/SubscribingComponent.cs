using Microsoft.AspNetCore.Components;
using StreamStudio.Core.Common;

namespace StreamStudio.App.Components;

/// <summary>
/// The base of a component that draws what services tell it. It listens with <c>Watch</c> (or <c>Listen</c>) and stops
/// listening by itself when it goes. A change can arrive on any thread: the component then draws again on the UI thread
/// (<see cref="Redraw()"/>), and changes that come together are drawn in one render.
/// </summary>
public abstract class SubscribingComponent : ComponentBase, IDisposable, IAsyncDisposable
{
    private readonly List<Subscription> _subscriptions = [];

    /// <summary>True once the component has gone: what it started must not draw any more.</summary>
    protected bool IsDisposed { get; private set; }

    /// <summary>
    /// Draws again whenever <paramref name="source"/> changes, until this component goes. With <paramref name="redrawWhen"/>,
    /// only when it says so: it runs on the UI thread first, so it can read what changed and compare it with what's shown.
    /// </summary>
    protected IDisposable Watch(INotifyChanged source, Func<bool>? redrawWhen = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Watch(handler => source.Changed += handler, handler => source.Changed -= handler, redrawWhen);
    }

    /// <summary>Like <see cref="Watch(INotifyChanged, Func{bool}?)"/>, for an event with another name: <c>Watch(h => Relay.StatusChanged += h, h => Relay.StatusChanged -= h)</c>.</summary>
    protected IDisposable Watch(Action<EventHandler> subscribe, Action<EventHandler> unsubscribe, Func<bool>? redrawWhen = null) =>
        Track(subscribe, unsubscribe, (_, _) => Redraw(redrawWhen));

    /// <summary>For an event with its own arguments, which <paramref name="redrawWhen"/> gets (on the UI thread).</summary>
    protected IDisposable Watch<TArgs>(Action<EventHandler<TArgs>> subscribe, Action<EventHandler<TArgs>> unsubscribe, Func<TArgs, bool>? redrawWhen = null) =>
        Track<EventHandler<TArgs>>(subscribe, unsubscribe, (_, args) => Redraw(redrawWhen is null ? null : () => redrawWhen(args)));

    /// <summary>Calls <paramref name="handler"/> where the event is raised, until this component goes: for work other than drawing.</summary>
    protected IDisposable Listen(INotifyChanged source, EventHandler handler)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Listen(h => source.Changed += h, h => source.Changed -= h, handler);
    }

    /// <inheritdoc cref="Listen(INotifyChanged, EventHandler)"/>
    protected IDisposable Listen(Action<EventHandler> subscribe, Action<EventHandler> unsubscribe, EventHandler handler) =>
        Track(subscribe, unsubscribe, handler);

    /// <inheritdoc cref="Listen(INotifyChanged, EventHandler)"/>
    protected IDisposable Listen<TArgs>(Action<EventHandler<TArgs>> subscribe, Action<EventHandler<TArgs>> unsubscribe, EventHandler<TArgs> handler) =>
        Track(subscribe, unsubscribe, handler);

    /// <summary>Asks the component to draw again, from any thread. Nothing happens once it has gone.</summary>
    protected void Redraw() => Redraw(null);

    /// <summary>Like <see cref="Redraw()"/>, when <paramref name="when"/> (run first, on the UI thread) says so.</summary>
    protected void Redraw(Func<bool>? when) => _ = InvokeAsync(() =>
    {
        if (!IsDisposed && (when is null || when())) StateHasChanged();
    });

    void IDisposable.Dispose()
    {
        if (StopWatching()) Dispose(disposing: true);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        if (!StopWatching()) return;
        await DisposeAsyncCore();
        Dispose(disposing: true);
    }

    /// <summary>Lets go of what else the component holds. It has stopped watching by then.</summary>
    protected virtual void Dispose(bool disposing)
    {
    }

    /// <summary>Lets go of what needs waiting for (the page's scripts), before <see cref="Dispose(bool)"/>.</summary>
    protected virtual ValueTask DisposeAsyncCore() => ValueTask.CompletedTask;

    private Subscription Track<THandler>(Action<THandler> subscribe, Action<THandler> unsubscribe, THandler handler)
    {
        ArgumentNullException.ThrowIfNull(subscribe);
        ArgumentNullException.ThrowIfNull(unsubscribe);
        subscribe(handler);
        var subscription = new Subscription(() => unsubscribe(handler));
        _subscriptions.Add(subscription);
        return subscription;
    }

    /// <summary>False when the component had already gone.</summary>
    private bool StopWatching()
    {
        if (IsDisposed) return false;
        IsDisposed = true;
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
        return true;
    }

    private sealed class Subscription(Action stop) : IDisposable
    {
        private Action? _stop = stop;

        public void Dispose() => Interlocked.Exchange(ref _stop, null)?.Invoke();
    }
}
