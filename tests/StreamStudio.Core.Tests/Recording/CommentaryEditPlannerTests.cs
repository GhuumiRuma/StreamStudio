using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Engine;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>Running FFmpeg and ffprobe to find the pauses in a commentary video, against made-up programs.</summary>
public sealed class CommentaryEditPlannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-commentary-" + Guid.NewGuid().ToString("N"));
    private readonly CaptureLogger<CommentaryEditPlanner> _log = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AppPaths Paths => AppPaths.ForRoot(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public async Task Pauses_are_found_from_ffmpegs_messages_in_the_whole_sound_without_a_voice_track()
    {
        var launcher = new FakeLauncher(
            new FakeRun(Output: """{"format":{"duration":"10.0"}}"""),
            new FakeRun(Output: "ignored", Errors: "[silencedetect] silence_start: 2\n[silencedetect] silence_end: 5 | silence_duration: 3\n"));

        var plan = await Planner(launcher).PlanAsync(Video(), new CommentaryEditOptions(), Ct);

        Assert.Null(plan.Problem);
        Assert.Equal(10, plan.Duration);
        Assert.NotNull(plan.Segments);
        Assert.True(plan.RemovedSeconds > 0);
        Assert.Equal("ffprobe.exe", Path.GetFileName(launcher.Processes[0].Program));
        Assert.Equal("ffmpeg.exe", Path.GetFileName(launcher.Processes[1].Program));
        Assert.Contains("0:a:0", launcher.Processes[1].Arguments);
        Assert.All(launcher.Processes, process => Assert.Equal(Paths.RuntimeDir, process.Folder));
    }

    [Fact]
    public async Task A_media_tool_that_fails_opens_the_video_uncut()
    {
        var launcher = new FakeLauncher(new FakeRun(ExitCode: 1, Errors: "Something about the file"));

        var plan = await Planner(launcher).PlanAsync(Video(), new CommentaryEditOptions(), Ct);

        Assert.Null(plan.Segments);
        Assert.Equal("The pauses couldn't be found, so the video opens without cuts.", plan.Problem);
        Assert.Contains(_log.Messages, m => m.StartsWith("Warning: Could not prepare the commentary cuts", StringComparison.Ordinal) && m.Contains("Media tool exited with 1.", StringComparison.Ordinal));
        Assert.DoesNotContain("Something about the file", _log.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_ends_the_tool_and_everything_it_started_and_waits_for_it_to_exit()
    {
        var launcher = new FakeLauncher(new FakeRun(Hang: true));
        using var cancel = new CancellationTokenSource();

        var planning = Planner(launcher).PlanAsync(Video(), new CommentaryEditOptions(), cancel.Token);
        var process = Assert.Single(launcher.Processes);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => planning);
        Assert.True(process.KilledTree);
        Assert.True(process.WaitedAfterKill);
    }

    [Fact]
    public async Task A_tool_that_cant_be_ended_after_cancelling_opens_the_video_uncut()
    {
        var launcher = new FakeLauncher(new FakeRun(Hang: true, KillFails: true));
        using var cancel = new CancellationTokenSource();

        var planning = Planner(launcher).PlanAsync(Video(), new CommentaryEditOptions(), cancel.Token);
        await cancel.CancelAsync();
        var plan = await planning;

        Assert.Equal("The pauses couldn't be found, so the video opens without cuts.", plan.Problem);
        Assert.Contains(_log.Messages, m => m.StartsWith("Warning: Could not prepare the commentary cuts", StringComparison.Ordinal) && m.Contains("Access is denied.", StringComparison.Ordinal));
    }

    private CommentaryEditPlanner Planner(FakeLauncher launcher) => new(new ToolPaths(), Paths, _log, launcher: launcher);

    private string Video()
    {
        Directory.CreateDirectory(_root);
        var video = Path.Combine(_root, "commentary.mp4");
        File.WriteAllText(video, "not really a video");
        return video;
    }

    private sealed class ToolPaths : IToolLocator
    {
        public string? MediaMtxPath => null;
        public string? FfmpegPath => @"C:\tools\ffmpeg.exe";
        public string? FfprobePath => @"C:\tools\ffprobe.exe";
        public bool IsReady => true;
        public event EventHandler? Changed { add { } remove { } }
    }

    internal sealed record FakeRun(string Output = "", string Errors = "", int ExitCode = 0, bool Hang = false, bool KillFails = false);

    /// <summary>Starts made-up programs, in order, as the test planned them.</summary>
    internal sealed class FakeLauncher(params FakeRun[] runs) : IProcessLauncher
    {
        private readonly Queue<FakeRun> _runs = new(runs);

        public List<FakeProcess> Processes { get; } = [];

        public IChildProcess Start(string fileName, IEnumerable<string> arguments, string workingDirectory)
        {
            var process = new FakeProcess(_runs.Dequeue(), fileName, [.. arguments], workingDirectory);
            Processes.Add(process);
            return process;
        }
    }

    internal sealed class FakeProcess(FakeRun run, string program, IReadOnlyList<string> arguments, string folder) : IChildProcess
    {
        private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _killed;

        public string Program { get; } = program;
        public IReadOnlyList<string> Arguments { get; } = arguments;
        public string Folder { get; } = folder;
        public bool KilledTree { get; private set; }
        public bool WaitedAfterKill { get; private set; }
        public int Id => 4242;
        public int ExitCode => run.ExitCode;
        public bool HasExited => _exited.Task.IsCompleted;
        public StreamReader StandardOutput { get; } = new(new MemoryStream(Encoding.UTF8.GetBytes(run.Output)));
        public StreamReader StandardError { get; } = new(new MemoryStream(Encoding.UTF8.GetBytes(run.Errors)));
        public StreamWriter StandardInput { get; } = new(new MemoryStream());
        public Process? InnerProcess => null;

        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            if (_killed) WaitedAfterKill = true;
            if (!run.Hang) _exited.TrySetResult();
            return _exited.Task.WaitAsync(cancellationToken);
        }

        public void Kill(bool entireProcessTree)
        {
            if (run.KillFails) throw new Win32Exception(5, "Access is denied.");
            _killed = true;
            KilledTree = entireProcessTree;
            _exited.TrySetResult();
        }

        public void Dispose()
        {
        }
    }
}
