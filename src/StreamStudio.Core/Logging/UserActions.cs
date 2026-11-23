using Microsoft.Extensions.Logging;
using StreamStudio.Core.History;

namespace StreamStudio.Core.Logging;

/// <summary>What happened when an action she asked for ran.</summary>
public sealed record UserActionResult(bool Succeeded, string? Problem = null)
{
    public static UserActionResult Ok { get; } = new(true);
}

/// <summary>
/// Runs something she asked for (a button press, a menu choice) the same way everywhere: it is logged by kind and area
/// only (never by a name she typed), a failure is kept in the log and handed back as plain words, and nothing escapes.
/// </summary>
public interface IUserActionRunner
{
    /// <param name="area">Where it happened, such as "soundboard". Never a name or text she typed.</param>
    /// <param name="action">What it was, such as "play sound". Never a name or text she typed.</param>
    /// <param name="run">The work.</param>
    /// <param name="problem">The plain words to show if it fails. A default is used when null.</param>
    Task<UserActionResult> RunAsync(string area, string action, Func<CancellationToken, Task> run, string? problem = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Same, as one undoable change: everything it changes in the saved studio, settings or video engine becomes ONE entry
    /// in the undo history named <paramref name="description"/> (plain words, e.g. "Rename sound"). Runs one at a time with
    /// undo, redo and clean-up. Don't use it for live controls.
    /// </summary>
    Task<UserActionResult> RunAsync(string area, string action, string description, Func<CancellationToken, Task> run, string? problem = null, CancellationToken cancellationToken = default) =>
        RunAsync(area, action, run, problem, cancellationToken);
}

internal sealed class UserActionRunner(ILogger<UserActionRunner> logger, TimeProvider? time = null, IUndoHistory? history = null) : IUserActionRunner
{
    public const string DefaultProblem = "That didn't work. Please try again.";
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public Task<UserActionResult> RunAsync(string area, string action, string description, Func<CancellationToken, Task> run, string? problem = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (history is null) return RunAsync(area, action, run, problem, cancellationToken);
        return RunAsync(area, action, async ct =>
        {
            await history.RunActionAsync<bool>(area, description, async inner =>
            {
                await run(inner).ConfigureAwait(false);
                return true;
            }, ct).ConfigureAwait(false);
        }, problem, cancellationToken);
    }

    public async Task<UserActionResult> RunAsync(string area, string action, Func<CancellationToken, Task> run, string? problem = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        var started = _time.GetTimestamp();
        try
        {
            await run(cancellationToken).ConfigureAwait(false);
            AppEvents.UserAction(logger, action, area, (long)_time.GetElapsedTime(started).TotalMilliseconds);
            return UserActionResult.Ok;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return UserActionResult.Ok;
        }
        catch (Exception ex)
        {
            AppEvents.UserActionFailed(logger, ex, action, area, (long)_time.GetElapsedTime(started).TotalMilliseconds);
            return new UserActionResult(false, problem ?? DefaultProblem);
        }
    }
}

public static class TaskLogging
{
    /// <summary>
    /// For work nobody waits for: a failure is written to the log instead of vanishing (or ending the app as an unobserved
    /// task). Not for work that has to be reported to her; use <see cref="IUserActionRunner"/> for that.
    /// </summary>
    public static void FireAndLog(this Task task, ILogger logger, string what)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(logger);
        _ = Observe(task, logger, what);
    }

    private static async Task Observe(Task task, ILogger logger, string what)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Background work failed: {What}", what);
        }
    }
}
