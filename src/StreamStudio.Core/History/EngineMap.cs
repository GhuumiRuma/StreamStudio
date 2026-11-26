using StreamStudio.Core.Obs;

namespace StreamStudio.Core.History;

/// <summary>One scene, as one logical thing. Every change that touches it shares this object; a rename only changes <see cref="Name"/>.</summary>
public sealed class SceneRef
{
    internal SceneRef(string name) => Name = name;

    public string Name { get; internal set; }

    /// <summary>True while the scene is deleted (a later undo may bring it back).</summary>
    public bool Removed { get; internal set; }
}

/// <summary>One source (an input), as one logical thing. A new source that reuses an old name is a different reference.</summary>
public sealed class SourceRef
{
    internal SourceRef(string name) => Name = name;

    public string Name { get; internal set; }

    public bool Removed { get; internal set; }
}

/// <summary>One item in one scene. <see cref="Id"/> follows the item when a change puts it back under a new number; 0 while it's out of the scene.</summary>
public sealed class ItemRef
{
    internal ItemRef(SceneRef scene, SourceRef source, int id)
    {
        Scene = scene;
        Source = source;
        Id = id;
    }

    public SceneRef Scene { get; }

    public SourceRef Source { get; }

    public int Id { get; internal set; }

    /// <summary>True when the item can never be found again (for example, a restored scene didn't get it back).</summary>
    public bool Gone { get; internal set; }
}

/// <summary>
/// Who is who in the video engine since this session began. Changes hold on to <see cref="SceneRef"/>, <see cref="SourceRef"/> and
/// <see cref="ItemRef"/> objects (made when the thing is made, or first seen), so a rename follows through, and a new thing that
/// happens to reuse an old name is never mistaken for the old one. Everything is forgotten when the engine session changes:
/// the changes made before it are greyed out anyway, and the engine numbers items afresh.
/// </summary>
public sealed class EngineMap
{
    private readonly object _gate = new();
    private readonly Func<long> _session;
    private readonly Dictionary<string, SceneRef> _scenes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SourceRef> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<(SceneRef Scene, int Id), ItemRef> _items = [];
    private long _seen;

    public EngineMap(Func<long>? session = null)
    {
        _session = session ?? (() => 0);
        _seen = _session();
    }

    /// <summary>The scene known by this name now (made the first time it's seen).</summary>
    public SceneRef Scene(string name)
    {
        lock (_gate)
        {
            Sync();
            if (!_scenes.TryGetValue(name, out var scene)) _scenes[name] = scene = new SceneRef(name);
            return scene;
        }
    }

    /// <summary>A scene that has just been made. It is always a new thing, whatever was called that before.</summary>
    public SceneRef NewScene(string name)
    {
        lock (_gate)
        {
            Sync();
            if (_scenes.TryGetValue(name, out var old)) old.Removed = true;
            return _scenes[name] = new SceneRef(name);
        }
    }

    public void RenameScene(SceneRef scene, string to)
    {
        lock (_gate)
        {
            Sync();
            if (string.Equals(scene.Name, to, StringComparison.Ordinal)) return;
            if (_scenes.TryGetValue(scene.Name, out var at) && ReferenceEquals(at, scene)) _scenes.Remove(scene.Name);
            if (_scenes.TryGetValue(to, out var other) && !ReferenceEquals(other, scene)) other.Removed = true;
            scene.Name = to;
            _scenes[to] = scene;
        }
    }

    /// <summary>Notes that a scene was deleted; its items are out of it until a change brings them back.</summary>
    public void SceneRemoved(SceneRef scene)
    {
        lock (_gate)
        {
            Sync();
            scene.Removed = true;
            if (_scenes.TryGetValue(scene.Name, out var at) && ReferenceEquals(at, scene)) _scenes.Remove(scene.Name);
            foreach (var key in _items.Keys.Where(k => ReferenceEquals(k.Scene, scene)).ToArray())
            {
                _items[key].Id = 0;
                _items.Remove(key);
            }
        }
    }

    /// <summary>Notes that a deleted scene is back, under <paramref name="name"/> (which may not be the name it had).</summary>
    public void SceneRestored(SceneRef scene, string name)
    {
        lock (_gate)
        {
            Sync();
            if (_scenes.TryGetValue(name, out var other) && !ReferenceEquals(other, scene)) other.Removed = true;
            scene.Name = name;
            scene.Removed = false;
            _scenes[name] = scene;
        }
    }

