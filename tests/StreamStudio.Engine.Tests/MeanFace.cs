using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The face mesh of an average face, for tests that need landmarks but must not carry anyone's photo. It is the mean of
/// four public-domain portraits' meshes after lining them up, so it belongs to no one. Points are in a frame where the
/// origin is halfway between the outer corners of the eyes, the eye line is level, x goes right, y goes down, and the ear
/// to ear distance is 1.
/// </summary>
internal static partial class MeanFace
{
    private static readonly float[] s_points = Decode();

    /// <summary>478 points, three floats (x, y, depth) each.</summary>
    public static ReadOnlySpan<float> Points => s_points;

    // The head turns about an upright line through the middle of the ears, which are level with each other in this frame.
    private const float PivotDepth = 0.45f;

    /// <summary>
    /// Puts the face into a picture: the point between the eyes lands on (<paramref name="x"/>, <paramref name="y"/>), the
    /// face is <paramref name="width"/> pixels from ear to ear, tilted by <paramref name="roll"/> radians and turned away
    /// from the camera by <paramref name="yaw"/> radians.
    /// </summary>
    public static void Place(float x, float y, float width, float roll, Span<float> into, float yaw = 0f)
    {
        var (sinRoll, cosRoll) = MathF.SinCos(roll);
        var (sinYaw, cosYaw) = MathF.SinCos(yaw);
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var depth = s_points[i * 3 + 2] - PivotDepth;
            var px = s_points[i * 3] * cosYaw + depth * sinYaw;
            var py = s_points[i * 3 + 1];
            into[i * 3] = x + width * (px * cosRoll - py * sinRoll);
            into[i * 3 + 1] = y + width * (px * sinRoll + py * cosRoll);
            into[i * 3 + 2] = (PivotDepth + depth * cosYaw - s_points[i * 3] * sinYaw) * width;
        }
    }

    private static float[] Decode()
    {
        var bytes = Convert.FromBase64String(Encoded);
        var points = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, points, 0, bytes.Length);
        if (points.Length != FaceLandmarkLayout.Length)
            throw new InvalidOperationException("The average face doesn't have every point.");
        return points;
    }
}
