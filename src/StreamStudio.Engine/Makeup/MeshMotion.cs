using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// How fast each point of a face mesh is moving, so the lips and eyelids can be put where they will be by the time the
/// look is on screen, not just the face as a whole. A blink, a mouth opening or a nod moves them differently from the
/// middle of the face, and the whole-face prediction can't follow that.
/// </summary>
/// <remarks>Face thread only.</remarks>
internal sealed class MeshMotion
{
    // Seconds for the speed of a point to settle on a new reading. The model's answer is a few pixels out in every look,
    // and the speed is that difference over 30 or 40 ms, so a short time here turns the wobble into a rush of speed.
    private const double SettleTime = 0.10;

    // A face that hasn't been seen for longer than this starts again with no idea how fast its points move.
    private const double LongestGap = 0.5;

    // Two looks closer together than this say nothing about speed.
    private const double ShortestGap = 0.005;

    // Slower than this, in face widths a second, is the model's own wobble and is left alone, as the steadying does.
    private const float Gate = 0.5f;

    // No point is moved on by more than this share of the face's width.
    private const float Farthest = 0.02f;

    private readonly float[] _previous = new float[FaceLandmarkLayout.Points * 2];
    private readonly Vector2[] _speed = new Vector2[FaceLandmarkLayout.Points];

    // The eyes are not moved on at all. A blink closes in one or two looks and opens again as fast, so a lid's speed
    // says where it has been, not where it is going, and moving it on shoots the lids through each other. Replaying a
    // recording of a face, the lead also made the eyes no more accurate; the steadying already follows them closely.
    private static readonly float[] s_gain = BuildGain();

    private double _at;
    private bool _started;

    private static float[] BuildGain()
    {
        var gain = new float[FaceLandmarkLayout.Points];
        for (var i = 0; i < gain.Length; i++)
        {
            gain[i] = FaceTightness.PerValue[i * FaceLandmarkLayout.Stride] >= FaceTightness.Eyes ? 0f : 1f;
        }

        return gain;
    }

    /// <summary>Forgets how the points were moving.</summary>
    public void Reset() => _started = false;

    /// <summary>Takes the model's own answer for the newest look, before it is steadied. <paramref name="now"/> is in seconds.</summary>
    public void Update(ReadOnlySpan<float> raw, double now)
    {
        var gap = now - _at;
        if (!_started || gap > LongestGap)
        {
            Array.Clear(_speed);
            Store(raw, now);
            _started = true;
            return;
        }

        if (gap < ShortestGap)
        {
            return;
        }

        var share = (float)(1 - Math.Exp(-gap / SettleTime));
        var perSecond = (float)(1 / gap);
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var seen = new Vector2(
                (raw[i * FaceLandmarkLayout.Stride] - _previous[i * 2]) * perSecond,
                (raw[i * FaceLandmarkLayout.Stride + 1] - _previous[i * 2 + 1]) * perSecond);
            _speed[i] = Vector2.Lerp(_speed[i], seen, share);
        }

        Store(raw, now);
    }

    /// <summary>
    /// Moves each point on by <paramref name="lead"/> seconds of how it moves compared with the face as a whole, which
    /// <paramref name="faceSpeed"/> (pixels a second) is already carrying along. Little movements are left out, and no
    /// point goes far, so a wobble in the model's answer can't be thrown on to the screen.
    /// </summary>
    /// <param name="points">The steadied mesh.</param>
    /// <param name="ahead">Receives the moved mesh; as long as <paramref name="points"/>.</param>
    public void Lead(ReadOnlySpan<float> points, Span<float> ahead, Vector2 faceSpeed, float lead, float faceWidth)
    {
        points.CopyTo(ahead);
        if (!_started || lead <= 0f)
        {
            return;
        }

        var gate = Gate * faceWidth;
        var farthest = Farthest * faceWidth;
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var relative = _speed[i] - faceSpeed;
            var speed = relative.Length();
            if (speed <= gate)
            {
                continue;
            }

            var move = relative * ((speed - gate) / speed * lead * s_gain[i]);
            var length = move.Length();
            if (length > farthest)
            {
                move *= farthest / length;
            }

            ahead[i * FaceLandmarkLayout.Stride] += move.X;
            ahead[i * FaceLandmarkLayout.Stride + 1] += move.Y;
        }
    }

    private void Store(ReadOnlySpan<float> raw, double now)
    {
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            _previous[i * 2] = raw[i * FaceLandmarkLayout.Stride];
            _previous[i * 2 + 1] = raw[i * FaceLandmarkLayout.Stride + 1];
        }

        _at = now;
    }
}
