using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>Sums about the face mesh that the tracker and the masks both need.</summary>
internal static class FaceGeometry
{
    /// <summary>
    /// How far the head may turn before the makeup starts to fade, and when it is gone. Turned this far the far side of the
    /// face is hidden, so the mesh is mostly guessing.
    /// </summary>
    public const float YawFadeStart = 40f * MathF.PI / 180f;

    public const float YawFadeEnd = 65f * MathF.PI / 180f;

    // How far the nose sticks out in front of the line between the ears, as a share of the face's width.
    private const float NoseDepth = 0.7f;

    /// <summary>The patch to search first for a face the detector found: 1.5 times its box, turned by the line between the eyes.</summary>
    public static FaceRoi RoiFrom(FaceDetection face)
    {
        var k = face.Keypoints;
        var roll = MathF.Atan2(k[3] - k[1], k[2] - k[0]);
        return new FaceRoi(face.Box.CentreX, face.Box.CentreY, 1.5f * Math.Max(face.Box.Width, face.Box.Height), roll);
    }

    /// <summary>
    /// Where to look for the face in the next picture, from where it was in this one: the box round every point, measured
    /// with the head upright, grown by half.
    /// </summary>
    public static FaceRoi NextRoi(ReadOnlySpan<float> points)
    {
        var roll = Roll(points);
        var (sin, cos) = MathF.SinCos(roll);
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var x = points[i * 3];
            var y = points[i * 3 + 1];
            var along = x * cos + y * sin;
            var across = -x * sin + y * cos;
            minX = Math.Min(minX, along);
            maxX = Math.Max(maxX, along);
            minY = Math.Min(minY, across);
            maxY = Math.Max(maxY, across);
        }

        var centreAlong = (minX + maxX) * 0.5f;
        var centreAcross = (minY + maxY) * 0.5f;
        return new FaceRoi(
            centreAlong * cos - centreAcross * sin,
            centreAlong * sin + centreAcross * cos,
            1.5f * Math.Max(maxX - minX, maxY - minY),
            roll);
    }

    /// <summary>How far the head is tilted, read across the face from its right to its left: 0 when level, clockwise on screen when the head tilts.</summary>
    public static float Roll(ReadOnlySpan<float> points)
    {
        var acrossX = 0f;
        var acrossY = 0f;
        foreach (var (right, left) in s_mirrored)
        {
            acrossX += points[left * 3] - points[right * 3];
            acrossY += points[left * 3 + 1] - points[right * 3 + 1];
        }

        return MathF.Atan2(acrossY, acrossX);
    }

    /// <summary>
    /// The middle of the parts of the face that hold their shape (the forehead, the temples, the corners of the eyes and the
    /// top of the nose), so a blink or a word doesn't move it and one point's wobble barely does.
    /// </summary>
    public static Vector2 Middle(ReadOnlySpan<float> points)
    {
        var x = 0f;
        var y = 0f;
        foreach (var i in s_rigid)
        {
            x += points[i * 3];
            y += points[i * 3 + 1];
        }

        return new Vector2(x, y) / s_rigid.Length;
    }

    // Points that mirror each other across the face: every pair round the outline, and the corners of the eyes. The tilt
    // is read from all of them at once, longer pairs counting for more, so the wobble of any one point (the model's answer
    // is a pixel or two out in every look) barely turns it; read from the two eye corners alone, that wobble rocked the
    // whole look.
    private static readonly (int Right, int Left)[] s_mirrored = BuildMirrored();

    private static readonly int[] s_rigid = BuildRigid();

    private static (int Right, int Left)[] BuildMirrored()
    {
        // The outline starts at the top of the forehead and goes round, so point i mirrors point Length - i.
        var oval = FaceRegions.Oval;
        var pairs = new List<(int, int)>
        {
            (FaceRegions.RightEyeOuter, FaceRegions.LeftEyeOuter),
            (FaceRegions.RightEyeInner, FaceRegions.LeftEyeInner),
        };
        for (var i = 1; i < oval.Length / 2; i++)
        {
            pairs.Add((oval[oval.Length - i], oval[i]));
        }

        return [.. pairs];
    }

    private static int[] BuildRigid()
    {
        // The outline from ear to ear over the top of the head.
        var oval = FaceRegions.Oval;
        var points = new List<int>
        {
            FaceRegions.RightEyeOuter, FaceRegions.RightEyeInner, FaceRegions.LeftEyeInner, FaceRegions.LeftEyeOuter,
            FaceRegions.NoseBridge,
        };
        var ear = oval.IndexOf(FaceRegions.LeftEdge);
        for (var i = 0; i <= ear; i++)
        {
            points.Add(oval[i]);
            if (i > 0)
            {
                points.Add(oval[oval.Length - i]);
            }
        }

        return [.. points];
    }

    /// <summary>The box round every point.</summary>
    public static FaceBox Bounds(ReadOnlySpan<float> points)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var x = points[i * 3];
            var y = points[i * 3 + 1];
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        return new FaceBox(minX, minY, maxX, maxY);
    }

    /// <summary>The distance from ear to ear in picture pixels.</summary>
    public static float Width(ReadOnlySpan<float> points)
    {
        var a = FaceRegions.RightEdge * 3;
        var b = FaceRegions.LeftEdge * 3;
        var dx = points[b] - points[a];
        var dy = points[b + 1] - points[a + 1];
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// How far the head is turned away from the camera, in radians, 0 when facing it. Judged two ways, from how much nearer
    /// one ear is than the other and from how far the nose has slid off the middle, and the larger answer wins.
    /// </summary>
    public static float Yaw(ReadOnlySpan<float> points, float roll)
    {
        var (sin, cos) = MathF.SinCos(roll);
        var right = FaceRegions.RightEdge * 3;
        var left = FaceRegions.LeftEdge * 3;
        var across = (points[left] - points[right]) * cos + (points[left + 1] - points[right + 1]) * sin;
        if (across < 1f)
            return MathF.PI / 2f;

        var byDepth = MathF.Abs(MathF.Atan2(points[left + 2] - points[right + 2], across));

        var nose = FaceRegions.NoseTip * 3;
        var middleX = (points[left] + points[right]) * 0.5f;
        var middleY = (points[left + 1] + points[right + 1]) * 0.5f;
        var offset = (points[nose] - middleX) * cos + (points[nose + 1] - middleY) * sin;
        var byNose = MathF.Abs(MathF.Atan(offset / (NoseDepth * across)));

        return Math.Max(byDepth, byNose);
    }

    /// <summary>1 when the face is turned little enough to show in full, down to 0 when it is turned away.</summary>
    public static float VisibleAt(float yaw)
    {
        var t = Math.Clamp((yaw - YawFadeStart) / (YawFadeEnd - YawFadeStart), 0f, 1f);
        return 1f - t * t * (3f - 2f * t);
    }
}
