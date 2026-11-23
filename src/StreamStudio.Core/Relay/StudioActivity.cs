using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Relay;

/// <summary>One answer to "is something running that a settings change or an undo must not interrupt?".</summary>
public interface IStudioActivity
{
    bool IsBusy { get; }
}

/// <summary>Busy while the stream is live, her own OBS is streaming, or a recording is being made.</summary>
internal sealed class StudioActivity(IServiceProvider services) : IStudioActivity
{
    public bool IsBusy => IsBusyNow(
        services.GetService<IRelayEngine>()?.Status.Phase ?? RelayPhase.Stopped,
        services.GetService<IObsController>()?.Status.Streaming ?? false,
        services.GetService<IStreamRecording>()?.Status.Phase ?? StreamRecordingPhase.Idle);

    internal static bool IsBusyNow(RelayPhase relay, bool obsStreaming, StreamRecordingPhase recording) =>
        relay == RelayPhase.Live
        || obsStreaming
        || recording is StreamRecordingPhase.Starting or StreamRecordingPhase.Recording or StreamRecordingPhase.Finishing;
}
