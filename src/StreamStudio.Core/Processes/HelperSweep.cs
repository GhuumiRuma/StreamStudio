using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Processes;

/// <summary>One process written down in the helpers marker.</summary>
public sealed record MarkedProcess(string Role, int ProcessId, DateTime StartTimeUtc, string ExecutablePath)
{
    public static MarkedProcess From(string role, ProcessIdentity identity) =>
        new(role, identity.ProcessId, identity.StartTimeUtc, identity.ExecutablePath);

    public ProcessIdentity ToIdentity() => new(ProcessId, StartTimeUtc, ExecutablePath);
}

/// <summary>The helpers marker: which copy of Stream Studio wrote it, and the helper programs it had running.</summary>
public sealed record HelperMarker(MarkedProcess? App, IReadOnlyList<MarkedProcess> Helpers);

public enum HelperSweepOutcome
{
    /// <summary>No marker, or it listed nothing.</summary>
    NothingToDo,

    /// <summary>The copy of Stream Studio that wrote the marker is still running, so its helpers are its own business.</summary>
    OwnerStillRunning,

    /// <summary>Every listed helper was checked (and the leftovers ended).</summary>
    Swept,
}

public sealed record HelperSweepResult(HelperSweepOutcome Outcome, IReadOnlyList<MarkedProcess> Ended, IReadOnlyList<MarkedProcess> CouldNotEnd)
{
    public static HelperSweepResult Nothing { get; } = new(HelperSweepOutcome.NothingToDo, [], []);
}

/// <summary>
/// Ends helper programs an earlier Stream Studio left running (for example after it was ended in Task Manager).
/// A process is only ever ended when it is still exactly the one that was written down (same id, same start time,
/// same program) AND that program lives in Stream Studio's own folders. Nothing is ever matched by its name, so
/// Streamlabs' or anyone else's obs64.exe, obs-browser-page.exe or ffmpeg.exe can never be hit.
/// </summary>
public static class HelperSweep
{
    public static bool IsLeftover(MarkedProcess recorded, ProcessIdentity? current, IReadOnlyList<string> ownFolders)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(ownFolders);
        return current is not null
            && recorded.ToIdentity().IsSameProcessAs(current)
            && ownFolders.Any(folder => PathGuard.IsUnder(current.ExecutablePath, folder));
    }

    public static HelperSweepResult Run(HelperMarker? marker, IProcessInspector inspector, IReadOnlyList<string> ownFolders, TimeSpan waitEach)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        if (marker is null || marker.Helpers is null || marker.Helpers.Count == 0)
        {
            return HelperSweepResult.Nothing;
        }

        if (marker.App is { } app && app.ToIdentity().IsSameProcessAs(inspector.Identify(app.ProcessId)))
        {
            return new HelperSweepResult(HelperSweepOutcome.OwnerStillRunning, [], []);
        }

        var ended = new List<MarkedProcess>();
        var failed = new List<MarkedProcess>();
        foreach (var helper in marker.Helpers)
        {
            if (helper is null || !IsLeftover(helper, inspector.Identify(helper.ProcessId), ownFolders))
            {
                continue;
            }

            if (inspector.TryEnd(helper.ToIdentity(), waitEach))
            {
                ended.Add(helper);
            }
            else
            {
                failed.Add(helper);
            }
        }

        return new HelperSweepResult(HelperSweepOutcome.Swept, ended, failed);
    }
}
