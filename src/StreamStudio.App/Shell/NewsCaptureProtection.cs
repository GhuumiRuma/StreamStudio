namespace StreamStudio.App.Shell;

internal sealed class NewsCaptureProtection(Func<bool> protect, Action restore, Action<Action> invokeOnDispatcher)
{
    private readonly HashSet<long> _leases = [];
    private readonly Dictionary<ulong, NavigationSnapshot> _navigations = [];
    private long _nextLeaseId;
    private long _documentGeneration;

    public IDisposable? Acquire()
    {
        IDisposable? lease = null;
        invokeOnDispatcher(() =>
        {
            if (_leases.Count != 0 || protect())
            {
                var id = ++_nextLeaseId;
                _leases.Add(id);
                lease = new Lease(() => Retire([id]));
            }
        });
        return lease;
    }

    public void NavigationStarting(ulong navigationId)
    {
        invokeOnDispatcher(() => _navigations.TryAdd(
            navigationId,
            new NavigationSnapshot(_documentGeneration, [.. _leases])));
    }

    public void SourceChanged(bool isNewDocument)
    {
        if (isNewDocument) invokeOnDispatcher(() => _documentGeneration++);
    }

    public void NavigationCompleted(ulong navigationId, bool isSuccess)
    {
        invokeOnDispatcher(() =>
        {
            if (!_navigations.Remove(navigationId, out var snapshot)
                || !isSuccess
                || _documentGeneration == snapshot.DocumentGeneration) return;

            RetireOnDispatcher(snapshot.LeaseIds);
        });
    }

    private void Retire(IEnumerable<long> leaseIds) =>
        invokeOnDispatcher(() => RetireOnDispatcher(leaseIds));

    private void RetireOnDispatcher(IEnumerable<long> leaseIds)
    {
        var removed = false;
        foreach (var id in leaseIds) removed |= _leases.Remove(id);
        if (removed && _leases.Count == 0) restore();
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    private sealed record NavigationSnapshot(long DocumentGeneration, long[] LeaseIds);
}
