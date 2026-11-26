using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Storage;

/// <summary>Something kept by name in an <see cref="INamedItemLibrary{TItem}"/>: its id stays, its name can change.</summary>
public interface INamedItem
{
    string Id { get; }

    string Name { get; }
}

/// <summary>Things kept by name ("My layouts", "My looks"): names are unique, ignoring case, and only so many can be saved.</summary>
public interface INamedItemLibrary<TItem> : INotifyChanged
    where TItem : class, INamedItem
{
    /// <summary>In the order they were first saved.</summary>
    IReadOnlyList<TItem> Items { get; }

    /// <summary>Plain-language problem found while loading (e.g. the file was damaged), or null.</summary>
    string? LoadWarning { get; }

    /// <summary>True when no more new names can be saved (replacing one with the same name still works).</summary>
    bool IsFull { get; }

    bool NameExists(string? name);

    /// <summary>False when there's no such item or another item already has that name.</summary>
    bool Rename(string id, string? name);

    /// <summary>Removes an item and says where it was, so "Undo" can put it back with <see cref="Restore"/>.</summary>
    (TItem Item, int Index)? Remove(string id);

    /// <summary>Puts a removed item back where it was. If its name was used again meanwhile, it gets a number on the end.</summary>
    void Restore(TItem item, int index);
}

/// <summary>
/// A list of things kept by name in one JSON file that stays on uninstall ("My layouts", "My looks"). Names are unique,
/// ignoring case; a removed item can be put back where it was; at most a set number of names can be saved. Thread-safe:
/// a change that really changes the list is written straight away, and when the file can't be written the list stays in
/// memory and is written with the next change. What makes an item keepable, and how a name sits in it, is the
/// library's own.
/// </summary>
internal abstract class NamedItemLibrary<TItem> : INamedItemLibrary<TItem>
    where TItem : class, INamedItem
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _itemsName;
    private readonly int _capacity;
    private readonly int _maxNameLength;
    private readonly ILogger _logger;
    private volatile IReadOnlyList<TItem> _items = [];

    /// <param name="itemsName">What the log calls the items ("layouts").</param>
    protected NamedItemLibrary(string path, string itemsName, int capacity, int maxNameLength, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _path = path;
        _itemsName = itemsName;
        _capacity = capacity;
        _maxNameLength = maxNameLength;
        _logger = logger;
    }

    public string? LoadWarning { get; protected init; }

    public bool IsFull => _items.Count >= _capacity;

    public event EventHandler? Changed;

    public IReadOnlyList<TItem> Items => _items;

    public bool NameExists(string? name) => IndexOfName(_items, CleanName(name)) >= 0;

    public bool Rename(string id, string? name)
    {
        var clean = CleanName(name);
        Mutate(list =>
        {
            var index = list.FindIndex(item => item.Id == id);
            if (index < 0) return false;
            var other = IndexOfName(list, clean);
            if (other >= 0 && other != index) return false;
            list[index] = WithName(list[index], clean);
            return true;
        }, out var renamed);
        return renamed;
    }

    public void Restore(TItem item, int index)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Normalize(item) is not { } clean) return;
        Mutate(list =>
        {
            if (list.Any(other => other.Id == clean.Id)) return false;
            list.Insert(Math.Clamp(index, 0, list.Count), WithName(clean, UniqueName(list, clean.Name)));
            return true;
        }, out _);
    }

    /// <summary>
    /// Takes the items read from the file: ones that can't be kept are left out, and ids and names are made unique.
    /// Returns how many were left out.
    /// </summary>
    protected int Load(IEnumerable<TItem?>? items)
    {
        var dropped = 0;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<TItem>();
        foreach (var item in items ?? [])
        {
            if (item is null || Normalize(item) is not { } clean)
            {
                dropped++;
                continue;
            }

            if (!ids.Add(clean.Id))
            {
                clean = WithId(clean, StudioIds.New());
                ids.Add(clean.Id);
            }

            list.Add(WithName(clean, UniqueName(list, clean.Name)));
        }

        _items = list;
        return dropped;
    }

    /// <summary>
    /// Adds the item, or replaces the one with the same name (ignoring case) in its place, keeping that one's id. Returns
    /// what was saved, or null when the library is full.
    /// </summary>
    protected TItem? SaveItem(TItem item)
    {
        Mutate<TItem?>(list =>
        {
            var existing = IndexOfName(list, item.Name);
            if (existing >= 0)
            {
                item = WithId(item, list[existing].Id);
                list[existing] = item;
                return item;
            }

            if (list.Count >= _capacity) return null;
            item = WithUniqueId(list, item);
            list.Add(item);
            return item;
        }, out var saved);
        return saved;
    }

    /// <summary>Adds the item as a new one even when its name is used: it then gets a number on the end. Null when the library is full.</summary>
    protected TItem? AddItem(TItem item)
    {
        Mutate<TItem?>(list =>
        {
            if (list.Count >= _capacity) return null;
            item = WithName(WithUniqueId(list, item), UniqueName(list, item.Name));
            list.Add(item);
            return item;
        }, out var added);
        return added;
    }

    public (TItem Item, int Index)? Remove(string id)
    {
        Mutate(list =>
        {
            var index = list.FindIndex(item => item.Id == id);
            if (index < 0) return ((TItem, int)?)null;
            var removed = list[index];
            list.RemoveAt(index);
            return (removed, index);
        }, out var result);
        return result;
    }

    /// <summary>A name as it is kept.</summary>
    protected abstract string CleanName(string? name);

    /// <summary>The start of <paramref name="name"/>, at most <paramref name="maxLength"/> long, to put a number after.</summary>
    protected abstract string Shorten(string name, int maxLength);

    /// <summary>The item as it is kept, or null when it can't be kept.</summary>
    protected abstract TItem? Normalize(TItem item);

    protected abstract TItem WithId(TItem item, string id);

    protected abstract TItem WithName(TItem item, string name);

    /// <summary>Writes the whole list to the library's file.</summary>
    protected abstract void Write(string path, IReadOnlyList<TItem> items);

    private static int IndexOfName(IReadOnlyList<TItem> list, string name)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        }

        return -1;
    }

    private string UniqueName(IReadOnlyList<TItem> list, string name) =>
        UniqueNames.Find(name, candidate => IndexOfName(list, candidate) >= 0, number =>
        {
            // The number always fits: the name gives way to it.
            var suffix = UniqueNames.Bracketed(string.Empty, number);
            return Shorten(name, _maxNameLength - suffix.Length) + suffix;
        });

    private TItem WithUniqueId(IReadOnlyList<TItem> list, TItem item) =>
        list.Any(other => other.Id == item.Id) ? WithId(item, StudioIds.New()) : item;

    private void Mutate<T>(Func<List<TItem>, T> change, out T result)
    {
        lock (_gate)
        {
            var list = _items.ToList();
            result = change(list);
            if (list.SequenceEqual(_items)) return;
            _items = list;
            try
            {
                Write(_path, list);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Could not save {File}. The {Items} stay in memory and are saved with the next change.", Path.GetFileName(_path), _itemsName);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
