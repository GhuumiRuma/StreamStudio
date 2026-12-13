namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Steadies a list of numbers that wobble from one picture to the next. It keeps them still while they barely move and
/// lets them follow quickly the moment they really do, so a face looks calm when you sit still and isn't left behind when
/// you turn your head or blink (the "One Euro" filter, with two additions: speeds below a small gate are taken as the
/// model's own wobble and don't loosen it, and the steadied numbers are never allowed to trail the new ones by more than
/// a set distance).
/// </summary>
internal sealed class OneEuroFilter
{
    // How quickly the speed estimate itself settles, in hertz. High enough that a blink is noticed as it starts.
    private const float SpeedCutoff = 6f;

    private readonly int _length;
    private readonly float[] _value;
    private readonly float[] _speed;
    private readonly float[]? _tightness;
    private readonly float[]? _quickness;
    private bool _started;

    /// <param name="length">How many numbers there are.</param>
    /// <param name="tightness">
    /// Optional, one for each number: how much more closely than the setting that number follows. 2 holds it half as still
    /// and lets it trail half as far; 0.5 the other way round. Leave out to treat them all the same.
    /// </param>
    /// <param name="quickness">
    /// Optional, one for each number: how much of the setting's beta it lets go with as it speeds up. 0.5 lets it go half
    /// as readily, so a number that is noisy while it moves (the edge of a turning face) isn't passed on as a shake.
    /// </param>
    public OneEuroFilter(int length, float[]? tightness = null, float[]? quickness = null)
    {
        if (tightness is not null && tightness.Length != length)
            throw new ArgumentException("There must be one weight for each number.", nameof(tightness));

        if (quickness is not null && quickness.Length != length)
            throw new ArgumentException("There must be one weight for each number.", nameof(quickness));

        _length = length;
        _value = new float[length];
        _speed = new float[length];
        _tightness = tightness;
        _quickness = quickness;
    }

    /// <summary>Forgets everything, so the next picture's numbers are taken as they are.</summary>
    public void Reset() => _started = false;

    /// <summary>
    /// Steadies <paramref name="values"/> in place.
    /// </summary>
    /// <param name="values">The new numbers; replaced by the steadied ones.</param>
    /// <param name="seconds">How long since the last picture.</param>
    /// <param name="minCutoff">How much to steady while still, in hertz: lower is steadier.</param>
    /// <param name="beta">How fast to let go as things speed up, in hertz for each unit of speed above the gate.</param>
    /// <param name="unit">How big a unit is, in the numbers' own measure (a face's width), so speed doesn't depend on picture size.</param>
    /// <param name="gate">Units a second below which a number counts as holding still. 0 turns the gate off.</param>
    /// <param name="cap">The most, in units, the steadied number may trail the new one. 0 turns the limit off.</param>
    public void Apply(Span<float> values, float seconds, float minCutoff, float beta, float unit, float gate = 0f, float cap = 0f)
    {
        if (!_started)
        {
            values[.._length].CopyTo(_value);
            Array.Clear(_speed);
            _started = true;
            return;
        }

        seconds = Math.Clamp(seconds, 1f / 240f, 1f);
        var speedGain = Gain(SpeedCutoff, seconds);
        var size = Math.Max(unit, 1e-3f);
        var perSecond = 1f / (seconds * size);
        var trail = cap * size;
        for (var i = 0; i < _length; i++)
        {
            var weight = _tightness is null ? 1f : _tightness[i];
            var quick = _quickness is null ? 1f : _quickness[i];
            var raw = values[i];
            var rate = (raw - _value[i]) * perSecond;
            _speed[i] += speedGain * (rate - _speed[i]);
            var cutoff = minCutoff * weight + beta * quick * MathF.Max(0f, MathF.Abs(_speed[i]) - gate);
            var next = _value[i] + Gain(cutoff, seconds) * (raw - _value[i]);
            if (trail > 0f)
            {
                var reach = trail / weight;
                next = Math.Clamp(next, raw - reach, raw + reach);
            }

            _value[i] = next;
            values[i] = next;
        }
    }

    // How much of the new number to take in: all of it for a very high cutoff, little of it for a low one.
    private static float Gain(float cutoff, float seconds)
    {
        var tau = 1f / (2f * MathF.PI * Math.Max(cutoff, 1e-3f));
        return 1f / (1f + tau / seconds);
    }
}
