using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.History;

/// <summary>Undo for saving a destination's stream key. The keys live only in these closures, in memory: they never reach a log, a report or the list's words.</summary>
public static class StreamKeyChange
{
    /// <summary>Null when nothing changed, so there is nothing to undo.</summary>
    public static DelegateEntry? Entry(string destinationId, string? before, string? after, Action<string, string?> apply)
    {
        if (string.Equals(before, after, StringComparison.Ordinal))
        {
            return null;
        }

        return new DelegateEntry(HistoryWords.ChangedStreamKey, HistoryAreas.Destinations,
            _ => { apply(destinationId, before); return Task.CompletedTask; },
            _ => { apply(destinationId, after); return Task.CompletedTask; });
    }
}
