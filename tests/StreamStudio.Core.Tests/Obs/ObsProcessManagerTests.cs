#pragma warning disable CS0067
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.Obs;

/// <summary>OBS in the background: finding it, opening it in the tray, and closing it only gracefully and only when it's safe.</summary>
public sealed class ObsProcessManagerTests : IDisposable
{
    private const string Installed = @"C:\Program Files\obs-studio";
    private const string InstalledExe = @"C:\Program Files\obs-studio\bin\64bit\obs64.exe";
    private const string InstalledBin = @"C:\Program Files\obs-studio\bin\64bit";
    private const string Portable = @"E:\TestOBS";
    private const string PortableExe = @"E:\TestOBS\bin\64bit\obs64.exe";

    private readonly FakeObsHost _host = new();
    private readonly TestSettings _settings = new();
    private readonly TestRelay _relay = new();
    private readonly InMemoryObsOwnership _ownership = new();
    private readonly FakeObsLink _obs;
    private readonly ObsProcessManager _manager;

    public ObsProcessManagerTests()
    {
        ObsProcessManager.PollInterval = TimeSpan.FromMilliseconds(5);
        ObsProcessManager.CloseTimeout = TimeSpan.FromSeconds(10);
        ObsProcessManager.ReconnectTimeout = TimeSpan.FromSeconds(10);
        ObsProcessManager.BlockedGrace = TimeSpan.FromMilliseconds(20);
        ObsProcessManager.QuitStreamSettle = TimeSpan.FromMilliseconds(500);
        _host.Files.Add(InstalledExe);
        _obs = new FakeObsLink(_host);
        _manager = new ObsProcessManager(_host, _settings, _obs, _obs, _relay, TimeProvider.System, NullLogger<ObsProcessManager>.Instance, ownership: _ownership);
    }

