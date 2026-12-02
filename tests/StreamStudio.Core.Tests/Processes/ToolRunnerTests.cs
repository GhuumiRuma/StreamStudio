using System.Diagnostics;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Tests.Recording;

namespace StreamStudio.Core.Tests.Processes;

/// <summary>
/// Running a helper program and waiting for it: for real with Windows' own command prompt where it starts in place (the
/// tools' quick checks), and against made-up programs for what happens when waiting is cancelled.
/// </summary>
public sealed class ToolRunnerTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_returns_its_exit_code_its_output_and_its_errors()
    {
        var result = await new ToolRunner().RunAsync(new ToolRun(Cmd, ["/d", "/c", "echo out& echo err 1>&2& exit 3"]) { Timeout = TimeSpan.FromSeconds(30), OnCancel = ToolCancel.Abandon }, Ct);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("out", result.Output.Trim());
        Assert.Equal("err", result.Errors.Trim());
    }

    [Fact]
    public async Task A_run_that_takes_too_long_is_given_up_on_without_waiting_for_it()
    {
        var clock = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ToolRunner().RunAsync(new ToolRun(Cmd, ["/d", "/c", "ping -n 30 127.0.0.1 >nul"]) { Timeout = TimeSpan.FromMilliseconds(300), OnCancel = ToolCancel.Abandon }, Ct));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"It took {clock.Elapsed.TotalSeconds} s.");
    }

    [Fact]
    public async Task An_abandoned_run_that_cant_be_ended_still_says_it_was_cancelled()
    {
        var launcher = new CommentaryEditPlannerTests.FakeLauncher(new CommentaryEditPlannerTests.FakeRun(Hang: true, KillFails: true));
        using var cancel = new CancellationTokenSource();

        var running = new ToolRunner(launcher: launcher).RunAsync(new ToolRun("tool.exe", []) { Folder = "work", OnCancel = ToolCancel.Abandon }, cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.False(Assert.Single(launcher.Processes).WaitedAfterKill);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancelled_run_is_ended_and_waited_for_and_keeps_the_callers_token(bool waitForOutput)
    {
        var launcher = new CommentaryEditPlannerTests.FakeLauncher(new CommentaryEditPlannerTests.FakeRun(Hang: true));
        using var cancel = new CancellationTokenSource();

        var running = new ToolRunner(launcher: launcher).RunAsync(new ToolRun("tool.exe", []) { Folder = "work", OnCancel = waitForOutput ? ToolCancel.WaitForOutput : ToolCancel.WaitForExit }, cancel.Token);
        await cancel.CancelAsync();

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Equal(cancel.Token, thrown.CancellationToken);
        var process = Assert.Single(launcher.Processes);
        Assert.True(process.KilledTree);
        Assert.True(process.WaitedAfterKill);
    }

    [Fact]
    public async Task A_run_that_waits_for_its_program_lets_a_failure_to_end_it_through()
    {
        var launcher = new CommentaryEditPlannerTests.FakeLauncher(new CommentaryEditPlannerTests.FakeRun(Hang: true, KillFails: true));
        using var cancel = new CancellationTokenSource();

        var running = new ToolRunner(launcher: launcher).RunAsync(new ToolRun("tool.exe", []) { Folder = "work", OnCancel = ToolCancel.WaitForExit }, cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => running);
    }
}