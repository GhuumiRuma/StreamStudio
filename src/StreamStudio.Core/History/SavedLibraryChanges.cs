using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.History;

/// <summary>
/// Saving, renaming and deleting in "My layouts" or "My looks", each as one undoable change. Deleting keeps the item's
/// data for undo. <paramref name="gone"/> is what undo says when the item isn't there any more.
/// </summary>
public abstract class SavedLibraryChanges<TItem>(INamedItemLibrary<TItem> library, IUndoHistory history, string area, string gone)
    where TItem : class, INamedItem
{
    /// <summary>Renames an item. False when there's no such item or the name is taken.</summary>
    public bool Rename(string id, string? name)
    {
        var before = Find(id)?.Name;
        if (before is null || !library.Rename(id, name) || Find(id)?.Name is not { } after) return false;
        history.Record(new DelegateEntry(RenamedWords(before, after), area,
            _ => Task.Run(() => RenameCore(id, before)),
            _ => Task.Run(() => RenameCore(id, after))));
        return true;
    }

    /// <summary>Deletes an item and returns it, or null when there's no such item. Undo puts it back where it was.</summary>
    public TItem? Delete(string id)
    {
        if (library.Remove(id) is not { } removed) return null;
        history.Record(new DelegateEntry(DeletedWords(removed.Item.Name), area,
            _ => Task.Run(() => library.Restore(removed.Item, removed.Index)),
            _ => Task.Run(() => RemoveById(removed.Item.Id))));
        return removed.Item;
    }

    /// <summary>
    /// Saves with <paramref name="save"/>, which replaces the item called <paramref name="name"/> (ignoring case) if there
    /// is one, and records it. Returns what was saved, or null when it couldn't be.
    /// </summary>
    protected TItem? Save(string name, Func<TItem?> save)
    {
        var replaced = library.Items.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (save() is not { } saved) return null;
        if (replaced is null)
        {
            RecordAdded(SavedWords(saved.Name), saved);
        }
        else
        {
            history.Record(new DelegateEntry(SavedWords(saved.Name), area,
                _ => Task.Run(() => SaveAgainCore(replaced)),
                _ => Task.Run(() => SaveAgainCore(saved))));
        }

        return saved;
    }

    /// <summary>Records <paramref name="added"/>, a new item: undo takes it away, redo puts it back at the end.</summary>
    protected void RecordAdded(string description, TItem added) =>
        history.Record(new DelegateEntry(description, area,
            _ => Task.Run(() => RemoveById(added.Id)),
            _ => Task.Run(() => library.Restore(added, library.Items.Count))));

    /// <summary>Saves the item as it was again (replacing the one with its name). Null when it couldn't be.</summary>
    protected abstract TItem? SaveAgain(TItem item);

    protected abstract string SavedWords(string name);

    protected abstract string RenamedWords(string before, string after);

    protected abstract string DeletedWords(string name);

    private TItem? Find(string id) => library.Items.FirstOrDefault(item => item.Id == id);

    private void RemoveById(string id)
    {
        if (library.Remove(id) is null) throw new HistoryCannotApplyException(gone);
    }

    private void SaveAgainCore(TItem item)
    {
        if (SaveAgain(item) is null) throw new HistoryCannotApplyException(gone);
    }

    private void RenameCore(string id, string name)
    {
        if (Find(id) is null) throw new HistoryCannotApplyException(gone);
        if (!library.Rename(id, name)) throw new HistoryBlockedException(HistoryWords.NameTaken(name));
    }
}
