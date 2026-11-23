using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Relay;

/// <summary>What is running that a settings change or an undo must not interrupt.</summary>
public enum StudioBusy { Nothing, Streaming, Recording }

/// <summary>One answer to "is something running that a settings change or an undo must not interrupt?".</summary>
public interface IStudioActivity
{
    StudioBusy Busy { get; }
    bool IsBusy => Busy != StudioBusy.Nothing;
}

/// <summary>Busy while the stream is live, her own OBS is streaming, or a recording is being made (here, or on the Record page).</summary>
internal sealed class StudioActivity(IServiceProvider services) : IStudioActivity
{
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
