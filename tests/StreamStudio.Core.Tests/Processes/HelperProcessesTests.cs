using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Processes;

/// <summary>
/// These start real, harmless programs: copies of Windows' ping.exe (pinging this PC) placed in a temporary Stream
/// Studio folder, standing in for FFmpeg, MediaMTX and the engine's helpers. Only processes a test started are ended.
/// </summary>
public sealed class HelperProcessesTests : IDisposable
{
    private static readonly TimeSpan Exit = TimeSpan.FromSeconds(10);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-helper-tests", Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly List<Process> _started = [];

    public HelperProcessesTests()
    {
        _paths = AppPaths.ForRoot(_root);
        Directory.CreateDirectory(_paths.ToolsDir);
        Directory.CreateDirectory(_paths.RuntimeDir);
    }

    [Fact]
    public void OwnFoldersIncludesOldToolAndRuntimeFoldersForUpdateCleanup()
    {
        var legacyRoot = Path.Combine(_root, "StreamStudio");
        var paths = new AppPaths(_paths.RoamingRoot, Path.Combine(_root, "StreamStudioData"), [legacyRoot]);

        using var helpers = new HelperProcesses(paths, NullLogger.Instance, Win32ProcessInspector.Instance, sweep: false);

        Assert.Contains(helpers.OwnFolders, folder => folder.EndsWith(Path.Combine("StreamStudioData", "tools"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(helpers.OwnFolders, folder => folder.EndsWith(Path.Combine("StreamStudioData", "runtime"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(helpers.OwnFolders, folder => folder.EndsWith(Path.Combine("StreamStudio", "tools"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(helpers.OwnFolders, folder => folder.EndsWith(Path.Combine("StreamStudio", "runtime"), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TrackedHelpersAreWrittenDownAndCloseWithStreamStudio()
    {
        var helpers = Create(sweep: false);
        var process = StartPing(InTools("ffmpeg.exe"));

        helpers.Track(process, "FFmpeg");

        // Windows may also start a console host (conhost.exe) for it, inside the same job.
        Assert.True(helpers.RunningCount >= 1);
        var marker = ReadMarker();
        Assert.Equal(Environment.ProcessId, marker.App!.ProcessId);
        var helper = Assert.Single(marker.Helpers, h => h.ProcessId == process.Id);
        Assert.Equal("FFmpeg", helper.Role);
        Assert.Equal("ffmpeg.exe", Path.GetFileName(helper.ExecutablePath), ignoreCase: true);
        Assert.Contains(helpers.OwnFolders, folder => ProcessIdentity.IsUnder(helper.ExecutablePath, folder));

        // However Stream Studio ends, its job closes, and that ends everything in it.
        helpers.Dispose();

        Assert.True(process.WaitForExit(Exit));
    }

    [Fact]
    public async Task EndAllEndsStragglersAndACleanQuitRemovesTheList()
    {
        using var helpers = Create(sweep: false);
        var process = StartPing(InTools("mediamtx.exe"));
        helpers.Track(process, "streaming relay (MediaMTX)");

        Assert.False(await helpers.WaitUntilAllClosedAsync(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken));
        Assert.False(helpers.CompleteQuit());
        Assert.True(File.Exists(helpers.MarkerPath));

        Assert.True(helpers.EndAll() >= 1);

        Assert.True(process.WaitForExit(Exit));
        Assert.True(await helpers.WaitUntilAllClosedAsync(Exit, TestContext.Current.CancellationToken));
        Assert.True(helpers.CompleteQuit());
        Assert.False(File.Exists(helpers.MarkerPath));
    }

    [Fact]
    public async Task ProgramsAHelperStartsAreCountedAndWrittenDownToo()
    {
        using var helpers = Create(sweep: false);
        var cmd = InTools("helper-host.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(cmd)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), cmd);
        var child = InTools("obs-browser-page.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), child);

        // It waits for a line before starting its own program, so that program is certainly started from inside the job.
        var parent = Start(cmd, waitForInput: true, "/d", "/c", "set /p go= & " + child + " -n 60 127.0.0.1");
        helpers.Track(parent, "video engine");
        await parent.StandardInput.WriteLineAsync("go");
        await parent.StandardInput.FlushAsync(TestContext.Current.CancellationToken);

        var deadline = Stopwatch.StartNew();
        var listed = false;
        while (!listed && deadline.Elapsed < Exit)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            helpers.Refresh();
            listed = ReadMarker().Helpers.Any(h => h.Role.Equals("obs-browser-page.exe", StringComparison.OrdinalIgnoreCase));
        }

        Assert.True(listed);
        HoldOnTo("obs-browser-page.exe");
        Assert.True(helpers.RunningCount >= 2);
        Assert.All(ReadMarker().Helpers, h => Assert.Contains(helpers.OwnFolders, folder => ProcessIdentity.IsUnder(h.ExecutablePath, folder)));

        Assert.True(helpers.EndAll() >= 2);
        Assert.True(parent.WaitForExit(Exit));
        Assert.True(await helpers.WaitUntilAllClosedAsync(Exit, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TheNextStartEndsOnlyItsOwnLeftovers()
    {
        var leftover = StartPing(InTools("obs-browser-page.exe"));
        var someoneElses = StartPing(Path.Combine(_root, "Streamlabs OBS", "obs-browser-page.exe"));
        var newerProcess = StartPing(InTools("ffmpeg.exe"));
        var deadApp = new MarkedProcess("Stream Studio", Environment.ProcessId, DateTime.UnixEpoch, @"C:\gone\StreamStudio.exe");
        var newer = Marked("FFmpeg", newerProcess);
        WriteMarker(new HelperMarker(deadApp,
        [
            Marked("obs-browser-page.exe", leftover),
            Marked("obs-browser-page.exe", someoneElses),
            newer with { StartTimeUtc = newer.StartTimeUtc.AddSeconds(-1) },
        ]));

        using var helpers = Create(sweep: true);

        Assert.Equal(HelperSweepOutcome.Swept, helpers.LastSweep!.Outcome);
        Assert.Equal([leftover.Id], helpers.LastSweep.Ended.Select(e => e.ProcessId));
        Assert.True(leftover.WaitForExit(Exit));
        Assert.False(someoneElses.HasExited);
        Assert.False(newerProcess.HasExited);
        Assert.False(File.Exists(helpers.MarkerPath));
    }

    [Fact]
    public void TheListIsLeftAloneWhileTheStreamStudioThatWroteItIsStillRunning()
    {
        var process = StartPing(InTools("ffmpeg.exe"));
        var me = Win32ProcessInspector.Instance.Identify(Environment.ProcessId)!;
        WriteMarker(new HelperMarker(MarkedProcess.From("Stream Studio", me), [Marked("FFmpeg", process)]));

        using var helpers = Create(sweep: true);

        Assert.Equal(HelperSweepOutcome.OwnerStillRunning, helpers.LastSweep!.Outcome);
        Assert.False(process.HasExited);
        Assert.True(File.Exists(helpers.MarkerPath));
    }

    [Fact]
    public void AHelperStartedWhileStreamStudioIsClosingIsEndedRightAway()
    {
        var helpers = Create(sweep: false);
        helpers.Dispose();
        var process = StartPing(InTools("ffmpeg.exe"));

        helpers.Track(process, "FFmpeg");

        Assert.True(process.WaitForExit(Exit));
    }

    [Fact]
    public void TheInspectorOnlyEndsTheExactProcessItWasGiven()
    {
        var process = StartPing(InTools("ffmpeg.exe"));
        var identity = Win32ProcessInspector.Instance.Identify(process.Id)!;
        Assert.Equal("ffmpeg.exe", Path.GetFileName(identity.ExecutablePath), ignoreCase: true);
        Assert.Equal(process.StartTime.ToUniversalTime(), identity.StartTimeUtc, TimeSpan.FromSeconds(1));

        Assert.False(Win32ProcessInspector.Instance.TryEnd(identity with { StartTimeUtc = identity.StartTimeUtc.AddMilliseconds(1) }, TimeSpan.FromSeconds(1)));
        Assert.False(Win32ProcessInspector.Instance.TryEnd(identity with { ExecutablePath = @"C:\Program Files\Streamlabs OBS\obs64.exe" }, TimeSpan.FromSeconds(1)));
        Assert.False(process.HasExited);

        Assert.True(Win32ProcessInspector.Instance.TryEnd(identity, Exit));
        Assert.True(process.HasExited);
        Assert.Null(Win32ProcessInspector.Instance.Identify(process.Id));
    }

    public void Dispose()
    {
        foreach (var process in _started)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                // Also when it already ended: this waits until Windows has fully finished ending it.
                process.WaitForExit(Exit);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }

            process.Dispose();
        }

        // A job counts a program as closed a moment before Windows lets go of its file, so deleting can briefly fail.
        for (var attempt = 1; Directory.Exists(_root); attempt++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 20)
                {
                    break;
                }

                Thread.Sleep(250);
            }
        }
    }

    /// <summary>Keeps hold of a program a helper started, so clean-up can wait until it has fully ended.</summary>
    private void HoldOnTo(string role)
    {
        var marked = ReadMarker().Helpers.First(h => h.Role.Equals(role, StringComparison.OrdinalIgnoreCase));
        var process = Process.GetProcessById(marked.ProcessId);
        _ = process.SafeHandle;

        // Checked after the handle is open, so it is certainly the program the list names, not a later one with its number.
        if (marked.ToIdentity().IsSameProcessAs(Win32ProcessInspector.Instance.Identify(marked.ProcessId)))
        {
            _started.Add(process);
        }
        else
        {
            process.Dispose();
        }
    }

    private HelperProcesses Create(bool sweep) =>
        new(_paths, NullLogger.Instance, Win32ProcessInspector.Instance, sweep);

    private string InTools(string fileName) => Path.Combine(_paths.ToolsDir, "test", fileName);

    private Process StartPing(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), path);
        return Start(path, waitForInput: false, "-n", "60", "127.0.0.1");
    }

    private Process Start(string path, bool waitForInput, params string[] arguments)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = waitForInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        var process = Process.Start(info)!;
        _started.Add(process);
        process.OutputDataReceived += static (_, _) => { };
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static MarkedProcess Marked(string role, Process process) =>
        MarkedProcess.From(role, Win32ProcessInspector.Instance.Identify(process.Id)!);

    private HelperMarker ReadMarker() =>
        JsonSerializer.Deserialize<HelperMarker>(File.ReadAllText(Path.Combine(_paths.RuntimeDir, HelperProcesses.MarkerFileName)), StudioJson.File)!;

    private void WriteMarker(HelperMarker marker) =>
        File.WriteAllText(Path.Combine(_paths.RuntimeDir, HelperProcesses.MarkerFileName), JsonSerializer.Serialize(marker, StudioJson.File));
}
