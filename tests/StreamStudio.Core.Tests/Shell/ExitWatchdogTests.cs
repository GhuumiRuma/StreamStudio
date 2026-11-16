using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

public sealed class ExitWatchdogTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task AQuitThatIsStillStuckWhenTimeRunsOutIsEnded()
    {
        var expired = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watchdog = new ExitWatchdog(limit => expired.TrySetResult(limit));

        watchdog.Arm(TimeSpan.FromMilliseconds(50));

        Assert.Equal(TimeSpan.FromMilliseconds(50), await expired.Task.WaitAsync(Patience, TestContext.Current.CancellationToken));
        Assert.True(watchdog.Fired);
    }

    [Fact]
    public async Task AQuitThatFinishesInTimeIsLeftAlone()
    {
        using var watchdog = new ExitWatchdog(_ => { });

        watchdog.Arm(TimeSpan.FromMilliseconds(300));
        watchdog.Disarm();
        await Task.Delay(TimeSpan.FromMilliseconds(800), TestContext.Current.CancellationToken);

        Assert.False(watchdog.Fired);
    }

    [Fact]
    public void ItSaysHowMuchTimeIsLeftOnlyWhileItCountsDown()
    {
        using var watchdog = new ExitWatchdog(_ => { });
        Assert.Null(watchdog.TimeLeft);

        watchdog.Arm(TimeSpan.FromMinutes(5));
        var left = watchdog.TimeLeft;
        Assert.NotNull(left);
        Assert.InRange(left.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));

        // ReelForge kept Stream Studio open, so the quit is off.
        watchdog.Disarm();
        Assert.Null(watchdog.TimeLeft);
    }

    [Fact]
    public async Task ArmingAgainOnlyEverBringsTheEndCloser()
    {
        var expired = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watchdog = new ExitWatchdog(limit => expired.TrySetResult(limit));

        watchdog.Arm(TimeSpan.FromMinutes(5));

        // Windows signs out during the quit, then something asks for more time: only the sooner end counts.
        watchdog.Arm(TimeSpan.FromMilliseconds(50));
        watchdog.Arm(TimeSpan.FromMinutes(5));

        Assert.Equal(TimeSpan.FromMilliseconds(50), await expired.Task.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AFailureWhileEndingNeverEscapesTheWatchdogsThread()
    {
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watchdog = new ExitWatchdog(_ =>
        {
            called.TrySetResult();
            throw new InvalidOperationException("The log couldn't be written.");
        });

        watchdog.Arm(TimeSpan.Zero);
        await called.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);

        // Escaping its thread would have crashed this test run (and, in the app, filed a crash report).
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        Assert.True(watchdog.Fired);
    }
}
