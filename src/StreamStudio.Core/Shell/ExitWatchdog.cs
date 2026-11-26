using System.Diagnostics;
using System.Runtime.InteropServices;

namespace StreamStudio.Core.Shell;

/// <summary>
/// Makes sure Stream Studio really ends once it's done. Once armed, it waits on a thread of its own (not the window's,
/// and not the shared thread pool, either of which may be what's stuck) and, if it isn't disarmed in time, calls its
/// <c>expired</c> action, which ends the process. Stream Studio's helper programs end with it: they're in a Windows job
/// that closes with the process.
/// </summary>
public sealed partial class ExitWatchdog : IDisposable
{
    /// <summary>The exit code when Stream Studio had to end itself because its quit got stuck.</summary>
    public const int StuckExitCode = 2;

    private static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(int.MaxValue);

    private readonly Action<TimeSpan> _expired;
    private readonly Action<Exception>? _failed;
    private readonly object _gate = new();
    private Thread? _thread;
    private long _deadline;
    private TimeSpan _limit;
    private bool _fired;
    private bool _disposed;

    /// <param name="expired">
    /// Runs on the watchdog's thread when time is up, with the time limit that passed. It should end the process, with
    /// <see cref="EndThisProcess"/> for example.
    /// </param>
    /// <param name="failed">Told when <paramref name="expired"/> itself threw, so it is kept in the log instead of vanishing.</param>
    public ExitWatchdog(Action<TimeSpan> expired, Action<Exception>? failed = null)
    {
        ArgumentNullException.ThrowIfNull(expired);
        _expired = expired;
        _failed = failed;
    }

    /// <summary>Whether time ran out (so <c>expired</c> was called).</summary>
    public bool Fired
    {
        get
        {
            lock (_gate)
            {
                return _fired;
            }
        }
    }

    /// <summary>How long until time runs out, or null when it isn't counting down.</summary>
    public TimeSpan? TimeLeft
    {
        get
        {
            lock (_gate)
            {
                if (_deadline == 0 || _fired || _disposed)
                {
                    return null;
                }

                var left = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), _deadline);
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }
    }

    /// <summary>
    /// Starts the countdown. Arming it again while it runs only ever brings the end closer (Windows signing out during
    /// a quit, say), never further away.
    /// </summary>
    public void Arm(TimeSpan limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, TimeSpan.Zero);
        lock (_gate)
        {
            if (_disposed || _fired)
            {
                return;
            }

            var deadline = Stopwatch.GetTimestamp() + (long)(limit.TotalSeconds * Stopwatch.Frequency);
            if (_deadline != 0 && _deadline <= deadline)
            {
                return;
            }

            _deadline = deadline;
            _limit = limit;
            if (_thread is null)
            {
                _thread = new Thread(Watch) { IsBackground = true, Name = "Stream Studio exit watchdog" };
                _thread.Start();
            }
            else
            {
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>Stops the countdown: what it was guarding finished in time.</summary>
    public void Disarm()
    {
        lock (_gate)
        {
            _deadline = 0;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Stops the countdown for good, and its thread with it.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _deadline = 0;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>
    /// Ends this process at once, with no clean-up, so nothing that's stuck can hold it up. Windows closes its files and
    /// its job (which ends the helper programs), and doesn't file a problem report, as it would for a crash.
    /// </summary>
    public static void EndThisProcess(int exitCode)
    {
        if (OperatingSystem.IsWindows())
        {
            TerminateProcess(GetCurrentProcess(), unchecked((uint)exitCode));
        }

        Environment.Exit(exitCode);
    }

    private void Watch()
    {
        TimeSpan limit;
        lock (_gate)
        {
            while (true)
            {
                if (_disposed)
                {
                    return;
                }

                if (_deadline == 0)
                {
                    Monitor.Wait(_gate);
                    continue;
                }

                var left = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), _deadline);
                if (left <= TimeSpan.Zero)
                {
                    break;
                }

                Monitor.Wait(_gate, left < LongestWait ? left : LongestWait);
            }

            _fired = true;
            limit = _limit;
        }

        try
        {
            _expired(limit);
        }
        catch (Exception ex)
        {
            // Nothing may escape this thread: that would be a crash, with a problem report, instead of a quiet end.
            try { _failed?.Invoke(ex); }
            catch (Exception) { }
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint hProcess, uint uExitCode);
}
