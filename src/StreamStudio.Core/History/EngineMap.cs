namespace StreamStudio.Core.History;

/// <summary>
/// Where things went since the video engine session began, so older changes still find them: scenes are referred to by
/// name (a rename leaves a forwarding note), items by scene and item id (an entry that recreates an item notes its new id).
/// Everything is forgotten when the engine session changes: the entries made before it are greyed out anyway, and the
/// engine numbers items afresh.
/// </summary>
public sealed class EngineMap
{
    private const int MaxHops = 64;

    private readonly object _gate = new();
    private readonly Func<long> _session;
    private readonly Dictionary<string, string> _scenes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Scene, int Id), int> _items = [];
    private long _seen;

    public EngineMap(Func<long>? session = null)
    {
        _session = session ?? (() => 0);
        _seen = _session();
    }

    /// <summary>The name a scene (or source) known by <paramref name="name"/> has now.</summary>
    public string Name(string name)
    {
        lock (_gate)
        {
            Sync();
            for (var i = 0; i < MaxHops && _scenes.TryGetValue(name, out var next); i++) name = next;
            return name;
        }
    }

    /// <summary>Notes that <paramref name="from"/> is now called <paramref name="to"/>.</summary>
    public void Renamed(string from, string to)
    {
        lock (_gate)
        {
            Sync();
            if (string.Equals(from, to, StringComparison.Ordinal)) return;
            _scenes.Remove(to);
            _scenes[from] = to;
            foreach (var key in _items.Keys.Where(k => string.Equals(k.Scene, from, StringComparison.Ordinal)).ToArray())
            {
                var id = _items[key];
                _items.Remove(key);
                _items[(to, key.Id)] = id;
            }
        }
    }

    /// <summary>Notes that something new now has this name, so an older forwarding note for it no longer applies.</summary>
    public void Appeared(string name)
    {
        lock (_gate)
        {
            Sync();
            _scenes.Remove(name);
        }
    }

    /// <summary>The id an item first known by <paramref name="id"/> has now in the scene.</summary>
    public int ItemId(string scene, int id)
    {
        lock (_gate)
        {
            Sync();
            return _items.TryGetValue((Resolve(scene), id), out var now) ? now : id;
        }
    }

    /// <summary>Notes that an entry put an item back (or made it again) under a new id.</summary>
    public void ItemRecreated(string scene, int oldId, int newId)
    {
        lock (_gate)
        {
            Sync();
            scene = Resolve(scene);
            if (oldId == newId) return;
            foreach (var key in _items.Where(p => p.Key.Scene == scene && p.Value == oldId).Select(p => p.Key).ToArray())
            {
                _items[key] = newId;
            }

            _items[(scene, oldId)] = newId;
            _items.Remove((scene, newId));
        }
    }

    private string Resolve(string name)
    {
        for (var i = 0; i < MaxHops && _scenes.TryGetValue(name, out var next); i++) name = next;
        return name;
    }

    private void Sync()
    {
        var now = _session();
        if (now == _seen) return;
        _seen = now;
        _scenes.Clear();
        _items.Clear();
    }
}
