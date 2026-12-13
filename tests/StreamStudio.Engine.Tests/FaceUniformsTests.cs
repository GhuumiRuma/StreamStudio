using System.Numerics;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class FaceUniformsTests
{
    private const int SourceWidth = 1920;
    private const int SourceHeight = 1080;
    private const int TapWidth = 960;
    private const int TapHeight = 540;
    private const int PerFace = 16;

    private static FaceEntry Face(int id, int slot = 0, float visible = 1f, float x = 480f, float y = 270f, Vector2 velocity = default, float faceWidth = 100f, float spin = 0f, float roll = 0f) =>
        new(id, slot, new FaceCell(x, y, roll, faceWidth * 1.4f, faceWidth * 1.9f, faceWidth), visible, new Vector3(0.8f, 0.6f, 0.5f), 0.65f, velocity, spin);

    private static FaceFrame Frame(double at, int columns, params FaceEntry[] faces) =>
        new(at, SourceWidth, SourceHeight, TapWidth, TapHeight, columns, MaskPlanes.Lips, faces);

    private static float[] Room() => new float[FaceUniforms.Floats];

    // How far in a face is drawn: the fourth number of its first row.
    private static float Fade(float[] floats, int index = 0) => floats[index * PerFace + 3];

    // Where a position in the whole picture falls in a face's cell, from 0 to 1 each way.
    private static (float U, float V) InCell(float[] floats, int index, float x, float y)
    {
        var at = index * PerFace;
        return (floats[at] * x + floats[at + 1] * y + floats[at + 2], floats[at + 4] * x + floats[at + 5] * y + floats[at + 6]);
    }

    [Fact]
    public void The_effect_reads_four_registers_for_each_face_it_can_draw()
    {
        Assert.Equal(MakeupEffect.FaceLimit * 16, FaceUniforms.Floats);
    }

    [Fact]
    public void A_face_comes_in_over_a_fraction_of_a_second()
    {
        var uniforms = new FaceUniforms();
        var frame = Frame(0, 1, Face(1));
        var floats = Room();

        Assert.Equal(0, uniforms.Build(frame, 0.00, floats));
        Assert.All(floats, number => Assert.Equal(0f, number));

        Assert.Equal(1, uniforms.Build(frame, 0.05, floats));
        Assert.Equal(0.05f / 0.15f, Fade(floats), 0.001f);

        uniforms.Build(frame, 0.10, floats);
        Assert.Equal(0.10f / 0.15f, Fade(floats), 0.001f);

        uniforms.Build(frame, 0.15, floats);
        Assert.Equal(1f, Fade(floats), 0.001f);
        uniforms.Build(frame, 0.20, floats);
        Assert.Equal(1f, Fade(floats), 0.001f);
    }

    [Fact]
    public void A_face_the_tracking_is_less_sure_of_is_drawn_no_stronger_than_it_is_sure()
    {
        var uniforms = new FaceUniforms();
        var frame = Frame(0, 1, Face(1, visible: 0.4f));
        var floats = Room();

        var before = 0f;
        for (var step = 0; step <= 10; step++)
        {
            uniforms.Build(frame, step * 0.05, floats);

            // It climbs to what the tracking is sure of and stays there, without going past it and coming back.
            Assert.InRange(Fade(floats), before, 0.4f + 0.001f);
            before = Fade(floats);
        }

        Assert.Equal(0.4f, Fade(floats), 0.001f);
    }

    [Fact]
    public void A_face_the_tracking_becomes_less_sure_of_fades_down_to_that_and_no_further()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        for (var step = 0; step <= 6; step++)
        {
            uniforms.Build(Frame(0, 1, Face(1)), step * 0.05, floats);
        }

        Assert.Equal(1f, Fade(floats), 0.001f);

        var unsure = Frame(0, 1, Face(1, visible: 0.4f));
        var before = Fade(floats);
        for (var step = 7; step <= 16; step++)
        {
            uniforms.Build(unsure, step * 0.05, floats);

            // It comes down to what the tracking is sure of and stays there, without going under it and coming back.
            Assert.InRange(Fade(floats), 0.4f - 0.001f, before);
            before = Fade(floats);
        }

        Assert.Equal(0.4f, Fade(floats), 0.001f);
    }

    [Fact]
    public void A_face_goes_out_more_slowly_than_it_comes_in_and_is_left_out_once_it_is_too_faint_to_see()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        for (var step = 0; step <= 6; step++)
        {
            uniforms.Build(Frame(0, 1, Face(1)), step * 0.05, floats);
        }

        Assert.Equal(1f, Fade(floats), 0.001f);

        var gone = Frame(0, 1, Face(1, visible: 0f));
        Assert.Equal(1, uniforms.Build(gone, 0.35, floats));
        Assert.Equal(0.75f, Fade(floats), 0.001f);

        uniforms.Build(gone, 0.40, floats);
        Assert.Equal(0.5f, Fade(floats), 0.001f);

        uniforms.Build(gone, 0.45, floats);
        uniforms.Build(gone, 0.50, floats);
        Assert.Equal(0, uniforms.Build(gone, 0.55, floats));
        Assert.All(floats, number => Assert.Equal(0f, number));
    }

    [Fact]
    public void A_long_pause_between_two_draws_does_not_jump_the_fade()
    {
        var uniforms = new FaceUniforms();
        var frame = Frame(0, 1, Face(1));
        var floats = Room();
        uniforms.Build(frame, 0, floats);

        uniforms.Build(frame, 30, floats);

        Assert.Equal(0.1f / 0.15f, Fade(floats), 0.001f);
    }

    [Fact]
    public void A_face_that_is_not_in_the_look_any_more_is_gone_at_once_and_comes_back_from_nothing()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        for (var step = 0; step <= 6; step++)
        {
            uniforms.Build(Frame(0, 1, Face(1)), step * 0.05, floats);
        }

        Assert.Equal(1f, Fade(floats), 0.001f);

        Assert.Equal(0, uniforms.Build(Frame(0.3, 1), 0.35, floats));
        Assert.All(floats, number => Assert.Equal(0f, number));

        Assert.Equal(1, uniforms.Build(Frame(0.3, 1, Face(1)), 0.40, floats));
        Assert.Equal(0.05f / 0.15f, Fade(floats), 0.001f);
    }

    [Fact]
    public void Forgetting_everything_starts_the_next_faces_from_nothing()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(0, 1, Face(1));
        for (var step = 0; step <= 6; step++)
        {
            uniforms.Build(frame, step * 0.05, floats);
        }

        uniforms.Reset();

        Assert.Equal(0, uniforms.Build(frame, 0.35, floats));
        Assert.Equal(1, uniforms.Build(frame, 0.40, floats));
        Assert.Equal(0.05f / 0.15f, Fade(floats), 0.001f);
    }

    [Fact]
    public void Faces_are_packed_with_no_gaps_and_whatever_is_left_over_is_zero()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(0, 2, Face(1, slot: 0), Face(2, slot: 1, visible: 0f), Face(3, slot: 2));

        uniforms.Build(frame, 0, floats);
        var count = uniforms.Build(frame, 0.1, floats);

        Assert.Equal(2, count);
        Assert.Equal(MaskAtlas.RectOf(2, 0).X, floats[8]);
        Assert.Equal(MaskAtlas.RectOf(2, 2).X, floats[PerFace + 8]);
        Assert.Equal(MaskAtlas.RectOf(2, 2).Y, floats[PerFace + 9]);
        Assert.All(floats.Skip(2 * PerFace), number => Assert.Equal(0f, number));
    }

    [Fact]
    public void The_registers_say_where_the_cell_is_where_the_masks_are_and_what_the_skin_is_like()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var entry = new FaceEntry(5, 3, new FaceCell(300f, 200f, 0f, 140f, 190f, 100f), 1f, new Vector3(0.1f, 0.2f, 0.3f), 0.4f, Vector2.Zero);
        var frame = Frame(0, 2, entry);
        uniforms.Build(frame, 0, floats);

        uniforms.Build(frame, 0.2, floats);

        // The cell: its middle, 300 by 200 in the small picture, is 600 by 400 in the whole one.
        var (u, v) = InCell(floats, 0, 600f, 400f);
        Assert.Equal(0.5f, u, 0.001f);
        Assert.Equal(0.5f, v, 0.001f);

        // The face is 100 wide in the small picture, which is 2 across in the whole.
        Assert.Equal(100f * MathF.Sqrt(2f * 2f), floats[7], 0.001f);

        // Slot 3 of two columns is the bottom right.
        Assert.Equal(new[] { 0.5f, 0.5f, 0.5f, 0.5f }, floats[8..12]);
        Assert.Equal(new[] { 0.1f, 0.2f, 0.3f, 0.4f }, floats[12..16]);
    }

    [Fact]
    public void A_face_is_moved_on_the_way_it_was_going_from_when_the_look_was_taken()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(1.00, 1, Face(1, x: 480f, y: 270f, velocity: new Vector2(60f, -30f)));
        uniforms.Build(frame, 1.00, floats);

        uniforms.Build(frame, 1.10, floats);

        // 0.1 s at 60 and -30 a second is 6 and -3 on, and the small picture is half the size of the whole.
        var (u, v) = InCell(floats, 0, (480f + 6f) * 2f, (270f - 3f) * 2f);
        Assert.Equal(0.5f, u, 0.001f);
        Assert.Equal(0.5f, v, 0.001f);
    }

    [Fact]
    public void A_briefly_missing_face_is_predicted_from_when_it_was_seen_and_expires_even_if_no_new_frame_arrives()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var face = Face(1, velocity: new Vector2(60f, 0f)) with { LastSeen = 1.0 };
        var frame = Frame(1.04, 1, face);
        uniforms.Build(frame, 1.04, floats);

        Assert.Equal(1, uniforms.Build(frame, 1.08, floats));
        var (u, _) = InCell(floats, 0, (480f + 60f * 0.08f) * 2f, 270f * 2f);
        Assert.Equal(0.5f, u, 0.001f);

        Assert.Equal(0, uniforms.Build(frame, 1.101, floats));
        Assert.All(floats, number => Assert.Equal(0f, number));
    }

    [Fact]
    public void A_new_look_that_puts_the_face_a_little_elsewhere_is_glided_onto_and_not_hopped_to()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        uniforms.Build(Frame(1.00, 1, Face(1, x: 480f, y: 270f)), 1.00, floats);
        uniforms.Build(Frame(1.00, 1, Face(1, x: 480f, y: 270f)), 1.02, floats);

        var next = Frame(1.03, 1, Face(1, x: 490f, y: 270f));
        uniforms.Build(next, 1.04, floats);

        // The first draw moves toward the new place without jumping straight to it.
        var oldPlace = InCell(floats, 0, 480f * 2f, 540f).U;
        Assert.InRange(oldPlace, 0.5f - 10f / 140f, 0.499f);

        for (var step = 1; step <= 10; step++)
        {
            uniforms.Build(next, 1.04 + step * 0.02, floats);
        }

        // And a moment later it has settled on the new place.
        Assert.Equal(0.5f, InCell(floats, 0, 490f * 2f, 540f).U, 0.01f);
    }

    [Fact]
    public void A_new_cell_that_moved_while_the_face_held_still_is_not_glided_over()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var still = new Vector2(480f, 270f);
        uniforms.Build(Frame(1.00, 1, Face(1) with { Anchor = still }), 1.00, floats);
        uniforms.Build(Frame(1.00, 1, Face(1) with { Anchor = still }), 1.02, floats);

        // The noisy edge of the face pushed the cell six pixels over, but the face itself didn't move, so its masks are
        // drawn six pixels across the new cell and must land where they are at once, not glide in from six pixels away.
        var next = Frame(1.03, 1, Face(1, x: 486f) with { Anchor = still });
        uniforms.Build(next, 1.04, floats);

        Assert.Equal(0.5f - 6f / 140f, InCell(floats, 0, 480f * 2f, 540f).U, 0.0005f);
    }

    [Fact]
    public void A_quickly_moving_face_catches_up_to_a_new_prediction_without_the_still_glide()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var before = Frame(1.00, 1, Face(1));
        uniforms.Build(before, 1.00, floats);
        uniforms.Build(before, 1.02, floats);

        var next = Frame(1.03, 1, Face(1, x: 490f, velocity: new Vector2(100f, 0)));
        uniforms.Build(next, 1.04, floats);

        // The new prediction is at 491; the old still-face glide would leave it over seven pixels behind.
        var (u, _) = InCell(floats, 0, 491f * 2f, 540f);
        Assert.InRange((u - 0.5f) * 140f, 0.01f, 2.5f);
    }

    [Fact]
    public void A_quick_head_tilt_catches_up_even_without_sideways_movement()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var before = Frame(1.00, 1, Face(1));
        uniforms.Build(before, 1.00, floats);
        uniforms.Build(before, 1.02, floats);

        var next = Frame(1.03, 1, Face(1, roll: 0.1f, spin: 2f));
        uniforms.Build(next, 1.04, floats);

        var drawnRoll = MathF.Atan2(floats[1], floats[0]);
        Assert.InRange(0.12f - drawnRoll, 0.001f, 0.03f);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    public void Fresh_looks_on_every_draw_still_glide_to_the_face(int framesPerSecond)
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        uniforms.Build(Frame(0, 1, Face(1)), 0, floats);
        uniforms.Build(Frame(0, 1, Face(1)), 0.1, floats);

        for (var i = 1; i <= framesPerSecond / 2; i++)
        {
            var now = 0.1 + (double)i / framesPerSecond;
            uniforms.Build(Frame(now, 1, Face(1, x: 490f)), now, floats);
        }

        Assert.Equal(0.5f, InCell(floats, 0, 490f * 2f, 540f).U, 0.001f);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    public void Fresh_looks_on_every_draw_keep_up_with_movement_and_tilt(int framesPerSecond)
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        uniforms.Build(Frame(0, 1, Face(1)), 0, floats);
        uniforms.Build(Frame(0, 1, Face(1)), 0.1, floats);

        for (var i = 1; i <= framesPerSecond / 2; i++)
        {
            var elapsed = (float)i / framesPerSecond;
            var now = 0.1 + (double)i / framesPerSecond;
            uniforms.Build(Frame(now, 1, Face(1, x: 480f + 30f * elapsed, roll: 0.2f * elapsed)), now, floats);
        }

        // The current position and angle are 495 pixels and 0.1 radians; allow for a short glide.
        var (sin, cos) = MathF.SinCos(0.1f);
        var (u, v) = InCell(floats, 0, (495f + 30f * cos - 40f * sin) * 2f, (270f + 30f * sin + 40f * cos) * 2f);
        Assert.Equal(0.5f + 30f / 140f, u, 0.02f);
        Assert.Equal(0.5f + 40f / 190f, v, 0.01f);
    }

    [Theory]
    [InlineData(30, 1)]
    [InlineData(60, 2)]
    [InlineData(60, 1)]
    public void Accurate_motion_predictions_are_not_smoothed_behind_the_face(int framesPerSecond, int lookEvery)
    {
        const float Speed = 120f;
        const float Spin = 0.6f;
        const double Delay = 0.066;
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(0, 1, Face(1));
        for (var i = 0; i <= framesPerSecond; i++)
        {
            var now = 1.0 + (double)i / framesPerSecond;
            if (i % lookEvery == 0)
            {
                var captured = now - Delay;
                var elapsed = (float)(captured - 1.0);
                frame = Frame(captured, 1, Face(1, x: 480f + Speed * elapsed, velocity: new Vector2(Speed, 0), spin: Spin, roll: Spin * elapsed));
            }

            uniforms.Build(frame, now, floats);
            if (i < framesPerSecond / 3)
            {
                continue;
            }

            var time = (float)(now - 1.0);
            var (sin, cos) = MathF.SinCos(Spin * time);
            var (u, v) = InCell(floats, 0, (480f + Speed * time + 30f * cos - 40f * sin) * 2f, (270f + 30f * sin + 40f * cos) * 2f);
            Assert.Equal(0.5f + 30f / 140f, u, 0.003f);
            Assert.Equal(0.5f + 40f / 190f, v, 0.003f);
        }
    }

    [Fact]
    public void A_look_that_is_very_old_only_moves_the_face_as_far_as_a_short_while_would()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(0, 1, Face(1, x: 480f, y: 270f, velocity: new Vector2(100f, 0f)));
        uniforms.Build(frame, 5, floats);

        uniforms.Build(frame, 5.1, floats);

        // Far older than a tenth of a second, so it moves for 0.12 seconds and no more: 12 on.
        var (u, _) = InCell(floats, 0, (480f + 12f) * 2f, 540f);
        Assert.Equal(0.5f, u, 0.001f);
    }

    [Fact]
    public void A_face_is_never_moved_by_more_than_a_quarter_of_its_width()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(1.00, 1, Face(1, x: 480f, y: 270f, velocity: new Vector2(3000f, 4000f), faceWidth: 100f));
        uniforms.Build(frame, 1.00, floats);

        uniforms.Build(frame, 1.10, floats);

        // A quarter of 100 is 25, in the direction of the face's way: 15 across and 20 down.
        var (u, v) = InCell(floats, 0, (480f + 15f) * 2f, (270f + 20f) * 2f);
        Assert.Equal(0.5f, u, 0.001f);
        Assert.Equal(0.5f, v, 0.001f);
    }

    // Where the spot 30 along the head and 40 across it from the middle of the default face lands in its cell, when the head
    // has tilted clockwise by this much from what the look saw: (30/140, 40/190) from the cell's middle if it was followed.
    private static (float U, float V) Tilted(float[] floats, float radians)
    {
        var (sin, cos) = MathF.SinCos(radians);
        return InCell(floats, 0, (480f + 30f * cos - 40f * sin) * 2f, (270f + 30f * sin + 40f * cos) * 2f);
    }

    [Fact]
    public void A_face_is_turned_on_the_way_it_was_tilting_from_when_the_look_was_taken()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(1.00, 1, Face(1, spin: 1f));
        uniforms.Build(frame, 1.00, floats);

        uniforms.Build(frame, 1.10, floats);

        // A tenth of a second at a radian a second is a tenth of a radian on.
        var (u, v) = Tilted(floats, 0.1f);
        Assert.Equal(0.5f + 30f / 140f, u, 0.001f);
        Assert.Equal(0.5f + 40f / 190f, v, 0.001f);
    }

    [Fact]
    public void A_look_that_is_very_old_only_turns_the_face_as_far_as_a_short_while_would()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(0, 1, Face(1, spin: 1f));
        uniforms.Build(frame, 5, floats);

        uniforms.Build(frame, 5.1, floats);

        // Far older than a tenth of a second, so it turns for 0.12 seconds and no more: 0.12 of a radian.
        var (u, v) = Tilted(floats, 0.12f);
        Assert.Equal(0.5f + 30f / 140f, u, 0.001f);
        Assert.Equal(0.5f + 40f / 190f, v, 0.001f);
    }

    [Theory]
    [InlineData(6f, 0.15f)]
    [InlineData(-6f, -0.15f)]
    public void A_face_is_never_turned_by_more_than_about_nine_degrees(float spin, float turned)
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(1.00, 1, Face(1, spin: spin));
        uniforms.Build(frame, 1.00, floats);

        uniforms.Build(frame, 1.10, floats);

        var (u, v) = Tilted(floats, turned);
        Assert.Equal(0.5f + 30f / 140f, u, 0.001f);
        Assert.Equal(0.5f + 40f / 190f, v, 0.001f);
    }

    [Fact]
    public void A_look_from_the_future_does_not_move_the_face_back()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = Frame(9, 1, Face(1, x: 480f, y: 270f, velocity: new Vector2(100f, 0f)));
        uniforms.Build(frame, 1.00, floats);

        uniforms.Build(frame, 1.10, floats);

        var (u, _) = InCell(floats, 0, 480f * 2f, 540f);
        Assert.Equal(0.5f, u, 0.001f);
    }

    [Fact]
    public void No_more_faces_than_the_effect_can_draw_are_given_to_it()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var faces = Enumerable.Range(1, 6).Select(id => Face(id, slot: id % 4)).ToArray();
        var frame = Frame(0, 2, faces);

        uniforms.Build(frame, 0, floats);

        Assert.Equal(MakeupEffect.FaceLimit, uniforms.Build(frame, 0.1, floats));
    }

    [Fact]
    public void A_look_that_found_nothing_leaves_every_number_at_zero()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        floats.AsSpan().Fill(7f);

        Assert.Equal(0, uniforms.Build(FaceFrame.Empty, 3, floats));

        Assert.All(floats, number => Assert.Equal(0f, number));
    }

    [Fact]
    public void A_look_that_says_it_has_no_picture_gives_no_faces_instead_of_dividing_by_nothing()
    {
        var uniforms = new FaceUniforms();
        var floats = Room();
        var frame = new FaceFrame(0, SourceWidth, SourceHeight, 0, 0, 1, MaskPlanes.Lips, [Face(1)]);

        uniforms.Build(frame, 0, floats);

        Assert.Equal(0, uniforms.Build(frame, 0.2, floats));
        Assert.All(floats, number => Assert.True(float.IsFinite(number)));
    }
}
