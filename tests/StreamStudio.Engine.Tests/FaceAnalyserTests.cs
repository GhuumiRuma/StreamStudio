using System.Numerics;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The face thread's work on one picture after another, driven by a pretend scene so no face model or photo is needed:
/// who is drawn, which cell of the mask pictures each face gets, what colour the skin is and how fast a face is moving.
/// </summary>
public sealed class FaceAnalyserTests
{
    private const int Width = 960;
    private const int Height = 560;
    private const double Picture = 1.0 / 24.0;

    private static readonly (byte R, byte G, byte B) Light = (214, 164, 134);
    private static readonly (byte R, byte G, byte B) Dark = (120, 90, 70);
    private static readonly (byte R, byte G, byte B) Blue = (20, 60, 220);

    private static readonly float Degrees = MathF.PI / 180f;

    private static Vector3 Unit((byte R, byte G, byte B) tone) => new Vector3(tone.R, tone.G, tone.B) / 255f;

    private static float Brightness(Vector3 colour) => 0.2126f * colour.X + 0.7152f * colour.Y + 0.0722f * colour.Z;

    private static void AssertColour(Vector3 expected, Vector3 actual, float tolerance = 0.003f)
    {
        Assert.Equal(expected.X, actual.X, tolerance);
        Assert.Equal(expected.Y, actual.Y, tolerance);
        Assert.Equal(expected.Z, actual.Z, tolerance);
    }

    private static int Number(MaskPlanes plane) => System.Numerics.BitOperations.TrailingZeroCount((uint)plane);

    // How many places in a cell of the mask pictures hold anything of one plane.
    private static int Lit(MaskAtlas atlas, int slot, MaskPlanes plane) => Lit(atlas, slot, Number(plane));

