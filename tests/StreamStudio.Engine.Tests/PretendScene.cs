using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>A pretend person standing in a pretend picture: the average face, put wherever and however the test says.</summary>
internal sealed class PretendPerson(float x, float y, float width)
{
    public float X = x;
    public float Y = y;
    public float Width = width;
    public float Roll;
    public float Yaw;
    public bool Here = true;

    public float[] Mesh()
    {
        var mesh = new float[FaceLandmarkLayout.Length];
        MeanFace.Place(X, Y, Width, Roll, mesh, Yaw);
        return mesh;
    }
}

/// <summary>
/// A pretend scene, so the tests that need faces need no face model or photo. It is both the face detector and the
/// landmark model: the detector sees everybody who is here, and the landmark model finds a face only where the search
/// patch really is on one, as the real model does.
/// </summary>
internal sealed class PretendScene : IFaceDetector, IFaceLandmarker
{
    private readonly Random _noise = new(7);

    public List<PretendPerson> People { get; } = [];

    /// <summary>Boxes the detector wrongly reports as faces, though the landmark model finds nothing there.</summary>
    public List<FaceBox> Ghosts { get; } = [];

    public float Presence { get; set; } = 0.99f;

    /// <summary>How many pixels each point of the mesh may stray from the truth in each picture.</summary>
    public float Wobble { get; set; }

    public int DetectorRuns { get; private set; }
    public int LandmarkerRuns { get; private set; }

    public PretendPerson Add(float x, float y, float width)
    {
        var person = new PretendPerson(x, y, width);
        People.Add(person);
        return person;
    }

    public IReadOnlyList<FaceDetection> Detect(TapImage image)
    {
        DetectorRuns++;
        var found = new List<FaceDetection>();
        foreach (var person in People.Where(p => p.Here))
        {
            var mesh = person.Mesh();
            var bounds = FaceGeometry.Bounds(mesh);
            var half = Math.Max(bounds.Width, bounds.Height) / 2f;
            var box = new FaceBox(bounds.CentreX - half, bounds.CentreY - half, bounds.CentreX + half, bounds.CentreY + half);
            float[] keypoints =
            [
                mesh[468 * 3], mesh[468 * 3 + 1],
                mesh[473 * 3], mesh[473 * 3 + 1],
                mesh[1 * 3], mesh[1 * 3 + 1],
                (mesh[13 * 3] + mesh[14 * 3]) / 2f, (mesh[13 * 3 + 1] + mesh[14 * 3 + 1]) / 2f,
                mesh[234 * 3], mesh[234 * 3 + 1],
                mesh[454 * 3], mesh[454 * 3 + 1],
            ];
            found.Add(new FaceDetection(0.95f, box, keypoints));
        }

        foreach (var ghost in Ghosts)
        {
            float[] keypoints =
            [
                ghost.CentreX - 20f, ghost.CentreY - 10f, ghost.CentreX + 20f, ghost.CentreY - 10f,
                ghost.CentreX, ghost.CentreY, ghost.CentreX, ghost.CentreY + 20f,
                ghost.CentreX - 30f, ghost.CentreY, ghost.CentreX + 30f, ghost.CentreY,
            ];
            found.Add(new FaceDetection(0.8f, ghost, keypoints));
        }

        return found;
    }

    public float Landmarks(TapImage image, FaceRoi roi, Span<float> landmarks)
    {
        LandmarkerRuns++;
        foreach (var person in People.Where(p => p.Here))
        {
            var mesh = person.Mesh();
            var bounds = FaceGeometry.Bounds(mesh);
            var fit = 1.5f * Math.Max(bounds.Width, bounds.Height);
            var apart = MathF.Sqrt(Square(roi.CentreX - bounds.CentreX) + Square(roi.CentreY - bounds.CentreY));
            var tilt = MathF.Abs(MathF.IEEERemainder(roi.Roll - person.Roll, MathF.Tau));

            // The real model copes with a patch that is a little off, but not one that is far off.
            if (apart > 0.2f * roi.Side || tilt > 0.25f || roi.Side < 0.7f * fit || roi.Side > 1.4f * fit)
                continue;

            for (var i = 0; i < mesh.Length; i++)
                landmarks[i] = mesh[i] + (Wobble > 0f ? ((float)_noise.NextDouble() - 0.5f) * 2f * Wobble : 0f);
            return Presence;
        }

        return 0.05f;
    }

    private static float Square(float value) => value * value;
}
