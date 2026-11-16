using System.IO;
using System.Threading;
using StreamStudio.Core.Shell;
using StreamStudio.Core.Storage;

namespace StreamStudio.App.Shell;

/// <summary>
/// How copies of Stream Studio (for the same data folder) talk to each other: a new copy asks the open one to show its
/// window and hears back when it did, sees when it's closing, and the installer asks it to quit.
/// </summary>
internal sealed class SingleInstanceSignals : IDisposable
{
    private SingleInstanceSignals(EventWaitHandle show, EventWaitHandle shown, EventWaitHandle closing, EventWaitHandle quit, EventWaitHandle uninstall, EventWaitHandle? trayQuit)
    {
        Show = show;
        Shown = shown;
        Closing = closing;
        Quit = quit;
        Uninstall = uninstall;
        TrayQuit = trayQuit;
    }

    /// <summary>Another copy asks this one to show its window.</summary>
    public EventWaitHandle Show { get; }

    /// <summary>Set once this copy has shown its window for another copy.</summary>
    public EventWaitHandle Shown { get; }

    /// <summary>Set while this copy is quitting: it can't show its window any more, so a new copy waits for it instead.</summary>
    public EventWaitHandle Closing { get; }

    /// <summary>An update is being installed: quit straight away, without questions.</summary>
    public EventWaitHandle Quit { get; }

    /// <summary>Stream Studio is being uninstalled: quit straight away, without questions.</summary>
    public EventWaitHandle Uninstall { get; }

    /// <summary>Test copies only: does what the tray icon's Quit does.</summary>
    public EventWaitHandle? TrayQuit { get; }

    public static SingleInstanceSignals Create(string mutexName, bool testCopy) => new(
        new EventWaitHandle(false, EventResetMode.AutoReset, SingleInstanceNames.ShowEventForMutex(mutexName)),
        new EventWaitHandle(false, EventResetMode.ManualReset, SingleInstanceNames.ShownEventForMutex(mutexName)),
        new EventWaitHandle(false, EventResetMode.ManualReset, SingleInstanceNames.ClosingEventForMutex(mutexName)),
        new EventWaitHandle(false, EventResetMode.AutoReset, SingleInstanceNames.QuitEventForMutex(mutexName)),
        new EventWaitHandle(false, EventResetMode.AutoReset, SingleInstanceNames.UninstallEventForMutex(mutexName)),
        testCopy ? new EventWaitHandle(false, EventResetMode.AutoReset, SingleInstanceNames.TrayQuitTestEventForMutex(mutexName)) : null);

    /// <summary>Signals nobody else can see (for the designer's parameterless <see cref="App"/>).</summary>
    public static SingleInstanceSignals Unnamed() => new(
        new EventWaitHandle(false, EventResetMode.AutoReset),
        new EventWaitHandle(false, EventResetMode.ManualReset),
        new EventWaitHandle(false, EventResetMode.ManualReset),
        new EventWaitHandle(false, EventResetMode.AutoReset),
        new EventWaitHandle(false, EventResetMode.AutoReset),
        null);

    /// <summary>A copy run by the end-to-end tests: it has its own data folder.</summary>
    public static bool IsTestCopy => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppPaths.DataRootVariable));

    /// <summary>This copy has just taken over: requests meant for an earlier copy no longer apply.</summary>
    public void ResetForNewOwner()
    {
        Show.Reset();
        Shown.Reset();
        Closing.Reset();
        Quit.Reset();
        Uninstall.Reset();
        TrayQuit?.Reset();
    }

    public void Dispose()
    {
        Show.Dispose();
        Shown.Dispose();
        Closing.Dispose();
        Quit.Dispose();
        Uninstall.Dispose();
        TrayQuit?.Dispose();
    }
}

/// <summary>The installer's side: asks the copy of Stream Studio that's running to quit, and waits until it has.</summary>
internal static class SingleInstanceHandoff
{
    /// <summary>
    /// Enough for any quit: one usually takes about 3 seconds, and even a stuck one ends within
    /// <see cref="QuitPlan.EndBy"/> (10 seconds) of being asked. Well inside the installer's 15 second limit.
    /// </summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(12);

    /// <returns>True when no copy is running any more.</returns>
    public static bool AskRunningCopyToQuit(bool uninstall, TimeSpan wait)
    {
        try
        {
            var mutexName = SingleInstanceNames.ForRoamingRoot(AppPaths.FromEnvironment().RoamingRoot);
            if (!Mutex.TryOpenExisting(mutexName, out var mutex))
            {
                return true;
            }

            using (mutex)
            {
                var requestName = uninstall ? SingleInstanceNames.UninstallEventForMutex(mutexName) : SingleInstanceNames.QuitEventForMutex(mutexName);
                if (!EventWaitHandle.TryOpenExisting(requestName, out var request))
                {
                    // A copy from before 0.3.1 can't be asked; the installer closes it itself.
                    return false;
                }

                using (request)
                {
                    request.Set();
                }

                try
                {
                    if (!mutex.WaitOne(wait))
                    {
                        return false;
                    }
                }
                catch (AbandonedMutexException)
                {
                    // It ended without letting go, which still means it has gone.
                }

                mutex.ReleaseMutex();
                return true;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException or ApplicationException)
        {
            return false;
        }
    }
}
