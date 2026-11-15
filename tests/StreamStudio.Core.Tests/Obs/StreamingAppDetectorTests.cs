using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class StreamingAppDetectorTests
{
    [Theory]
    [InlineData("obs64.exe", @"C:\Program Files\obs-studio\bin\64bit\obs64.exe", StreamingAppKind.ObsStudio)]
    [InlineData("obs32.exe", @"D:\OBS\obs32.exe", StreamingAppKind.ObsStudio)]
    [InlineData("obs64.exe", @"C:\Program Files\Streamlabs Desktop\resources\app.asar.unpacked\node_modules\obs-studio-node\obs64.exe", StreamingAppKind.Streamlabs)]
    [InlineData("Streamlabs Desktop.exe", @"C:\Program Files\Streamlabs Desktop\Streamlabs Desktop.exe", StreamingAppKind.Streamlabs)]
    [InlineData("Streamlabs OBS.exe", null, StreamingAppKind.Streamlabs)]
    [InlineData("StreamStudio.exe", @"C:\StreamStudio\StreamStudio.exe", null)]
    [InlineData("StreamStudio.Engine.exe", null, null)]
    [InlineData("chrome.exe", null, null)]
    public void ClassifiesStreamingAppsWithoutCountingStreamStudio(string name, string? path, StreamingAppKind? expected) =>
        Assert.Equal(expected, StreamingAppDetector.Classify(name, path));

    [Fact]
    public void DetectHandlesAccessDeniedPaths()
    {
        var detector = new StreamingAppDetector(new FakeProcesses([new ProcessSnapshot("obs64.exe", null), new ProcessSnapshot("Streamlabs Desktop.exe", null)]));
        var status = detector.Detect();
        Assert.True(status.ObsStudioOpen);
        Assert.True(status.StreamlabsOpen);
    }

    [Fact]
    public void ALookAtTheRunningProgramsCountsForAFewSecondsSoRedrawingDoesNotRepeatIt()
    {
        var time = new FakeTimeProvider();
        var processes = new FakeProcesses([new ProcessSnapshot("obs64.exe", @"C:\Program Files\obs-studio\bin\64bit\obs64.exe")]);
        var detector = new StreamingAppDetector(processes, time);
        Assert.True(detector.Detect().ObsStudioOpen);

        // OBS closes; Go Live redraws every second.
        processes.Current = [];
        time.Advance(StreamingAppDetector.Fresh - TimeSpan.FromMilliseconds(1));
        Assert.True(detector.Detect().ObsStudioOpen);
        Assert.Equal(1, processes.Looks);

        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(detector.Detect().ObsStudioOpen);
        Assert.Equal(2, processes.Looks);
    }

    private sealed class FakeProcesses(IReadOnlyList<ProcessSnapshot> processes) : IProcessSnapshotProvider
    {
        public IReadOnlyList<ProcessSnapshot> Current { get; set; } = processes;

        public int Looks { get; private set; }

        public IReadOnlyList<ProcessSnapshot> Processes()
        {
            Looks++;
            return Current;
        }
    }
}
