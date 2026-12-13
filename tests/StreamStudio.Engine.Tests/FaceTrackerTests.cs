using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The face tracker, driven by a pretend scene so no face model or photo is needed. Pretend people stand at places in the
/// picture; the pretend detector sees all of them, and the pretend landmark model finds a face only where the search patch
/// really is on one, as the real model does.
/// </summary>
public sealed class FaceTrackerTests
{
    private const float Frame = 1f / 24f;

    private static readonly TapImage Picture = Blank();

    [Fact]
    public void A_face_is_found_once_and_then_followed_with_a_single_landmark_run_a_picture()
    {
        var rig = new Rig();
        rig.Scene.Add(480f, 270f, 160f);

        var id = Assert.Single(rig.Step()).Id;
        rig.Run(19);

        var face = Assert.Single(rig.Tracker.Faces);
        Assert.Equal(id, face.Id);
        Assert.Equal(20, rig.Scene.LandmarkerRuns);
        Assert.InRange(rig.Scene.DetectorRuns, 1, 3);
        Assert.Equal(480f, EyeMiddle(face).X, 0.5f);
        Assert.Equal(270f, EyeMiddle(face).Y, 0.5f);
        Assert.Equal(160f, FaceGeometry.Width(face.Points), 0.5f);
        Assert.Equal(1f, face.Visible, 0.001f);
    }

    [Fact]
    public void A_face_that_moves_and_tilts_keeps_its_identity_and_the_mesh_goes_with_it()
    {
        var rig = new Rig();
        var person = rig.Scene.Add(200f, 270f, 160f);
        var id = Assert.Single(rig.Step()).Id;

        for (var i = 0; i < 60; i++)
        {
            person.X += 10f;
            person.Y += MathF.Sin(i / 5f) * 4f;
            person.Roll += 0.01f;
            rig.Step();
        }

        var face = Assert.Single(rig.Tracker.Faces);
        Assert.Equal(id, face.Id);
        Assert.Equal(person.X, EyeMiddle(face).X, 8f);
        Assert.Equal(person.Y, EyeMiddle(face).Y, 8f);
        Assert.Equal(person.Roll, face.Roll, 0.03f);
        Assert.InRange(rig.Scene.DetectorRuns, 1, 8);
    }

    [Fact]
    public void Each_face_in_the_picture_is_followed_and_a_newcomer_is_picked_up_without_disturbing_the_others()
    {
        var rig = new Rig();
        rig.Scene.Add(300f, 300f, 200f);
        rig.Scene.Add(800f, 300f, 120f);

        var faces = rig.Step();
        Assert.Equal(2, faces.Count);
        var ids = faces.Select(f => f.Id).ToArray();
        Assert.Equal(2, ids.Distinct().Count());

        rig.Run(10);
        Assert.Equal(ids, rig.Tracker.Faces.Select(f => f.Id));

        rig.Scene.Add(1300f, 300f, 150f);
        rig.Run(15);
        Assert.Equal(3, rig.Tracker.Faces.Count);
        Assert.Equal(ids, rig.Tracker.Faces.Take(2).Select(f => f.Id));
    }

    [Fact]
    public void No_more_faces_than_the_limit_are_followed_and_the_biggest_ones_win()
    {
        var rig = new Rig();
        for (var i = 0; i < 6; i++)
            rig.Scene.Add(150f + i * 250f, 300f, 100f + i * 10f);

        var faces = rig.Step();

        Assert.Equal(FaceTracker.Limit, faces.Count);
        Assert.All(faces, f => Assert.True(FaceGeometry.Width(f.Points) > 119f));
    }

    [Fact]
    public void A_face_that_vanishes_is_hidden_at_once_and_forgotten_after_two_misses()
    {
        var rig = new Rig();
        var person = rig.Scene.Add(480f, 270f, 160f);
        rig.Run(5);
        var looks = rig.Scene.DetectorRuns;

        person.Here = false;
        var held = Assert.Single(rig.Step());
        Assert.Equal(480f, EyeMiddle(held).X, 0.5f);
        Assert.Equal(0f, held.Visible);
        Assert.True(rig.Scene.DetectorRuns > looks);

        Assert.Empty(rig.Step());
    }

