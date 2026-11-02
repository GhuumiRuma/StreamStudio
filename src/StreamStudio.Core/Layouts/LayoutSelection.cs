namespace StreamStudio.Core.Layouts;

/// <summary>
/// The items picked in the scene being arranged, in the order they were picked. The last one is the main one: the
/// properties panel shows it and single-item actions use it. Immutable, so components can compare old and new values.
/// </summary>
public sealed class LayoutSelection : IEquatable<LayoutSelection>
{
    private readonly int[] _ids;

    private LayoutSelection(int[] ids) => _ids = ids;

    public static LayoutSelection None { get; } = new([]);

    /// <summary>The picked item ids, oldest pick first.</summary>
    public IReadOnlyList<int> Ids => _ids;

    public int Count => _ids.Length;

    public bool IsEmpty => _ids.Length == 0;

    /// <summary>The most recently picked item, or null when nothing is picked.</summary>
    public int? Primary => _ids.Length == 0 ? null : _ids[^1];

    /// <summary>The item when exactly one is picked, otherwise null.</summary>
    public int? Single => _ids.Length == 1 ? _ids[0] : null;

    public static LayoutSelection One(int? id) => id is { } value ? new([value]) : None;

    /// <summary>The given items in order; a repeated id keeps its last position.</summary>
    public static LayoutSelection Of(IEnumerable<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var ordered = new List<int>();
        foreach (var id in ids)
        {
            ordered.Remove(id);
            ordered.Add(id);
        }

        return ordered.Count == 0 ? None : new([.. ordered]);
    }

    public bool Contains(int id) => Array.IndexOf(_ids, id) >= 0;

    /// <summary>Adds the item as the main one (moving it to the end if it was already picked).</summary>
    public LayoutSelection Add(int id) => new([.. _ids.Where(i => i != id), id]);

    public LayoutSelection Without(int id) => Contains(id) ? Of(_ids.Where(i => i != id)) : this;

    /// <summary>Ctrl+click: unpicks a picked item, otherwise adds it.</summary>
    public LayoutSelection Toggle(int id) => Contains(id) ? Without(id) : Add(id);

    /// <summary>Drops items that no longer exist (removed, or the scene changed). Returns this when nothing changed.</summary>
    public LayoutSelection Prune(IEnumerable<int> existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var keep = existing as ISet<int> ?? existing.ToHashSet();
        return _ids.All(keep.Contains) ? this : Of(_ids.Where(keep.Contains));
    }

    public bool Equals(LayoutSelection? other) => other is not null && _ids.AsSpan().SequenceEqual(other._ids);

    public override bool Equals(object? obj) => Equals(obj as LayoutSelection);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var id in _ids) hash.Add(id);
        return hash.ToHashCode();
    }

    public static bool operator ==(LayoutSelection? left, LayoutSelection? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(LayoutSelection? left, LayoutSelection? right) => !(left == right);

    public override string ToString() => _ids.Length == 0 ? "(none)" : string.Join(", ", _ids);
}
