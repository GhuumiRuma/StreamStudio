namespace StreamStudio.Core.Studio;

/// <summary>
/// Read side of the studio model. <see cref="Current"/> is an immutable snapshot: every change produces a new
/// instance, so readers on any thread may serialize it safely but must never modify it.
/// </summary>
public interface IStudioStateProvider
{
    StudioState Current { get; }

    /// <summary>Raised after <see cref="Current"/> has been replaced.</summary>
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
