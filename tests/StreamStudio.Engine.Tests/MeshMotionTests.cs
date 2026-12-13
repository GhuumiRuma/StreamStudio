using System.Numerics;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class MeshMotionTests
{
    private const float Width = 200f;
    private const int Moving = 61;

    private static float[] Mesh(float x = 0f, float y = 0f)
    {
        var mesh = new float[FaceLandmarkLayout.Points * FaceLandmarkLayout.Stride];
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            mesh[i * FaceLandmarkLayout.Stride] = 100f + i;
            mesh[i * FaceLandmarkLayout.Stride + 1] = 100f;
        }

        mesh[Moving * FaceLandmarkLayout.Stride] += x;
        mesh[Moving * FaceLandmarkLayout.Stride + 1] += y;
        return mesh;
    }

    // Looks 30 ms apart with the one point moving down at the given speed.
    private static MeshMotion Run(float pixelsPerSecond, int looks = 12)
    {
        var motion = new MeshMotion();
        for (var i = 0; i < looks; i++)
        {
            motion.Update(Mesh(y: pixelsPerSecond * 0.03f * i), i * 0.03);
        }

        return motion;
    }

    private static float[] Lead(MeshMotion motion, Vector2 faceSpeed, float lead)
    {
        var steadied = Mesh();
        var ahead = new float[steadied.Length];
        motion.Lead(steadied, ahead, faceSpeed, lead, Width);
        return ahead;
    }

    [Fact]
    public void A_point_moving_against_the_face_is_moved_on()
    {
        var ahead = Lead(Run(600f), Vector2.Zero, 0.05f);

        Assert.True(ahead[Moving * FaceLandmarkLayout.Stride + 1] > 100f + 1f);
        Assert.Equal(100f + Moving, ahead[Moving * FaceLandmarkLayout.Stride], 3);
    }

    [Fact]
    public void Points_that_do_not_move_stay_where_they_are()
    {
        var steadied = Mesh();
        var ahead = Lead(Run(600f), Vector2.Zero, 0.05f);

        Assert.Equal(steadied[0], ahead[0]);
        Assert.Equal(steadied[1], ahead[1]);
    }

    [Fact]
    public void Movement_the_whole_face_is_already_carrying_is_not_added_again()
    {
        var ahead = Lead(Run(600f), new Vector2(0f, 600f), 0.05f);

        Assert.Equal(100f, ahead[Moving * FaceLandmarkLayout.Stride + 1], 1);
    }

    [Fact]
    public void Wobble_below_the_gate_is_left_alone()
    {
        var ahead = Lead(Run(0.4f * Width), Vector2.Zero, 0.05f);

        Assert.Equal(100f, ahead[Moving * FaceLandmarkLayout.Stride + 1], 3);
    }

    [Fact]
    public void No_point_is_moved_far()
    {
        var ahead = Lead(Run(5000f), Vector2.Zero, 0.12f);

        Assert.True(ahead[Moving * FaceLandmarkLayout.Stride + 1] - 100f <= 0.03f * Width + 0.001f);
    }

    [Fact]
    public void No_lead_changes_nothing()
    {
        var steadied = Mesh();

        Assert.Equal(steadied, Lead(Run(600f), Vector2.Zero, 0f));
    }

    [Fact]
    public void A_long_gap_forgets_the_speed()
    {
        var motion = Run(600f);
        motion.Update(Mesh(y: 500f), 10.0);

        Assert.Equal(100f, Lead(motion, Vector2.Zero, 0.05f)[Moving * FaceLandmarkLayout.Stride + 1], 3);
    }

    [Fact]
    public void An_eyelid_that_moves_alone_is_led_only_a_little_so_a_blink_cannot_push_the_lids_through_each_other()
    {
        var lid = FaceRegions.Eyes[0].UpperLid[4];
        const int cheek = 300;
        var motion = new MeshMotion();
        for (var i = 0; i < 12; i++)
        {
            var mesh = Mesh();
            mesh[lid * FaceLandmarkLayout.Stride + 1] += 600f * 0.03f * i;
            mesh[cheek * FaceLandmarkLayout.Stride + 1] += 600f * 0.03f * i;
            motion.Update(mesh, i * 0.03);
        }

        var ahead = Lead(motion, Vector2.Zero, 0.12f);

        var lidLead = ahead[lid * FaceLandmarkLayout.Stride + 1] - 100f;
        Assert.InRange(lidLead, 0f, 0.012f * Width + 0.01f);
        Assert.True(ahead[cheek * FaceLandmarkLayout.Stride + 1] > 100f + 1f);
    }

    [Fact]
    public void An_eye_whose_corners_move_is_moved_on_as_one_piece()
    {
        var eye = FaceRegions.Eyes[0];
        var motion = new MeshMotion();
        for (var i = 0; i < 12; i++)
        {
            var mesh = Mesh();
            foreach (var point in new[] { eye.Outer, eye.Inner, eye.UpperLid[3], eye.LowerLid[3] })
            {
                mesh[point * FaceLandmarkLayout.Stride + 1] += 600f * 0.03f * i;
            }

            motion.Update(mesh, i * 0.03);
        }

        var ahead = Lead(motion, Vector2.Zero, 0.12f);
        var lid = ahead[eye.UpperLid[3] * FaceLandmarkLayout.Stride + 1] - 100f;
        var corner = ahead[eye.Outer * FaceLandmarkLayout.Stride + 1] - 100f;

        Assert.True(corner > 1f);
        Assert.Equal(corner, lid, 3);
    }

    [Fact]
    public void Reset_forgets_the_speed()
    {
        var motion = Run(600f);
        motion.Reset();

        Assert.Equal(100f, Lead(motion, Vector2.Zero, 0.05f)[Moving * FaceLandmarkLayout.Stride + 1], 3);
    }
}
