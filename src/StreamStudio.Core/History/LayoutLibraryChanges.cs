using StreamStudio.Core.Layouts;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.History;

/// <summary>Saving, renaming and deleting saved layouts ("My layouts"), each as one undoable change. Deleting keeps the layout's data for undo.</summary>
public sealed class LayoutLibraryChanges : SavedLibraryChanges<SavedLayout>
{
    public const string Area = HistoryAreas.Layouts;
    private readonly ILayoutLibrary _library;

    public LayoutLibraryChanges(ILayoutLibrary library, IUndoHistory history)
        : base(library, history, Area, "That layout isn’t in My layouts any more.") => _library = library;

    /// <summary>Saves a layout (replacing the one with the same name). Returns what was saved, or null when it couldn't be.</summary>
    public SavedLayout? Save(SavedLayout layout) => Save(SavedLayoutMath.CleanName(layout.Name), () => _library.Save(layout));

    protected override SavedLayout? SaveAgain(SavedLayout layout) => _library.Save(layout);

    protected override string SavedWords(string name) => HistoryWords.SavedLayout(name);

    protected override string RenamedWords(string before, string after) => HistoryWords.RenamedLayout(before, after);

    protected override string DeletedWords(string name) => HistoryWords.DeletedLayout(name);
}
