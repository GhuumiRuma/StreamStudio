using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.History;

/// <summary>Saving, renaming, deleting and opening saved looks ("My looks"), each as one undoable change. Deleting keeps the look's data for undo.</summary>
public sealed class FaceLookLibraryChanges(IFaceLookLibrary library, IUndoHistory history)
{
    public const string Area = HistoryAreas.Looks;

    /// <summary>Saves a look (replacing the one with the same name). Returns what was saved, or null when the library is full.</summary>
    public SavedFaceLook? Save(FaceLook look)
    {
        var replaced = library.Looks.FirstOrDefault(l => string.Equals(l.Name, FaceLook.CleanName(look.Name), StringComparison.OrdinalIgnoreCase));
        var saved = library.Save(look);
        if (saved is null) return null;
        var description = HistoryWords.SavedLook(saved.Name);
        history.Record(replaced is null
            ? new DelegateEntry(description, Area,
                _ => Task.Run(() => RemoveById(saved.Id)),
                _ => Task.Run(() => library.Restore(saved, library.Looks.Count)))
            : new DelegateEntry(description, Area,
                _ => Task.Run(() => Replace(replaced)),
                _ => Task.Run(() => Replace(saved))));
        return saved;
    }

    /// <summary>Adds a look that was opened from a file, as a new one. Returns it, or null when the library is full.</summary>
    public SavedFaceLook? Add(FaceLook look)
    {
        var added = library.Add(look);
        if (added is null) return null;
        history.Record(new DelegateEntry(HistoryWords.OpenedLook(added.Name), Area,
            _ => Task.Run(() => RemoveById(added.Id)),
            _ => Task.Run(() => library.Restore(added, library.Looks.Count))));
        return added;
    }

    /// <summary>Renames a look. False when there's no such look or the name is taken.</summary>
    public bool Rename(string id, string? name)
    {
        var before = library.Looks.FirstOrDefault(l => l.Id == id)?.Name;
        if (before is null || !library.Rename(id, name)) return false;
        var after = library.Looks.First(l => l.Id == id).Name;
        history.Record(new DelegateEntry(HistoryWords.RenamedLook(before, after), Area,
            _ => Task.Run(() => RenameCore(id, before)),
            _ => Task.Run(() => RenameCore(id, after))));
        return true;
    }

    /// <summary>Deletes a look. Undo puts it back where it was.</summary>
    public (SavedFaceLook Look, int Index)? Delete(string id)
    {
        if (library.Remove(id) is not { } removed) return null;
        history.Record(new DelegateEntry(HistoryWords.DeletedLook(removed.Look.Name), Area,
            _ => Task.Run(() => library.Restore(removed.Look, removed.Index)),
            _ => Task.Run(() => RemoveById(removed.Look.Id))));
        return removed;
    }

    private void RemoveById(string id)
    {
        if (library.Remove(id) is null) throw new HistoryCannotApplyException(Gone);
    }

    private void Replace(SavedFaceLook look)
    {
        if (library.Save(look.ToLook()) is null) throw new HistoryCannotApplyException(Gone);
    }

    private void RenameCore(string id, string name)
    {
        if (library.Looks.All(l => l.Id != id)) throw new HistoryCannotApplyException(Gone);
        if (!library.Rename(id, name)) throw new HistoryBlockedException(HistoryWords.NameTaken(name));
    }

    private const string Gone = "That look isn’t in My looks any more.";
}
