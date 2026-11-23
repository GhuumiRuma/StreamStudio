using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The face models and their C# ports. The first test needs nothing but the engine. The others compare with the
/// points the models' own reference code finds on a few public-domain portraits, so they run only when
/// STREAMSTUDIO_TEST_FACES names the folder holding the pictures (as raw pixels) and the reference answers.
/// </summary>
public sealed class FaceModelsTests(ITestOutputHelper output)
{
    private const string FacesVariable = "STREAMSTUDIO_TEST_FACES";

    [Fact]
    public void The_models_inside_the_engine_are_the_ones_that_were_checked_and_they_load()
    {
        Assert.NotNull(FaceModelFiles.Read(FaceModelFiles.Detector, FaceModelFiles.DetectorSha256));
        Assert.NotNull(FaceModelFiles.Read(FaceModelFiles.Landmarker, FaceModelFiles.LandmarkerSha256));
        Assert.Null(FaceModelFiles.Read(FaceModelFiles.Detector, FaceModelFiles.LandmarkerSha256));
        Assert.Null(FaceModelFiles.Read("not-a-model.onnx", FaceModelFiles.DetectorSha256));

        using var models = FaceModels.Load();
        Assert.Single(models.Detector.InputNames);
        Assert.Equal(2, models.Detector.OutputNames.Count);
        Assert.Single(models.Landmarker.InputNames);
        Assert.Equal(2, models.Landmarker.OutputNames.Count);
    }

    [Fact]
    public void Loading_the_models_tells_the_runtime_to_stop_reporting_usage()
    {
        using var models = FaceModels.Load();
        Assert.True(OrtPrivacy.Applied);
    }

    [Theory]
    [InlineData("portrait-1")]
    [InlineData("portrait-2")]
    [InlineData("portrait-3")]
    [InlineData("portrait-4")]
    public void On_the_full_picture_the_ports_agree_with_the_reference(string name)
    {
        var (folder, reference) = Reference.Open(name);
        using var models = FaceModels.Load();
        var image = Reference.Image(folder, name, "full");

        var found = new OrtFaceDetector(models.Detector).Detect(image);
        var face = Assert.Single(found);
        Assert.True(face.Score > 0.9f, face.Score.ToString(CultureInfo.InvariantCulture));
        var boxError = Distance(reference.Box, [face.Box.X1, face.Box.Y1, face.Box.X2, face.Box.Y2], 2);
        var keypointError = Distance(reference.Keypoints, face.Keypoints, 2);
        output.WriteLine($"{name}: box off by {boxError.Mean:0.00} px, keypoints off by {keypointError.Mean:0.00} px");
        Assert.True(boxError.Max < 12f, $"box {boxError.Max}");
        Assert.True(keypointError.Max < 15f, $"keypoints {keypointError.Max}");

        // The reference answer for the same patch of picture.
        var points = new float[FaceLandmarkLayout.Length];
        var presence = new OrtFaceLandmarker(models.Landmarker).Landmarks(image, reference.Roi, points);
        var error = Distance(reference.Landmarks, points, 3);
        output.WriteLine($"{name}: presence {presence:0.000}, points off by {error.Mean:0.00} px on average and {error.Max:0.00} at worst");
        Assert.True(presence > 0.99f);
        Assert.True(error.Mean < 0.75f, $"mean {error.Mean}");
        Assert.True(error.Max < 4f, $"max {error.Max}");
    }

    [Theory]
    [InlineData("portrait-1")]
    [InlineData("portrait-2")]
    [InlineData("portrait-3")]
    [InlineData("portrait-4")]
    public void On_the_smaller_picture_the_filter_reads_the_points_stay_put(string name)
    {
        var (folder, reference) = Reference.Open(name);
        using var models = FaceModels.Load();
        var image = Reference.Image(folder, name, "tap");
        var scale = image.Height / (float)Reference.FullHeight;

        var detector = new OrtFaceDetector(models.Detector);
        var face = Assert.Single(detector.Detect(image));
        Assert.True(face.Score > 0.85f, face.Score.ToString(CultureInfo.InvariantCulture));
        var expected = reference.Box.Select(v => v * scale).ToArray();
        var boxError = Distance(expected, [face.Box.X1, face.Box.Y1, face.Box.X2, face.Box.Y2], 2);
        Assert.True(boxError.Max < 8f, $"box {boxError.Max}");

        // Search from the box this picture gave, as the filter does, and compare with the reference at this scale.
        var roi = FaceGeometry.RoiFrom(face);
        var points = new float[FaceLandmarkLayout.Length];
        var landmarker = new OrtFaceLandmarker(models.Landmarker);
        var presence = landmarker.Landmarks(image, roi, points);
        var error = Distance(reference.Landmarks.Select(v => v * scale).ToArray(), points, 3);
        output.WriteLine($"{name}: presence {presence:0.000}, points off by {error.Mean:0.00} px on average and {error.Max:0.00} at worst ({image.Width}x{image.Height})");
        Assert.True(presence > 0.99f);
        Assert.True(error.Mean < 1.5f, $"mean {error.Mean}");
        Assert.True(error.Max < 6f, $"max {error.Max}");
    }

