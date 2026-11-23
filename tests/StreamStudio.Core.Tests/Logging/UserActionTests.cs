using StreamStudio.Core.Tests.Engine;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Tests.Logging;

public sealed class UserActionTests
{
    [Fact]
    public async Task ReportsASuccessWithoutAProblem()
    {
        var runner = new UserActionRunner(new CaptureLogger<UserActionRunner>());

        var result = await runner.RunAsync("soundboard", "play sound", _ => Task.CompletedTask);

        Assert.True(result.Succeeded);
        Assert.Null(result.Problem);
    }

    [Fact]
    public async Task TurnsAFailureIntoPlainWordsAndKeepsItInTheLog()
    {
        var logger = new CaptureLogger<UserActionRunner>();
        var runner = new UserActionRunner(logger);

        var result = await runner.RunAsync("soundboard", "play sound", _ => throw new InvalidOperationException("boom"));

        Assert.False(result.Succeeded);
        Assert.Equal(UserActionRunner.DefaultProblem, result.Problem);
        Assert.Contains("play sound", logger.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UsesTheWordsItWasGiven()
    {
        var runner = new UserActionRunner(new CaptureLogger<UserActionRunner>());

        var result = await runner.RunAsync("a", "b", _ => throw new IOException(), "Couldn't save that.");

        Assert.Equal("Couldn't save that.", result.Problem);
    }

    [Fact]
    public async Task ACancelledActionIsNotAProblem()
    {
        var runner = new UserActionRunner(new CaptureLogger<UserActionRunner>());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await runner.RunAsync("a", "b", ct => Task.FromCanceled(ct), cancellationToken: cts.Token);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task FireAndLogWritesAFailureInsteadOfLosingIt()
    {
        var logger = new CaptureLogger();
        var failing = Task.Run(() => throw new InvalidOperationException("late failure"));

        failing.FireAndLog(logger, "tidy up");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Contains("tidy up", logger.AllText, StringComparison.Ordinal);
    }
}
