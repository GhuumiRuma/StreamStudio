namespace StreamStudio.Overlay;

/// <summary>
/// One feed's in-app listeners. Adding, removing and copying them happen under the lock it's given (the hub's), so
/// sending to the copy happens outside it.
/// </summary>
internal sealed class SubscriberSet<T>(object gate)
    where T : class
{
    private readonly List<T> _subscribers = [];

    public T Add(T subscriber)
    {
        lock (gate)
        {
            _subscribers.Add(subscriber);
        }

        return subscriber;
    }

    public void Remove(T subscriber)
    {
        lock (gate)
        {
            _subscribers.Remove(subscriber);
        }
    }

    public T[] Snapshot()
    {
        lock (gate)
        {
            return [.. _subscribers];
        }
    }
}
