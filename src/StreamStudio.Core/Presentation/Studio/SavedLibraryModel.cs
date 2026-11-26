using StreamStudio.Core.Common;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>What she picked in the menu of one of her saved layouts or looks.</summary>
public enum SavedPick
{
    Use,
    Rename,
    Delete,
}

/// <summary>The menu on each of her saved layouts and looks: "Use it", then "Rename…" and "Delete".</summary>
public static class SavedMenu
{
    private static readonly string[] Picks = ["use", "rename", "delete"];

    public static IReadOnlyList<IReadOnlyList<MenuChoice>> For(string id) =>
    [
        [new MenuChoice(Key(SavedPick.Use, id), "Use it")],
        [new MenuChoice(Key(SavedPick.Rename, id), "Rename…"), new MenuChoice(Key(SavedPick.Delete, id), "Delete")],
    ];

    /// <summary>What the menu choice <paramref name="key"/> asks for, and for which saved one. Null when it isn't one.</summary>
    public static (SavedPick Pick, string Id)? Read(string key)
    {
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        var pick = colon < 0 ? -1 : Array.IndexOf(Picks, key[..colon]);
        return pick < 0 ? null : ((SavedPick)pick, key[(colon + 1)..]);
    }

    private static string Key(SavedPick pick, string id) => Picks[(int)pick] + ":" + id;
}

/// <summary>What "My layouts" or "My looks" says when a name won't do.</summary>
public sealed record SavedNameWords(string Missing, string TooLong, string Taken, Func<int, string> Full);

/// <summary>
/// The names in "My layouts" and "My looks": what's wrong with the one she typed, which saved one it would replace, and a
/// free one to suggest. Names are kept the way <paramref name="cleanName"/> writes them, unique ignoring case.
/// </summary>
public sealed class SavedLibraryModel<TItem>(INamedItemLibrary<TItem> library, Func<string?, string> cleanName, int maxNameLength, SavedNameWords words)
    where TItem : class, INamedItem
{
    /// <summary>Why <paramref name="name"/> won't do for a new one, or for renaming <paramref name="renamingId"/>; null when it will.</summary>
    public string? Check(string? name, string? renamingId = null)
    {
        var trimmed = (name ?? "").Trim();
        var clean = cleanName(name);
        if (trimmed.Length == 0 || clean.Length == 0) return words.Missing;
        if (trimmed.Length > maxNameLength) return words.TooLong;
        if (renamingId is not null) return library.Items.Any(item => item.Id != renamingId && SameName(item.Name, clean)) ? words.Taken : null;
        return library.IsFull && !library.NameExists(clean) ? words.Full(library.Items.Count) : null;
    }

    /// <summary>The saved one that saving under <paramref name="name"/> would replace, or null.</summary>
    public TItem? Replaced(string? name)
    {
        var clean = cleanName(name);
        return library.Items.FirstOrDefault(item => SameName(item.Name, clean));
    }

    /// <summary><paramref name="name"/>, or it with a number on the end: one she doesn't have yet, so saving never replaces one by surprise.</summary>
    public string UniqueName(string name)
    {
        var start = cleanName(name);
        if (start.Length > maxNameLength - 4) start = start[..(maxNameLength - 4)].TrimEnd();
        return UniqueNames.Find(start, library.NameExists, number => UniqueNames.Spaced(start, number), below: 1000) ?? start;
    }

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
