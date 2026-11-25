using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Shallot;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.History;

/// <summary>
/// Undo for removing a story from the ShallotStudio rundown. The story, script and take path stay in the entry's memory
/// and in shallot.json; only the story's short name goes into the entry's words.
/// </summary>
public sealed class ShallotChanges(IUndoHistory history, IShallotService shallot)
{
    public const string Area = "shallot";

    /// <param name="removed">The story as it was (a copy it keeps).</param>
    /// <param name="index">Where it sat in the rundown.</param>
    public void RecordRundownItemRemoved(ShallotRundownItem removed, int index)
    {
        var kept = StudioJson.DeepClone(removed);
        history.Record(new DelegateEntry(HistoryWords.RemovedFromRundown(kept.Slug), Area,
            _ =>
            {
                shallot.Update(state =>
                {
                    state.Rundown.Insert(Math.Clamp(index, 0, state.Rundown.Count), StudioJson.DeepClone(kept));
                    state.SelectedRundownId = kept.Id;
                });
                return Task.CompletedTask;
            },
            _ =>
            {
                shallot.Update(state => RemoveFrom(state, kept.Id, index));
                return Task.CompletedTask;
            }));
    }

    /// <summary>Takes a story out and picks the one that took its place, as removing it by hand does.</summary>
    public static void RemoveFrom(ShallotState state, string id, int index)
    {
        state.Rundown.RemoveAll(item => item.Id == id);
        state.SelectedRundownId = state.Rundown.Count == 0
            ? null
            : state.Rundown[Math.Clamp(index, 0, state.Rundown.Count - 1)].Id;
        if (state.OnAirRundownId == id) state.OnAirRundownId = null;
    }
}
