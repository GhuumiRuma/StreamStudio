using System.Text.Json;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Processes;

public sealed class HelperSweepTests
{
    private const string Tools = @"C:\Users\someone\AppData\Local\StreamStudio\tools";
    private const string Runtime = @"C:\Users\someone\AppData\Local\StreamStudio\runtime";
    private const string EnginePath = Tools + @"\obs\32.2.2\bin\64bit\StreamStudio.Engine.exe";
    private const string BrowserHelperPath = Tools + @"\obs\32.2.2\obs-plugins\64bit\obs-browser-page.exe";
    private const string StreamlabsObs = @"C:\Program Files\Streamlabs OBS\resources\app.asar.unpacked\node_modules\obs-studio-node\obs64.exe";
    private const string StreamlabsBrowserHelper = @"C:\Program Files\Streamlabs OBS\resources\app.asar.unpacked\node_modules\obs-studio-node\obs-browser-page.exe";
    private const string HerObs = @"C:\Program Files\obs-studio\bin\64bit\obs64.exe";

    private static readonly IReadOnlyList<string> OwnFolders = [Tools, Runtime];
    private static readonly DateTime Started = new(2026, 10, 9, 18, 1, 2, DateTimeKind.Utc);
    private static readonly MarkedProcess DeadApp = new("Stream Studio", 4000, Started.AddMinutes(-1), @"C:\Users\someone\AppData\Local\StreamStudio\current\StreamStudio.exe");

    [Fact]
    public void AHelperAnEarlierRunLeftBehindIsEnded()
    {
        var engine = new MarkedProcess("video engine", 5000, Started, EnginePath);
        var helper = new MarkedProcess("obs-browser-page.exe", 5001, Started.AddSeconds(3), BrowserHelperPath);
        var inspector = new FakeInspector(engine.ToIdentity(), helper.ToIdentity());

        var result = HelperSweep.Run(new HelperMarker(DeadApp, [engine, helper]), inspector, OwnFolders, TimeSpan.FromSeconds(1));

        Assert.Equal(HelperSweepOutcome.Swept, result.Outcome);
        Assert.Equal([engine, helper], result.Ended);
        Assert.Empty(result.CouldNotEnd);
        Assert.Equal([5000, 5001], inspector.Ended.Select(e => e.ProcessId));
    }

    [Fact]
    public void StreamlabsIsNeverTouchedEvenIfTheMarkerNamesItExactly()
    {
        // Even a marker that somehow lists Streamlabs' own OBS by its real id and start time can't get it ended:
        // it isn't in Stream Studio's folders.
        var streamlabs = new MarkedProcess("video engine", 56664, Started, StreamlabsObs);
        var streamlabsHelper = new MarkedProcess("obs-browser-page.exe", 56700, Started, StreamlabsBrowserHelper);
        var herObs = new MarkedProcess("OBS", 7000, Started, HerObs);
        var inspector = new FakeInspector(streamlabs.ToIdentity(), streamlabsHelper.ToIdentity(), herObs.ToIdentity());

        var result = HelperSweep.Run(new HelperMarker(DeadApp, [streamlabs, streamlabsHelper, herObs]), inspector, OwnFolders, TimeSpan.FromSeconds(1));

        Assert.Empty(result.Ended);
        Assert.Empty(inspector.Ended);
    }

    [Fact]
    public void AProgramWithTheSameNameInAnotherFolderIsNeverTouched()
    {
        // The id was reused by Streamlabs' browser helper, which even started at the same moment: the program differs.
        var recorded = new MarkedProcess("obs-browser-page.exe", 5001, Started, BrowserHelperPath);
        var inspector = new FakeInspector(new ProcessIdentity(5001, Started, StreamlabsBrowserHelper));

        var result = HelperSweep.Run(new HelperMarker(DeadApp, [recorded]), inspector, OwnFolders, TimeSpan.FromSeconds(1));

        Assert.Empty(result.Ended);
        Assert.Empty(inspector.Ended);
    }

    [Fact]
    public void AReusedProcessIdIsNeverTouched()
    {
        // Same id and even the same program, but it started at a different moment, so it's a newer process.
        var recorded = new MarkedProcess("FFmpeg", 6000, Started, Tools + @"\ffmpeg\7.1\ffmpeg.exe");
        var inspector = new FakeInspector(new ProcessIdentity(6000, Started.AddTicks(1), recorded.ExecutablePath));

        var result = HelperSweep.Run(new HelperMarker(DeadApp, [recorded]), inspector, OwnFolders, TimeSpan.FromSeconds(1));

        Assert.Empty(result.Ended);
        Assert.Empty(inspector.Ended);
    }

    [Theory]
    [InlineData(@"C:\Users\someone\AppData\Local\StreamStudio\tools-evil\ffmpeg.exe")]
    [InlineData(@"C:\Users\someone\AppData\Local\StreamStudio\tools\..\elsewhere\ffmpeg.exe")]
    [InlineData(@"C:\Users\someone\AppData\Local\StreamStudio\toolsffmpeg.exe")]
    [InlineData(@"C:\Users\someone\AppData\Local\StreamStudio\ffmpeg.exe")]
    [InlineData(@"D:\StreamStudio\tools\ffmpeg.exe")]
    [InlineData("")]
    public void LookalikeFoldersDontCountAsStreamStudios(string path)
    {
        var recorded = new MarkedProcess("FFmpeg", 6000, Started, path);
        var inspector = new FakeInspector(new ProcessIdentity(6000, Started, path));

        var result = HelperSweep.Run(new HelperMarker(DeadApp, [recorded]), inspector, OwnFolders, TimeSpan.FromSeconds(1));

        Assert.Empty(result.Ended);
        Assert.Empty(inspector.Ended);
    }

