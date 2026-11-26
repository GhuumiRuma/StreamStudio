using System.Diagnostics;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Tools;

/// <summary>The tools' quick checks (ffmpeg -version and the like), run for real with Windows' own command prompt.</summary>
public sealed class ToolProcessRunnerTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_check_returns_its_exit_code_and_everything_it_wrote_output_first()
    {
        var result = await new ProcessToolRunner().RunAsync(Cmd, ["/d", "/c", "echo out& echo err 1>&2& exit 3"], TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("out", result.Output, StringComparison.Ordinal);
        Assert.Contains("err", result.Output, StringComparison.Ordinal);
        Assert.True(result.Output.IndexOf("out", StringComparison.Ordinal) < result.Output.IndexOf("err", StringComparison.Ordinal), result.Output);
    }

    [Fact]
    public async Task A_check_that_takes_too_long_is_given_up_on_without_waiting_for_it()
    {
        var clock = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ProcessToolRunner().RunAsync(Cmd, ["/d", "/c", "ping -n 30 127.0.0.1 >nul"], TimeSpan.FromMilliseconds(300), Ct));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"It took {clock.Elapsed.TotalSeconds} s.");
    }
}
