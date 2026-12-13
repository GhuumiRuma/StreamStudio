using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class FaceGeometryTests
{
    private static float[] Face(float width = 200f, float roll = 0f, float yaw = 0f)
    {
        var points = new float[FaceLandmarkLayout.Length];
        MeanFace.Place(400f, 300f, width, roll, points, yaw);
        return points;
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.2f)]
    [InlineData(-0.35f)]
    public void The_tilt_and_the_width_of_a_face_are_read_from_its_mesh(float roll)
    {
        var points = Face(180f, roll);

        Assert.Equal(roll, FaceGeometry.Roll(points), 0.01f);
        Assert.Equal(180f, FaceGeometry.Width(points), 1f);
    }

    [Fact]
    public void One_eye_corner_wobbling_barely_turns_the_tilt()
    {
        var points = Face();
        var level = FaceGeometry.Roll(points);
        points[FaceRegions.RightEyeOuter * 3 + 1] += 2f;

        // Read from the eye corners alone, two pixels on a face 200 wide was a tilt of about a degree.
        Assert.InRange(MathF.Abs(FaceGeometry.Roll(points) - level), 0f, 0.002f);
    }

    [Fact]
    public void The_steady_middle_of_the_face_is_not_moved_by_a_blink_or_by_opening_the_mouth_and_moves_with_the_head()
    {
        var points = Face();
        var before = FaceGeometry.Middle(points);
        foreach (var lid in FaceRegions.RightEye.UpperLid[1..^1])
        {
            points[lid * 3 + 1] += 8f;
        }

        foreach (var i in (ReadOnlySpan<int>)[FaceRegions.LowerLipBottom, FaceRegions.LowerLipMiddle, FaceRegions.Chin])
        {
            points[i * 3 + 1] += 20f;
        }

        Assert.Equal(before, FaceGeometry.Middle(points));

        var moved = Face();
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            moved[i * 3] += 12f;
        }

        Assert.Equal(before.X + 12f, FaceGeometry.Middle(moved).X, 0.01f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.3f)]
    [InlineData(-0.4f)]
    public void The_next_search_patch_holds_the_whole_face_and_is_turned_with_it(float roll)
    {
        var points = Face(roll: roll);

        var roi = FaceGeometry.NextRoi(points);

        Assert.Equal(roll, roi.Roll, 0.01f);
        var (sin, cos) = MathF.SinCos(roi.Roll);
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var dx = points[i * 3] - roi.CentreX;
            var dy = points[i * 3 + 1] - roi.CentreY;
            Assert.True(MathF.Abs(dx * cos + dy * sin) <= roi.Side / 2f, $"point {i} along");
            Assert.True(MathF.Abs(-dx * sin + dy * cos) <= roi.Side / 2f, $"point {i} across");
        }
    }

    [Fact]
    public void The_next_search_patch_is_one_and_a_half_times_the_face_and_centred_on_it()
    {
        var points = Face();
        var box = FaceGeometry.Bounds(points);

        var roi = FaceGeometry.NextRoi(points);

        Assert.Equal(1.5f * Math.Max(box.Width, box.Height), roi.Side, 0.5f);
        Assert.Equal(box.CentreX, roi.CentreX, 0.5f);
        Assert.Equal(box.CentreY, roi.CentreY, 0.5f);
    }

    [Fact]
    public void A_detected_face_gets_a_search_patch_one_and_a_half_times_its_box_turned_with_its_eyes()
    {
        var detection = new FaceDetection(0.9f, new FaceBox(100f, 50f, 300f, 230f), [150f, 100f, 250f, 120f, 200f, 150f, 200f, 190f, 110f, 140f, 290f, 140f]);

        var roi = FaceGeometry.RoiFrom(detection);

        Assert.Equal(200f, roi.CentreX);
        Assert.Equal(140f, roi.CentreY);
        Assert.Equal(300f, roi.Side);
        Assert.Equal(MathF.Atan2(20f, 100f), roi.Roll, 0.0001f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(15f)]
    [InlineData(40f)]
    [InlineData(60f)]
    public void How_far_the_head_is_turned_is_read_from_the_mesh(float degrees)
    {
        var points = Face(yaw: degrees * MathF.PI / 180f);

        var yaw = FaceGeometry.Yaw(points, FaceGeometry.Roll(points));

        Assert.Equal(degrees, yaw * 180f / MathF.PI, 3f);
    }

    [Fact]
    public void A_tilted_head_is_not_taken_for_a_turned_one()
    {
        var points = Face(roll: 0.5f);

        Assert.True(FaceGeometry.Yaw(points, FaceGeometry.Roll(points)) < 3f * MathF.PI / 180f);
    }

    [Fact]
    public void The_makeup_fades_out_between_the_two_turning_limits()
    {
        Assert.Equal(1f, FaceGeometry.VisibleAt(0f));
        Assert.Equal(1f, FaceGeometry.VisibleAt(FaceGeometry.YawFadeStart));
        Assert.Equal(0f, FaceGeometry.VisibleAt(FaceGeometry.YawFadeEnd));
        Assert.Equal(0f, FaceGeometry.VisibleAt(MathF.PI / 2f));
        Assert.InRange(FaceGeometry.VisibleAt((FaceGeometry.YawFadeStart + FaceGeometry.YawFadeEnd) / 2f), 0.45f, 0.55f);

        var last = 1f;
        for (var step = 0; step <= 25; step++)
        {
            var visible = FaceGeometry.VisibleAt(FaceGeometry.YawFadeStart + step * (FaceGeometry.YawFadeEnd - FaceGeometry.YawFadeStart) / 25f);
            Assert.True(visible <= last);
            last = visible;
        }
    }
}
