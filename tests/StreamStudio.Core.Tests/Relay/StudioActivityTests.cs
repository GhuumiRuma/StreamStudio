using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;

namespace StreamStudio.Core.Tests.Relay;

public sealed class StudioActivityTests
{
    [Theory]
    [InlineData(RelayPhase.Live, false, StreamRecordingPhase.Idle, false, StudioBusy.Streaming)]
    [InlineData(RelayPhase.Stopped, true, StreamRecordingPhase.Idle, false, StudioBusy.Streaming)]
    [InlineData(RelayPhase.WaitingForObs, false, StreamRecordingPhase.Recording, false, StudioBusy.Recording)]
    [InlineData(RelayPhase.WaitingForObs, false, StreamRecordingPhase.Finishing, false, StudioBusy.Recording)]
    [InlineData(RelayPhase.WaitingForObs, false, StreamRecordingPhase.Idle, true, StudioBusy.Recording)]
    [InlineData(RelayPhase.Live, false, StreamRecordingPhase.Idle, true, StudioBusy.Streaming)]
    [InlineData(RelayPhase.WaitingForObs, false, StreamRecordingPhase.Idle, false, StudioBusy.Nothing)]
    [InlineData(RelayPhase.Error, false, StreamRecordingPhase.Failed, false, StudioBusy.Nothing)]
    public void Busy_says_what_is_running(RelayPhase relay, bool obsStreaming, StreamRecordingPhase recording, bool offline, StudioBusy expected) =>
        Assert.Equal(expected, StudioActivity.BusyNow(relay, obsStreaming, recording, offline));
}