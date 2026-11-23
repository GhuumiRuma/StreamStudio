namespace StreamStudio.Core.Studio;

/// <summary>A list where null means "everything", such as the scenes or the social media accounts a text is shown for.</summary>
internal static class ListSelection
{
    /// <summary>
    /// Switches one entry on or off. Once every entry of <paramref name="universe"/> is on again, the list goes back to null,
    /// so entries added later are included too.
    /// </summary>
    public static List<string>? Set(List<string>? current, string entry, bool on, IEnumerable<string> universe)
    {
        var all = universe.Distinct(StringComparer.Ordinal).ToList();
        if (!all.Contains(entry, StringComparer.Ordinal))
        {
            all.Add(entry);
        }

        var chosen = current?.ToList() ?? all.ToList();
        if (on)
        {
            if (!chosen.Contains(entry, StringComparer.Ordinal))
            {
                chosen.Add(entry);
            }
        }
        else
        {
            chosen.RemoveAll(s => string.Equals(s, entry, StringComparison.Ordinal));
        }

        return all.All(s => chosen.Contains(s, StringComparer.Ordinal)) ? null : chosen;
    }
}
