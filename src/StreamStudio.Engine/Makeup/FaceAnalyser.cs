using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Looks at one small picture and works out what the video effect needs to draw a look on the faces in it: it follows the
/// faces, draws their masks into the shared pictures, and keeps a little of what it has learnt about each face from one
/// look to the next (the colour of the skin, and how fast the face moves and tilts).
/// </summary>
/// <remarks>Use it from one thread only. It never touches the graphics, so it can run anywhere.</remarks>
internal sealed class FaceAnalyser(IFaceDetector detector, IFaceLandmarker landmarker)
{
    // How long the skin colour takes to settle on a new reading, so a passing shadow doesn't flicker the tone.
    private const double SkinSettleTime = 0.4;

    // The mask pictures only get smaller after fewer faces have been about for this long, so a second face that
    // comes and goes doesn't have them reallocated every time.
    private const double ShrinkAfter = 3;

    // A face that hasn't been seen for longer than this starts again with no idea how fast it moves.
    private const double LongestGap = 0.5;

    // Two looks closer together than this say nothing about speed.
    private const double ShortestGap = 0.005;

    // Motion prediction must catch a start, stop or change of direction within a look, even at a low look rate.
    private const double MotionSettleTime = 0.020;

    // The speeds below these are measurement noise on a head held still, and are read as no movement at all. They fade
    // in up to twice the value, in face widths a second and radians a second.
    private const float StillSpeed = 0.15f;
    private const float StillSpin = 0.15f;

    // No face moves faster than this many of its own widths a second.
    private const float FastestFaceWidths = 3;

    // No head tilts faster than this, in radians a second (about 340 degrees).
    private const float FastestSpin = 6f;

    private const float Faintest = 0.001f;

    // Bridge at most one missed landmark result, and never keep it on screen beyond this age.
    internal const double MissingGrace = 0.1;

    // What the video effect is given for a skin colour when the look doesn't read it.
    private static readonly Vector3 s_unusedSkin = new(0.8f, 0.6f, 0.5f);

    private readonly FaceTracker _tracker = new(detector, landmarker);
    private readonly FaceMasks _masks = new();
    private readonly Dictionary<int, Memory> _memory = [];
    private readonly List<int> _forget = [];
    private readonly FaceEntry[] _entries = new FaceEntry[FaceTracker.Limit];
    private readonly float[] _ahead = new float[FaceLandmarkLayout.Length];
    private int _cycle;
    private int _columns = 1;
    private double _fewerSince = double.NaN;
    private int _tapWidth;
    private int _tapHeight;
    private double _lead;
    /// <summary>
    /// How many seconds a look takes to get on screen once it is taken, which the points of each face are moved on by.
    /// 0 (the start) leaves them where they were seen. It is clamped to <see cref="LongestLead"/>.
    /// </summary>
    public double Lead
    {
        get => _lead;
        set => _lead = Math.Clamp(value, 0, LongestLead);
    }

    /// <summary>The longest <see cref="Lead"/>, in seconds.</summary>
    internal const double LongestLead = 0.12;

    /// <summary>
    /// Finds the faces in a picture and draws the masks the look needs into <paramref name="atlas"/>, which is emptied
    /// first. The picture has to be taken from a source that is <paramref name="sourceWidth"/> by
    /// <paramref name="sourceHeight"/>, and <paramref name="capturedAt"/> says when, in seconds.
    /// </summary>
    public FaceFrame Analyse(TapImage tap, double capturedAt, int sourceWidth, int sourceHeight, MakeupSettings settings, MaskAtlas atlas)
    {
        if (settings.Needs == MaskPlanes.None)
        {
            Reset();
            return FaceFrame.Empty;
        }

        if (tap.Width != _tapWidth || tap.Height != _tapHeight)
        {
            Reset();
            _tapWidth = tap.Width;
            _tapHeight = tap.Height;
        }

        _tracker.MainOnly = settings.MainOnly;
        _tracker.Steadiness = settings.Steadiness;
        var faces = _tracker.Update(tap, capturedAt);

        ChooseColumns(faces.Count, capturedAt);
        if (!atlas.Resize(_columns))
        {
            atlas.Clear();
        }

        _cycle++;
        var needsSkinColour = MaskNeeds.NeedsSkinColour(settings.Needs);
        var kept = 0;
        foreach (var face in faces)
        {
            var memory = Remember(face.Id);
            var missing = face.Misses == 1 && memory.HasCentre &&
                capturedAt >= face.LastSeen && capturedAt - face.LastSeen <= MissingGrace;
            if (face.Visible <= Faintest && !missing)
            {
                memory.HasCentre = false;
                continue;
            }

            var width = Math.Max(FaceGeometry.Width(face.Points), 1f);
            var (velocity, spin) = missing
                ? (memory.Velocity, memory.Spin)
                : Follow(memory, face.Middle, face.Roi.Roll, width, capturedAt);

            // Put each point where it is heading by the time this look is on screen, so the lips and lids follow their
            // own movement; the face as a whole is carried on by the video effect.
            ReadOnlySpan<float> points = face.Points;
            if (!missing && Lead > 0)
            {
                face.Motion.Lead(face.Points, _ahead, velocity, (float)Lead, width);
                points = _ahead;
            }

            var cell = FaceCell.Around(points);
            if (!cell.IsUsable || !_masks.Build(points, cell, settings.Needs, settings.Shape))
            {
                memory.HasCentre = false;
                continue;
            }

            var skin = s_unusedSkin;
            var luma = 0.6f;
            if (needsSkinColour)
            {
                if (!missing && SkinColour.Estimate(_masks, tap, out var reading, out var light))
                {
                    SettleSkin(memory, reading, light, capturedAt);
                }
                else if (!memory.HasSkin)
                {
                    memory.HasCentre = false;
                    continue;
                }

                skin = memory.Skin;
                luma = memory.Luma;
            }

            if (missing)
            {
                memory.HasCentre = false;
            }
            else
            {
                memory.Visible = face.Visible;
            }

            atlas.Write(kept, _masks, settings.Needs);
            _entries[kept] = new FaceEntry(face.Id, kept, cell, missing ? memory.Visible : face.Visible,
                skin, luma, velocity, spin, missing ? face.LastSeen : null, FaceGeometry.Middle(face.Points));
            kept++;
        }

        Forget();
        var entries = kept == 0 ? [] : _entries.AsSpan(0, kept).ToArray();
        return new FaceFrame(capturedAt, sourceWidth, sourceHeight, tap.Width, tap.Height, atlas.Columns, settings.Needs, entries);
    }

