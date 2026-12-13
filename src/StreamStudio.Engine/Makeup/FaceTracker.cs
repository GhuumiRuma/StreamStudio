namespace StreamStudio.Engine.Makeup;

/// <summary>One face being followed from picture to picture.</summary>
internal sealed class TrackedFace(int id)
{
    /// <summary>Stays the same for as long as the face is followed, so its makeup doesn't jump to someone else.</summary>
    public int Id { get; } = id;

    /// <summary>Every point of the mesh, steadied: x, y and depth for each, in picture pixels.</summary>
    public float[] Points { get; } = new float[FaceLandmarkLayout.Length];

    /// <summary>The box round the mesh.</summary>
    public FaceBox Box { get; internal set; }

    /// <summary>How far the head is tilted, in radians.</summary>
    public float Roll { get; internal set; }

    /// <summary>How far the head is turned away from the camera, in radians.</summary>
    public float Yaw { get; internal set; }

    /// <summary>How sure the model is that this is a face, 0 to 1.</summary>
    public float Presence { get; internal set; }

    /// <summary>How fully to show the makeup, 0 to 1: less when the head is turned away or the model is unsure.</summary>
    public float Visible { get; internal set; }

    /// <summary>When the mesh was last updated, in seconds on the clock the tracker was given.</summary>
    public double LastSeen { get; internal set; }

    internal FaceRoi Roi;

    // The middle of the steady parts of the model's own answer, which how fast the head moves is measured from.
    internal System.Numerics.Vector2 Middle;
    internal int Misses;
    internal OneEuroFilter Filter { get; } = new(FaceLandmarkLayout.Length, FaceTightness.PerValue, FaceTightness.Quickness);

    /// <summary>How fast each point of the mesh is moving, from the model's own answers.</summary>
    internal MeshMotion Motion { get; } = new();
}

/// <summary>
/// Finds the faces in each picture and follows them from one to the next. A face that is already being followed costs one
/// run of the landmark model, placed where the face was a moment ago; the detector only runs now and then, to find faces
/// that have just arrived, and straight away when one is lost.
/// </summary>
/// <remarks>Used from one thread only. The faces it returns are updated in place by the next call, so copy what you need.</remarks>
internal sealed class FaceTracker(IFaceDetector detector, IFaceLandmarker landmarker)
{
    public const int Limit = MakeupEffect.FaceLimit;

    // Below this the model isn't sure there is a face in the patch, and its mesh isn't trusted.
    private const float KeepPresence = 0.5f;

    // From here up the face is shown in full; in between it fades.
    private const float FullPresence = 0.85f;

    private const int MissesBeforeLoss = 2;

    // Seconds between looks for new faces while the faces being followed are fine.
    private const double LookEvery = 0.45;

    // How much bigger (across, so the square root of the area) a face must be than the main face, and for how many
    // seconds, before it takes over. ReelForge follows the same rule, so "main face" means the same in both apps.
    private const float Clearly = 1.25f;
    private const float SwitchRatio = Clearly * Clearly;
    private const double SwitchAfter = 0.5;

    // How much of two boxes' area they must share to be the same face.
    private const float SameFace = 0.3f;
    private const float Duplicate = 0.55f;

    // How quickly the steadying lets go when a face really moves (hertz for each face width a second above StillSpeed).
    private const float Beta = 60f;

    // Slower than this (face widths a second) counts as holding still: the model's own wobble reads as about this much
    // speed, and shouldn't loosen the steadying.
    private const float StillSpeed = 0.12f;

    // The furthest the steadied mesh may trail the model's answer, in face widths: a little at the quick end of the
    // steadiness setting, more at the calm end. Without it a blink or a glance is smoothed away before it is seen.
    private const float TrailLeast = 0.002f;
    private const float TrailMost = 0.009f;

    private readonly List<TrackedFace> _faces = [];
    private readonly List<FaceDetection> _candidates = [];
    private readonly List<FaceDetection> _loose = [];
    private readonly List<TrackedFace> _claimed = [];
    private readonly float[] _raw = new float[FaceLandmarkLayout.Length];
    private int _nextId = 1;
    private double _lastLook = double.NegativeInfinity;
    private double _challengerSince = double.NaN;
    private FaceBox _challenger;

    /// <summary>True to follow only the biggest face; false to follow everyone, up to <see cref="Limit"/> faces.</summary>
    public bool MainOnly { get; set; }

    /// <summary>0 to 1: how much to steady the mesh while the face is still. More is calmer but slower to settle.</summary>
    public float Steadiness { get; set; } = 0.5f;

