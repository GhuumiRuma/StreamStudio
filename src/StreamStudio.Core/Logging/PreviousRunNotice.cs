using StreamStudio.Core.Common;

namespace StreamStudio.Core.Logging;

/// <summary>
/// Whether the page should say that Stream Studio closed unexpectedly last time. It stays until she dismisses it, and is
/// not shown again once she has.
/// </summary>
public sealed class PreviousRunNotice : INotifyChanged
{
    private readonly ObservableState<bool> _pending;

    public PreviousRunNotice() => _pending = new ObservableState<bool>(false, this);

    public bool Pending => _pending.Current;

    public event EventHandler? Changed
    {
        add => _pending.Changed += value;
        remove => _pending.Changed -= value;
    }

    public void Set(bool endedUnexpectedly) => _pending.Update(_ => endedUnexpectedly);

    public void Dismiss() => Set(false);
}