    public void Dispose()
    {
        ObsProcessManager.PollInterval = TimeSpan.FromMilliseconds(500);
        ObsProcessManager.CloseTimeout = TimeSpan.FromSeconds(45);
        ObsProcessManager.ReconnectTimeout = TimeSpan.FromSeconds(90);
        ObsProcessManager.BlockedGrace = TimeSpan.FromSeconds(2);
        ObsProcessManager.QuitStreamSettle = TimeSpan.FromSeconds(2);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan QuitWait = TimeSpan.FromSeconds(10);

    [Fact]
    public void FindsObsInTheChosenFolderThenTheRegistryThenProgramFiles()
    {
        var found = _manager.Locate(out var problem);
        Assert.Null(problem);
        Assert.Equal(new ObsInstall(Installed, InstalledExe, false), found);
        Assert.Equal(InstalledBin, found!.WorkingDirectory);

        _host.RegistryThrows = true;
        Assert.Equal(Installed, _manager.Locate(out _)?.Folder);

        _host.RegistryThrows = false;
        _host.Files.Add(@"D:\Apps\OBS\bin\64bit\obs64.exe");
        _host.RegistryFolder = @"D:\Apps\OBS\";
        Assert.Equal(@"D:\Apps\OBS", _manager.Locate(out _)?.Folder);

        AddPortableObs();
        _settings.Current.Obs.ObsPath = Portable;
        Assert.Equal(new ObsInstall(Portable, PortableExe, true), _manager.Locate(out _));
        _settings.Current.Obs.ObsPath = PortableExe;
        Assert.Equal(new ObsInstall(Portable, PortableExe, true), _manager.Locate(out _));

        _settings.Current.Obs.ObsPath = @"F:\Nothing here";
        Assert.Null(_manager.Locate(out problem));
        Assert.Contains("no OBS in the folder chosen in Settings", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void RefreshSaysTheStatusChangedOnlyWhenItDidAndListenersSeeTheNewStatus()
    {
        var seen = new List<ObsProcessState>();
        _manager.StatusChanged += (sender, _) =>
        {
            Assert.Same(_manager, sender);
            seen.Add(_manager.Status.State);
        };

        _manager.Refresh();
        _manager.Refresh();
        _host.OpenedOutside(InstalledExe);
        _manager.Refresh();
        _manager.Refresh();

        Assert.Equal([ObsProcessState.NotRunning, ObsProcessState.Running], seen);
    }

    [Fact]
    public void AStatusListenerThatThrowsIsLoggedAndTheListenersAfterItAreSkipped()
    {
        var log = new CaptureLogger<ObsProcessManager>();
        var manager = new ObsProcessManager(_host, _settings, _obs, _obs, _relay, TimeProvider.System, log, ownership: _ownership);
        var later = 0;
        manager.StatusChanged += (_, _) => throw new InvalidOperationException("The page broke.");
        manager.StatusChanged += (_, _) => later++;

        var status = manager.Refresh();

        Assert.Equal(ObsProcessState.NotRunning, status.State);
        Assert.Equal(0, later);
        Assert.Contains(log.Messages, m => m.StartsWith("Debug: An OBS status listener failed.", StringComparison.Ordinal) && m.Contains("The page broke.", StringComparison.Ordinal));
    }

    [Fact]
    public void TestCopiesOfStreamStudioOnlyUseTheChosenObsAndNeverTheRealSettingsFolder()
    {
        Assert.Equal(@"C:\Users\test\AppData\Roaming\obs-studio", _manager.FindConfigFolder());

        _host.Environment[AppPaths.DataRootVariable] = @"C:\Temp\ss-dev";
        Assert.Null(_manager.Locate(out var problem));
        Assert.Contains("only uses the OBS folder chosen in Settings", problem, StringComparison.Ordinal);
        Assert.Null(_manager.FindConfigFolder());

        _settings.Current.Obs.ObsPath = Installed;
        Assert.NotNull(_manager.Locate(out _));
        Assert.Null(_manager.FindConfigFolder());

        AddPortableObs();
        _settings.Current.Obs.ObsPath = Portable;
        Assert.Equal(@"E:\TestOBS\config\obs-studio", _manager.FindConfigFolder());
    }

    [Fact]
    public async Task StartOpensObsInTheTrayFromItsOwnFolderAndOnlyOnce()
    {
        _host.Environment[ObsProcessManager.ExtraArgsVariable] = " --portable  --multi ";

        var result = await _manager.StartAsync(cancellationToken: Ct);

        Assert.True(result.Ok);
        Assert.Contains("tray", result.Message, StringComparison.Ordinal);
        var start = Assert.Single(_host.Starts);
        Assert.Equal(InstalledExe, start.Exe);
        Assert.Equal(InstalledBin, start.WorkingDirectory);
        Assert.Equal(["--minimize-to-tray", "--portable", "--multi"], start.Arguments);
        Assert.Equal(ObsProcessState.Running, _manager.Status.State);
        Assert.False(_manager.Status.WindowVisible);

        var again = await _manager.StartAsync(cancellationToken: Ct);
        Assert.True(again.Ok);
        Assert.Equal("OBS is already open.", again.Message);
        Assert.Single(_host.Starts);
    }

    [Fact]
    public async Task NeverOpensOrShowsObsOnAnotherComputer()
    {
        _settings.Current.Obs.Host = "192.168.1.20";

        Assert.False((await _manager.StartAsync(cancellationToken: Ct)).Ok);
        Assert.False((await _manager.ShowAsync(Ct)).Ok);
        Assert.False((await _manager.StartAndConnectAsync(Ct)).Ok);
        Assert.Contains("another computer", await _manager.WhyNotSafeToCloseAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(_host.Starts);
    }

    [Fact]
    public async Task LeavesObsAloneWhileTheBuiltInEngineIsUsedButStillFindsItsFilesForImporting()
    {
        _settings.Current.VideoEngine = VideoEngineKind.BuiltIn;

        foreach (var result in new[]
        {
            await _manager.StartAsync(cancellationToken: Ct),
            await _manager.StartAsync(minimized: false, Ct),
            await _manager.ShowAsync(Ct),
            await _manager.StartAndConnectAsync(Ct),
            await _manager.RestartAsync(Ct),
        })
        {
            Assert.False(result.Ok);
            Assert.Equal(ObsProcessManager.BuiltInEngineMessage, result.Message);
        }

        Assert.Empty(_host.Starts);
        Assert.Equal(ObsProcessState.NotRunning, _manager.Refresh().State);
        Assert.Equal(@"C:\Users\test\AppData\Roaming\obs-studio", _manager.FindConfigFolder());

        // Even when she opens OBS herself, Stream Studio never closes it, restarts it or changes its files.
        _host.OpenedOutside(InstalledExe);
        Assert.Equal(ObsProcessState.Running, _manager.Refresh().State);
        Assert.Equal(ObsProcessManager.BuiltInEngineMessage, await _manager.WhyNotSafeToCloseAsync(Ct));
        var workRan = false;
        var changed = await _manager.RunWithObsClosedAsync(_ => { workRan = true; return Task.FromResult("Changed."); }, cancellationToken: Ct);
        Assert.False(changed.Ok);
        Assert.False(workRan);
        Assert.False((await _manager.RestartAsync(Ct)).Ok);
        Assert.False((await _manager.ShowAsync(Ct)).Ok);
        Assert.Equal(0, _host.CloseRequests);
        Assert.Equal(0, _host.TrayClicks);
        Assert.Equal(0, _host.BroughtToFront);
        Assert.Empty(_host.Starts);
    }

    [Fact]
    public async Task StartAndConnectOpensObsAndWaitsUntilItIsConnected()
    {
        var result = await _manager.StartAndConnectAsync(Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("OBS is ready.", result.Message);
        Assert.True(_obs.IsConnected);
        Assert.Contains("--minimize-to-tray", Assert.Single(_host.Starts).Arguments);
        Assert.Null(_manager.Status.Activity);

        Assert.True((await _manager.StartAndConnectAsync(Ct)).Ok);
        Assert.Single(_host.Starts);
    }

    [Fact]
    public async Task StartAndConnectSaysSoWhenObsOpensButNeverConnects()
    {
        ObsProcessManager.ReconnectTimeout = TimeSpan.FromMilliseconds(150);
        _obs.AutoConnect = false;

        var result = await _manager.StartAndConnectAsync(Ct);

        Assert.False(result.Ok);
        Assert.Contains("hasn't connected to it yet", result.Message, StringComparison.Ordinal);
        Assert.Equal(ObsProcessState.Running, _manager.Status.State);
        Assert.Null(_manager.Status.Activity);
    }

    [Theory]
    [InlineData("relay", "Stop streaming first")]
    [InlineData("stream", "OBS is streaming")]
    [InlineData("record", "OBS is recording")]
    [InlineData("replay", "replay buffer")]
    [InlineData("virtualcam", "virtual camera")]
    public async Task NeverClosesObsWhileItIsBusy(string busy, string expected)
    {
        await StartRunningObsAsync();
        switch (busy)
        {
            case "relay": _relay.Status = RelayStatus.Initial with { Phase = RelayPhase.Live }; break;
            default: _obs.ActiveOutputs.Add(busy); break;
        }

        var restart = await _manager.RestartAsync(Ct);
        var workRan = false;
        var edit = await _manager.RunWithObsClosedAsync(_ => { workRan = true; return Task.FromResult("Saved."); }, cancellationToken: Ct);

        Assert.False(restart.Ok);
        Assert.Contains(expected, restart.Message, StringComparison.Ordinal);
        Assert.False(edit.Ok);
        Assert.False(workRan);
        Assert.Equal(0, _host.CloseRequests);
        Assert.Single(_host.Starts);
    }

    [Fact]
    public async Task NeverClosesObsItCannotCheckOrWhenTwoCopiesAreOpen()
    {
        await StartRunningObsAsync();
        _obs.AutoConnect = false;
        var notConnected = await _manager.RestartAsync(Ct);
        Assert.False(notConnected.Ok);
        Assert.Contains("isn't connected to OBS", notConnected.Message, StringComparison.Ordinal);

        _obs.AutoConnect = true;
        _obs.BatchFails = true;
        var cantCheck = await _manager.RestartAsync(Ct);
        Assert.False(cantCheck.Ok);
        Assert.Contains("couldn't check", cantCheck.Message, StringComparison.Ordinal);

        _obs.BatchFails = false;
        _host.ExtraCopy = true;
        var twoCopies = await _manager.RestartAsync(Ct);
        Assert.False(twoCopies.Ok);
        Assert.Contains("More than one copy of OBS", twoCopies.Message, StringComparison.Ordinal);

        Assert.Equal(0, _host.CloseRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartClosesObsTheNormalWayAndReopensItWhereItWas(bool onScreen)
    {
        await StartRunningObsAsync();
        _host.WindowVisible = onScreen;

        var result = await _manager.RestartAsync(Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(1, _host.CloseRequests);
        Assert.Equal(2, _host.Starts.Count);
        Assert.Equal(!onScreen, _host.Starts[1].Arguments.Contains("--minimize-to-tray"));
        Assert.True(_obs.IsConnected);
        Assert.Null(_manager.Status.Activity);
    }

    [Fact]
    public async Task ChangesFilesOnlyWhileObsIsClosedThenOpensItAgain()
    {
        await StartRunningObsAsync();
        bool? runningDuringWork = null;
        var steps = new List<string>();

        var result = await _manager.RunWithObsClosedAsync(
            _ =>
            {
                runningDuringWork = _host.RunningPid is not null;
                return Task.FromResult("Saved your quality settings.");
            },
            new SyncProgress(steps),
            Ct);

        Assert.True(result.Ok, result.Message);
        Assert.Equal("Saved your quality settings.", result.Message);
        Assert.False(runningDuringWork);
        Assert.Equal(1, _host.CloseRequests);
        Assert.Equal(2, _host.Starts.Count);
        Assert.NotNull(_host.RunningPid);
        Assert.Equal(["Closing OBS…", "Changing OBS's settings…", "Opening OBS again…", "Waiting for OBS to connect…"], steps);
    }

    [Fact]
    public async Task OpensObsAgainEvenWhenChangingItsFilesFails()
    {
        await StartRunningObsAsync();

        var result = await _manager.RunWithObsClosedAsync(_ => throw new IOException("basic.ini is in use by another program."), cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.Equal("basic.ini is in use by another program.", result.Message);
        Assert.Equal(2, _host.Starts.Count);
        Assert.NotNull(_host.RunningPid);
        Assert.True(_obs.IsConnected);
    }

    [Fact]
    public async Task ChangesNothingWhenObsDoesNotClose()
    {
        await StartRunningObsAsync();
        ObsProcessManager.CloseTimeout = TimeSpan.FromMilliseconds(150);
        _host.ClosesWhenAsked = false;
        var workRan = false;

        var result = await _manager.RunWithObsClosedAsync(_ => { workRan = true; return Task.FromResult("Saved."); }, cancellationToken: Ct);

        Assert.False(result.Ok);
        Assert.Contains("OBS hasn't closed", result.Message, StringComparison.Ordinal);
        Assert.False(workRan);
        Assert.Equal(1, _host.CloseRequests);
        Assert.Equal(1, _host.TrayClicks);
        Assert.Equal(0, _host.BroughtToFront);
        Assert.Single(_host.Starts);
        Assert.NotNull(_host.RunningPid);
    }

    [Fact]
    public async Task SaysWhichMessageObsIsShowingInsteadOfAskingItToClose()
    {
        await StartRunningObsAsync();
        _host.BlockingTitle = "Authentication Failure";
        var workRan = false;

        var result = await _manager.RunWithObsClosedAsync(_ => { workRan = true; return Task.FromResult("Saved."); }, cancellationToken: Ct);
        var restart = await _manager.RestartAsync(Ct);

        Assert.False(result.Ok);
        Assert.Equal("OBS is showing “Authentication Failure”, so it can't close yet. Click OK or close that window in OBS, then try again. Nothing was changed.", result.Message);
        Assert.False(restart.Ok);
        Assert.Equal(result.Message, restart.Message);
        Assert.False(workRan);
        Assert.Equal(0, _host.CloseRequests);
        Assert.Equal(FakeObsHost.DialogHandle, _host.LastBroughtToFront);
        Assert.Single(_host.Starts);
        Assert.NotNull(_host.RunningPid);
    }

    [Fact]
    public async Task ShowsObsWhenSomethingUnknownBlocksItFromClosing()
    {
        await StartRunningObsAsync();
        _host.BlockingTitle = string.Empty;

        var result = await _manager.RestartAsync(Ct);

        Assert.False(result.Ok);
        Assert.Contains("OBS has a window open that's waiting for you", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, _host.CloseRequests);
        Assert.Equal(1, _host.TrayClicks);
        Assert.Single(_host.Starts);
    }

    [Fact]
    public async Task StopsWaitingWhenObsShowsAMessageJustAsItIsAskedToClose()
    {
        await StartRunningObsAsync();
        _host.MessageOnClose = "Authentication Failure";
        var started = DateTimeOffset.UtcNow;

        var result = await _manager.RestartAsync(Ct);

        Assert.False(result.Ok);
        Assert.StartsWith("OBS is showing “Authentication Failure”", result.Message, StringComparison.Ordinal);
        Assert.True(DateTimeOffset.UtcNow - started < ObsProcessManager.CloseTimeout);
        Assert.Equal(1, _host.CloseRequests);
        Assert.Single(_host.Starts);
        Assert.NotNull(_host.RunningPid);
    }

    [Fact]
    public async Task ChangesFilesStraightAwayWhenObsIsClosedAndLeavesItClosed()
    {
        var result = await _manager.RunWithObsClosedAsync(_ => Task.FromResult("Fixed the sign-in popup."), cancellationToken: Ct);

        Assert.True(result.Ok);
        Assert.Equal("Fixed the sign-in popup.", result.Message);
        Assert.Empty(_host.Starts);
        Assert.Equal(0, _host.CloseRequests);
    }

    [Fact]
    public async Task ShowBringsObsBackFromTheTrayOrOpensItOnScreen()
    {
        var opened = await _manager.ShowAsync(Ct);
        Assert.True(opened.Ok);
        Assert.DoesNotContain("--minimize-to-tray", Assert.Single(_host.Starts).Arguments);

        _host.WindowVisible = false;
        var shown = await _manager.ShowAsync(Ct);

        Assert.True(shown.Ok, shown.Message);
        Assert.Equal(1, _host.TrayClicks);
        Assert.Equal(1, _host.BroughtToFront);
        Assert.True(_manager.Status.WindowVisible);
        Assert.Single(_host.Starts);
    }

    [Fact]
    public async Task WatchingNoticesObsClosedOrOpenedOutsideStreamStudioOnlyWhileAPageWatchesAndCanBeSeen()
    {
        var time = new FakeTimeProvider();
        var visibility = new TestVisibility();
        var manager = new ObsProcessManager(_host, _settings, _obs, _obs, _relay, time, NullLogger<ObsProcessManager>.Instance, visibility);
        Assert.True((await manager.StartAsync(cancellationToken: Ct)).Ok);
        var changes = 0;
        manager.StatusChanged += (_, _) => changes++;

        _host.ClosedOutside();
        time.Advance(ObsProcessManager.WatchInterval * 2);
        Assert.Equal(ObsProcessState.Running, manager.Status.State);
        Assert.Equal(0, changes);

        var page = manager.Watch();
        var otherPage = manager.Watch();
        time.Advance(ObsProcessManager.WatchInterval);
        Assert.Equal(ObsProcessState.NotRunning, manager.Status.State);
        Assert.Equal(1, changes);

        // Stream Studio is minimized: nobody sees the page, so nothing is checked until it's back on screen.
        visibility.SetVisible(false);
        _host.OpenedOutside(InstalledExe);
        time.Advance(ObsProcessManager.WatchInterval * 3);
        Assert.Equal(ObsProcessState.NotRunning, manager.Status.State);

        visibility.SetVisible(true);
        time.Advance(ObsProcessManager.WatchInterval);
        Assert.Equal(ObsProcessState.Running, manager.Status.State);
        Assert.True(manager.Status.WindowVisible);
        Assert.Equal(2, changes);

        page.Dispose();
        page.Dispose();
        _host.ClosedOutside();
        time.Advance(ObsProcessManager.WatchInterval);
        Assert.Equal(ObsProcessState.NotRunning, manager.Status.State);

        otherPage.Dispose();
        _host.OpenedOutside(InstalledExe);
        time.Advance(ObsProcessManager.WatchInterval * 3);
        Assert.Equal(ObsProcessState.NotRunning, manager.Status.State);
        Assert.Equal(3, changes);
        Assert.Single(_host.Starts);
    }

    [Fact]
    public async Task QuittingClosesTheObsStreamStudioOpenedTheNormalWay()
    {
        await StartRunningObsAsync();
        Assert.Equal(_host.RunningPid, _ownership.Owned?.ProcessId);
        Assert.Equal(InstalledExe, _ownership.Owned?.ExecutablePath);

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.Closed, result.Outcome);
        Assert.Null(result.Message);
        Assert.Equal(1, _host.CloseRequests);
        Assert.Null(_host.RunningPid);
        Assert.Null(_ownership.Owned);
    }

    [Fact]
    public async Task QuittingNeverTouchesAnObsSheOpenedHerselfEvenAfterStreamStudioRestartedIt()
    {
        _host.OpenedOutside(InstalledExe);
        Assert.True((await _manager.RestartAsync(Ct)).Ok);
        Assert.True((await _manager.RunWithObsClosedAsync(_ => Task.FromResult("Saved."), cancellationToken: Ct)).Ok);
        Assert.Null(_ownership.Owned);

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.NothingToClose, result.Outcome);
        Assert.Equal(2, _host.CloseRequests);
        Assert.NotNull(_host.RunningPid);
    }

    [Fact]
    public async Task RestartingOrFixingTheObsStreamStudioOpenedKeepsItStreamStudios()
    {
        await StartRunningObsAsync();
        Assert.True((await _manager.RestartAsync(Ct)).Ok);
        Assert.True((await _manager.RunWithObsClosedAsync(_ => Task.FromResult("Saved."), cancellationToken: Ct)).Ok);
        Assert.Equal(3, _host.Starts.Count);
        Assert.Equal(_host.RunningPid, _ownership.Owned?.ProcessId);

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.Closed, result.Outcome);
        Assert.Null(_host.RunningPid);
    }

    [Fact]
    public async Task QuittingLeavesObsAloneOnceItsProcessIdBelongsToAnotherOne()
    {
        await StartRunningObsAsync();
        _host.ReopenedOutsideWithTheSameProcessId();

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.NothingToClose, result.Outcome);
        Assert.Equal(0, _host.CloseRequests);
        Assert.NotNull(_host.RunningPid);
        Assert.Null(_ownership.Owned);
    }

    [Fact]
    public async Task QuittingNeverClosesAnotherProgramsCopyOfObs()
    {
        await StartRunningObsAsync();
        // Same process id and start, but Streamlabs' own copy of OBS: a different program, so never Stream Studio's.
        _ownership.Remember(_ownership.Owned! with { ExecutablePath = @"C:\Program Files\Streamlabs OBS\resources\app.asar.unpacked\node_modules\obs-studio-node\obs64.exe" });

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.NothingToClose, result.Outcome);
        Assert.Equal(0, _host.CloseRequests);
        Assert.NotNull(_host.RunningPid);
        Assert.Null(_ownership.Owned);
    }

    [Theory]
    [InlineData("stream", "OBS is still streaming, so Stream Studio left it open. Stop streaming in OBS, then close OBS.")]
    [InlineData("record", "OBS is still recording, so Stream Studio left it open. Stop recording in OBS, then close OBS.")]
    [InlineData("replay", "OBS's replay buffer is still on, so Stream Studio left OBS open. Stop it in OBS, then close OBS.")]
    [InlineData("virtualcam", "OBS's virtual camera is still on, so Stream Studio left OBS open. Turn it off in OBS, then close OBS.")]
    [InlineData("not connected", "Stream Studio couldn't check whether OBS is streaming or recording, so it left OBS open. Close OBS yourself when you're done with it.")]
    [InlineData("no answer", "Stream Studio couldn't check whether OBS is streaming or recording, so it left OBS open. Close OBS yourself when you're done with it.")]
    public async Task QuittingLeavesABusyObsOpenAndSaysWhy(string busy, string expected)
    {
        await StartRunningObsAsync();
        switch (busy)
        {
            case "not connected": _obs.AutoConnect = false; break;
            case "no answer": _obs.BatchFails = true; break;
            default: _obs.ActiveOutputs.Add(busy); break;
        }

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.LeftOpen, result.Outcome);
        Assert.Equal(expected, result.Message);
        Assert.Equal(0, _host.CloseRequests);
        Assert.NotNull(_host.RunningPid);
        Assert.Equal(_host.RunningPid, _ownership.Owned?.ProcessId);
    }

    [Fact]
    public async Task QuittingGivesAStreamThatIsStoppingAMomentToFinish()
    {
        await StartRunningObsAsync();
        _obs.ActiveOutputs.Add("stream");
        _obs.StreamStopsAfterChecks = 2;

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.Closed, result.Outcome);
        Assert.Equal(1, _host.CloseRequests);
    }

    [Fact]
    public async Task QuittingLeavesObsOpenWhileItShowsAMessageAndBringsTheMessageForward()
    {
        await StartRunningObsAsync();
        _host.BlockingTitle = "Authentication Failure";

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.LeftOpen, result.Outcome);
        Assert.Equal("OBS is showing “Authentication Failure”, so Stream Studio left it open. Answer it in OBS, then close OBS.", result.Message);
        Assert.Equal(0, _host.CloseRequests);
        Assert.Equal(FakeObsHost.DialogHandle, _host.LastBroughtToFront);
        Assert.NotNull(_host.RunningPid);

        _host.BlockingTitle = string.Empty;
        var unknown = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);
        Assert.Equal("OBS has a window open that's waiting for you, so Stream Studio left it open. Answer it in OBS, then close OBS.", unknown.Message);
        Assert.Equal(1, _host.TrayClicks);
        Assert.Equal(0, _host.CloseRequests);
    }

