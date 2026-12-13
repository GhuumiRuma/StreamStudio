namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Decides which of the pictures that get drawn to take a small copy from for the face thread, so that looks at the faces
/// come as often as the rate setting asks, however the pictures happen to fall.
/// </summary>
/// <remarks>
/// A look can only start when a picture is drawn. Waiting a whole interval after the last look makes every look that comes
/// a little early wait for the picture after it, so a canvas of 30 pictures a second asked for 20 looks a second gave 15.
/// This keeps step with the moments looks were due instead of the moments they were taken, and takes the picture nearest to
/// each due moment, so the looks average out to the setting (and never go faster than the pictures do). Not thread safe:
/// it belongs to the graphics thread.
/// </remarks>
internal sealed class LookSchedule
{
    // A longer wait between pictures means the source was not being drawn, which says nothing about how often it is.
    private const double LongestGap = 0.25;

    // How much of each new gap between pictures goes into the running figure for it.
    private const double GapWeight = 0.1;

    private bool _seen;
    private double _now;
    private double _gap;
    private double _due;
    private bool _anchored;

    /// <summary>Whether a look is due at the picture being drawn now.</summary>
    public bool IsDue => !_anchored || _now + _gap / 2 >= _due;

    /// <summary>Keeps a due picture fresh while the face thread is busy, then leaves it alone for readback.</summary>
    public bool ShouldCapture(bool staged, bool busy) => IsDue && (!staged || busy);

    /// <summary>Notes that a picture is being drawn at this time, in seconds. Call it for every picture, before anything else.</summary>
    public void Picture(double now)
    {
        if (_seen)
        {
            var gap = now - _now;
            if (gap > 0 && gap <= LongestGap)
            {
                _gap = _gap > 0 ? _gap + GapWeight * (gap - _gap) : gap;
            }
        }

        _now = now;
        _seen = true;
    }

    /// <summary>Notes that a picture was handed to the face thread; the next is due this many seconds after this one was due.</summary>
    public void Took(double interval)
    {
        _due = _anchored ? _due + interval : _now + interval;

        // Far behind (the face thread was busy, or nothing was drawn for a while): start again from now rather than rush to catch up.
        if (_due + _gap / 2 < _now)
        {
            _due = _now + interval;
        }

        _anchored = true;
    }

    /// <summary>Makes a look due at the very next picture, and counts the interval from that one.</summary>
    public void Restart() => _anchored = false;
}