    public IReadOnlyList<TrackedFace> Faces => _faces;

    // From 4 hertz (barely steadied) down to half a hertz (very calm), spaced evenly on a log scale.
    private float MinCutoff => 4f * MathF.Pow(0.125f, Math.Clamp(Steadiness, 0f, 1f));

    private float Trail => TrailLeast + (TrailMost - TrailLeast) * Math.Clamp(Steadiness, 0f, 1f);

    /// <summary>Forgets every face, as when the picture changes size.</summary>
    public void Reset()
    {
        _faces.Clear();
        _lastLook = double.NegativeInfinity;
        _challengerSince = double.NaN;
    }

    /// <summary>Takes the next picture and returns the faces in it. <paramref name="now"/> is seconds on any steady clock.</summary>
    public IReadOnlyList<TrackedFace> Update(TapImage image, double now)
    {
        if (MainOnly && _faces.Count > 1)
        {
            var main = ChooseMain(_faces, static f => f.Box);
            _faces.RemoveAll(f => f != main);
        }

        var lost = false;
        foreach (var face in _faces)
        {
            if (!Follow(face, image, now))
                lost = true;
        }

        var limit = MainOnly ? 1 : Limit;
        var wantsMore = _faces.Count < limit || MainOnly;
        var every = double.IsNaN(_challengerSince) ? LookEvery : LookEvery / 3;
        if (_faces.Count == 0 || lost || (wantsMore && now - _lastLook >= every))
            Look(image, now, limit);

        _faces.RemoveAll(f => f.Misses >= MissesBeforeLoss);
        RemoveDuplicates();
        return _faces;
    }

    private bool Follow(TrackedFace face, TapImage image, double now)
    {
        var presence = landmarker.Landmarks(image, face.Roi, _raw);
        face.Presence = presence;
        if (presence < KeepPresence)
        {
            face.Visible = 0f;
            face.Misses++;
            return false;
        }

        face.Misses = 0;
        Accept(face, now);
        return true;
    }

    // Takes the mesh in _raw as the face's newest position.
    private void Accept(TrackedFace face, double now)
    {
        // The next search follows the model's own answer, not the steadied copy, so a quick move isn't left behind.
        face.Roi = FaceGeometry.NextRoi(_raw);
        face.Middle = FaceGeometry.Middle(_raw);

        var seconds = (float)(now - face.LastSeen);
        if (seconds > 0.5f)
            face.Filter.Reset();
        face.Motion.Update(_raw, now);
        face.Filter.Apply(_raw, seconds, MinCutoff, Beta, Math.Max(FaceGeometry.Width(_raw), 1f), StillSpeed, Trail);
        _raw.CopyTo(face.Points, 0);

        face.LastSeen = now;
        face.Box = FaceGeometry.Bounds(face.Points);
        face.Roll = FaceGeometry.Roll(face.Points);
        face.Yaw = FaceGeometry.Yaw(face.Points, face.Roll);
        var sure = Math.Clamp((face.Presence - KeepPresence) / (FullPresence - KeepPresence), 0f, 1f);
        face.Visible = FaceGeometry.VisibleAt(face.Yaw) * sure * sure * (3f - 2f * sure);
    }

    private void Look(TapImage image, double now, int limit)
    {
        _lastLook = now;
        var found = detector.Detect(image);
        if (found.Count == 0)
        {
            _challengerSince = double.NaN;
            return;
        }

        // The biggest first, so when there are more faces than room, the nearest ones win.
        _candidates.Clear();
        _candidates.AddRange(found);
        _candidates.Sort((a, b) => b.Box.Area.CompareTo(a.Box.Area));

        // With nobody followed yet, the main face is chosen the way ReelForge chooses it.
        if (MainOnly && _faces.Count == 0)
        {
            var first = ChooseMain(_candidates, static d => d.Box);
            _candidates.Remove(first);
            _candidates.Insert(0, first);
        }

        // First the faces already being followed claim the detections that sit on them.
        _claimed.Clear();
        _loose.Clear();
        var mainArea = 0f;
        var main = MainOnly && _faces.Count == 1 ? _faces[0] : null;
        foreach (var detection in _candidates)
        {
            var owner = OwnerOf(detection);
            if (owner is null)
            {
                _loose.Add(detection);
                continue;
            }

            _claimed.Add(owner);
            if (owner == main)
                mainArea = detection.Box.Area;
            if (owner.Misses > 0)
                Reseat(owner, detection, image, now);
        }

        // What's left is a new face, or a lost one that turned up somewhere else.
        var biggestLoose = (FaceDetection?)null;
        foreach (var detection in _loose)
        {
            var returning = NearestLost(detection);
            if (returning is not null)
            {
                _claimed.Add(returning);
                Reseat(returning, detection, image, now);
            }
            else if (_faces.Count < limit)
            {
                Seed(detection, image, now);
            }
            else if (MainOnly)
            {
                biggestLoose ??= detection;
            }
        }

        if (main is null || mainArea <= 0f || biggestLoose is null)
        {
            _challengerSince = double.NaN;
            return;
        }

        ConsiderSwitch(main, mainArea, biggestLoose, image, now);
    }

