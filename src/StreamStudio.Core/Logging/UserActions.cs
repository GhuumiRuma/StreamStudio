using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Logging;

public static class TaskLogging
{
    /// <summary>
    /// For work nobody waits for: a failure is written to the log instead of vanishing (or ending the app as an unobserved
    /// task). Not for work that has to be reported to her; report it to her in the page instead.
    /// </summary>
    public static void FireAndLog(this Task task, ILogger logger, string what)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(logger);
        _ = ObserveAsync(task, logger, what);
    }

    private static async Task ObserveAsync(Task task, ILogger logger, string what)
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