    [Fact]
    public void A_face_hidden_for_one_miss_is_visible_again_without_changing_identity()
    {
        var rig = new Rig();
        var person = rig.Scene.Add(480f, 270f, 160f);
        var id = Assert.Single(rig.Step()).Id;

        person.Here = false;
        Assert.Equal(0f, Assert.Single(rig.Step()).Visible);
        person.Here = true;

        var back = Assert.Single(rig.Step());
        Assert.Equal(id, back.Id);
        Assert.Equal(1f, back.Visible, 0.001f);
    }

    [Fact]
    public void The_main_face_follows_quick_moves_across_the_whole_picture_without_leaving_makeup_behind()
    {
        var rig = new Rig();
        rig.Tracker.MainOnly = true;
        var person = rig.Scene.Add(160f, 140f, 120f);
        var id = Assert.Single(rig.Step()).Id;

        foreach (var (x, y) in new[] { (800f, 140f), (800f, 420f), (160f, 420f), (480f, 270f) })
        {
            person.X = x;
            person.Y = y;
            var face = Assert.Single(rig.Step());
            Assert.Equal(id, face.Id);
            Assert.Equal(x, EyeMiddle(face).X, 1f);
            Assert.Equal(y, EyeMiddle(face).Y, 1f);
            Assert.Equal(1f, face.Visible, 0.001f);
        }

        person.Here = false;
        Assert.Equal(0f, Assert.Single(rig.Step()).Visible);
    }

    [Fact]
    public void A_face_that_jumps_out_of_the_search_patch_is_found_again_by_the_detector_and_stays_itself()
    {
        var rig = new Rig();
        var person = rig.Scene.Add(300f, 270f, 160f);
        var id = Assert.Single(rig.Run(10)).Id;

        person.X = 900f;
        var face = Assert.Single(rig.Step());

        Assert.Equal(id, face.Id);
        // The steadying starts afresh, so the mesh is on the face straight away and doesn't slide over from where it was.
        Assert.Equal(900f, EyeMiddle(face).X, 0.5f);
    }

    [Fact]
    public void A_detection_the_landmark_model_does_not_agree_with_is_ignored()
    {
        var rig = new Rig();
        rig.Scene.Ghosts.Add(new FaceBox(400f, 200f, 600f, 400f));

        Assert.Empty(rig.Run(5));
        Assert.Equal(5, rig.Scene.DetectorRuns);
    }

    [Fact]
    public void Faces_that_end_up_on_the_same_face_become_one_and_the_older_stays()
    {
        var rig = new Rig();
        var first = rig.Scene.Add(300f, 300f, 160f);
        var second = rig.Scene.Add(800f, 300f, 150f);
        var ids = rig.Step().Select(f => f.Id).ToArray();
        Assert.Equal(2, ids.Length);

        // The second person walks across until they stand where the first one is.
        while (second.X > first.X)
        {
            second.X = Math.Max(second.X - 40f, first.X);
            rig.Step();
        }

        rig.Run(3);
        var face = Assert.Single(rig.Tracker.Faces);
        Assert.Equal(ids[0], face.Id);
    }

    [Theory]
    [InlineData(0f, 0.99f, 1f, 1f)]
    [InlineData(20f, 0.99f, 1f, 1f)]
    [InlineData(52f, 0.99f, 0.3f, 0.7f)]
    [InlineData(75f, 0.99f, 0f, 0.001f)]
    [InlineData(0f, 0.65f, 0.05f, 0.5f)]
    [InlineData(0f, 0.45f, 0f, 0f)]
    public void The_makeup_is_shown_less_when_the_head_is_turned_away_or_the_model_is_unsure(float degrees, float presence, float least, float most)
    {
        var rig = new Rig();
        rig.Scene.Presence = presence;
        rig.Scene.Add(480f, 270f, 160f).Yaw = degrees * MathF.PI / 180f;

        var faces = rig.Run(3);

        if (presence < 0.5f)
        {
            Assert.Empty(faces);
            return;
        }

        var face = Assert.Single(faces);
        Assert.InRange(face.Visible, least, most);
        Assert.Equal(degrees, face.Yaw * 180f / MathF.PI, 3f);
    }