    // A bigger face has turned up beside the main one. It only takes over once it has stayed bigger for a while.
    private void ConsiderSwitch(TrackedFace main, float mainArea, FaceDetection challenger, TapImage image, double now)
    {
        if (challenger.Box.Area < mainArea * SwitchRatio)
        {
            _challengerSince = double.NaN;
            return;
        }

        if (double.IsNaN(_challengerSince) || FaceBox.Overlap(_challenger, challenger.Box) < SameFace)
            _challengerSince = now;
        _challenger = challenger.Box;
        if (now - _challengerSince < SwitchAfter)
            return;

        _challengerSince = double.NaN;
        if (Seed(challenger, image, now) is not null)
            _faces.Remove(main);
    }

    // The face "main face" goes to when none holds the spot: the biggest, or, when others aren't clearly smaller than it,
    // the one furthest left, so the pick doesn't hang on a few pixels.
    private static T ChooseMain<T>(IReadOnlyList<T> items, Func<T, FaceBox> box)
    {
        var biggest = items[0];
        foreach (var item in items)
        {
            if (box(item).Area > box(biggest).Area)
                biggest = item;
        }

        var area = box(biggest).Area;
        var chosen = biggest;
        foreach (var item in items)
        {
            var b = box(item);
            if (area <= b.Area * SwitchRatio && b.CentreX < box(chosen).CentreX)
                chosen = item;
        }

        return chosen;
    }

    // The followed face a detection sits on: the one whose box it shares the most with, if it shares enough.
    private TrackedFace? OwnerOf(FaceDetection detection)
    {
        TrackedFace? best = null;
        var bestOverlap = SameFace;
        foreach (var face in _faces)
        {
            if (_claimed.Contains(face))
                continue;
            var overlap = FaceBox.Overlap(face.Box, detection.Box);
            if (overlap > bestOverlap)
            {
                best = face;
                bestOverlap = overlap;
            }
        }

        return best;
    }

    private TrackedFace? NearestLost(FaceDetection detection)
    {
        TrackedFace? best = null;
        var bestDistance = float.MaxValue;
        foreach (var face in _faces)
        {
            if (face.Misses == 0 || _claimed.Contains(face))
                continue;
            var dx = face.Box.CentreX - detection.Box.CentreX;
            var dy = face.Box.CentreY - detection.Box.CentreY;
            var distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                best = face;
                bestDistance = distance;
            }
        }

        return best;
    }

    // Starts following a face the detector found, if the landmark model agrees there is a face there.
    private TrackedFace? Seed(FaceDetection detection, TapImage image, double now)
    {
        var presence = landmarker.Landmarks(image, FaceGeometry.RoiFrom(detection), _raw);
        if (presence < KeepPresence)
            return null;

        var face = new TrackedFace(_nextId++) { Presence = presence, LastSeen = now };
        Accept(face, now);
        _faces.Add(face);
        return face;
    }

    // A face that was lost has been found again: carry on with it from the detector's patch.
    private void Reseat(TrackedFace face, FaceDetection detection, TapImage image, double now)
    {
        var presence = landmarker.Landmarks(image, FaceGeometry.RoiFrom(detection), _raw);
        if (presence < KeepPresence)
            return;

        face.Presence = presence;
        face.Misses = 0;
        face.Filter.Reset();
        face.Motion.Reset();
        Accept(face, now);
    }

    // Two followers can end up on one face; the older one stays.
    private void RemoveDuplicates()
    {
        for (var i = 0; i < _faces.Count; i++)
        {
            for (var j = _faces.Count - 1; j > i; j--)
            {
                if (FaceBox.Overlap(_faces[i].Box, _faces[j].Box) > Duplicate)
                    _faces.RemoveAt(j);
            }
        }
    }
}