    [Fact]
    public async Task QuittingStopsWaitingWhenObsShowsAMessageJustAsItIsAskedToClose()
    {
        await StartRunningObsAsync();
        _host.MessageOnClose = "Authentication Failure";

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.LeftOpen, result.Outcome);
        Assert.StartsWith("OBS is showing “Authentication Failure”, so Stream Studio left it open.", result.Message, StringComparison.Ordinal);
        Assert.Equal(1, _host.CloseRequests);
        Assert.NotNull(_host.RunningPid);
    }

    [Fact]
    public async Task QuittingNeverWaitsLongerThanItsTimeAndNeverForcesObs()
    {
        await StartRunningObsAsync();
        _host.ClosesWhenAsked = false;
        var started = DateTimeOffset.UtcNow;

        var result = await _manager.CloseOwnedForQuitAsync(TimeSpan.FromMilliseconds(200), Ct);

        Assert.Equal(ObsQuitOutcome.StillClosing, result.Outcome);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(5));
        Assert.Equal(1, _host.CloseRequests);
        Assert.NotNull(_host.RunningPid);
        Assert.Equal(_host.RunningPid, _ownership.Owned?.ProcessId);
    }

    [Theory]
    [InlineData("setting off")]
    [InlineData("other computer")]
    [InlineData("built-in engine")]
    public async Task QuittingLeavesObsOpenWhenItIsNotStreamStudiosToClose(string why)
    {
        await StartRunningObsAsync();
        switch (why)
        {
            case "setting off": _settings.Current.Obs.CloseObsOnQuit = false; break;
            case "other computer": _settings.Current.Obs.Host = "192.168.1.20"; break;
            default: _settings.Current.VideoEngine = VideoEngineKind.BuiltIn; break;
        }

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.NothingToClose, result.Outcome);
        Assert.Equal(0, _host.CloseRequests);
        Assert.NotNull(_host.RunningPid);
        Assert.NotNull(_ownership.Owned);
    }

    [Fact]
    public async Task QuittingLeavesAnObsThatIsStillLoadingOpen()
    {
        Assert.True((await _manager.StartAsync(cancellationToken: Ct)).Ok);
        _host.NoWindowYet = true;

        var result = await _manager.CloseOwnedForQuitAsync(QuitWait, Ct);

        Assert.Equal(ObsQuitOutcome.LeftOpen, result.Outcome);
        Assert.Equal("OBS was still starting, so Stream Studio left it open. Close OBS yourself once it has opened.", result.Message);
        Assert.Equal(0, _host.CloseRequests);
    }

    [Fact]
    public async Task QuittingLeavesObsOpenWhileStreamStudioIsStillChangingIt()
    {
        await StartRunningObsAsync();
        var working = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixing = _manager.RunWithObsClosedAsync(_ => { working.TrySetResult(); return finish.Task; }, cancellationToken: Ct);
        await working.Task.WaitAsync(Ct);

        var result = await _manager.CloseOwnedForQuitAsync(TimeSpan.FromMilliseconds(50), Ct);
        finish.SetResult("Saved.");
        Assert.True((await fixing).Ok);

        Assert.Equal(ObsQuitOutcome.LeftOpen, result.Outcome);
        Assert.Equal("Stream Studio was still changing OBS, so it left OBS open. Close OBS yourself once it's done.", result.Message);
        Assert.NotNull(_host.RunningPid);
        Assert.Equal(_host.RunningPid, _ownership.Owned?.ProcessId);
    }

    private async Task StartRunningObsAsync()
    {
        var started = await _manager.StartAndConnectAsync(Ct);
        Assert.True(started.Ok, started.Message);
    }

    private void AddPortableObs()
    {
        _host.Files.Add(PortableExe);
        _host.Files.Add(Path.Combine(Portable, "portable_mode.txt"));
    }

    private sealed class SyncProgress(List<string> steps) : IProgress<string>
    {
        public void Report(string value)
        {
            lock (steps) steps.Add(value);
        }
    }

    /// <summary>A pretend Windows: files, the registry, one OBS process and its window. There is deliberately no way to kill it.</summary>
    private sealed class FakeObsHost : IObsProcessHost
    {
        private static readonly DateTime FirstStart = new(2025, 10, 9, 18, 0, 0, DateTimeKind.Utc);
        private readonly Dictionary<int, DateTime> _startTimes = [];
        private int _nextPid = 4000;

        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

        public string? RegistryFolder { get; set; }

        public bool RegistryThrows { get; set; }

        public string ProgramFilesFolder => @"C:\Program Files";

        public string AppDataFolder => @"C:\Users\test\AppData\Roaming";

        public List<(string Exe, string WorkingDirectory, IReadOnlyList<string> Arguments)> Starts { get; } = [];

        public int? RunningPid { get; private set; }

        public string? RunningExe { get; private set; }

        public bool WindowVisible { get; set; }

        public bool ExtraCopy { get; set; }

        public bool ClosesWhenAsked { get; set; } = true;

        public int CloseRequests { get; private set; }

        public int BroughtToFront { get; private set; }

        public nint? LastBroughtToFront { get; private set; }

        public int TrayClicks { get; private set; }

        public const nint DialogHandle = 43;

        /// <summary>The title of a message OBS is showing that blocks it (empty: blocked by a window that can't be found).</summary>
        public string? BlockingTitle { get; set; }

        /// <summary>A message OBS shows just as it's asked to close, so it ignores the request.</summary>
        public string? MessageOnClose { get; set; }

        public string? ReadRegistryInstallFolder() => RegistryThrows ? throw new UnauthorizedAccessException("No access to the registry.") : RegistryFolder;

        public bool FileExists(string path) => Files.Contains(path);

        public string? GetEnvironmentVariable(string name) => Environment.GetValueOrDefault(name);

        public IReadOnlyList<int> FindProcesses(string exePath) =>
            RunningPid is { } pid && string.Equals(exePath, RunningExe, StringComparison.OrdinalIgnoreCase)
                ? ExtraCopy ? [pid, pid + 1] : [pid]
                : [];

        public int Start(string exePath, string workingDirectory, IReadOnlyList<string> arguments)
        {
            Assert.Null(RunningPid);
            Starts.Add((exePath, workingDirectory, arguments.ToArray()));
            RunningPid = ++_nextPid;
            RunningExe = exePath;
            _startTimes[RunningPid.Value] = FirstStart.AddSeconds(RunningPid.Value);
            WindowVisible = !arguments.Contains("--minimize-to-tray");
            return RunningPid.Value;
        }

        public bool IsRunning(int processId) => RunningPid == processId;

        public ProcessIdentity? Identify(int processId) =>
            RunningPid == processId && RunningExe is { } exe ? new ProcessIdentity(processId, _startTimes[processId], exe) : null;

        /// <summary>OBS is open but hasn't made its window yet (it's still loading).</summary>
        public bool NoWindowYet { get; set; }

        /// <summary>She closes OBS herself (or it crashes), without Stream Studio.</summary>
        public void ClosedOutside()
        {
            RunningPid = null;
            WindowVisible = false;
        }

        /// <summary>She opens OBS herself, from the Start menu.</summary>
        public void OpenedOutside(string exePath)
        {
            Assert.Null(RunningPid);
            RunningPid = ++_nextPid;
            RunningExe = exePath;
            _startTimes[RunningPid.Value] = FirstStart.AddSeconds(RunningPid.Value);
            WindowVisible = true;
        }

        /// <summary>OBS closed, and Windows gave its process id to an OBS she then opened herself.</summary>
        public void ReopenedOutsideWithTheSameProcessId()
        {
            var pid = RunningPid ?? throw new InvalidOperationException("OBS isn't open.");
            _startTimes[pid] = _startTimes[pid].AddMinutes(5);
            WindowVisible = true;
        }

        public ObsWindow? FindMainWindow(int processId) =>
            RunningPid == processId && !NoWindowYet ? new ObsWindow(42, processId, "OBS 29.1.3 - Profile: Untitled - Scenes: Untitled", WindowVisible, false) : null;

        public bool BringToFront(ObsWindow window)
        {
            BroughtToFront++;
            LastBroughtToFront = window.Handle;
            if (window.Handle != DialogHandle) WindowVisible = true;
            return true;
        }

        public bool ClickTrayIcon(int processId)
        {
            if (RunningPid != processId) return false;
            TrayClicks++;
            WindowVisible = true;
            return true;
        }

        public bool RequestClose(ObsWindow window)
        {
            CloseRequests++;
            if (MessageOnClose is { } message)
            {
                BlockingTitle = message;
                return true;
            }

            if (ClosesWhenAsked && BlockingTitle is null && RunningPid == window.ProcessId)
            {
                RunningPid = null;
                WindowVisible = false;
            }

            return true;
        }

        public ObsWindow? FindBlockingWindow(ObsWindow mainWindow) => BlockingTitle switch
        {
            null => null,
            "" => mainWindow,
            var title => new ObsWindow(DialogHandle, mainWindow.ProcessId, title, true, false),
        };
    }

    /// <summary>The connection to the pretend OBS: connected whenever it runs (like the background auto-connect).</summary>
    private sealed class FakeObsLink(FakeObsHost host) : IObsConnection, IObsController
    {
        private bool _dropped;
        private int? _droppedPid;

        public bool AutoConnect { get; set; } = true;

        public bool BatchFails { get; set; }

        /// <summary>OBS's stream is stopping: it still says it's streaming for this many more checks.</summary>
        public int? StreamStopsAfterChecks { get; set; }

        public HashSet<string> ActiveOutputs { get; } = new(StringComparer.Ordinal);

        public bool IsConnected => AutoConnect && host.RunningPid is { } pid && !(_dropped && _droppedPid == pid);

        public ObsCapabilities Capabilities => ObsCapabilities.None;

        public ObsStatus Status => ObsStatus.Disconnected;

        public bool HasBackup => false;

        public event EventHandler<ObsEvent>? EventReceived;

        public event EventHandler? Connected;

        public event EventHandler? Disconnected;

        public event EventHandler? StatusChanged;

        public Task<IReadOnlyList<ObsBatchResult>> RequestBatchAsync(IReadOnlyList<ObsBatchRequest> requests, bool haltOnFailure = false, CancellationToken cancellationToken = default)
        {
            if (BatchFails) throw new TimeoutException("OBS didn't answer.");
            if (StreamStopsAfterChecks is { } left)
            {
                if (left <= 0) ActiveOutputs.Remove("stream");
                StreamStopsAfterChecks = left - 1;
            }

            IReadOnlyList<ObsBatchResult> results = requests.Select(request => new ObsBatchResult(
                request.RequestType, true, 100, null, JsonSerializer.SerializeToElement(new { outputActive = ActiveOutputs.Contains(Output(request.RequestType)) }))).ToArray();
            return Task.FromResult(results);
        }

        private static string Output(string requestType) => requestType switch
        {
            "GetStreamStatus" => "stream",
            "GetRecordStatus" => "record",
            "GetReplayBufferStatus" => "replay",
            "GetVirtualCamStatus" => "virtualcam",
            _ => requestType,
        };

        public Task DisconnectAsync()
        {
            _dropped = true;
            _droppedPid = host.RunningPid;
            return Task.CompletedTask;
        }

        public Task ConnectQuietlyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<JsonElement> RequestAsync(string requestType, JsonObject? requestData = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IDisposable LeaseEvents(int eventSubscriptions) => throw new NotSupportedException();

        public Task<ObsStatus> ConnectAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ObsStatus> TestConnectionAsync(string host, int port, string? password, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task StartStreamingAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task StopStreamingAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ObsSetupResult> SetUpAsync(ObsSetupOptions options, IProgress<ObsSetupStep>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> RestoreBackupAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RefreshAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
