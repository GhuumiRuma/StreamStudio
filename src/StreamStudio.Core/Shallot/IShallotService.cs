namespace StreamStudio.Core.Shallot;

public interface IShallotService
{
    ShallotState Current { get; }
    string? LoadWarning { get; }
    event EventHandler? Changed;
    ShallotState Update(Action<ShallotState> mutate);

    /// <summary>Like <see cref="Update"/>, for something she edited: it becomes one step in the undo history.</summary>
    ShallotState Edit(Action<ShallotState> mutate);
    Task FlushAsync();
}
