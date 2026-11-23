namespace StreamStudio.Core.Studio;

/// <summary>Moves one item up or down in a saved list. The list's order is recorded by the history as one change.</summary>
public static class ListMoves
{
    /// <summary>Moves the first item matching <paramref name="match"/> by <paramref name="delta"/> places. False when it can't move that way.</summary>
    public static bool Move<T>(IList<T> list, Func<T, bool> match, int delta)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(match);
        var index = -1;
        for (var i = 0; i < list.Count; i++)
        {
            if (match(list[i])) { index = i; break; }
        }

        var target = index + delta;
        if (index < 0 || target < 0 || target >= list.Count) return false;
        (list[index], list[target]) = (list[target], list[index]);
        return true;
    }

    /// <summary>Whether the first item matching <paramref name="match"/> has room to move by <paramref name="delta"/>.</summary>
    public static bool CanMove<T>(IReadOnlyList<T> list, Func<T, bool> match, int delta)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (match(list[i])) return i + delta >= 0 && i + delta < list.Count;
        }

        return false;
    }
}
