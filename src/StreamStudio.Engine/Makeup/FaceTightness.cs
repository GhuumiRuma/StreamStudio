namespace StreamStudio.Engine.Makeup;

/// <summary>
/// How tightly each number of the mesh is made to follow the model, against how still it is held. The eyes get the most
/// slack to follow, because they are small, quick (a blink is over in a tenth of a second) and the places where makeup
/// lagging behind shows most. The lips and brows get a little, the rest of the face none, and depth is held calmer than
/// the rest because it only decides how much to fade the makeup when the head turns.
/// </summary>
internal static class FaceTightness
{
    /// <summary>The lids, the eye corners and the iris.</summary>
    public const float Eyes = 2.6f;

    /// <summary>The lips, the brows and the skin round the eyes.</summary>
    public const float Features = 1.5f;

    /// <summary>The cheeks, jaw, forehead and nose: held a little stiller, as the contour and blush drawn from them show every wobble.</summary>
    public const float Rest = 0.7f;

    /// <summary>The depth of every point.</summary>
    public const float Depth = 0.5f;

    /// <summary>One weight for each number of the mesh (x, y and depth for each point, in that order), where 1 is the plain setting.</summary>
    public static float[] PerValue { get; } = Build();

    /// <summary>How readily the edge of the face lets go as it speeds up: less than the rest, as it is noisy while the head turns.</summary>
    public const float EdgeQuickness = 0.45f;

    private static readonly bool[] s_edge = BuildEdge();

    /// <summary>How readily each number of the mesh lets go as it speeds up, where 1 is the plain setting.</summary>
    public static float[] Quickness { get; } = BuildQuickness();

    /// <summary>Whether a point is on the edge of the face: the jaw, the chin and the temples.</summary>
    public static bool IsEdge(int point) => s_edge[point];

    private static bool[] BuildEdge()
    {
        var edge = new bool[FaceLandmarkLayout.Points];
        foreach (var index in FaceRegions.Oval)
            edge[index] = true;
        foreach (var index in FaceRegions.JawRight)
            edge[index] = true;
        foreach (var index in FaceRegions.JawLeft)
            edge[index] = true;
        foreach (var index in FaceRegions.TempleEdgeRight)
            edge[index] = true;
        foreach (var index in FaceRegions.TempleEdgeLeft)
            edge[index] = true;
        return edge;
    }

    private static float[] BuildQuickness()
    {
        var values = new float[FaceLandmarkLayout.Length];
        for (var i = 0; i < values.Length; i++)
            values[i] = s_edge[i / FaceLandmarkLayout.Stride] ? EdgeQuickness : 1f;

        return values;
    }

    private static float[] Build()
    {
        var points = new float[FaceLandmarkLayout.Points];
        Array.Fill(points, Rest);

        Mark(points, Features, FaceRegions.LipsOuter);
        Mark(points, Features, FaceRegions.LipsInner);
        foreach (var eye in FaceRegions.Eyes)
        {
            Mark(points, Features, eye.Crease);
            Mark(points, Features, eye.LowerShade);
            Mark(points, Features, eye.UnderEyeEdge);
            Mark(points, Features, eye.BrowUpper);
            Mark(points, Features, eye.BrowLower);

            // Last, so a point that is in both an eye's outline and a feature takes the eye's.
            Mark(points, Eyes, eye.Opening);
            Mark(points, Eyes, eye.UpperLid);
            Mark(points, Eyes, eye.LowerLid);
            Mark(points, Eyes, eye.Lid);
            Mark(points, Eyes, eye.IrisRing);
            Mark(points, Eyes, [eye.Outer, eye.Inner, eye.Iris]);
        }

        var values = new float[FaceLandmarkLayout.Length];
        for (var i = 0; i < values.Length; i++)
            values[i] = i % FaceLandmarkLayout.Stride == FaceLandmarkLayout.Stride - 1 ? Depth : points[i / FaceLandmarkLayout.Stride];

        return values;
    }

    private static void Mark(float[] points, float weight, ReadOnlySpan<int> indices)
    {
        foreach (var index in indices)
            points[index] = weight;
    }
}
