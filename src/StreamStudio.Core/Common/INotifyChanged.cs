namespace StreamStudio.Core.Common;

/// <summary>
/// Something that says when it has changed, so pages and presenters can listen to every service and page model the same
/// way: subscribe to <see cref="Changed"/>, then read what they show again.
/// </summary>
public interface INotifyChanged
{
    /// <summary>Raised after a change. It can arrive on any thread.</summary>
    event EventHandler? Changed;
}
