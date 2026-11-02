using StreamStudio.Core.Engine;

namespace StreamStudio.Core.Tests.Engine;

/// <summary>
/// Game capture's files are fetched before the engine starts (engines installed by 0.3 don't have them), without ever
/// holding a start up for long or delaying a restart after a crash.
/// </summary>
public sealed class EngineSupervisorGameCaptureTests
{
    private const string Starting = "Starting the video engine…";
    private const string GettingReady = "Getting game capture ready…";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FilesThatAreAlreadyThereDontChangeTheStart()
    {
        await using var harness = new EngineTestHarness();

        await harness.StartRunningAsync();

        Assert.Equal(1, harness.Tools.EnsureGameCaptureCalls);
        Assert.Equal([Starting, null], harness.StatusHistory.Select(s => s.Message));
    }

    [Fact]
    public async Task WaitsForAShortDownloadBeforeStarting()
    {
        var download = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool? allowedFullDownload = null;
        await using var harness = new EngineTestHarness();
        harness.Tools.OnEnsureGameCaptureFiles = (full, _) =>
        {
            allowedFullDownload = full;
            return download.Task;
        };

        await harness.StartAsync();
        await harness.WaitUntilAsync(() => harness.Supervisor.Status.Message == GettingReady, "the start to wait for game capture");
        Assert.Empty(harness.Launcher.Started);

        download.SetResult(true);
        await harness.WaitForRunningEngineAsync(1);

        // Never the whole 188 MB package without asking.
        Assert.False(allowedFullDownload);
        Assert.Equal([Starting, GettingReady, Starting, null], harness.StatusHistory.Select(s => s.Message));
    }

    [Fact]
    public async Task ASlowDownloadDoesntHoldTheEngineUpAndACrashDoesntWaitOrAskAgain()
    {
        var download = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var harness = new EngineTestHarness(EngineTestHarness.DefaultOptions with { GameCaptureWait = TimeSpan.FromMilliseconds(100) });
        harness.Tools.OnEnsureGameCaptureFiles = (_, _) => download.Task;

        await harness.StartRunningAsync();

        Assert.Contains(GettingReady, harness.StatusHistory.Select(s => s.Message));
        Assert.Contains(harness.Logger.Messages, m => m.StartsWith("Information: Starting the video engine before game capture's files finished downloading", StringComparison.Ordinal));
        var waits = harness.StatusHistory.Count(s => s.Message == GettingReady);

        harness.Launcher.Latest!.Crash();
        await harness.WaitForRunningEngineAsync(2);

        Assert.Equal(1, harness.Tools.EnsureGameCaptureCalls);
        Assert.Equal(waits, harness.StatusHistory.Count(s => s.Message == GettingReady));
        download.SetResult(true);
    }

    [Fact]
    public async Task FilesThatWereThereAreCheckedAgainOnTheNextStartButARestartNeverWaits()
    {
        await using var harness = new EngineTestHarness(EngineTestHarness.DefaultOptions with { GameCaptureWait = TimeSpan.FromMinutes(5) });
        await harness.StartRunningAsync();
        var download = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Tools.OnEnsureGameCaptureFiles = (_, _) => download.Task;

        harness.Launcher.Latest!.Crash();
        await harness.WaitForRunningEngineAsync(2);

        Assert.Equal(2, harness.Tools.EnsureGameCaptureCalls);
        Assert.DoesNotContain(GettingReady, harness.StatusHistory.Select(s => s.Message));
        download.SetResult(true);
    }

    [Fact]
    public async Task AFailedDownloadIsntTriedAgainOnEveryStart()
    {
        await using var harness = new EngineTestHarness(EngineTestHarness.DefaultOptions with { GameCaptureRetryAfter = TimeSpan.FromMinutes(10) });
        harness.Tools.OnEnsureGameCaptureFiles = (_, _) => Task.FromResult(false);
        await harness.StartRunningAsync();

        await (await harness.Supervisor.PauseAsync("Repairing the video engine…", Ct)).DisposeAsync();
        await harness.WaitForRunningEngineAsync(2);

        Assert.Equal(1, harness.Tools.EnsureGameCaptureCalls);
    }

    [Fact]
    public async Task AFailedDownloadIsTriedAgainOnceItsTimeHasCome()
    {
        await using var harness = new EngineTestHarness(EngineTestHarness.DefaultOptions with { GameCaptureRetryAfter = TimeSpan.Zero });
        harness.Tools.OnEnsureGameCaptureFiles = (_, _) => Task.FromResult(false);
        await harness.StartRunningAsync();

        await (await harness.Supervisor.PauseAsync("Repairing the video engine…", Ct)).DisposeAsync();
        await harness.WaitForRunningEngineAsync(2);

        Assert.Equal(2, harness.Tools.EnsureGameCaptureCalls);
    }

    [Fact]
    public async Task AProblemCheckingTheFilesDoesntStopTheEngine()
    {
        await using var harness = new EngineTestHarness();
        harness.Tools.OnEnsureGameCaptureFiles = (_, _) => throw new InvalidOperationException("The disk went away.");

        await harness.StartRunningAsync();

        Assert.Contains(harness.Logger.Messages, m => m.StartsWith("Warning: Couldn't check game capture's files.", StringComparison.Ordinal));
        Assert.DoesNotContain(GettingReady, harness.StatusHistory.Select(s => s.Message));
    }

    [Fact]
    public async Task ClosingWhileWaitingForTheFilesDoesntHang()
    {
        var harness = new EngineTestHarness(EngineTestHarness.DefaultOptions with { GameCaptureWait = TimeSpan.FromMinutes(5) });
        harness.Tools.OnEnsureGameCaptureFiles = (_, cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => false, TaskScheduler.Default);
        await harness.StartAsync();
        await harness.WaitUntilAsync(() => harness.Supervisor.Status.Message == GettingReady, "the start to wait for game capture");

        await harness.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }
}