    [Fact]
    public void More_steadiness_makes_a_still_face_calmer()
    {
        var calm = Jitter(1f);
        var lively = Jitter(0f);

        Assert.True(calm < lively * 0.7f, $"calm {calm}, lively {lively}");
        Assert.True(calm < 0.3f, $"calm {calm}");
    }

    [Fact]
    public void Even_the_calmest_setting_keeps_up_with_a_face_that_really_moves()
    {
        var rig = new Rig();
        rig.Tracker.Steadiness = 1f;
        var person = rig.Scene.Add(200f, 270f, 160f);
        rig.Run(3);

        for (var i = 0; i < 40; i++)
        {
            person.X += 8f;
            rig.Step();
        }

        Assert.Equal(person.X, EyeMiddle(Assert.Single(rig.Tracker.Faces)).X, 6f);
    }

    [Fact]
    public void In_main_face_mode_only_the_biggest_face_is_followed()
    {
        var rig = new Rig();
        rig.Tracker.MainOnly = true;
        rig.Scene.Add(300f, 300f, 140f);
        rig.Scene.Add(800f, 300f, 220f);
        rig.Scene.Add(1300f, 300f, 120f);

        var faces = rig.Run(20);

        var face = Assert.Single(faces);
        Assert.Equal(220f, FaceGeometry.Width(face.Points), 1f);
    }

    [Fact]
    public void When_two_faces_are_about_the_same_size_the_main_face_is_the_one_furthest_left()
    {
        var rig = new Rig();
        rig.Tracker.MainOnly = true;
        rig.Scene.Add(1000f, 300f, 200f);
        rig.Scene.Add(300f, 300f, 170f);

        var face = Assert.Single(rig.Run(10));

        Assert.Equal(300f, EyeMiddle(face).X, 1f);
    }

    [Fact]
    public void A_face_has_to_be_a_quarter_bigger_across_to_take_the_main_spot()
    {
        var rig = new Rig();
        rig.Tracker.MainOnly = true;
        rig.Scene.Add(300f, 300f, 160f);
        var main = Assert.Single(rig.Run(5)).Id;

        var guest = rig.Scene.Add(900f, 300f, 192f);
        Assert.Equal(main, Assert.Single(rig.Run(80)).Id);

        guest.Width = 208f;
        rig.Run(40);

        var now = Assert.Single(rig.Tracker.Faces);
        Assert.NotEqual(main, now.Id);
        Assert.Equal(guest.X, EyeMiddle(now).X, 1f);
    }

    [Fact]
    public void A_bigger_face_takes_over_as_the_main_face_only_after_it_has_stayed_bigger_for_a_while()
    {
        var rig = new Rig();
        rig.Tracker.MainOnly = true;
        rig.Scene.Add(300f, 300f, 160f);
        var main = Assert.Single(rig.Run(5)).Id;

        var guest = rig.Scene.Add(900f, 300f, 240f);
        Assert.Equal(main, Assert.Single(rig.Run(8)).Id);

        rig.Run(60);
        var now = Assert.Single(rig.Tracker.Faces);
        Assert.NotEqual(main, now.Id);
        Assert.Equal(guest.X, EyeMiddle(now).X, 1f);
    }

    [Fact]
    public void A_bigger_face_that_is_only_passing_through_does_not_take_the_main_spot()
    {
        var rig = new Rig();
        rig.Tracker.MainOnly = true;
        rig.Scene.Add(300f, 300f, 160f);
        var main = Assert.Single(rig.Run(5)).Id;

        var passer = rig.Scene.Add(900f, 300f, 240f);
        rig.Run(8);
        passer.Here = false;
        rig.Run(40);

        Assert.Equal(main, Assert.Single(rig.Tracker.Faces).Id);
    }

