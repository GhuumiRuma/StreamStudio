using StreamStudio.Core.FaceLooks;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.History;

/// <summary>Saving, renaming, deleting and opening saved looks ("My looks"), each as one undoable change. Deleting keeps the look's data for undo.</summary>
public sealed class FaceLookLibraryChanges : SavedLibraryChanges<SavedFaceLook>
{
    public const string Area = HistoryAreas.Looks;
    private readonly IFaceLookLibrary _library;

    public FaceLookLibraryChanges(IFaceLookLibrary library, IUndoHistory history)
        : base(library, history, Area, "That look isn’t in My looks any more.") => _library = library;

    /// <summary>Saves a look (replacing the one with the same name). Returns what was saved, or null when the library is full.</summary>
    public SavedFaceLook? Save(FaceLook look) => Save(FaceLook.CleanName(look.Name), () => _library.Save(look));

    /// <summary>Adds a look that was opened from a file, as a new one. Returns it, or null when the library is full.</summary>
    public SavedFaceLook? Add(FaceLook look)
    {
        var added = _library.Add(look);
        if (added is not null) RecordAdded(HistoryWords.OpenedLook(added.Name), added);
        return added;
    }

    protected override SavedFaceLook? SaveAgain(SavedFaceLook look) => _library.Save(look.ToLook());

    protected override string SavedWords(string name) => HistoryWords.SavedLook(name);

    protected override string RenamedWords(string before, string after) => HistoryWords.RenamedLook(before, after);

    protected override string DeletedWords(string name) => HistoryWords.DeletedLook(name);
}
