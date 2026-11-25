namespace StreamStudio.Core.Audio;

/// <summary>The picture of a recording that she trims by: how loud it is, from start to end.</summary>
public static class Waveform
{
    /// <summary>How many bars the picture has.</summary>
    public const int Bars = 240;

    // A very quiet recording isn't stretched to the full height: that would just show the hiss.
    private const float QuietestScale = 0.05f;

    /// <summary>
    /// The loudest sample in each of <paramref name="bars"/> equal parts of <paramref name="stereo"/>, from 0 to 1,
    /// where 1 is the loudest part (or a bit more than a very quiet recording's loudest).
    /// </summary>
    public static float[] Build(ReadOnlySpan<float> stereo, int bars = Bars)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bars, 1);
        var result = new float[bars];
        var frames = stereo.Length / 2;
        if (frames == 0)
        {
            return result;
        }

        var loudest = 0f;
        for (var bar = 0; bar < bars; bar++)
        {
            var from = (int)((long)bar * frames / bars);
            var to = (int)((long)(bar + 1) * frames / bars);
            if (to <= from)
            {
                to = Math.Min(frames, from + 1);
            }

            var peak = 0f;
            for (var i = from * 2; i < to * 2; i++)
            {
                var value = MathF.Abs(stereo[i]);
                if (value > peak)
                {
                    peak = value;
                }
            }

            result[bar] = peak;
            loudest = MathF.Max(loudest, peak);
        }

        var scale = 1f / MathF.Max(loudest, QuietestScale);
        for (var bar = 0; bar < bars; bar++)
        {
            result[bar] = MathF.Min(1f, result[bar] * scale);
        }

        return result;
    }

    /// <summary>The loudest sample in <paramref name="stereo"/>, ignoring anything that isn't a number.</summary>
    public static float Peak(ReadOnlySpan<float> stereo)
    {
        var peak = 0f;
        foreach (var sample in stereo)
        {
            var value = MathF.Abs(sample);
            if (value > peak && float.IsFinite(value))
            {
                peak = value;
            }
        }

        return peak;
    }
}