    [Theory]
    [InlineData("portrait-1")]
    [InlineData("portrait-2")]
    [InlineData("portrait-3")]
    [InlineData("portrait-4")]
    public void Searching_where_the_mesh_says_the_face_will_be_finds_the_same_points_as_the_reference(string name)
    {
        var (folder, reference) = Reference.Open(name);
        using var models = FaceModels.Load();
        var image = Reference.Image(folder, name, "full");

        var roi = FaceGeometry.NextRoi(reference.Landmarks);
        var points = new float[FaceLandmarkLayout.Length];
        var presence = new OrtFaceLandmarker(models.Landmarker).Landmarks(image, roi, points);

        var error = Distance(reference.Tracked, points, 3);
        output.WriteLine($"{name}: presence {presence:0.000}, points off by {error.Mean:0.00} px on average and {error.Max:0.00} at worst");
        Assert.True(presence > 0.99f);
        Assert.True(error.Mean < 0.75f, $"mean {error.Mean}");
        Assert.True(error.Max < 4f, $"max {error.Max}");
    }

    [Theory]
    [InlineData("portrait-1")]
    [InlineData("portrait-2")]
    [InlineData("portrait-3")]
    [InlineData("portrait-4")]
    public void The_tracker_finds_the_face_in_a_portrait_and_follows_it_as_it_slides_across_the_picture(string name)
    {
        var (folder, reference) = Reference.Open(name);
        using var models = FaceModels.Load();
        var picture = Reference.Image(folder, name, "tap");
        var scale = picture.Height / (float)Reference.FullHeight;
        var detector = new CountingDetector(new OrtFaceDetector(models.Detector));
        var tracker = new FaceTracker(detector, new OrtFaceLandmarker(models.Landmarker));

        var face = Assert.Single(tracker.Update(picture, 0d));
        var id = face.Id;
        Assert.True(face.Visible > 0.95f, $"visible {face.Visible}");
        Assert.True(face.Yaw < 15f * MathF.PI / 180f, $"yaw {face.Yaw}");

        // As if the head slid across the camera: the same picture, a few pixels further over each time.
        const int Pictures = 20;
        const int StepX = 6;
        const int StepY = 3;
        for (var i = 1; i <= Pictures; i++)
            face = Assert.Single(tracker.Update(Shifted(picture, i * StepX, i * StepY), i / 24d));

        Assert.Equal(id, face.Id);
        Assert.True(face.Visible > 0.95f, $"visible {face.Visible}");
        var expected = reference.Landmarks.Select((v, i) => v * scale + (i % 3 == 0 ? Pictures * StepX : i % 3 == 1 ? Pictures * StepY : 0f)).ToArray();
        var error = Distance(expected, face.Points, 3);
        output.WriteLine($"{name}: after sliding, points off by {error.Mean:0.00} px on average and {error.Max:0.00} at worst; the detector ran {detector.Runs} times for {Pictures + 1} pictures");
        Assert.True(error.Mean < 3f, $"mean {error.Mean}");
        Assert.True(error.Max < 10f, $"max {error.Max}");
        Assert.InRange(detector.Runs, 1, 3);
    }

    [Fact]
    public void A_picture_with_no_face_in_it_finds_none()
    {
        using var models = FaceModels.Load();
        var image = new TapImage(320, 240);
        image.Begin(320, 240);
        // A plain wall that fades from dark to light.
        for (var y = 0; y < 240; y++)
        {
            for (var x = 0; x < 320; x++)
            {
                var at = (y * 320 + x) * 4;
                image.Pixels[at] = image.Pixels[at + 1] = image.Pixels[at + 2] = (byte)(40 + x * 150 / 320);
                image.Pixels[at + 3] = 255;
            }
        }

        Assert.Empty(new OrtFaceDetector(models.Detector).Detect(image));
    }

