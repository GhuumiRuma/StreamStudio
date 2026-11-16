using System.Diagnostics;

namespace StreamStudio.Core.Shell;

/// <summary>What one look at the window found (see <see cref="StallWatch.Check"/>).</summary>
/// <param name="Ask">Ask the window for a moment of its time now.</param>
/// <param name="StalledFor">Set once per stall, when the window has stopped answering for too long.</param>
/// <param name="AnsweredAfter">Set when a window that had stopped answering answers again: how long it took.</param>
public readonly record struct StallCheck(bool Ask, TimeSpan? StalledFor = null, TimeSpan? AnsweredAfter = null);

/// <summary>
/// Notices when the window stops answering (Windows calls it "Not responding" after five seconds) and when it answers
/// again, so the log can say when a freeze happened and how long it lasted. The watching thread looks every second or
/// so (<see cref="Check"/>) and asks the window for a moment of its time; the window says when it got to it
/// (<see cref="Answered"/>). Times are <see cref="Stopwatch"/> timestamps.
/// </summary>
public sealed class StallWatch(TimeSpan threshold)
{
    private long _answeredAt;
    private long _askedAt;
    private long _lastCheck;
    private bool _reported;

    public TimeSpan Threshold => threshold;

    /// <summary>The window got to the request (called on the window's thread).</summary>
    public void Answered(long now) => Volatile.Write(ref _answeredAt, now);

    /// <summary>One look, from the watching thread.</summary>
    public StallCheck Check(long now)
    {
        // A long gap since the last look means the PC was asleep (or this thread couldn't run): the window's silence
        // over that time says nothing about the window.
        var slept = _lastCheck != 0 && Stopwatch.GetElapsedTime(_lastCheck, now) > threshold;
        _lastCheck = now;
        if (slept)
        {
            _reported = false;
            return AskNow(now);
        }

        if (_askedAt == 0)
        {
            return AskNow(now);
        }

        var answered = Volatile.Read(ref _answeredAt);
        if (answered >= _askedAt)
        {
            TimeSpan? after = _reported ? Stopwatch.GetElapsedTime(_askedAt, answered) : null;
            _reported = false;
            return AskNow(now) with { AnsweredAfter = after };
        }

        // Still waiting: no second request piles up behind the first.
        var waiting = Stopwatch.GetElapsedTime(_askedAt, now);
        if (_reported || waiting < threshold)
        {
            return new StallCheck(Ask: false);
        }

        _reported = true;
        return new StallCheck(Ask: false, StalledFor: waiting);
    }

    private StallCheck AskNow(long now)
    {
        _askedAt = now;
        return new StallCheck(Ask: true);
    }
}