    [Fact]
    public void When_the_main_face_leaves_the_biggest_one_left_becomes_the_main_face_at_once()
    {
        var rig = new Rig();
        rig.Tracker.MainOnly = true;
        var main = rig.Scene.Add(300f, 300f, 200f);
        var other = rig.Scene.Add(900f, 300f, 140f);
        rig.Run(5);

        main.Here = false;
        var face = Assert.Single(rig.Step());

        Assert.Equal(other.X, EyeMiddle(face).X, 1f);
    }

    [Fact]
    public void Resetting_forgets_every_face_and_new_ones_get_new_identities()
    {
        var rig = new Rig();
        rig.Scene.Add(480f, 270f, 160f);
        var before = Assert.Single(rig.Run(5)).Id;

        rig.Tracker.Reset();
        Assert.Empty(rig.Tracker.Faces);

        Assert.NotEqual(before, Assert.Single(rig.Step()).Id);
    }

    [Fact]
    public void With_nobody_in_the_picture_nothing_is_followed_and_the_detector_keeps_looking()
    {
        var rig = new Rig();

        Assert.Empty(rig.Run(4));
        Assert.Equal(4, rig.Scene.DetectorRuns);
        Assert.Equal(0, rig.Scene.LandmarkerRuns);
    }

    [Fact]
    public void The_eyes_trail_a_slow_drift_least_then_the_lips_and_the_rest_of_the_face_most()
    {
        var rig = new Rig();
        var person = rig.Scene.Add(480f, 270f, 300f);
        rig.Run(30);

        // Slower than the steadying takes for a real move, so only how tightly each point is held decides how far it trails.
        for (var i = 0; i < 40; i++)
        {
            person.X += 0.3f;
            rig.Step();
        }

        var shown = Assert.Single(rig.Tracker.Faces).Points;
        var truth = person.Mesh();
        float Trail(int point) => truth[point * FaceLandmarkLayout.Stride] - shown[point * FaceLandmarkLayout.Stride];

        var eye = Trail(FaceRegions.RightEye.Iris);
        var lip = Trail(FaceRegions.UpperLipMiddle);
        var nose = Trail(FaceRegions.NoseTip);

        Assert.True(eye > 0f, $"eye {eye}");
        Assert.True(eye < lip && lip < nose, $"eye {eye}, lip {lip}, nose {nose}");
        Assert.True(eye < nose * 0.7f, $"eye {eye}, nose {nose}");
    }

    // How far the nose strays from where it really is, after the face has settled, with the mesh wobbling a little each picture.
    private static float Jitter(float steadiness)
    {
        var rig = new Rig();
        rig.Scene.Wobble = 0.6f;
        var person = rig.Scene.Add(480f, 270f, 300f);
        rig.Tracker.Steadiness = steadiness;
        rig.Run(30);

        var nose = FaceRegions.NoseTip * 3;
        var truth = person.Mesh();
        double total = 0;
        const int Pictures = 120;
        for (var i = 0; i < Pictures; i++)
        {
            var points = Assert.Single(rig.Step()).Points;
            var dx = points[nose] - truth[nose];
            var dy = points[nose + 1] - truth[nose + 1];
            total += dx * dx + dy * dy;
        }

        return (float)Math.Sqrt(total / Pictures);
    }

    private static (float X, float Y) EyeMiddle(TrackedFace face)
    {
        var right = FaceRegions.RightEyeOuter * 3;
        var left = FaceRegions.LeftEyeOuter * 3;
        return ((face.Points[right] + face.Points[left]) / 2f, (face.Points[right + 1] + face.Points[left + 1]) / 2f);
    }

    private static TapImage Blank()
    {
        var image = new TapImage(64, 64);
        image.Begin(64, 64);
        return image;
    }

    private sealed class Rig
    {
        public Rig() => Tracker = new FaceTracker(Scene, Scene);

        public PretendScene Scene { get; } = new();
        public FaceTracker Tracker { get; }
        public double Now { get; private set; }

        public IReadOnlyList<TrackedFace> Step() => Tracker.Update(Picture, Now += Frame);

        public IReadOnlyList<TrackedFace> Run(int pictures)
        {
            IReadOnlyList<TrackedFace> faces = [];
            for (var i = 0; i < pictures; i++)
                faces = Step();
            return faces;
        }
    }
}
