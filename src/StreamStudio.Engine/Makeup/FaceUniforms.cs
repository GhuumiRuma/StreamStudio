using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Turns the faces of the latest look at the picture into the numbers the video effect reads them from, each time the
/// picture is drawn. It brings a face in and out gently, and moves and tilts it a little the way it was going, so the makeup
/// follows a face that is moving between one look and the next.
/// </summary>
/// <remarks>Graphics thread only.</remarks>
internal sealed class FaceUniforms
{
    /// <summary>How many numbers the video effect reads: four registers of four for each face it can work on.</summary>
    public const int Floats = MakeupEffect.FaceRegisters * 4;

    private const int FloatsPerFace = MakeupEffect.FaceRows * 4;

    // Seconds for a face to come all the way in, and all the way out.
    private const float FadeInTime = 0.15f;
    private const float FadeOutTime = 0.2f;

    // The longest gap between two draws that counts as time passing, so a pause doesn't jump the fades.
    private const double LongestStep = 0.1;

    // A look is only moved on this far, however old it gets.
    private const double LongestMove = 0.12;

    // And never by more than this much of the width of the face.
    private const float FarthestMove = 0.25f;

    // A look is only turned on by this much, in radians (about nine degrees), however fast the head was tilting.
    private const float FarthestTurn = 0.15f;

    // Seconds for a face to glide onto the place a new look puts it, after being drawn somewhere a little different.
    private const float GlideTime = 0.045f;

    // A difference bigger than this (a share of the face's width, or radians) is a real jump, not a hop to smooth over.
    private const float LargestHop = 0.2f;
    private const float LargestTwist = 0.25f;

    // Too faint to be worth drawing.
    private const float Faintest = 0.001f;

    private readonly Dictionary<int, Fade> _fades = [];
    private readonly List<int> _forget = [];
    private double _last = double.NaN;
    private int _stamp;

    /// <summary>
    /// Fills <paramref name="floats"/> (which has to be <see cref="Floats"/> long) and says how many faces to draw. The
    /// faces come first, with no gaps; whatever is left over is zero.
    /// </summary>
    public int Build(FaceFrame frame, double now, Span<float> floats)
    {
        floats.Clear();
        var step = double.IsNaN(_last) ? 0 : Math.Clamp(now - _last, 0, LongestStep);
        _last = now;
        _stamp++;

        var count = 0;
        if (frame.TapWidth > 0 && frame.TapHeight > 0)
        {
            var scaleX = (float)frame.SourceWidth / frame.TapWidth;
            var scaleY = (float)frame.SourceHeight / frame.TapHeight;
            var age = (float)Math.Clamp(now - frame.CapturedAt, 0, LongestMove);
            foreach (var face in frame.Faces)
            {
                if (!_fades.TryGetValue(face.Id, out var fade))
                {
                    fade = new Fade();
                    _fades.Add(face.Id, fade);
                }

                fade.Stamp = _stamp;
                fade.Value = Ramp(fade.Value, face.Visible, (float)step);
                if (fade.Value < Faintest || count == MakeupEffect.FaceLimit)
                {
                    continue;
                }

                var move = face.Velocity * age;
                var farthest = FarthestMove * face.Cell.FaceWidth;
                var length = move.Length();
                if (length > farthest)
                {
                    move *= farthest / length;
                }

                var turn = Math.Clamp(face.Spin * age, -FarthestTurn, FarthestTurn);
                SettleIn(fade, frame, face, ref move, ref turn, (float)step);
                var at = floats.Slice(count * FloatsPerFace, FloatsPerFace);
                face.Cell.WriteRows(at, scaleX, scaleY, move.X, move.Y, fade.Value, turn);
                var place = MaskAtlas.RectOf(frame.AtlasColumns, face.Slot);
                at[8] = place.X;
                at[9] = place.Y;
                at[10] = place.Z;
                at[11] = place.W;
                at[12] = face.Skin.X;
                at[13] = face.Skin.Y;
                at[14] = face.Skin.Z;
                at[15] = face.Luma;
                count++;
            }
        }

        // A face that isn't in the frame is gone at once: its place in the mask pictures may already hold another face.
        foreach (var (id, fade) in _fades)
        {
            if (fade.Stamp != _stamp)
            {
                _forget.Add(id);
            }
        }

        foreach (var id in _forget)
        {
            _fades.Remove(id);
        }

        _forget.Clear();
        return count;
    }

    /// <summary>Forgets every face, so the next ones come in from nothing.</summary>
    public void Reset()
    {
        _fades.Clear();
        _last = double.NaN;
    }

    private static float Ramp(float value, float target, float step) =>
        target > value
            ? Math.Min(target, value + step / FadeInTime)
            : Math.Max(target, value - step / FadeOutTime);

    // When a new look arrives the face's predicted place rarely matches where it was drawn a moment ago, and drawing the
    // new place at once makes the makeup hop. Instead the face starts from where it was last drawn and eases onto the
    // new place, so the makeup glides from look to look. `move` and `turn` are replaced by the place to draw now.
    private static void SettleIn(Fade fade, FaceFrame frame, in FaceEntry face, ref Vector2 move, ref float turn, float step)
    {
        var target = new Vector2(face.Cell.CentreX, face.Cell.CentreY) + move;
        var targetRoll = face.Cell.Roll + turn;
        if (!ReferenceEquals(fade.Frame, frame))
        {
            fade.Offset = Vector2.Zero;
            fade.OffsetTurn = 0f;
            if (fade.HasShown)
            {
                var hop = fade.Shown - target;
                var twist = MathF.IEEERemainder(fade.ShownRoll - targetRoll, MathF.Tau);
                if (hop.Length() <= LargestHop * face.Cell.FaceWidth && MathF.Abs(twist) <= LargestTwist)
                {
                    fade.Offset = hop;
                    fade.OffsetTurn = twist;
                }
            }

            fade.Frame = frame;
        }
        else
        {
            var keep = MathF.Exp(-step / GlideTime);
            fade.Offset *= keep;
            fade.OffsetTurn *= keep;
        }

        move += fade.Offset;
        turn += fade.OffsetTurn;
        fade.Shown = target + fade.Offset;
        fade.ShownRoll = targetRoll + fade.OffsetTurn;
        fade.HasShown = true;
    }

    private sealed class Fade
    {
        public float Value;
        public int Stamp;
        public FaceFrame? Frame;
        public bool HasShown;
        public Vector2 Shown;
        public float ShownRoll;
        public Vector2 Offset;
        public float OffsetTurn;
    }
}