    /// <summary>Starts again: the next look finds the faces from scratch and nothing is remembered about them.</summary>
    public void Reset()
    {
        _tracker.Reset();
        _memory.Clear();
        _fewerSince = double.NaN;
    }

    // Grows at once, and shrinks only after the smaller number has held for a while.
    private void ChooseColumns(int faces, double now)
    {
        var want = MaskAtlas.ColumnsFor(faces);
        if (want > _columns)
        {
            _columns = want;
            _fewerSince = double.NaN;
        }
        else if (want < _columns)
        {
            if (double.IsNaN(_fewerSince))
            {
                _fewerSince = now;
            }
            else if (now - _fewerSince >= ShrinkAfter)
            {
                _columns = want;
                _fewerSince = double.NaN;
            }
        }
        else
        {
            _fewerSince = double.NaN;
        }
    }

    private Memory Remember(int id)
    {
        if (!_memory.TryGetValue(id, out var memory))
        {
            memory = new Memory();
            _memory.Add(id, memory);
        }

        memory.Cycle = _cycle;
        return memory;
    }

    private static void SettleSkin(Memory memory, Vector3 reading, float light, double now)
    {
        if (!memory.HasSkin)
        {
            memory.HasSkin = true;
            memory.Skin = reading;
            memory.Luma = light;
        }
        else
        {
            var share = (float)(1 - Math.Exp(-Math.Max(0, now - memory.SkinAt) / SkinSettleTime));
            memory.Skin = Vector3.Lerp(memory.Skin, reading, share);
            memory.Luma += (light - memory.Luma) * share;
        }

        memory.SkinAt = now;
    }

    // How fast the steady middle of the face is moving, in pixels of the small picture a second, and how fast the head is
    // tilting, in radians a second, both a little smoothed.
    private static (Vector2 Velocity, float Spin) Follow(Memory memory, Vector2 centre, float roll, float faceWidth, double now)
    {
        // Use the model's own answer, not the steadied mesh: smoothing it twice delays stops and changes of direction.
        if (!memory.HasCentre || now - memory.CentreAt > LongestGap)
        {
            memory.HasCentre = true;
            memory.Velocity = Vector2.Zero;
            memory.Spin = 0f;
            memory.Centre = centre;
            memory.Roll = roll;
            memory.CentreAt = now;
            return (Vector2.Zero, 0f);
        }

        var gap = now - memory.CentreAt;
        if (gap >= ShortestGap)
        {
            var seen = (centre - memory.Centre) / (float)gap;
            var share = (float)(1 - Math.Exp(-gap / MotionSettleTime));
            var velocity = Vector2.Lerp(memory.Velocity, seen, share);
            var most = FastestFaceWidths * faceWidth;
            var speed = velocity.Length();
            if (speed > most)
            {
                velocity *= most / speed;
            }

            // The shortest way round, so a head that goes past straight up in the picture isn't taken to spin.
            var turned = MathF.IEEERemainder(roll - memory.Roll, MathF.Tau) / (float)gap;
            memory.Spin = Math.Clamp(memory.Spin + (turned - memory.Spin) * share, -FastestSpin, FastestSpin);
            memory.Velocity = velocity;
            memory.Centre = centre;
            memory.Roll = roll;
            memory.CentreAt = now;
        }

        return (WithoutNoise(memory.Velocity, StillSpeed * faceWidth), WithoutNoise(memory.Spin, StillSpin));
    }

    // Fades a speed in over the noise floor, keeping its direction: nothing at or below the floor, all of it from
    // twice the floor up, so a real movement is not weakened.
    private static float WithoutNoise(float value, float floor) =>
        value * Math.Clamp((MathF.Abs(value) - floor) / floor, 0f, 1f);

    private static Vector2 WithoutNoise(Vector2 value, float floor) =>
        value * Math.Clamp((value.Length() - floor) / floor, 0f, 1f);

    // Lets go of what was remembered about the faces the tracking no longer holds.
    private void Forget()
    {
        foreach (var (id, memory) in _memory)
        {
            if (memory.Cycle != _cycle)
            {
                _forget.Add(id);
            }
        }

        foreach (var id in _forget)
        {
            _memory.Remove(id);
        }

        _forget.Clear();
    }

    private sealed class Memory
    {
        public int Cycle;
        public bool HasSkin;
        public Vector3 Skin;
        public float Luma;
        public double SkinAt;
        public bool HasCentre;
        public Vector2 Centre;
        public float Roll;
        public double CentreAt;
        public Vector2 Velocity;
        public float Spin;
        public float Visible;
    }
}
