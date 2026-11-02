using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Events;

/// <summary>
/// Turns libobs signals into obs-websocket 5 events (obs-websocket's EventHandler), so the app sees the same events
/// whichever engine it drives. Signals arrive on libobs threads; events are sent from the dispatcher thread.
/// </summary>
/// <remarks>
/// libobs holds a signal's mutex while it calls back, and disconnecting waits for callbacks in flight, so this class
/// never connects or disconnects a signal while it holds its own lock. Every callback goes through <see cref="Active"/>,
/// so a connection left behind by a stopped bridge does nothing.
/// </remarks>
internal sealed unsafe partial class EventBridge : IDisposable
{
    private const string Category = "events";
    private const string TransformChanged = "SceneItemTransformChanged";

    private static EventBridge? s_current;

    private readonly IEngineEvents _events;
    private readonly EngineDispatcher _dispatcher;
    private readonly Lock _gate = new();

    // Sources and filters whose own signals are connected: pointer -> weak reference (to spot a reused address).
    private Dictionary<nint, nint> _connected = [];

    // Scenes (obs_scene_t*, each holding a reference) -> ids of items whose transform changed since the last flush.
    private Dictionary<nint, HashSet<long>> _transforms = [];
    private bool _transformFlushQueued;
    private volatile bool _running;
    private int _generation;

    public EventBridge(IEngineEvents events, EngineDispatcher dispatcher)
    {
        _events = events;
        _dispatcher = dispatcher;
    }

    public bool IsRunning => _running;

    private static EventBridge? Active => Volatile.Read(ref s_current) is { _running: true } bridge ? bridge : null;

    /// <summary>Connects to libobs' signals and to every source that exists now. Call on the dispatcher thread.</summary>
    public void Start()
    {
        if (_running)
        {
            return;
        }

        var other = Interlocked.CompareExchange(ref s_current, this, null);
        if (other is not null && other != this)
        {
            throw new InvalidOperationException("Another event bridge is already running.");
        }

        Interlocked.Increment(ref _generation);
        _running = true;
        WireGlobal(true);

        var sources = ObsEnum.Sources();
        var scenes = ObsEnum.Scenes();
        try
        {
            foreach (var source in sources)
            {
                Connect(source.Handle, Obs.obs_source_get_type(source.Handle));
            }

            foreach (var scene in scenes)
            {
                Connect(scene.Handle, ObsSourceType.Scene);
            }
        }
        finally
        {
            ObsEnum.DisposeAll(sources);
            ObsEnum.DisposeAll(scenes);
        }
    }

    /// <summary>
    /// Disconnects everything. Call on the dispatcher thread, then let queued work run (<c>await Task.Yield()</c>)
    /// before freeing sources or shutting libobs down, so queued work can drop the references it holds.
    /// </summary>
    public void Stop()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        Interlocked.Increment(ref _generation);
        WireGlobal(false);

        Dictionary<nint, nint> connected;
        Dictionary<nint, HashSet<long>> transforms;
        lock (_gate)
        {
            connected = _connected;
            transforms = _transforms;
            _connected = [];
            _transforms = [];
            _transformFlushQueued = false;
        }

        foreach (var weak in connected.Values)
        {
            var source = Obs.obs_weak_source_get_source(weak);
            if (source != 0)
            {
                WireSource(source, Obs.obs_source_get_type(source), connect: false);
                Obs.obs_source_release(source);
            }

            Obs.obs_weak_source_release(weak);
        }

        foreach (var scene in transforms.Keys)
        {
            Obs.obs_scene_release(scene);
        }

