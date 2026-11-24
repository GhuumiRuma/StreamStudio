using StreamStudio.Core.Sounds.Recorder;

namespace StreamStudio.Core.Recording;

/// <summary>
/// The recording itself: everything the recorder heard, at 48,000 a second in stereo, with each source added in at the
/// moment it was heard. Adding the sources up (instead of taking turns) lets a microphone and the speakers play at the
/// same time, and a source that said nothing for a while just leaves silence there.
/// </summary>
public sealed class RecordingTimeline
{
    public const int Rate = AudioResampler.OutputRate;

    /// <summary>A recorded sound can't be longer than this, so it always fits in the media library (about 11 MB).</summary>
    public const int MaxSeconds = 60;

    public const int MaxFrames = MaxSeconds * Rate;

    private readonly int _capFrames;
    private float[] _samples = new float[Rate * 2];

    public RecordingTimeline(int capFrames = MaxFrames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capFrames, 1);
        _capFrames = capFrames;
    }

    /// <summary>How long it can get, in frames.</summary>
    public int CapFrames => _capFrames;

    /// <summary>
    /// Adds stereo frames (left, right, left, right…) in at <paramref name="startFrame"/>, counted from when recording
    /// began. What came before the start, or would run past the longest allowed, is left out.
    /// </summary>
    public void Mix(long startFrame, ReadOnlySpan<float> stereo)
    {
        var frames = stereo.Length / 2;
        var skip = startFrame < 0 ? -startFrame : 0;
        if (skip >= frames || startFrame >= _capFrames)
        {
            return;
        }

        var first = (int)(startFrame + skip);
        var count = (int)Math.Min(frames - skip, _capFrames - first);
        var needed = (first + count) * 2;
        if (needed > _samples.Length)
        {
            Array.Resize(ref _samples, (int)Math.Min((long)_capFrames * 2, Math.Max(needed, (long)_samples.Length * 2)));
        }

        var source = stereo[(int)(skip * 2)..];
        var target = _samples.AsSpan(first * 2, count * 2);
        for (var i = 0; i < target.Length; i++)
        {
            target[i] += source[i];
        }
    }

    /// <summary>
    /// The recording, <paramref name="frames"/> long (never past the longest allowed). Sound that never came in is
    /// silence.
    /// </summary>
    public float[] Finish(int frames)
    {
        frames = Math.Clamp(frames, 0, _capFrames);
        var result = new float[frames * 2];
        Array.Copy(_samples, result, Math.Min(result.Length, _samples.Length));
        return result;
    }
}
