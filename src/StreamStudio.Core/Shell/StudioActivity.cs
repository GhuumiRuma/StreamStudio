using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.Common;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;

namespace StreamStudio.Core.Shell;

/// <summary>What is running that a settings change or an undo must not interrupt.</summary>
public enum StudioBusy { Nothing, Streaming, Recording }

/// <summary>
/// One answer to "is something running that a settings change or an undo must not interrupt?".
/// <see cref="INotifyChanged.Changed"/> is raised when the stream or a recording starts or stops, so a page that shows
/// or locks things by it can redraw.
/// </summary>
public interface IStudioActivity : INotifyChanged
{
    StudioBusy Busy { get; }

    bool IsBusy => Busy != StudioBusy.Nothing;
}

/// <summary>Busy while the stream is live, her own OBS is streaming, or a recording is being made (here, or on the Record page).</summary>
internal sealed class StudioActivity(IServiceProvider services) : IStudioActivity
{
    private readonly object _gate = new();
    private EventHandler? _changed;
    private bool _watching;

    // Watching starts with the first listener, so building this doesn't pull in every service it looks at.
    public event EventHandler? Changed
    {
        add
        {
            lock (_gate) _changed += value;
            Watch();
        }
        remove
        {
            lock (_gate) _changed -= value;
        }
    }

    private void Watch()
    {
        lock (_gate)
        {
            if (_watching) return;
            _watching = true;
        }

        if (services.GetService<IRelayEngine>() is { } relay) relay.StatusChanged += Raise;
        if (services.GetService<IObsController>() is { } obs) obs.StatusChanged += Raise;
        if (services.GetService<IStreamRecording>() is { } recording) recording.Changed += Raise;
        if (services.GetService<IOfflineRecording>() is { } offline) offline.Changed += Raise;
    }

    private void Raise(object? sender, EventArgs e)
    {
        EventHandler? handlers;
        lock (_gate) handlers = _changed;
        handlers?.Invoke(this, EventArgs.Empty);
    }

    public StudioBusy Busy => BusyNow(
        services.GetService<IRelayEngine>()?.Status.Phase ?? RelayPhase.Stopped,
        services.GetService<IObsController>()?.Status.Streaming ?? false,
        services.GetService<IStreamRecording>()?.Status.Phase ?? StreamRecordingPhase.Idle,
        services.GetService<IOfflineRecording>()?.Status.Active ?? false);

    internal static StudioBusy BusyNow(RelayPhase relay, bool obsStreaming, StreamRecordingPhase recording, bool offlineRecording)
    {
        if (relay == RelayPhase.Live || obsStreaming) return StudioBusy.Streaming;
        return offlineRecording || recording is StreamRecordingPhase.Starting or StreamRecordingPhase.Recording or StreamRecordingPhase.Finishing
            ? StudioBusy.Recording
            : StudioBusy.Nothing;
    }
}
