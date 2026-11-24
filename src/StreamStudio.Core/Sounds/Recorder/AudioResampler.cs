using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Sounds.Recorder;

/// <summary>
/// Turns stereo sound at any rate into stereo at 48,000 a second as it comes in, in pieces of any size. It filters the
/// sound first (a windowed-sinc filter), so a high sound the new rate can't hold is removed instead of turning into a
/// whistle, and the pieces join up exactly: cutting the same sound in different places gives the very same result.
/// </summary>
public sealed class AudioResampler
{
    public const int OutputRate = 48000;

    // How many output samples the filter looks at on each side. More is sharper and costs more; this keeps a
    // 5 kHz sound untouched and removes what's above the new rate by 60 dB or more.
    private const int HalfWidth = 32;

    // Rates that don't divide into 48,000 neatly (44,101 and the like) use this many filters and the nearest one.
    private const int MaxPhases = 1024;

    // The filter starts cutting at this part of the way to the new rate's top, so nothing right at the edge folds back.
    private const double Cutoff = 0.98;

    private const double KaiserBeta = 8.0;

    private readonly int _inRate;
    private readonly int _half;
    private readonly int _phases;
    private readonly float[][]? _taps;
    private float[] _in = [];
    private int _inFrames;
    private long _inStart;
    private long _nextOut;
    private float[] _out = new float[2048];

    public AudioResampler(int inputRate)
    {
        if (inputRate is < 1000 or > 768000)
        {
            throw new ArgumentOutOfRangeException(nameof(inputRate), "That rate can't be listened to.");
        }

        _inRate = inputRate;
        if (inputRate == OutputRate)
        {
            return;
        }

        var ratio = Math.Max(1.0, (double)inputRate / OutputRate);
        _half = (int)Math.Ceiling(HalfWidth * ratio);
        _phases = Math.Min(MaxPhases, OutputRate / Gcd(inputRate, OutputRate));
        _taps = BuildTaps(inputRate, _half, _phases);
        _in = new float[(_half + 4096) * 2];
        Reset();
    }

    /// <summary>The sound already is at 48,000 a second, so it passes through as it is.</summary>
    public bool PassThrough => _inRate == OutputRate;

    /// <summary>Starts a new stretch of sound: what came before no longer shapes what comes next.</summary>
    public void Reset()
    {
        if (PassThrough)
        {
            return;
        }

        _inStart = -_half;
        _inFrames = _half;
        Array.Clear(_in, 0, _half * 2);
        _nextOut = 0;
    }

    /// <summary>
    /// Takes stereo frames (left, right, left, right…) at the input rate and gives back what is ready at 48,000 a
    /// second. The result is only good until the next call. A little of the newest sound waits for what follows it,
    /// so a piece can give back a few frames less (or more) than its share.
    /// </summary>
    public ReadOnlySpan<float> Process(ReadOnlySpan<float> stereo)
    {
        stereo = stereo[..(stereo.Length & ~1)];
        if (PassThrough)
        {
            EnsureOutput(stereo.Length);
            stereo.CopyTo(_out);
            return _out.AsSpan(0, stereo.Length);
        }

        var taps = _taps!;
        var newFrames = stereo.Length / 2;
        var needed = (_inFrames + newFrames) * 2;
        if (needed > _in.Length)
        {
            Array.Resize(ref _in, Math.Max(needed, _in.Length * 2));
        }

        stereo.CopyTo(_in.AsSpan(_inFrames * 2));
        _inFrames += newFrames;

        // An output frame can be made once all the input around it has come in.
        var available = _inStart + _inFrames - _half;
        var end = available <= 0 ? 0 : (available * OutputRate + _inRate - 1) / _inRate;
        var written = 0;
        if (end > _nextOut)
        {
            var count = (int)(end - _nextOut);
            EnsureOutput(count * 2);
            var input = _in;
            var output = _out;
            for (var k = _nextOut; k < end; k++)
            {
                var position = k * _inRate;
                var start = position / OutputRate;
                var remainder = (int)(position % OutputRate);
                var filter = taps[(int)((long)remainder * _phases / OutputRate)];
                var at = (int)(start - _half + 1 - _inStart) * 2;
                float left = 0;
                float right = 0;
                for (var j = 0; j < filter.Length; j++)
                {
                    var tap = filter[j];
                    left += tap * input[at];
                    right += tap * input[at + 1];
                    at += 2;
                }

                output[written++] = left;
                output[written++] = right;
            }

            _nextOut = end;
        }

        // Keep only what the next output frame still needs.
        var keepFrom = _nextOut * _inRate / OutputRate - _half + 1;
        var drop = (int)Math.Clamp(keepFrom - _inStart, 0, _inFrames);
        if (drop > 0)
        {
            Array.Copy(_in, drop * 2, _in, 0, (_inFrames - drop) * 2);
            _inFrames -= drop;
            _inStart += drop;
        }

        return _out.AsSpan(0, written);
    }

    private void EnsureOutput(int floats)
    {
        if (floats > _out.Length)
        {
            _out = new float[Math.Max(floats, _out.Length * 2)];
        }
    }

    private static float[][] BuildTaps(int inputRate, int half, int phases)
    {
        // The filter's cutoff, as a part of the input's top frequency: below the new rate's top when going down.
        var cutoff = Math.Min(1.0, (double)OutputRate / inputRate) * Cutoff;
        var edge = KaiserI0(KaiserBeta);
        var filters = new float[phases][];
        var raw = new double[2 * half];
        for (var phase = 0; phase < phases; phase++)
        {
            var fraction = (double)phase / phases;
            var sum = 0.0;
            for (var j = 0; j < raw.Length; j++)
            {
                // How far this input sample is from the instant being made, in input samples.
                var distance = fraction + half - 1 - j;
                var x = distance / half;
                var window = Math.Abs(x) >= 1 ? 0 : KaiserI0(KaiserBeta * Math.Sqrt(1 - x * x)) / edge;
                var value = cutoff * Sinc(cutoff * distance) * window;
                raw[j] = value;
                sum += value;
            }

            // Every filter lets a steady level through exactly as it is.
            var filter = new float[raw.Length];
            for (var j = 0; j < filter.Length; j++)
            {
                filter[j] = (float)(raw[j] / sum);
            }

            filters[phase] = filter;
        }

        return filters;
    }

    private static double Sinc(double x) => x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    private static double KaiserI0(double x)
    {
        var sum = 1.0;
        var term = 1.0;
        var quarter = x * x / 4;
        for (var k = 1; k < 80; k++)
        {
            term *= quarter / ((double)k * k);
            sum += term;
            if (term < sum * 1e-17)
            {
                break;
            }
        }

        return sum;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }
}
