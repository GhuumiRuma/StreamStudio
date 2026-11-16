using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

public sealed class QuitDecisionTests
{
    // SingleInstanceHandoff.DefaultWait in the app: how long an update or uninstall waits for Stream Studio to close.
    private static readonly TimeSpan SingleInstanceInstallerWait = TimeSpan.FromSeconds(12);

    [Theory]
    [InlineData(CloseWindowAction.Ask, false, CloseButtonStep.AskQuitOrTray)]
    [InlineData(CloseWindowAction.Ask, true, CloseButtonStep.AskLive)]
    [InlineData(CloseWindowAction.Quit, false, CloseButtonStep.Quit)]
    [InlineData(CloseWindowAction.Quit, true, CloseButtonStep.AskLive)]
    [InlineData(CloseWindowAction.Tray, false, CloseButtonStep.HideToTray)]
    [InlineData(CloseWindowAction.Tray, true, CloseButtonStep.HideToTray)]
    public void TheXButtonQuitsHidesOrAsks(CloseWindowAction setting, bool live, CloseButtonStep expected)
    {
        Assert.Equal(expected, CloseButtonPolicy.Decide(setting, live));
    }

    [Theory]
    [InlineData(CloseButtonAnswer.Quit, true, CloseWindowAction.Quit)]
    [InlineData(CloseButtonAnswer.KeepInTray, true, CloseWindowAction.Tray)]
    [InlineData(CloseButtonAnswer.Quit, false, null)]
    [InlineData(CloseButtonAnswer.KeepInTray, false, null)]
    [InlineData(CloseButtonAnswer.Cancel, true, null)]
    public void TheOneTimeQuestionIsRememberedOnlyWhenTicked(CloseButtonAnswer answer, bool remember, CloseWindowAction? expected)
    {
        Assert.Equal(expected, CloseButtonPolicy.ToRemember(CloseButtonStep.AskQuitOrTray, answer, remember));
    }

    [Theory]
    [InlineData(CloseButtonAnswer.Quit)]
    [InlineData(CloseButtonAnswer.KeepInTray)]
    [InlineData(CloseButtonAnswer.Cancel)]
    public void TheLiveQuestionNeverChangesTheSetting(CloseButtonAnswer answer)
    {
        Assert.Null(CloseButtonPolicy.ToRemember(CloseButtonStep.AskLive, answer, remember: true));
    }

    [Fact]
    public void AnUnknownSettingAsksRatherThanQuitting()
    {
        Assert.Equal(CloseButtonStep.AskQuitOrTray, CloseButtonPolicy.Decide((CloseWindowAction)42, live: false));
        Assert.Equal(CloseButtonStep.AskLive, CloseButtonPolicy.Decide((CloseWindowAction)42, live: true));
    }

    [Fact]
    public void ARelaunchOpensNormallyOnceTheClosingCopyHasGone()
    {
        var waits = 0;
        var outcome = RelaunchWait.Run(
            _ => ++waits == 1 ? SingleInstanceSignal.TimedOut : SingleInstanceSignal.Acquired,
            otherCopyIsClosing: () => true,
            askToKeepWaiting: () => true,
            TimeSpan.FromSeconds(15));

        Assert.Equal(RelaunchOutcome.OpenHere, outcome);
        Assert.Equal(2, waits);
    }

    [Fact]
    public void ARelaunchLeavesItToTheOpenCopyWhenThatCopyShowsItself()
    {
        var asked = false;
        var outcome = RelaunchWait.Run(_ => SingleInstanceSignal.Shown, () => false, () => asked = true, RelaunchWait.DefaultTimeout);

        Assert.Equal(RelaunchOutcome.OtherCopyShows, outcome);
        Assert.False(asked);
    }

    [Fact]
    public void ARelaunchWhileTheOtherCopyIsStillOpeningDoesNotAsk()
    {
        var asked = false;
        var outcome = RelaunchWait.Run(_ => SingleInstanceSignal.TimedOut, () => false, () => asked = true, RelaunchWait.DefaultTimeout);

        Assert.Equal(RelaunchOutcome.OtherCopyShows, outcome);
        Assert.False(asked);
    }

