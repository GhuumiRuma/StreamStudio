namespace StreamStudio.Core.Shallot;

public interface IShallotService
{
    ShallotState Current { get; }
    string? LoadWarning { get; }
    event EventHandler? Changed;

    /// <summary>A finished take was attached to its story, whether or not ShallotStudio is open.</summary>
    event EventHandler<ShallotTakeSavedEventArgs>? TakeSaved;
    ShallotState Update(Action<ShallotState> mutate);

    /// <summary>Like <see cref="Update"/>, for something she edited: it becomes one step in the undo history.</summary>
    ShallotState Edit(Action<ShallotState> mutate);
    Task FlushAsync();
}

/// <param name="Slug">The story's short name.</param>
/// <param name="Length">How long the take is, or zero when that isn't known.</param>
public sealed class ShallotTakeSavedEventArgs(string slug, TimeSpan length) : EventArgs
{
    public string Slug { get; } = slug;
    public TimeSpan Length { get; } = length;
}
