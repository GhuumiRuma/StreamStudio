using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Shell;

/// <summary>What clicking the window's X (or Alt+F4, or "Close window" on the taskbar) does next.</summary>
public enum CloseButtonStep
{
    /// <summary>Quit Stream Studio and close everything it started.</summary>
    Quit,

    /// <summary>Hide the window; Stream Studio keeps running in the tray.</summary>
    HideToTray,

    /// <summary>Ask once: "Quit Stream Studio" or "Keep it running in the tray" (with "Remember my choice").</summary>
    AskQuitOrTray,

    /// <summary>Live: "End stream and quit", "Keep streaming in the tray" or "Cancel".</summary>
    AskLive,
}

/// <summary>The button picked in one of the close questions.</summary>
public enum CloseButtonAnswer
{
    /// <summary>"Quit Stream Studio" (or "End stream and quit" while live).</summary>
    Quit,

    /// <summary>"Keep it running in the tray" (or "Keep streaming in the tray" while live).</summary>
    KeepInTray,

    /// <summary>The question was closed without choosing: nothing happens.</summary>
    Cancel,
}

public static class CloseButtonPolicy
{
    /// <summary>
    /// Keeping it in the tray never ends anything, so it never asks. Quitting while live always asks first.
    /// Otherwise it quits, or asks once when nothing has been chosen yet.
    /// </summary>
    public static CloseButtonStep Decide(CloseWindowAction setting, bool live) => setting switch
    {
        CloseWindowAction.Tray => CloseButtonStep.HideToTray,
        _ when live => CloseButtonStep.AskLive,
        CloseWindowAction.Quit => CloseButtonStep.Quit,
        _ => CloseButtonStep.AskQuitOrTray,
    };

    /// <summary>
    /// The setting to save after a question, or null to leave it as it is. Only the one-time question saves,
    /// and only when "Remember my choice" is ticked. The live question never changes the setting.
    /// </summary>
    public static CloseWindowAction? ToRemember(CloseButtonStep step, CloseButtonAnswer answer, bool remember) =>
        step == CloseButtonStep.AskQuitOrTray && remember
            ? answer switch
            {
                CloseButtonAnswer.Quit => CloseWindowAction.Quit,
                CloseButtonAnswer.KeepInTray => CloseWindowAction.Tray,
                _ => null,
            }
            : null;
}

/// <summary>Why Stream Studio is quitting.</summary>
public enum QuitReason
{
    /// <summary>She quit: the X (when it quits), the tray's Quit, Alt+F4 or the taskbar's "Close window".</summary>
    User,

    /// <summary>An update is being installed; Stream Studio opens again straight after.</summary>
    Update,

    /// <summary>Stream Studio is being uninstalled.</summary>
    Uninstall,

    /// <summary>Windows is signing out, restarting or shutting down.</summary>
    SignOut,
}