    private static int Lit(MaskAtlas atlas, int slot, int plane)
    {
        var bytes = atlas.Picture(plane >> 2);
        var channel = plane & 3;
        var left = slot % atlas.Columns * atlas.CellSize;
        var top = slot / atlas.Columns * atlas.CellSize;
        var count = 0;
        for (var y = 0; y < atlas.CellSize; y++)
        {
            for (var x = 0; x < atlas.CellSize; x++)
            {
                if (bytes[((top + y) * atlas.Width + left + x) * 4 + channel] != 0)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static bool IsEmpty(MaskAtlas atlas)
    {
        for (var picture = 0; picture < MaskAtlas.Pictures; picture++)
        {
            if (atlas.Picture(picture).AsSpan().IndexOfAnyExcept((byte)0) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    private sealed class Rig
    {
        public Rig(params string[] features)
        {
            foreach (var feature in features)
            {
                Look.SetOn(feature, true);
            }

            Analyser = new FaceAnalyser(Scene, Scene);
            Image.Begin(Width, Height);
            Paint(Light);
        }

        public PretendScene Scene { get; } = new();

        public FaceLook Look { get; } = new();

        public FaceAnalyser Analyser { get; }

        public MaskAtlas Atlas { get; } = new();

        public TapImage Image { get; } = new(Width, Height);

        public double Now { get; private set; }

        public double Steadiness { get; init; } = 0.5;

        // The picture is half the size of the one it is taken from.
        public FaceFrame Step(double after = Picture)
        {
            Now += after;
            return Analyser.Analyse(Image, Now, Width * 2, Height * 2, new MakeupSettings(Look, Steadiness, 20), Atlas);
        }

        public FaceFrame Run(int pictures)
        {
            var frame = FaceFrame.Empty;
            for (var i = 0; i < pictures; i++)
            {
                frame = Step();
            }

            return frame;
        }

        public void Paint((byte R, byte G, byte B) colour)
        {
            var pixels = Image.Pixels;
            for (var at = 0; at < Image.Width * Image.Height * 4; at += 4)
            {
                pixels[at] = colour.R;
                pixels[at + 1] = colour.G;
                pixels[at + 2] = colour.B;
                pixels[at + 3] = 255;
            }
        }
    }

    [Fact]
    public void A_look_that_does_nothing_looks_for_no_faces_at_all()
    {
        var rig = new Rig();
        rig.Scene.Add(240f, 230f, 200f);

        var frame = rig.Run(3);

        Assert.Same(FaceFrame.Empty, frame);
        Assert.Equal(0, rig.Scene.DetectorRuns);
        Assert.Equal(0, rig.Scene.LandmarkerRuns);
    }

    [Fact]
    public void A_look_that_stops_doing_anything_lets_go_of_the_faces_so_they_start_again_when_it_does_something()
    {
        var rig = new Rig("lips");
        rig.Scene.Add(240f, 230f, 200f);
        var before = Assert.Single(rig.Run(3).Faces).Id;

        rig.Look.SetOn("lips", false);
        Assert.Same(FaceFrame.Empty, rig.Step());

        rig.Look.SetOn("lips", true);
        Assert.NotEqual(before, Assert.Single(rig.Step().Faces).Id);
    }

    [Fact]
    public void A_face_gets_the_first_cell_and_the_frame_says_what_it_was_made_from()
    {
        var rig = new Rig("lips");
        rig.Scene.Add(240f, 230f, 200f);

        var frame = rig.Run(3);

        var face = Assert.Single(frame.Faces);
        Assert.Equal(0, face.Slot);
        Assert.Equal(1f, face.Visible, 0.001f);
        Assert.Equal(200f, face.Cell.FaceWidth, 2f);
        Assert.Equal(1, frame.AtlasColumns);
        Assert.Equal(MaskNeeds.For("lips"), frame.Planes);
        Assert.Equal(rig.Now, frame.CapturedAt, 1e-9);
        Assert.Equal(Width * 2, frame.SourceWidth);
        Assert.Equal(Height * 2, frame.SourceHeight);
        Assert.Equal(Width, frame.TapWidth);
        Assert.Equal(Height, frame.TapHeight);
        Assert.True(Lit(rig.Atlas, 0, MaskPlanes.Lips) > 0);
    }

    [Fact]
    public void Each_face_gets_a_cell_of_its_own_and_only_the_parts_the_look_needs_are_drawn_in_it()
    {
        var rig = new Rig("lips");
        rig.Scene.Add(240f, 230f, 200f);
        rig.Scene.Add(700f, 230f, 200f);

        var frame = rig.Run(3);

        Assert.Equal(new[] { 0, 1 }, frame.Faces.Select(f => f.Slot));
        Assert.Equal(2, frame.AtlasColumns);
        var needed = MaskNeeds.For("lips");
        for (var slot = 0; slot < 2; slot++)
        {
            Assert.True(Lit(rig.Atlas, slot, MaskPlanes.Lips) > 0, $"lips in cell {slot}");
            for (var plane = 0; plane < MaskNeeds.Count; plane++)
            {
                if ((needed & (MaskPlanes)(1 << plane)) == 0)
                {
                    Assert.Equal(0, Lit(rig.Atlas, slot, plane));
                }
            }
        }

        // The cells nobody uses are empty.
        Assert.Equal(0, Lit(rig.Atlas, 2, MaskPlanes.Lips));
        Assert.Equal(0, Lit(rig.Atlas, 3, MaskPlanes.Lips));
    }

    [Fact]
    public void Four_faces_fill_the_four_cells_and_a_fifth_is_left_out()
    {
        var rig = new Rig("lips");
        for (var i = 0; i < 5; i++)
        {
            rig.Scene.Add(100f + i * 190f, 230f, 160f + i * 4f);
        }

        var frame = rig.Run(3);

        Assert.Equal(new[] { 0, 1, 2, 3 }, frame.Faces.Select(f => f.Slot));
        Assert.Equal(2, frame.AtlasColumns);
        for (var slot = 0; slot < 4; slot++)
        {
            Assert.True(Lit(rig.Atlas, slot, MaskPlanes.Lips) > 0, $"lips in cell {slot}");
        }
    }

    [Fact]
    public void The_cells_grow_at_once_for_a_second_face_and_shrink_only_after_it_has_been_gone_a_while()
    {
        var rig = new Rig("lips");
        rig.Scene.Add(240f, 230f, 200f);
        var guest = rig.Scene.Add(700f, 230f, 200f);
        Assert.Equal(2, rig.Run(3).AtlasColumns);

        guest.Here = false;
        var tries = 0;
        FaceFrame frame;
        do
        {
            frame = rig.Step();
        }
        while (frame.Faces.Count == 2 && ++tries < 10);

        Assert.Single(frame.Faces);
        Assert.Equal(2, frame.AtlasColumns);

        // Two and a half seconds later it is still two cells across.
        Assert.Equal(2, rig.Run(60).AtlasColumns);

        // Three and a bit seconds later it is one.
        frame = rig.Run(17);
        Assert.Equal(1, frame.AtlasColumns);
        Assert.Equal(0, Assert.Single(frame.Faces).Slot);
        Assert.True(Lit(rig.Atlas, 0, MaskPlanes.Lips) > 0);

        // And two again the moment the guest is back.
        guest.Here = true;
        tries = 0;
        do
        {
            frame = rig.Step();
        }
        while (frame.Faces.Count < 2 && ++tries < 15);

        Assert.Equal(2, frame.Faces.Count);
        Assert.Equal(2, frame.AtlasColumns);
    }

    [Fact]
    public void A_cell_that_has_gone_back_to_one_is_not_left_a_wrong_size_or_filled_with_the_old_faces()
    {
        var rig = new Rig("lips");
        rig.Scene.Add(240f, 230f, 200f);
        var guest = rig.Scene.Add(700f, 230f, 200f);
        rig.Run(3);

        guest.Here = false;
        rig.Run(80);

        Assert.Equal(1, rig.Atlas.Columns);
        Assert.Equal(0, Lit(rig.Atlas, 0, MaskPlanes.Blush));
        Assert.True(Lit(rig.Atlas, 0, MaskPlanes.Lips) > 0);
    }

    [Fact]
    public void A_face_turned_right_away_is_not_drawn_and_is_drawn_again_when_it_turns_back()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(240f, 230f, 200f);
        var id = Assert.Single(rig.Run(3).Faces).Id;

        person.Yaw = 80f * Degrees;
        var away = rig.Run(2);

        Assert.Empty(away.Faces);
        Assert.True(IsEmpty(rig.Atlas));

        person.Yaw = 0f;
        var back = Assert.Single(rig.Run(2).Faces);
        Assert.Equal(id, back.Id);
        Assert.True(Lit(rig.Atlas, 0, MaskPlanes.Lips) > 0);
    }

    [Fact]
    public void The_cells_are_emptied_before_each_look_so_nothing_is_left_from_the_one_before()
    {
        var rig = new Rig("lips");
        for (var picture = 0; picture < MaskAtlas.Pictures; picture++)
        {
            rig.Atlas.Picture(picture).AsSpan().Fill(0xFF);
        }

        var frame = rig.Step();

        Assert.Empty(frame.Faces);
        Assert.True(IsEmpty(rig.Atlas));
    }

    [Fact]
    public void The_skin_colour_is_read_from_the_picture_at_once_and_how_light_it_is_goes_with_it()
    {
        var rig = new Rig("tone");
        rig.Scene.Add(240f, 230f, 200f);

        var face = Assert.Single(rig.Step().Faces);

        AssertColour(Unit(Light), face.Skin);
        Assert.Equal(Brightness(Unit(Light)), face.Luma, 0.003f);
    }

    [Fact]
    public void A_change_in_the_colour_of_the_skin_is_eased_in_and_has_arrived_a_few_seconds_later()
    {
        var rig = new Rig("tone");
        rig.Scene.Add(240f, 230f, 200f);
        rig.Run(3);

        rig.Paint(Dark);
        var next = Assert.Single(rig.Step().Faces);

        var share = (float)(1 - Math.Exp(-Picture / 0.4));
        AssertColour(Vector3.Lerp(Unit(Light), Unit(Dark), share), next.Skin);
        Assert.Equal(Brightness(next.Skin), next.Luma, 0.001f);

        var settled = Assert.Single(rig.Run(72).Faces);
        AssertColour(Unit(Dark), settled.Skin, 0.01f);
        Assert.Equal(Brightness(Unit(Dark)), settled.Luma, 0.01f);
    }

    [Fact]
    public void A_look_that_does_not_use_the_skin_colour_does_not_read_it()
    {
        var rig = new Rig("lips");
        rig.Paint(Blue);
        rig.Scene.Add(240f, 230f, 200f);

        var face = Assert.Single(rig.Step().Faces);

        Assert.Equal(new Vector3(0.8f, 0.6f, 0.5f), face.Skin);
        Assert.Equal(0.6f, face.Luma);
    }

    [Fact]
    public void A_face_that_leaves_the_picture_keeps_the_skin_colour_it_had()
    {
        var rig = new Rig("tone");
        var person = rig.Scene.Add(240f, 230f, 200f);
        var id = Assert.Single(rig.Run(3).Faces).Id;

        rig.Paint(Blue);
        person.X = 1100f;
        var gone = Assert.Single(rig.Step().Faces);

        Assert.Equal(id, gone.Id);
        AssertColour(Unit(Light), gone.Skin);
    }

    [Fact]
    public void A_face_whose_skin_has_never_been_seen_is_left_out_only_when_the_look_needs_the_skin_colour()
    {
        var tone = new Rig("tone");
        tone.Scene.Add(1100f, 230f, 200f);
        var lips = new Rig("lips");
        lips.Scene.Add(1100f, 230f, 200f);

        Assert.Empty(tone.Run(3).Faces);
        Assert.Single(lips.Run(3).Faces);
    }

    [Fact]
    public void What_is_known_about_a_face_is_kept_while_it_is_turned_away()
    {
        var rig = new Rig("tone");
        var person = rig.Scene.Add(240f, 230f, 200f);
        rig.Run(3);
        var read = rig.Now;

        person.Yaw = 80f * Degrees;
        rig.Paint(Dark);
        Assert.Empty(rig.Run(3).Faces);
        person.Yaw = 0f;
        var back = Assert.Single(rig.Step().Faces);

        // It carries on from the colour it had, rather than taking the new picture as if it had never seen the face.
        var share = (float)(1 - Math.Exp(-(rig.Now - read) / 0.4));
        AssertColour(Vector3.Lerp(Unit(Light), Unit(Dark), share), back.Skin);
    }

    [Fact]
    public void A_face_that_leaves_and_comes_back_is_a_new_face_and_its_skin_is_read_afresh()
    {
        var rig = new Rig("tone");
        var person = rig.Scene.Add(240f, 230f, 200f);
        var before = Assert.Single(rig.Run(3).Faces).Id;

        person.Here = false;
        Assert.Empty(rig.Run(6).Faces);
        rig.Paint(Dark);
        person.Here = true;
        var back = Assert.Single(rig.Step().Faces);

        Assert.NotEqual(before, back.Id);
        AssertColour(Unit(Dark), back.Skin);
    }

    [Fact]
    public void One_missing_picture_keeps_the_last_face_briefly_and_a_return_starts_without_old_motion()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(240f, 230f, 200f);
        rig.Run(3);
        person.X += 10;
        var moving = Assert.Single(rig.Step().Faces);
        Assert.True(moving.Velocity.X > 100f);

        person.Here = false;
        var held = Assert.Single(rig.Step().Faces);
        Assert.Equal(moving.Id, held.Id);
        Assert.Equal(moving.Velocity, held.Velocity);
        Assert.Equal(rig.Now - Picture, held.LastSeen!.Value, 1e-9);
        Assert.True(Lit(rig.Atlas, 0, MaskPlanes.Lips) > 0);
        person.Here = true;

        var back = Assert.Single(rig.Step().Faces);
        Assert.Equal(moving.Id, back.Id);
        Assert.Equal(Vector2.Zero, back.Velocity);
        Assert.Equal(0f, back.Spin);
        Assert.True(Lit(rig.Atlas, 0, MaskPlanes.Lips) > 0);
    }

    [Fact]
    public void A_missing_face_is_not_held_for_two_pictures_or_across_a_long_gap()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(240f, 230f, 200f);
        rig.Run(3);

        person.Here = false;
        Assert.Single(rig.Step().Faces);
        Assert.Empty(rig.Step().Faces);
        Assert.True(IsEmpty(rig.Atlas));

        person.Here = true;
        Assert.Single(rig.Step().Faces);
        person.Here = false;
        Assert.Empty(rig.Step(0.11).Faces);
        Assert.True(IsEmpty(rig.Atlas));
    }

    [Fact]
    public void A_missing_face_does_not_read_skin_from_the_new_picture()
    {
        var rig = new Rig("tone");
        var person = rig.Scene.Add(240f, 230f, 200f);
        var seen = Assert.Single(rig.Run(3).Faces);
        person.Here = false;
        rig.Paint(Blue);

        var held = Assert.Single(rig.Step().Faces);

        Assert.NotNull(held.LastSeen);
        AssertColour(seen.Skin, held.Skin);
        Assert.Equal(seen.Luma, held.Luma);
    }

    [Fact]
    public void A_missing_face_keeps_its_own_cell_not_another_faces()
    {
        var rig = new Rig("lips");
        var first = rig.Scene.Add(240f, 230f, 200f);
        rig.Scene.Add(700f, 230f, 180f);
        var initial = rig.Run(3).Faces.ToArray();

        first.Here = false;
        var held = rig.Step();
        Assert.Equal(initial.Select(face => face.Id), held.Faces.Select(face => face.Id));
        Assert.NotNull(held.Faces[0].LastSeen);
        Assert.Null(held.Faces[1].LastSeen);
        Assert.True(Lit(rig.Atlas, held.Faces[0].Slot, MaskPlanes.Lips) > 0);
        Assert.True(Lit(rig.Atlas, held.Faces[1].Slot, MaskPlanes.Lips) > 0);

        var gone = rig.Step();
        Assert.Equal(initial[1].Id, Assert.Single(gone.Faces).Id);
        Assert.Equal(0, Lit(rig.Atlas, 1, MaskPlanes.Lips));
    }

    [Fact]
    public void Motion_prediction_picks_up_a_move_within_one_look_and_settles_on_its_speed()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(100f, 230f, 200f);
        var still = Assert.Single(rig.Run(3).Faces);
        Assert.True(still.Velocity.Length() < 1f, $"{still.Velocity}");

        // Ten pixels a picture is 240 a second.
        person.X += 10f;
        var first = Assert.Single(rig.Step().Faces);
        Assert.InRange(first.Velocity.X, 180f, 240f);

        var frame = FaceFrame.Empty;
        for (var i = 0; i < 40; i++)
        {
            person.X += 10f;
            frame = rig.Step();
        }

        var settled = Assert.Single(frame.Faces).Velocity;
        Assert.Equal(240f, settled.X, 15f);
        Assert.Equal(0f, settled.Y, 5f);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(20)]
    [InlineData(30)]
    public void Prediction_follows_a_stop_or_reversal_on_the_next_look(double rate)
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(240f, 230f, 200f);
        var interval = 1 / rate;
        const float Speed = 120f;
        var moving = Assert.Single(rig.Step(interval).Faces);
        for (var i = 0; i < 4; i++)
        {
            person.X += Speed * (float)interval;
            moving = Assert.Single(rig.Step(interval).Faces);
        }

        Assert.Equal(Speed, moving.Velocity.X, 5f);
        var stopped = Assert.Single(rig.Step(interval).Faces);
        Assert.InRange(Math.Abs(stopped.Velocity.X) * 0.1f, 0f, 4f);

        person.X -= Speed * (float)interval;
        var reversed = Assert.Single(rig.Step(interval).Faces);
        Assert.InRange(reversed.Velocity.X, -Speed - 5f, -Speed * 0.65f);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(20)]
    [InlineData(30)]
    public void Tilt_prediction_follows_a_stop_or_reversal_on_the_next_look(double rate)
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(240f, 230f, 200f);
        var interval = 1 / rate;
        var moving = Assert.Single(rig.Step(interval).Faces);
        for (var i = 0; i < 4; i++)
        {
            person.Roll += 0.5f * (float)interval;
            moving = Assert.Single(rig.Step(interval).Faces);
        }

        Assert.Equal(0.5f, moving.Spin, 0.02f);
        var stopped = Assert.Single(rig.Step(interval).Faces);
        Assert.InRange(Math.Abs(stopped.Spin), 0f, 0.15f);

        person.Roll -= 0.5f * (float)interval;
        var reversed = Assert.Single(rig.Step(interval).Faces);
        Assert.InRange(reversed.Spin, -0.52f, -0.3f);
    }

