namespace StreamStudio.Core.Recording;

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

/// <summary>Where a recording starts and stops being worth keeping: the quiet before and after it is cut off.</summary>
public static class TrimSuggestion
{
    /// <summary>About -50 dB: quieter than this is room hiss, not a sound.</summary>
    public const float Threshold = 0.003f;

    private const int Rate = RecordingTimeline.Rate;
    private const int WindowFrames = Rate / 100;

    /// <summary>A little is kept before the first sound, so its beginning isn't clipped.</summary>
    public const int LeadFrames = Rate * 8 / 100;

    /// <summary>And more after the last one, so it can fade away.</summary>
    public const int TailFrames = Rate / 5;

    /// <summary>
    /// The part of <paramref name="stereo"/> from the first sound to the last, with a little kept either side. False
    /// when there's no sound in it at all.
    /// </summary>
    public static bool TryFind(ReadOnlySpan<float> stereo, out int startFrame, out int endFrame)
    {
        var frames = stereo.Length / 2;
        var first = -1;
        var last = -1;
        for (var from = 0; from < frames; from += WindowFrames)
        {
            var to = Math.Min(frames, from + WindowFrames);
            if (!IsLoud(stereo[(from * 2)..(to * 2)]))
            {
                continue;
            }

            if (first < 0)
            {
                first = from;
            }

            last = to;
        }

        if (first < 0)
        {
            startFrame = 0;
            endFrame = frames;
            return false;
        }

        startFrame = Math.Max(0, first - LeadFrames);
        endFrame = Math.Min(frames, last + TailFrames);
        return true;
    }

    private static bool IsLoud(ReadOnlySpan<float> window)
    {
        foreach (var sample in window)
        {
            if (MathF.Abs(sample) >= Threshold)
            {
                return true;
            }
        }

        return false;
    }
}
