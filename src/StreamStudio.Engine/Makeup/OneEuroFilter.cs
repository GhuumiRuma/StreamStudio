namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Steadies a list of numbers that wobble from one picture to the next. It keeps them still while they barely move and
/// lets them follow quickly the moment they really do, so a face looks calm when you sit still and isn't left behind when
/// you turn your head (the "One Euro" filter).
/// </summary>
internal sealed class OneEuroFilter(int length)
{
    // How quickly the speed estimate itself settles, in hertz.
    private const float SpeedCutoff = 1f;

    private readonly float[] _value = new float[length];
    private readonly float[] _speed = new float[length];
    private bool _started;

    /// <summary>Forgets everything, so the next picture's numbers are taken as they are.</summary>
    public void Reset() => _started = false;

    /// <summary>
    /// Steadies <paramref name="values"/> in place.
    /// </summary>
    /// <param name="values">The new numbers; replaced by the steadied ones.</param>
    /// <param name="seconds">How long since the last picture.</param>
    /// <param name="minCutoff">How much to steady while still, in hertz: lower is steadier.</param>
    /// <param name="beta">How fast to let go as things speed up, in hertz for each unit of speed.</param>
    /// <param name="unit">How big a unit is, in the numbers' own measure (a face's width), so speed doesn't depend on picture size.</param>
    public void Apply(Span<float> values, float seconds, float minCutoff, float beta, float unit)
    {
        if (!_started)
        {
            values[..length].CopyTo(_value);
            Array.Clear(_speed);
            _started = true;
            return;
        }

        seconds = Math.Clamp(seconds, 1f / 240f, 1f);
        var speedGain = Gain(SpeedCutoff, seconds);
        var perSecond = 1f / (seconds * Math.Max(unit, 1e-3f));
        for (var i = 0; i < length; i++)
        {
            var raw = values[i];
            var rate = (raw - _value[i]) * perSecond;
            _speed[i] += speedGain * (rate - _speed[i]);
            var cutoff = minCutoff + beta * MathF.Abs(_speed[i]);
            _value[i] += Gain(cutoff, seconds) * (raw - _value[i]);
            values[i] = _value[i];
        }
    }

    // How much of the new number to take in: all of it for a very high cutoff, little of it for a low one.
    private static float Gain(float cutoff, float seconds)
    {
        var tau = 1f / (2f * MathF.PI * Math.Max(cutoff, 1e-3f));
        return 1f / (1f + tau / seconds);
    }
}