    [Fact]
    public void Quicker_prediction_does_not_turn_small_model_wobble_into_visible_swimming()
    {
        var rig = new Rig("lips") { Steadiness = 1 };
        rig.Scene.Add(480f, 270f, 300f);
        var still = Assert.Single(rig.Run(3).Faces).Cell;
        rig.Scene.Wobble = 0.6f;

        var squared = 0f;
        const int Pictures = 60;
        for (var i = 0; i < Pictures; i++)
        {
            var face = Assert.Single(rig.Step().Faces);
            var predicted = new Vector2(face.Cell.CentreX, face.Cell.CentreY) + face.Velocity * 0.05f;
            squared += Vector2.DistanceSquared(new Vector2(still.CentreX, still.CentreY), predicted);
            Assert.InRange(Math.Abs(face.Cell.Roll + face.Spin * 0.05f - still.Roll), 0f, 0.015f);
        }

        Assert.True(MathF.Sqrt(squared / Pictures) < 1f, $"predicted wobble {MathF.Sqrt(squared / Pictures)} pixels");
    }

    [Fact]
    public void A_face_is_never_taken_to_be_moving_faster_than_three_of_its_widths_a_second()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(100f, 230f, 200f);
        rig.Run(5);

        person.X = 800f;
        var jumped = Assert.Single(rig.Step().Faces);

