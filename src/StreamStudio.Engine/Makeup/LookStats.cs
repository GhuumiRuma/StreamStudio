using System.Diagnostics;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Counts how the face thread is keeping up, and says so in the log every few seconds while looks are coming: how many a
/// second, how long each took, and how old the picture was by the time its answer was ready. That is the figure that tells
/// the makeup lagging behind a moving face from the face thread being too slow to keep up.
/// </summary>
/// <remarks>Face thread only.</remarks>
internal sealed class LookStats
{
    private const double ReportEvery = 5;

    private double _since = double.NaN;
    private int _looks;
    private int _withFaces;
    private double _took;
    private double _slowest;
    private double _delay;
    private double _longestDelay;

    public void Add(int faces, double milliseconds, double delaySeconds)
    {
        var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        if (double.IsNaN(_since))
        {
            _since = now;
        }

        _looks++;
        if (faces > 0)
        {
            _withFaces++;
        }

        _took += milliseconds;
        _slowest = Math.Max(_slowest, milliseconds);
        _delay += delaySeconds * 1000;
        _longestDelay = Math.Max(_longestDelay, delaySeconds * 1000);

        var span = now - _since;
        if (span < ReportEvery)
        {
            return;
        }

        EngineLog.Current.Info("makeup",
            $"Looks: {_looks / span:0.0} a second ({_withFaces} with a face), {_took / _looks:0.0} ms each (slowest {_slowest:0}), " +
            $"answer ready {_delay / _looks:0} ms after the picture (longest {_longestDelay:0}).");
        _since = now;
        _looks = _withFaces = 0;
        _took = _slowest = _delay = _longestDelay = 0;
    }
}
