using StreamStudio.Core.Layouts;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.History;

/// <summary>Saving, renaming and deleting saved layouts ("My layouts"), each as one undoable change. Deleting keeps the layout's data for undo.</summary>
public sealed class LayoutLibraryChanges(ILayoutLibrary library, IUndoHistory history)
{
    public const string Area = HistoryAreas.Layouts;

    /// <summary>Saves a layout (replacing the one with the same name). Returns what was saved, or null when it couldn't be.</summary>
    public SavedLayout? Save(SavedLayout layout)
    {
        var replaced = library.Layouts.FirstOrDefault(l => string.Equals(l.Name, SavedLayoutMath.CleanName(layout.Name), StringComparison.OrdinalIgnoreCase));
        var saved = library.Save(layout);
        if (saved is null) return null;
        var description = HistoryWords.SavedLayout(saved.Name);
        history.Record(replaced is null
            ? new DelegateEntry(description, Area,
                _ => Task.Run(() => RemoveById(saved.Id)),
                _ => Task.Run(() => library.Restore(saved, library.Layouts.Count)))
            : new DelegateEntry(description, Area,
                _ => Task.Run(() => library.Save(replaced)),
                _ => Task.Run(() => library.Save(saved))));
        return saved;
    }

    /// <summary>Renames a layout. False when there's no such layout or the name is taken.</summary>
    public bool Rename(SavedLayout layout, string? name)
    {
        var clean = SavedLayoutMath.CleanName(name);
        var before = library.Layouts.FirstOrDefault(l => l.Id == layout.Id)?.Name;
        if (before is null || !library.Rename(layout.Id, clean)) return false;
        history.Record(new DelegateEntry(HistoryWords.RenamedLayout(before, clean), Area,
            _ => Task.Run(() => RenameCore(layout.Id, before)),
            _ => Task.Run(() => RenameCore(layout.Id, clean))));
        return true;
    }

    /// <summary>Deletes a layout. Undo puts it back where it was.</summary>
    public bool Delete(SavedLayout layout)
    {
        if (library.Remove(layout.Id) is not { } removed) return false;
        history.Record(new DelegateEntry(HistoryWords.DeletedLayout(removed.Layout.Name), Area,
            _ => Task.Run(() => library.Restore(removed.Layout, removed.Index)),
            _ => Task.Run(() => RemoveById(removed.Layout.Id))));
        return true;
    }

    private void RemoveById(string id)
    {
        if (library.Remove(id) is null) throw new HistoryCannotApplyException("That layout isn’t in My layouts any more.");
    }

    private void RenameCore(string id, string name)
    {
        if (library.Layouts.All(l => l.Id != id)) throw new HistoryCannotApplyException("That layout isn’t in My layouts any more.");
        if (!library.Rename(id, name)) throw new HistoryBlockedException(HistoryWords.NameTaken(name));
    }
}
