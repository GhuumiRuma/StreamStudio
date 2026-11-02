namespace StreamStudio.Core.Tests.Tools;

/// <summary>
/// Reports synchronously on the calling thread. <see cref="Progress{T}"/> posts callbacks to the thread pool, so
/// they can still be pending (or run concurrently on a List) when the awaited operation completes.
/// </summary>
internal sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    private readonly object _gate = new();

    public void Report(T value)
    {
        lock (_gate)
        {
            handler(value);
        }
    }
}