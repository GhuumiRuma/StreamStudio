namespace StreamStudio.Engine.Makeup;

/// <summary>A rectangle in picture pixels.</summary>
internal readonly record struct FaceBox(float X1, float Y1, float X2, float Y2)
{
    public float Width => X2 - X1;
    public float Height => Y2 - Y1;
    public float CentreX => (X1 + X2) * 0.5f;
    public float CentreY => (Y1 + Y2) * 0.5f;
    public float Area => Math.Max(Width, 0f) * Math.Max(Height, 0f);

    /// <summary>How much of the two boxes' combined area they share, 0 to 1.</summary>
    public static float Overlap(FaceBox a, FaceBox b)
    {
        var w = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
        var h = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        if (w <= 0f || h <= 0f)
            return 0f;
        var shared = w * h;
        var total = a.Area + b.Area - shared;
        return total <= 0f ? 0f : shared / total;
    }

    public bool Contains(float x, float y) => x >= X1 && x <= X2 && y >= Y1 && y <= Y2;
}

/// <summary>One face found by the detector. Keypoints are right eye, left eye, nose, mouth, right ear, left ear (x then y).</summary>
internal sealed record FaceDetection(float Score, FaceBox Box, float[] Keypoints);

/// <summary>
/// The square patch the landmark model looks at: where its centre is, how long its sides are and how far the face is
/// turned (radians, clockwise on screen, 0 when the eyes are level).
/// </summary>
internal readonly record struct FaceRoi(float CentreX, float CentreY, float Side, float Roll);

/// <summary>The landmark model's answer for one face.</summary>
internal static class FaceLandmarkLayout
{
    /// <summary>Points per face: 468 mesh points and ten for the irises.</summary>
    public const int Points = 478;

    /// <summary>Floats per point (x, y, depth).</summary>
    public const int Stride = 3;

    public const int Length = Points * Stride;
}

/// <summary>Finds faces in a picture.</summary>
internal interface IFaceDetector
{
    IReadOnlyList<FaceDetection> Detect(TapImage image);
}

/// <summary>Places the face mesh on a face inside a patch of the picture.</summary>
internal interface IFaceLandmarker
{
    /// <summary>
    /// Fills <paramref name="landmarks"/> (x, y, depth per point, in picture pixels) and returns how sure the model is that
    /// there is a face in the patch, 0 to 1.
    /// </summary>
    float Landmarks(TapImage image, FaceRoi roi, Span<float> landmarks);
}
