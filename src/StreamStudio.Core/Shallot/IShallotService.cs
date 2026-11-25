namespace StreamStudio.Core.Shallot;

public interface IShallotService
{
    ShallotState Current { get; }
    string? LoadWarning { get; }
    event EventHandler? Changed;
    ShallotState Update(Action<ShallotState> mutate);
    Task FlushAsync();
}
