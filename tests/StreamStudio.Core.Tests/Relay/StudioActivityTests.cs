using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;

namespace StreamStudio.Core.Tests.Relay;

public sealed class StudioActivityTests
{
    [Theory]
    [InlineData(RelayPhase.Live, false, StreamRecordingPhase.Idle, true)]
    [InlineData(RelayPhase.Stopped, true, StreamRecordingPhase.Idle, true)]
    [InlineData(RelayPhase.WaitingForObs, false, StreamRecordingPhase.Recording, true)]
    [InlineData(RelayPhase.WaitingForObs, false, StreamRecordingPhase.Finishing, true)]
    [InlineData(RelayPhase.WaitingForObs, false, StreamRecordingPhase.Idle, false)]
    [InlineData(RelayPhase.Error, false, StreamRecordingPhase.Failed, false)]
    public void Busy_means_live_streaming_or_recording(RelayPhase relay, bool obsStreaming, StreamRecordingPhase recording, bool expected) =>
        Assert.Equal(expected, StudioActivity.IsBusyNow(relay, obsStreaming, recording));
}
