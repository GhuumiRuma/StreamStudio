using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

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

    [Fact]
    public void Changed_is_raised_when_a_recording_starts_or_stops_so_the_Settings_page_unlocks()
    {
        var recording = new FakeRecording();
        var activity = new StudioActivity(new ServiceCollection().AddSingleton<IOfflineRecording>(recording).BuildServiceProvider());
        var raised = 0;
        activity.Changed += (_, _) => raised++;

        recording.Set(true);
        Assert.Equal((1, StudioBusy.Recording), (raised, activity.Busy));
        recording.Set(false);
        Assert.Equal((2, StudioBusy.Nothing), (raised, activity.Busy));
    }

    private sealed class FakeRecording : IOfflineRecording
    {
        public OfflineRecordingStatus Status { get; private set; } = new();
        public event EventHandler? Changed;

        public void Set(bool active)
        {
            Status = new OfflineRecordingStatus { Phase = active ? StreamRecordingPhase.Recording : StreamRecordingPhase.Idle };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ToggleAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<TimeSpan?> MarkAsync(CancellationToken cancellationToken = default) => Task.FromResult<TimeSpan?>(null);
    }
}