using StreamStudio.Core.Common;

namespace StreamStudio.Core.Logging;

/// <summary>
/// Whether the page should say that Stream Studio closed unexpectedly last time. It stays until she dismisses it, and is
/// not shown again once she has.
/// </summary>
public sealed class PreviousRunNotice : INotifyChanged
{
    private volatile bool _pending;

    public bool Pending => _pending;

    public event EventHandler? Changed;

    public void Set(bool endedUnexpectedly)
    {
        if (_pending == endedUnexpectedly) return;
        _pending = endedUnexpectedly;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dismiss() => Set(false);
}