    [Fact]
    public void ARelaunchAsksWhenClosingTakesTooLongAndStopsWhenTold()
    {
        var timeouts = new List<TimeSpan>();
        var asked = 0;
        var outcome = RelaunchWait.Run(
            timeout => { timeouts.Add(timeout); return SingleInstanceSignal.TimedOut; },
            otherCopyIsClosing: () => true,
            askToKeepWaiting: () => ++asked < 2,
            TimeSpan.FromSeconds(15));

        Assert.Equal(RelaunchOutcome.GaveUp, outcome);
        Assert.Equal(2, asked);
        Assert.Equal([TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15)], timeouts);
    }

    [Fact]
    public void TheSingleInstanceEventsAreDistinct()
    {
        var mutex = SingleInstanceNames.ForRoamingRoot("C:\\Data\\StreamStudio");
        string[] names =
        [
            mutex,
            SingleInstanceNames.ShowEventForMutex(mutex),
            SingleInstanceNames.ShownEventForMutex(mutex),
            SingleInstanceNames.ClosingEventForMutex(mutex),
            SingleInstanceNames.QuitEventForMutex(mutex),
            SingleInstanceNames.UninstallEventForMutex(mutex),
            SingleInstanceNames.TrayQuitTestEventForMutex(mutex),
        ];

        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, name => Assert.StartsWith(mutex, name, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(QuitReason.User, true, true)]
    [InlineData(QuitReason.Uninstall, true, false)]
    [InlineData(QuitReason.Update, false, false)]
    [InlineData(QuitReason.SignOut, false, false)]
    public void OnlySheOrTheUninstallerClosesTheObsThatStreamStudioOpened(QuitReason reason, bool closesObs, bool saysWhy)
    {
        var plan = QuitPlan.For(reason);

        Assert.Equal(closesObs, plan.CloseOwnedObs);
        Assert.Equal(saysWhy, plan.SayWhyObsStayedOpen);
        Assert.Equal(closesObs, plan.ObsWait > TimeSpan.Zero);
    }

    [Theory]
    [InlineData(QuitReason.User)]
    [InlineData(QuitReason.Uninstall)]
    [InlineData(QuitReason.Update)]
    [InlineData(QuitReason.SignOut)]
    public void EveryQuitHasAHardCapAfterTheWaits(QuitReason reason)
    {
        var plan = QuitPlan.For(reason);

        Assert.True(plan.EngineWait > TimeSpan.Zero);
        Assert.True(plan.HardCap > plan.EngineWait, "The engine gets its chance to save before the cap.");
        Assert.True(plan.HardCap > plan.ObsWait, "OBS gets its chance to close before the cap.");
        Assert.True(plan.HardCap <= TimeSpan.FromSeconds(10), "Quitting never takes long.");
        Assert.True(plan.EndBy > plan.HardCap, "The last steps after the cap get their time before Stream Studio ends itself.");
        Assert.True(plan.EndBy < SingleInstanceInstallerWait, "EndBy counts from the installer's request, so Stream Studio has ended before the installer stops waiting for it.");
    }

    [Theory]
    [InlineData(QuitReason.User, 10, 8)] // Nothing held the quit up: the clean-up gets all of its time.
    [InlineData(QuitReason.Update, 4, 2)] // ReelForge took its longest: 5 seconds to answer, then 1 to close.
    [InlineData(QuitReason.SignOut, 3.5, 2.5)] // ReelForge took its second to close as Windows signed out.
    [InlineData(QuitReason.Uninstall, 1, 0)] // No time is left for it.
    public void TheCleanUpOnlyGetsTheTimeThatIsLeft(QuitReason reason, double secondsLeft, double expectedSeconds)
    {
        var plan = QuitPlan.For(reason);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), plan.CleanUpWait(TimeSpan.FromSeconds(secondsLeft)));
    }

    [Fact]
    public void SigningOutFitsInsideWindowsTimeLimit()
    {
        // Windows gives apps about five seconds before it offers to end them.
        var plan = QuitPlan.For(QuitReason.SignOut);

        Assert.True(plan.HardCap <= TimeSpan.FromSeconds(4.5));
        Assert.True(plan.EndBy <= TimeSpan.FromSeconds(5), "A stuck quit ends before Windows offers to end it.");
        Assert.False(plan.CloseOwnedObs);
    }

    [Fact]
    public void AnUnknownReasonIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => QuitPlan.For((QuitReason)42));
    }
}
