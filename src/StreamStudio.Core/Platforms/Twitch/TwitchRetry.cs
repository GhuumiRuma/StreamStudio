namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>What one try at Twitch came to: settled with a result, or try again after a wait.</summary>
internal readonly record struct TwitchTry<T>(bool Settled, T Result, TimeSpan Wait)
{
    public static implicit operator TwitchTry<T>(T result) => new(true, result, TimeSpan.Zero);

    public static implicit operator TwitchTry<T>(TwitchRetry.Pause pause) => new(false, default!, pause.Wait);
}

/// <summary>Asks Twitch again and again until an answer settles it, waiting between tries as each one says.</summary>
internal static class TwitchRetry
{
    /// <summary>Try again after <paramref name="wait"/>.</summary>
    public static Pause After(TimeSpan wait) => new(wait);

    /// <summary>
    /// Tries until one settles, counting tries from 1. The first try is straight away unless <paramref name="before"/>
    /// says to wait first (or settles without trying).
    /// </summary>
    public static async Task<T> UntilSettledAsync<T>(Func<int, Task<TwitchTry<T>>> tryAsync, TimeProvider time, CancellationToken cancellationToken, TwitchTry<T>? before = null)
    {
        var next = before;
        for (var attempt = 1; ; attempt++)
        {
            if (next is { } decided)
            {
                if (decided.Settled) return decided.Result;
                await Task.Delay(decided.Wait, time, cancellationToken).ConfigureAwait(false);
            }

            next = await tryAsync(attempt).ConfigureAwait(false);
        }
    }

    internal readonly record struct Pause(TimeSpan Wait);
}
