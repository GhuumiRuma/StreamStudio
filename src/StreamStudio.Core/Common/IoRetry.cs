namespace StreamStudio.Core.Common;

/// <summary>
/// Trying a file operation again for a moment while something else holds the file: an antivirus scan, OneDrive, or
/// another app saving it. Each caller says how many tries, how long to pause between them and which failures are worth
/// another try.
/// </summary>
internal static class IoRetry
{
    /// <summary>
    /// Runs <paramref name="read"/> up to <paramref name="attempts"/> times (at least once), pausing
    /// <paramref name="pause"/> after a try that fails in a way <paramref name="retryable"/> accepts. No pause follows the
    /// last try, and its failure reaches the caller; so does any failure <paramref name="retryable"/> doesn't accept.
    /// </summary>
    /// <param name="sleep">How to pause; <see cref="Thread.Sleep(TimeSpan)"/> by default.</param>
    public static T Run<T>(Func<T> read, int attempts, TimeSpan pause, Func<Exception, bool> retryable, Action<TimeSpan>? sleep = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(retryable);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (attempt < attempts && retryable(ex))
            {
                Pause(pause, sleep);
            }
        }
    }

    /// <summary>Like <see cref="Run{T}"/> for an action, pausing without blocking.</summary>
    /// <param name="delay">How to pause; <see cref="Task.Delay(TimeSpan, CancellationToken)"/> by default.</param>
    public static async Task RunAsync(Action action, int attempts, TimeSpan pause, Func<Exception, bool> retryable, Func<TimeSpan, CancellationToken, Task>? delay = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(retryable);
        delay ??= Task.Delay;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < attempts && retryable(ex))
            {
                await delay(pause, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Asks <paramref name="find"/> up to <paramref name="attempts"/> times until it finds something, pausing after every
    /// try that finds nothing, the last one too. Null when no try found anything.
    /// </summary>
    /// <param name="sleep">How to pause; <see cref="Thread.Sleep(TimeSpan)"/> by default.</param>
    public static T? UntilFound<T>(Func<T?> find, int attempts, TimeSpan pause, Action<TimeSpan>? sleep = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(find);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (find() is { } found) return found;
            Pause(pause, sleep);
        }

        return null;
    }

    private static void Pause(TimeSpan pause, Action<TimeSpan>? sleep)
    {
        if (sleep is null)
        {
            Thread.Sleep(pause);
        }
        else
        {
            sleep(pause);
        }
    }
}