        Interlocked.CompareExchange(ref s_current, null, this);
    }

    public void Dispose() => Stop();

    // --- Wiring ---------------------------------------------------------------------------------------------

    private static void Wire(nint handler, string signal, delegate* unmanaged<nint, nint, void> callback, bool connect)
    {
        if (connect)
        {
            Obs.signal_handler_connect(handler, signal, callback, 0);
        }
        else
        {
            Obs.signal_handler_disconnect(handler, signal, callback, 0);
        }
    }

    private static void WireGlobal(bool connect)
    {
        var handler = Obs.obs_get_signal_handler();
        if (handler == 0)
        {
            return;
        }

        Wire(handler, "source_create", &OnSourceCreate, connect);
        Wire(handler, "source_remove", &OnSourceRemove, connect);
        Wire(handler, "source_destroy", &OnSourceDestroy, connect);
        Wire(handler, "source_rename", &OnSourceRename, connect);
        Wire(handler, "source_update", &OnSourceUpdate, connect);
    }

    private static void WireSource(nint source, ObsSourceType type, bool connect)
    {
        var handler = Obs.obs_source_get_signal_handler(source);
        if (handler == 0)
        {
            return;
        }

        switch (type)
        {
            case ObsSourceType.Input:
                Wire(handler, "mute", &OnMute, connect);
                Wire(handler, "volume", &OnVolume, connect);
                Wire(handler, "audio_monitoring", &OnAudioMonitoring, connect);
                break;
            case ObsSourceType.Scene:
                Wire(handler, "item_add", &OnItemAdd, connect);
                Wire(handler, "item_remove", &OnItemRemove, connect);
                Wire(handler, "reorder", &OnReorder, connect);
                Wire(handler, "item_visible", &OnItemVisible, connect);
                Wire(handler, "item_locked", &OnItemLocked, connect);
                Wire(handler, "item_transform", &OnItemTransform, connect);
                break;
            case ObsSourceType.Filter:
                Wire(handler, "enable", &OnFilterEnable, connect);
                Wire(handler, "rename", &OnFilterRename, connect);
                Wire(handler, "update", &OnFilterUpdate, connect);
                return;
            default:
                return;
        }

        Wire(handler, "filter_add", &OnFilterAdd, connect);
        Wire(handler, "filter_remove", &OnFilterRemove, connect);
        Wire(handler, "reorder_filters", &OnReorderFilters, connect);
    }

    /// <summary>Connects a source's own signals (and, for inputs and scenes, its filters') once.</summary>
    private void Connect(nint source, ObsSourceType type)
    {
        if (source == 0 || type is not (ObsSourceType.Input or ObsSourceType.Scene or ObsSourceType.Filter))
        {
            return;
        }

        if (type != ObsSourceType.Filter && Obs.obs_source_removed(source))
        {
            return;
        }

        var weak = Obs.obs_source_get_weak_source(source);
        if (weak == 0)
        {
            return;
        }

        nint replaced = 0;
        var connect = false;
        lock (_gate)
        {
            if (_running)
            {
                if (!_connected.TryGetValue(source, out var existing))
                {
                    connect = true;
                }
                else if (Obs.obs_weak_source_expired(existing))
                {
                    // A source that died without us hearing about it, and a new one at the same address.
                    replaced = existing;
                    connect = true;
                }

                if (connect)
                {
                    _connected[source] = weak;
                }
            }
        }

        if (replaced != 0)
        {
            Obs.obs_weak_source_release(replaced);
        }

        if (!connect)
        {
            Obs.obs_weak_source_release(weak);
            return;
        }

        WireSource(source, type, connect: true);
        if (type == ObsSourceType.Filter)
        {
            return;
        }

        var filters = ObsEnum.Filters(source);
        try
        {
            foreach (var filter in filters)
            {
                Connect(filter.Handle, ObsSourceType.Filter);
            }
        }
        finally
        {
            ObsEnum.DisposeAll(filters);
        }
    }

    private void Disconnect(nint source, ObsSourceType type)
    {
        nint weak;
        lock (_gate)
        {
            if (!_connected.Remove(source, out weak))
            {
                return;
            }
        }

        WireSource(source, type, connect: false);
        Obs.obs_weak_source_release(weak);
    }

    // --- Delivery -------------------------------------------------------------------------------------------

    /// <summary>Queues work for the dispatcher thread; it's skipped if the bridge stops (or restarts) first.</summary>
    private void Queue(Action work)
    {
        var generation = Volatile.Read(ref _generation);
        _dispatcher.Post(_ =>
        {
            if (_running && generation == Volatile.Read(ref _generation))
            {
                work();
            }
        }, null);
    }

    /// <summary>Runs work on the dispatcher thread: now when already there, otherwise queued.</summary>
    private void Dispatch(Action work)
    {
        if (_dispatcher.IsDispatcherThread)
        {
            work();
        }
        else
        {
            Queue(work);
        }
    }

    /// <summary>Like <see cref="Dispatch(Action)"/>, keeping <paramref name="source"/> alive until the work has run.</summary>
    private void Dispatch(nint source, Action<nint> work)
    {
        if (_dispatcher.IsDispatcherThread)
        {
            work(source);
            return;
        }

        var reference = Obs.obs_source_get_ref(source);
        if (reference == 0)
        {
            return;
        }

        var generation = Volatile.Read(ref _generation);
        _dispatcher.Post(_ =>
        {
            try
            {
                if (_running && generation == Volatile.Read(ref _generation))
                {
                    work(reference);
                }
            }
            finally
            {
                Obs.obs_source_release(reference);
            }
        }, null);
    }

    /// <summary>On the dispatcher thread: marks the collection changed (when <paramref name="dirty"/>) and sends the event.</summary>
    /// <param name="data">The event's data, or null when the app didn't want it at the time of the signal.</param>
    private void Send(string type, JsonNode? data, bool dirty)
    {
        Dispatch(() =>
        {
            if (dirty)
            {
                _events.MarkDirty();
            }

            if (data is not null && _events.Wants(type))
            {
                _events.Emit(type, data);
            }
        });
    }

    /// <summary>Builds an event's data only when the app wants the event.</summary>
    private JsonNode? Data(string type, Func<JsonNode> build) => _events.Wants(type) ? build() : null;

    private static void Run(string signal, nint calldata, Action<EventBridge, nint> handler)
    {
        try
        {
            if (Active is { } bridge)
            {
                handler(bridge, calldata);
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, $"Handling the {signal} signal failed.", ex);
        }
    }
}
