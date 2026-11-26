using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Studio;

/// <summary>
/// Read side of the studio model. Its <see cref="IStateSource{TState}.Current"/> snapshot is never changed in place.
/// </summary>
public interface IStudioStateProvider : IStateSource<StudioState>
{
    /// <summary>Raised after <see cref="IStateSource{TState}.Current"/> has been replaced.</summary>
    event EventHandler<StudioChangedEventArgs>? Changed;
}

public sealed class StudioChangedEventArgs(string area) : EventArgs
{
    /// <summary>Which part changed ("soundboards", "stickers", "goals", "timers", "texts", "screens", "chat", "all").</summary>
    public string Area { get; } = area;
}

/// <summary>Live-stream facts the overlay needs (e.g. for the stream-uptime timer). Implemented by the relay engine.</summary>
public interface IStreamRuntimeInfo
{
    /// <summary>When the current stream went live (OBS started publishing), or null when offline.</summary>
    DateTimeOffset? LiveSince { get; }

    event EventHandler? Changed;
}