    [Fact]
    public void Time_taken_by_the_models()
    {
        var (folder, reference) = Reference.Open("portrait-1");
        using var models = FaceModels.Load();
        var image = Reference.Image(folder, "portrait-1", "tap");
        var detector = new OrtFaceDetector(models.Detector);
        var landmarker = new OrtFaceLandmarker(models.Landmarker);
        var points = new float[FaceLandmarkLayout.Length];
        var roi = FaceGeometry.RoiFrom(Assert.Single(detector.Detect(image)));

        for (var i = 0; i < 3; i++)
        {
            detector.Detect(image);
            landmarker.Landmarks(image, roi, points);
        }

        const int Runs = 30;
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < Runs; i++)
            detector.Detect(image);
        var detect = clock.Elapsed.TotalMilliseconds / Runs;
        clock.Restart();
        for (var i = 0; i < Runs; i++)
            landmarker.Landmarks(image, roi, points);
        var landmarks = clock.Elapsed.TotalMilliseconds / Runs;
        output.WriteLine($"detector {detect:0.0} ms, landmarks {landmarks:0.0} ms per face at {image.Width}x{image.Height} ({reference.Landmarks.Length / 3} points)");
        Assert.True(detect < 250 && landmarks < 250);
    }

    // The picture moved over by (dx, dy) pixels, its edges stretched to fill the gap.
    private static TapImage Shifted(TapImage source, int dx, int dy)
    {
        var image = new TapImage(source.Width, source.Height);
        image.Begin(source.Width, source.Height);
        for (var y = 0; y < source.Height; y++)
        {
            var fromY = Math.Clamp(y - dy, 0, source.Height - 1);
            for (var x = 0; x < source.Width; x++)
            {
                var fromX = Math.Clamp(x - dx, 0, source.Width - 1);
                Buffer.BlockCopy(source.Pixels, (fromY * source.Width + fromX) * 4, image.Pixels, (y * source.Width + x) * 4, 4);
            }
        }

        return image;
    }

    private sealed class CountingDetector(IFaceDetector inner) : IFaceDetector
    {
        public int Runs { get; private set; }

        public IReadOnlyList<FaceDetection> Detect(TapImage image)
        {
            Runs++;
            return inner.Detect(image);
        }
    }

    // How far apart two lists of points are, comparing the first two numbers (x, y) of each group of `stride`.
    private static (float Mean, float Max) Distance(float[] expected, float[] actual, int stride)
    {
        var count = Math.Min(expected.Length, actual.Length) / stride;
        float total = 0f, worst = 0f;
        for (var i = 0; i < count; i++)
        {
            var dx = expected[i * stride] - actual[i * stride];
            var dy = expected[i * stride + 1] - actual[i * stride + 1];
            var d = MathF.Sqrt(dx * dx + dy * dy);
            total += d;
            worst = Math.Max(worst, d);
        }

        return (total / count, worst);
    }

    private sealed record Reference(float[] Box, float[] Keypoints, FaceRoi Roi, float[] Landmarks, float[] Tracked)
    {
        public const int FullHeight = 1600;

        public static (string Folder, Reference Reference) Open(string name)
        {
            var folder = Environment.GetEnvironmentVariable(FacesVariable);
            Assert.SkipUnless(!string.IsNullOrWhiteSpace(folder) && File.Exists(Path.Combine(folder, name + ".ref.json")), $"Set {FacesVariable} to the folder with the reference portraits.");
            using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder!, name + ".ref.json")));
            // One entry per face the reference found; each portrait has just the one.
            var root = document.RootElement[0];
            var roi = root.GetProperty("roi").EnumerateArray().Select(e => e.GetSingle()).ToArray();
            return (folder!, new Reference(
                Floats(root.GetProperty("box")),
                Floats(root.GetProperty("kp")),
                new FaceRoi(roi[0], roi[1], roi[2], roi[3]),
                Floats(root.GetProperty("landmarks")),
                Floats(root.GetProperty("landmarks2"))));
        }

        public static TapImage Image(string folder, string name, string kind) => FacePortraits.Read(folder, name, kind);

        private static float[] Floats(JsonElement element)
        {
            var list = new List<float>();
            Flatten(element, list);
            return [.. list];
        }

        private static void Flatten(JsonElement element, List<float> into)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                    Flatten(item, into);
            }
            else
            {
                into.Add(element.GetSingle());
            }
        }
    }
}