        Assert.Equal(3f * jumped.Cell.FaceWidth, jumped.Velocity.Length(), 1f);
    }

    [Fact]
    public void After_a_long_wait_how_fast_a_face_was_going_is_not_carried_over()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(100f, 230f, 200f);
        var frame = FaceFrame.Empty;
        for (var i = 0; i < 30; i++)
        {
            person.X += 10f;
            frame = rig.Step();
        }

        Assert.True(Assert.Single(frame.Faces).Velocity.X > 100f);

        var later = Assert.Single(rig.Step(0.6).Faces);

        Assert.Equal(Vector2.Zero, later.Velocity);
    }

    [Fact]
    public void A_still_head_whose_mesh_wobbles_a_pixel_or_two_is_not_predicted_to_move_or_tilt()
    {
        var rig = new Rig("lips");
        rig.Scene.Add(480f, 270f, 200f);
        rig.Run(3);
        rig.Scene.Wobble = 1.5f;

        var squaredSpeed = 0f;
        var squaredSpin = 0f;
        const int Pictures = 60;
        for (var i = 0; i < Pictures; i++)
        {
            var face = Assert.Single(rig.Step().Faces);
            squaredSpeed += face.Velocity.LengthSquared();
            squaredSpin += face.Spin * face.Spin;
        }

        // Read from the two eye corners, this wobble came out as about half a radian a second of tilt, which rocked the
        // whole look back and forth.
        Assert.True(MathF.Sqrt(squaredSpin / Pictures) < 0.02f, $"spin {MathF.Sqrt(squaredSpin / Pictures)} radians a second");
        Assert.True(MathF.Sqrt(squaredSpeed / Pictures) < 2f, $"speed {MathF.Sqrt(squaredSpeed / Pictures)} pixels a second");
    }

    [Fact]
    public void A_head_that_only_trembles_is_not_predicted_to_move()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(100f, 230f, 200f);
        var frame = rig.Run(3);

        for (var i = 0; i < 20; i++)
        {
            person.X += i % 2 == 0 ? 0.5f : -0.5f;
            frame = rig.Step();
        }

        Assert.Equal(Vector2.Zero, Assert.Single(frame.Faces).Velocity);
    }

    [Fact]
    public void Tilt_prediction_picks_up_a_move_within_one_look_and_settles_on_its_rate()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(100f, 230f, 200f);
        var still = Assert.Single(rig.Run(3).Faces);
        Assert.Equal(0f, still.Spin, 0.05f);

        // A fiftieth of a radian a picture, 24 pictures a second: about half a radian a second, clockwise.
        person.Roll += 0.02f;
        var first = Assert.Single(rig.Step().Faces);
        Assert.InRange(first.Spin, 0.35f, 0.48f);

        var frame = FaceFrame.Empty;
        for (var i = 0; i < 40; i++)
        {
            person.Roll += 0.02f;
            frame = rig.Step();
        }

        Assert.Equal(0.48f, Assert.Single(frame.Faces).Spin, 0.05f);

        for (var i = 0; i < 40; i++)
        {
            person.Roll -= 0.02f;
            frame = rig.Step();
        }

        Assert.Equal(-0.48f, Assert.Single(frame.Faces).Spin, 0.05f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_head_that_tilts_past_straight_up_in_the_picture_is_not_taken_to_spin_the_long_way_round(int way)
    {
        // The camera is upside down, so the tilt is round about half a turn and the angle wraps from one end to the other.
        var rig = new Rig("lips");
        var person = rig.Scene.Add(230f, 230f, 200f);
        person.Roll = way * (MathF.PI - 0.30f);
        rig.Run(3);
        for (var i = 0; i < 12; i++)
        {
            person.Roll += way * 0.02f;
            rig.Step();
        }

        for (var i = 0; i < 8; i++)
        {
            person.Roll = MathF.IEEERemainder(person.Roll + way * 0.02f, MathF.Tau);
            var face = Assert.Single(rig.Step().Faces);
            Assert.Equal(way * 0.48f, face.Spin, 0.05f);
        }

        Assert.True(way * person.Roll < 0, $"{person.Roll}");
    }

    [Fact]
    public void A_head_is_never_taken_to_be_tilting_faster_than_six_radians_a_second()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(230f, 230f, 200f);
        rig.Run(3);

        // A tenth of a radian every hundredth of a second is ten a second.
        var frame = FaceFrame.Empty;
        for (var i = 0; i < 20; i++)
        {
            person.Roll += 0.1f;
            frame = rig.Step(0.01);
        }

        Assert.Equal(6f, Assert.Single(frame.Faces).Spin, 0.01f);
    }

    [Fact]
    public void After_a_long_wait_how_fast_a_head_was_tilting_is_not_carried_over()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(100f, 230f, 200f);
        var frame = FaceFrame.Empty;
        for (var i = 0; i < 30; i++)
        {
            person.Roll += 0.02f;
            frame = rig.Step();
        }

        Assert.True(Assert.Single(frame.Faces).Spin > 0.3f);

        var later = Assert.Single(rig.Step(0.6).Faces);

        Assert.Equal(0f, later.Spin);
    }

    [Fact]
    public void A_picture_of_another_size_starts_the_faces_again_from_nothing()
    {
        var rig = new Rig("lips");
        var person = rig.Scene.Add(100f, 230f, 200f);
        var frame = FaceFrame.Empty;
        for (var i = 0; i < 30; i++)
        {
            person.X += 10f;
            frame = rig.Step();
        }

        var before = Assert.Single(frame.Faces);
        Assert.True(before.Velocity.X > 100f);

        rig.Image.Begin(Width - 160, Height);
        rig.Paint(Light);
        var after = Assert.Single(rig.Step().Faces);

        Assert.NotEqual(before.Id, after.Id);
        Assert.Equal(Vector2.Zero, after.Velocity);
    }

    [Fact]
    public void When_the_look_is_for_the_main_face_only_the_biggest_face_is_the_one_drawn()
    {
        var rig = new Rig("lips");
        rig.Look.Who = FaceLookWho.Main;
        rig.Scene.Add(240f, 230f, 140f);
        rig.Scene.Add(700f, 230f, 220f);

        var frame = rig.Run(10);

        Assert.Equal(220f, Assert.Single(frame.Faces).Cell.FaceWidth, 3f);
        Assert.Equal(1, frame.AtlasColumns);
    }

    [Fact]
    public void The_steadiness_of_the_look_is_the_steadiness_the_faces_are_followed_with()
    {
        var calm = Jitter(1.0);
        var lively = Jitter(0.0);

        Assert.True(calm < lively * 0.7f, $"calm {calm}, lively {lively}");
    }

    // How far the middle of the cell strays from where it settles, with the mesh wobbling a little each picture.
    private static float Jitter(double steadiness)
    {
        var rig = new Rig("lips") { Steadiness = steadiness };
        rig.Scene.Wobble = 3f;
        rig.Scene.Add(480f, 270f, 300f);
        rig.Run(30);

        var centres = new List<Vector2>();
        for (var i = 0; i < 90; i++)
        {
            var cell = Assert.Single(rig.Step().Faces).Cell;
            centres.Add(new Vector2(cell.CentreX, cell.CentreY));
        }

        var mean = centres.Aggregate(Vector2.Zero, (sum, centre) => sum + centre) / centres.Count;
        var spread = centres.Sum(centre => Vector2.DistanceSquared(centre, mean)) / centres.Count;
        return MathF.Sqrt(spread);
    }
}