    [Fact]
    public void WhileTheCopyThatWroteTheMarkerIsStillRunningNothingIsTouched()
    {
        var app = new MarkedProcess("Stream Studio", 4000, Started, @"C:\Users\someone\AppData\Local\StreamStudio\current\StreamStudio.exe");
        var engine = new MarkedProcess("video engine", 5000, Started, EnginePath);
        var inspector = new FakeInspector(app.ToIdentity(), engine.ToIdentity());

        var result = HelperSweep.Run(new HelperMarker(app, [engine]), inspector, OwnFolders, TimeSpan.FromSeconds(1));

        Assert.Equal(HelperSweepOutcome.OwnerStillRunning, result.Outcome);
        Assert.Empty(inspector.Ended);
    }

    [Fact]
    public void ANewerProgramWithTheOldStreamStudiosIdDoesntBlockTheSweep()
    {
        var app = new MarkedProcess("Stream Studio", 4000, Started, @"C:\Users\someone\AppData\Local\StreamStudio\current\StreamStudio.exe");
        var engine = new MarkedProcess("video engine", 5000, Started, EnginePath);
        var inspector = new FakeInspector(new ProcessIdentity(4000, Started.AddHours(1), @"C:\Windows\notepad.exe"), engine.ToIdentity());

        var result = HelperSweep.Run(new HelperMarker(app, [engine]), inspector, OwnFolders, TimeSpan.FromSeconds(1));

        Assert.Equal(HelperSweepOutcome.Swept, result.Outcome);
        Assert.Equal([engine], result.Ended);
    }

    [Fact]
    public void HelpersThatAlreadyClosedAreSkipped()
    {
        var engine = new MarkedProcess("video engine", 5000, Started, EnginePath);
        var inspector = new FakeInspector();

        var result = HelperSweep.Run(new HelperMarker(DeadApp, [engine]), inspector, OwnFolders, TimeSpan.FromSeconds(1));

        Assert.Equal(HelperSweepOutcome.Swept, result.Outcome);
        Assert.Empty(result.Ended);
        Assert.Empty(result.CouldNotEnd);
        Assert.Empty(inspector.Ended);
    }

    [Fact]
    public void AHelperThatWontEndIsReported()
    {
        var engine = new MarkedProcess("video engine", 5000, Started, EnginePath);
        var inspector = new FakeInspector(engine.ToIdentity()) { RefuseToEnd = true };

        var result = HelperSweep.Run(new HelperMarker(DeadApp, [engine]), inspector, OwnFolders, TimeSpan.FromSeconds(1));

        Assert.Empty(result.Ended);
        Assert.Equal([engine], result.CouldNotEnd);
    }

    [Fact]
    public void NoMarkerMeansNothingToDo()
    {
        Assert.Equal(HelperSweepOutcome.NothingToDo, HelperSweep.Run(null, new FakeInspector(), OwnFolders, TimeSpan.Zero).Outcome);
        Assert.Equal(HelperSweepOutcome.NothingToDo, HelperSweep.Run(new HelperMarker(DeadApp, []), new FakeInspector(), OwnFolders, TimeSpan.Zero).Outcome);
    }

    [Fact]
    public void TheMarkerKeepsTheExactStartTime()
    {
        var precise = new DateTime(638_640_000_000_000_123, DateTimeKind.Utc);
        var marker = new HelperMarker(DeadApp, [new MarkedProcess("video engine", 5000, precise, EnginePath)]);

        var json = JsonSerializer.Serialize(marker, StudioJson.File);
        var back = JsonSerializer.Deserialize<HelperMarker>(json, StudioJson.File)!;

        Assert.True(back.Helpers[0].ToIdentity().IsSameProcessAs(new ProcessIdentity(5000, precise, EnginePath)));
        Assert.DoesNotContain("arguments", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheSameMomentWrittenWithoutATimeZoneStillMatches()
    {
        var utc = new ProcessIdentity(5000, Started, EnginePath);
        var unspecified = new ProcessIdentity(5000, DateTime.SpecifyKind(Started, DateTimeKind.Unspecified), EnginePath.ToUpperInvariant());

        Assert.True(utc.IsSameProcessAs(unspecified));
        Assert.False(utc.IsSameProcessAs(null));
    }

    [Theory]
    [InlineData(EnginePath, true)]
    [InlineData(Runtime + @"\helper.exe", true)]
    [InlineData(Tools, false)]
    [InlineData(StreamlabsObs, false)]
    [InlineData(HerObs, false)]
    public void OnlyProgramsInsideStreamStudiosFoldersCount(string path, bool expected)
    {
        Assert.Equal(expected, OwnFolders.Any(folder => ProcessIdentity.IsUnder(path, folder)));
    }

    private sealed class FakeInspector(params ProcessIdentity[] running) : IProcessInspector
    {
        private readonly Dictionary<int, ProcessIdentity> _running = running.ToDictionary(p => p.ProcessId);

        public List<ProcessIdentity> Ended { get; } = [];

        public bool RefuseToEnd { get; init; }

        public ProcessIdentity? Identify(int processId) => _running.GetValueOrDefault(processId);

        public bool TryEnd(ProcessIdentity expected, TimeSpan wait)
        {
            if (RefuseToEnd || !expected.IsSameProcessAs(Identify(expected.ProcessId)))
            {
                return false;
            }

            Ended.Add(expected);
            _running.Remove(expected.ProcessId);
            return true;
        }
    }
}