    public SourceRef Source(string name)
    {
        lock (_gate)
        {
            Sync();
            if (!_sources.TryGetValue(name, out var source)) _sources[name] = source = new SourceRef(name);
            return source;
        }
    }

    public SourceRef NewSource(string name)
    {
        lock (_gate)
        {
            Sync();
            if (_sources.TryGetValue(name, out var old)) old.Removed = true;
            return _sources[name] = new SourceRef(name);
        }
    }

    public void RenameSource(SourceRef source, string to)
    {
        lock (_gate)
        {
            Sync();
            if (string.Equals(source.Name, to, StringComparison.Ordinal)) return;
            if (_sources.TryGetValue(source.Name, out var at) && ReferenceEquals(at, source)) _sources.Remove(source.Name);
            if (_sources.TryGetValue(to, out var other) && !ReferenceEquals(other, source)) other.Removed = true;
            source.Name = to;
            _sources[to] = source;
        }
    }

    public void SourceRemoved(SourceRef source)
    {
        lock (_gate)
        {
            Sync();
            source.Removed = true;
            if (_sources.TryGetValue(source.Name, out var at) && ReferenceEquals(at, source)) _sources.Remove(source.Name);
        }
    }

    public void SourceRestored(SourceRef source)
    {
        lock (_gate)
        {
            Sync();
            source.Removed = false;
            if (_sources.TryGetValue(source.Name, out var other) && !ReferenceEquals(other, source)) other.Removed = true;
            _sources[source.Name] = source;
        }
    }

    /// <summary>The item with this id in the scene. If a different source was last seen there, the older item is gone and this is a new one.</summary>
    public ItemRef Item(SceneRef scene, int id, SourceRef source)
    {
        lock (_gate)
        {
            Sync();
            if (_items.TryGetValue((scene, id), out var item))
            {
                if (ReferenceEquals(item.Source, source)) return item;
                item.Gone = true;
                item.Id = 0;
            }

            return _items[(scene, id)] = new ItemRef(scene, source, id);
        }
    }

    /// <summary>Notes that an item was taken out of its scene.</summary>
    public void ItemRemoved(ItemRef item)
    {
        lock (_gate)
        {
            Sync();
            if (_items.TryGetValue((item.Scene, item.Id), out var at) && ReferenceEquals(at, item)) _items.Remove((item.Scene, item.Id));
            item.Id = 0;
        }
    }

    /// <summary>Notes that an item is back in its scene, under this id.</summary>
    public void ItemRestored(ItemRef item, int id)
    {
        lock (_gate)
        {
            Sync();
            if (_items.TryGetValue((item.Scene, item.Id), out var at) && ReferenceEquals(at, item)) _items.Remove((item.Scene, item.Id));
            if (_items.TryGetValue((item.Scene, id), out var held) && !ReferenceEquals(held, item))
            {
                held.Gone = true;
                held.Id = 0;
            }

            item.Id = id;
            item.Gone = false;
            _items[(item.Scene, id)] = item;
        }
    }

    /// <summary>
    /// A restored scene numbers its items afresh. Matches every older item to one of the new ones in a single step (the same
    /// source, in the same order, bottom first). An older item with no match is gone, never left on a number that now means
    /// something else.
    /// </summary>
    public void ItemsRestored(SceneRef scene, IReadOnlyList<ItemRef> before, IReadOnlyList<ObsSceneItem> now)
    {
        lock (_gate)
        {
            Sync();
            foreach (var key in _items.Keys.Where(k => ReferenceEquals(k.Scene, scene)).ToArray()) _items.Remove(key);
            foreach (var item in before) item.Id = 0;

            var taken = new HashSet<int>();
            foreach (var item in before)
            {
                var match = now.FirstOrDefault(n => !n.IsGroup && !taken.Contains(n.Id) && string.Equals(n.SourceName, item.Source.Name, StringComparison.Ordinal));
                if (match is null)
                {
                    item.Gone = true;
                    continue;
                }

                taken.Add(match.Id);
                item.Id = match.Id;
                item.Gone = false;
                _items[(scene, match.Id)] = item;
            }
        }
    }

    private void Sync()
    {
        var now = _session();
        if (now == _seen) return;
        _seen = now;
        _scenes.Clear();
        _sources.Clear();
        _items.Clear();
    }
}
