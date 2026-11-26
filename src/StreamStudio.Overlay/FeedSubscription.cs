using Microsoft.Extensions.Logging;

namespace StreamStudio.Overlay;

/// <summary>One in-app listener on the overlay feed. It stays subscribed until a run of failures shows it is gone.</summary>
internal sealed class FeedSubscription(Func<string, ValueTask> handler, Action<FeedSubscription> unsubscribe, ILogger logger) : IDisposable
{
    // One failed delivery must not silence the in-app player; only a run of failures means the page is gone.
    private const int MaxFailuresInARow = 5;
    private int _disposed;
    private int _failures;

    public async ValueTask SendAsync(string message)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            await handler(message).ConfigureAwait(false);
            Volatile.Write(ref _failures, 0);
        }
        catch (Exception ex)
        {
            var failures = Interlocked.Increment(ref _failures);
            logger.LogWarning(ex, "The in-app preview skipped one update ({Failures} in a row).", failures);
            if (failures >= MaxFailuresInARow) Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            unsubscribe(this);
        }
    }
}
