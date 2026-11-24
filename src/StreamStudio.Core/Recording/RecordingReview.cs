namespace StreamStudio.Core.Recording;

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
