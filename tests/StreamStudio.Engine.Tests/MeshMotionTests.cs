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
        var ahead = Lead(Run(200f), Vector2.Zero, 0.05f);

        Assert.True(ahead[Moving * FaceLandmarkLayout.Stride + 1] > 100f + 1f);
        Assert.Equal(100f + Moving, ahead[Moving * FaceLandmarkLayout.Stride], 3);
    }

    [Fact]
    public void Points_that_do_not_move_stay_where_they_are()
    {
        var steadied = Mesh();
        var ahead = Lead(Run(200f), Vector2.Zero, 0.05f);

        Assert.Equal(steadied[0], ahead[0]);
        Assert.Equal(steadied[1], ahead[1]);
    }

    [Fact]
    public void Movement_the_whole_face_is_already_carrying_is_not_added_again()
    {
        var ahead = Lead(Run(200f), new Vector2(0f, 200f), 0.05f);

        Assert.Equal(100f, ahead[Moving * FaceLandmarkLayout.Stride + 1], 1);
    }

    [Fact]
    public void Wobble_below_the_gate_is_left_alone()
    {
        var ahead = Lead(Run(0.1f * Width), Vector2.Zero, 0.05f);

        Assert.Equal(100f, ahead[Moving * FaceLandmarkLayout.Stride + 1], 3);
    }

    [Fact]
    public void No_point_is_moved_far()
    {
        var ahead = Lead(Run(5000f), Vector2.Zero, 0.12f);

        Assert.True(ahead[Moving * FaceLandmarkLayout.Stride + 1] - 100f <= 0.045f * Width + 0.001f);
    }

    [Fact]
    public void No_lead_changes_nothing()
    {
        var steadied = Mesh();

        Assert.Equal(steadied, Lead(Run(200f), Vector2.Zero, 0f));
    }

    [Fact]
    public void A_long_gap_forgets_the_speed()
    {
        var motion = Run(200f);
        motion.Update(Mesh(y: 500f), 10.0);

        Assert.Equal(100f, Lead(motion, Vector2.Zero, 0.05f)[Moving * FaceLandmarkLayout.Stride + 1], 3);
    }

    [Fact]
    public void An_eyelid_is_moved_on_further_than_a_point_on_the_cheek()
    {
        var lid = FaceRegions.Eyes[0].UpperLid[0];
        const int cheek = 300;
        var motion = new MeshMotion();
        for (var i = 0; i < 12; i++)
        {
            var mesh = Mesh();
            mesh[lid * FaceLandmarkLayout.Stride + 1] += 100f * 0.03f * i;
            mesh[cheek * FaceLandmarkLayout.Stride + 1] += 100f * 0.03f * i;
            motion.Update(mesh, i * 0.03);
        }

        var ahead = Lead(motion, Vector2.Zero, 0.05f);
        var lidMove = ahead[lid * FaceLandmarkLayout.Stride + 1] - 100f;
        var cheekMove = ahead[cheek * FaceLandmarkLayout.Stride + 1] - 100f;

        Assert.True(lidMove > cheekMove * 1.2f, $"lid {lidMove} against cheek {cheekMove}");
    }

    [Fact]
    public void Reset_forgets_the_speed()
    {
        var motion = Run(200f);
        motion.Reset();

        Assert.Equal(100f, Lead(motion, Vector2.Zero, 0.05f)[Moving * FaceLandmarkLayout.Stride + 1], 3);
    }
}