/// <summary>
/// How a quit goes. Every quit stops the relay, FFmpeg, MediaMTX, the video engine (which saves the scenes and closes
/// its browser helpers) and the window, then ends any of Stream Studio's own helpers still running at
/// <see cref="HardCap"/>. Only some quits also close the OBS that Stream Studio opened.
/// </summary>
/// <param name="CloseOwnedObs">Close the OBS that Stream Studio opened (when Settings say to). Never an OBS she opened herself.</param>
/// <param name="SayWhyObsStayedOpen">Tell her in plain words when that OBS had to stay open (streaming, recording, a dialog).</param>
/// <param name="ObsWait">How long to wait for that OBS to finish closing.</param>
/// <param name="EngineWait">How long the video engine gets to save and close before it's ended.</param>
/// <param name="HardCap">
/// The longest the clean-up is waited for (less when ReelForge took a while to save, see <see cref="CleanUpWait"/>).
/// After it, Stream Studio's own helpers that are still running are ended (never OBS).
/// </param>
/// <param name="EndBy">
/// Counted from when the quit was asked for, so waiting for ReelForge counts too. If something is still stuck by then
/// (the window, say), Stream Studio ends itself, and its helpers end with it. It leaves time for the last steps after
/// <see cref="HardCap"/>, and comes before the installer stops waiting.
/// </param>
public sealed record QuitPlan(bool CloseOwnedObs, bool SayWhyObsStayedOpen, TimeSpan ObsWait, TimeSpan EngineWait, TimeSpan HardCap, TimeSpan EndBy)
{
    /// <summary>
    /// She quit, or uninstalls: the OBS that Stream Studio opened closes too. An update keeps it open (the new version
    /// takes it over), and Windows closes OBS itself when it signs out or shuts down, which also leaves only about
    /// five seconds.
    /// </summary>
    public static QuitPlan For(QuitReason reason) => reason switch
    {
        QuitReason.User => new(true, true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(10)),
        QuitReason.Uninstall => new(true, false, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(10)),
        QuitReason.Update => new(false, false, TimeSpan.Zero, TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(10)),
        QuitReason.SignOut => new(false, false, TimeSpan.Zero, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3.5), TimeSpan.FromSeconds(4.5)),
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    /// <summary>
    /// How long to wait for the clean-up when <paramref name="timeLeft"/> is all that's left before Stream Studio would
    /// end itself: at most <see cref="HardCap"/>, and short enough that the last steps keep the time they need.
    /// </summary>
    public TimeSpan CleanUpWait(TimeSpan timeLeft) =>
        TimeSpan.FromTicks(Math.Clamp((timeLeft - (EndBy - HardCap)).Ticks, 0, HardCap.Ticks));
}

/// <summary>What a second copy got while waiting for the first one.</summary>
public enum SingleInstanceSignal
{
    /// <summary>The first copy finished closing, so this copy now owns the single-instance lock.</summary>
    Acquired,

    /// <summary>The first copy showed its window.</summary>
    Shown,

    /// <summary>Neither happened in time.</summary>
    TimedOut,
}

public enum RelaunchOutcome
{
    /// <summary>The first copy has closed: this copy opens normally.</summary>
    OpenHere,

    /// <summary>The first copy showed its window (or will, as soon as it has finished opening): this copy exits.</summary>
    OtherCopyShows,

    /// <summary>The first copy is still closing and the owner chose not to keep waiting.</summary>
    GaveUp,
}

/// <summary>
/// Opening Stream Studio while it's still open, or still closing. An open copy is asked to show its window.
/// A copy that's closing is waited for (it can't show itself any more), then this copy opens normally.
/// </summary>
public static class RelaunchWait
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    /// <param name="wait">Waits up to the timeout for the lock (<see cref="SingleInstanceSignal.Acquired"/>) or the first copy's "shown" reply.</param>
    /// <param name="otherCopyIsClosing">True once the first copy has started quitting.</param>
    /// <param name="askToKeepWaiting">Asked when a closing copy takes longer than the timeout: true = wait again.</param>
    public static RelaunchOutcome Run(Func<TimeSpan, SingleInstanceSignal> wait, Func<bool> otherCopyIsClosing, Func<bool> askToKeepWaiting, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(wait);
        ArgumentNullException.ThrowIfNull(otherCopyIsClosing);
        ArgumentNullException.ThrowIfNull(askToKeepWaiting);
        while (true)
        {
            switch (wait(timeout))
            {
                case SingleInstanceSignal.Acquired:
                    return RelaunchOutcome.OpenHere;
                case SingleInstanceSignal.Shown:
                    return RelaunchOutcome.OtherCopyShows;
            }

            if (!otherCopyIsClosing())
            {
                // Still opening: the request to show stays waiting and the window appears as soon as it's ready.
                return RelaunchOutcome.OtherCopyShows;
            }

            if (!askToKeepWaiting())
            {
                return RelaunchOutcome.GaveUp;
            }
        }
    }
}
