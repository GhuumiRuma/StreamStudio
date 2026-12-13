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
    private const float Farthest = 0.03f;

    // An eye as a whole is steadier to read than a point, so it is led from a lower speed, a little further and by more
    // than the rest; and its speed settles in about a look, as averaging over its points already takes the noise out.
    private const double QuickSettleTime = 0.035;
    private const float EyeGate = 0.25f;
    private const float EyeFarthest = 0.05f;
    private const float EyeGain = 1.2f;

    // A lid on its own, against the rest of its eye, is led only a little: a blink is over in a few looks and a full lead
    // sends the lids through each other.
    private const float LidGate = 0.5f;
    private const float LidFarthest = 0.012f;
    private const float LidGain = 0.4f;

    private readonly float[] _previous = new float[FaceLandmarkLayout.Points * 2];
    private readonly Vector2[] _speed = new Vector2[FaceLandmarkLayout.Points];
    private readonly Vector2[] _quick = new Vector2[FaceLandmarkLayout.Points];

    // The eyes' own points are not moved on one by one at the pace of the rest. Moving each lid at its own full speed
    // shoots the lids through each other on a blink, so the eye is moved on as one piece, which a blink leaves alone but
    // a nod or a turn of the head carries along, and each lid only a little on top.
    private static readonly float[] s_gain = BuildGain();
    private static readonly EyeGroup[] s_eyes = BuildEyes();

    // The edge of a turning face is the noisiest part of the mesh, so it is led only half as far.
    private const float EdgeGain = 0.5f;

    private double _at;
    private bool _started;

    private readonly record struct EyeGroup(int Outer, int Inner, int[] Points);

    private static float[] BuildGain()
    {
        var gain = new float[FaceLandmarkLayout.Points];
        for (var i = 0; i < gain.Length; i++)
        {
            gain[i] = FaceTightness.PerValue[i * FaceLandmarkLayout.Stride] >= FaceTightness.Eyes ? 0f
                : FaceTightness.IsEdge(i) ? EdgeGain
                : 1f;
        }

        return gain;
    }

    private static EyeGroup[] BuildEyes()
    {
        var groups = new List<EyeGroup>();
        foreach (var eye in FaceRegions.Eyes)
        {
            var points = new SortedSet<int> { eye.Outer, eye.Inner, eye.Iris };
            points.UnionWith(eye.Opening.ToArray());
            points.UnionWith(eye.UpperLid.ToArray());
            points.UnionWith(eye.LowerLid.ToArray());
            points.UnionWith(eye.Lid.ToArray());
            points.UnionWith(eye.IrisRing.ToArray());
            groups.Add(new EyeGroup(eye.Outer, eye.Inner, [.. points]));
        }

        return [.. groups];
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
            Array.Clear(_quick);
            Store(raw, now);
            _started = true;
            return;
        }

        if (gap < ShortestGap)
        {
            return;
        }

        var share = (float)(1 - Math.Exp(-gap / SettleTime));
        var quickShare = (float)(1 - Math.Exp(-gap / QuickSettleTime));
        var perSecond = (float)(1 / gap);
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var seen = new Vector2(
                (raw[i * FaceLandmarkLayout.Stride] - _previous[i * 2]) * perSecond,
                (raw[i * FaceLandmarkLayout.Stride + 1] - _previous[i * 2 + 1]) * perSecond);
            _speed[i] = Vector2.Lerp(_speed[i], seen, share);
            _quick[i] = Vector2.Lerp(_quick[i], seen, quickShare);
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
            Move(ahead, i, _speed[i] - faceSpeed, lead * s_gain[i], gate, farthest);
        }

        foreach (var eye in s_eyes)
        {
            // The eye as a whole follows the head quickly: averaged over its points the noise mostly cancels, and a
            // blink (the lids going opposite ways) cancels out of it too.
            var whole = Vector2.Zero;
            foreach (var i in eye.Points)
            {
                whole += _quick[i];
            }

            whole /= eye.Points.Length;
            var carried = whole - faceSpeed;
            var wholeGate = EyeGate * faceWidth;
            var wholeFarthest = EyeFarthest * faceWidth;
            var lidGate = LidGate * faceWidth;
            var lidFarthest = LidFarthest * faceWidth;
            foreach (var i in eye.Points)
            {
                Move(ahead, i, carried, lead * EyeGain, wholeGate, wholeFarthest);
                Move(ahead, i, _quick[i] - whole, lead * LidGain, lidGate, lidFarthest);
            }
        }
    }

    private static void Move(Span<float> ahead, int i, Vector2 relative, float lead, float gate, float farthest)
    {
        var speed = relative.Length();
        if (speed <= gate || lead <= 0f)
        {
            return;
        }

        var move = relative * ((speed - gate) / speed * lead);
        var length = move.Length();
        if (length > farthest)
        {
            move *= farthest / length;
        }

        ahead[i * FaceLandmarkLayout.Stride] += move.X;
        ahead[i * FaceLandmarkLayout.Stride + 1] += move.Y;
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
