namespace StreamStudio.Core.Shallot;

public static class ShallotRundownEdits
{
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
