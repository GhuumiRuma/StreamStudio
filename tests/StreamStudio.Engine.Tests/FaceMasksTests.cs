using System.Numerics;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The masks drawn for the average face, which belongs to no one, so these run everywhere. The same layout checks on
/// real faces are in <see cref="FaceMasksOnPortraitsTests"/>.
/// </summary>
public sealed class FaceMasksTests
{
    private const float FaceWidth = 200f;

    // A face of the average shape, put into a picture, with the masks drawn for it.
    private sealed class Placed
    {
        public Placed(
            float x = 400f,
            float y = 300f,
            float width = FaceWidth,
            float roll = 0f,
            float yaw = 0f,
            MaskPlanes needs = MaskPlanes.All,
            FaceShape? shape = null,
            Action<float[]>? bend = null)
        {
            Points = new float[FaceLandmarkLayout.Length];
            MeanFace.Place(x, y, width, roll, Points, yaw);
            bend?.Invoke(Points);
            Cell = FaceCell.Around(Points);
            Masks = new FaceMasks();
            Assert.True(Masks.Build(Points, Cell, needs, shape ?? FaceShape.From(new FaceLook())));
        }

        public float[] Points { get; }

        public FaceCell Cell { get; }

        public FaceMasks Masks { get; }

        public Vector2 Of(int index) => new(Points[index * 3], Points[index * 3 + 1]);

        public Vector2 Mid(int a, int b) => (Of(a) + Of(b)) * 0.5f;

        public float At(MaskPlanes plane, Vector2 where) => Masks.Sample(plane, where.X, where.Y);

        public float Total(MaskPlanes plane) => Masks.Plane(plane).Sum();

        // Where a pixel of a plane is in the picture.
        private Vector2 Position(int pixel)
        {
            var size = Masks.Size;
            return Cell.Unalign(new Vector2(
                (((pixel % size) + 0.5f) / size - 0.5f) * Cell.Width,
                (((pixel / size) + 0.5f) / size - 0.5f) * Cell.Height));
        }

        // The middle of a plane, weighting each pixel by how strong it is.
        public Vector2 Centre(MaskPlanes plane)
        {
            double x = 0d, y = 0d, sum = 0d;
            var pixels = Masks.Plane(plane);
            for (var i = 0; i < pixels.Length; i++)
            {
                if (pixels[i] <= 0f)
                {
                    continue;
                }

                var at = Position(i);
                x += at.X * pixels[i];
                y += at.Y * pixels[i];
                sum += pixels[i];
            }

            Assert.True(sum > 0d, $"{plane} is empty");
            return new Vector2((float)(x / sum), (float)(y / sum));
        }

        // How far toward the left of the picture a plane gets, where it is at least a tenth strong.
        public float Leftmost(MaskPlanes plane)
        {
            var left = float.MaxValue;
            var pixels = Masks.Plane(plane);
            for (var i = 0; i < pixels.Length; i++)
            {
                if (pixels[i] >= 0.1f)
                {
                    left = Math.Min(left, Position(i).X);
                }
            }

            return left;
        }

        // The pixel of a plane that reaches furthest toward the left of the picture, where it is at least a sixth strong.
        public Vector2 LeftmostPoint(MaskPlanes plane)
        {
            var found = new Vector2(float.MaxValue, 0f);
            var pixels = Masks.Plane(plane);
            for (var i = 0; i < pixels.Length; i++)
            {
                if (pixels[i] >= 0.15f && Position(i).X < found.X)
                {
                    found = Position(i);
                }
            }

            return found;
        }
    }

    // Drops the lower lip, so the mouth opens on the teeth.
    private static void OpenMouth(float[] points)
    {
        ReadOnlySpan<int> inner = FaceRegions.LipsInner;
        ReadOnlySpan<int> outer = FaceRegions.LipsOuter;
        foreach (var index in inner[11..])
        {
            points[index * 3 + 1] += 0.06f * FaceWidth;
        }

        foreach (var index in outer[11..])
        {
            points[index * 3 + 1] += 0.06f * FaceWidth;
        }
    }

    // Brings the lower lip up to the upper one, so nothing is left between them. The average face has its mouth a little open.
    private static void ShutMouth(float[] points)
    {
        ReadOnlySpan<int> inner = FaceRegions.LipsInner;
        ReadOnlySpan<int> outer = FaceRegions.LipsOuter;

        // The upper inner edge runs across the picture from index 0 and the lower one back again from index 11, so the two pair up end to end.
        for (var k = 0; k < 9; k++)
        {
            var lift = points[inner[9 - k] * 3 + 1] - points[inner[11 + k] * 3 + 1];
            points[inner[11 + k] * 3 + 1] += lift;
            points[outer[11 + k] * 3 + 1] += lift;
        }
    }

    private static void Blink(float[] points, EyeLandmarks eye, float opening)
    {
        for (var i = 1; i < eye.UpperLid.Length - 1; i++)
        {
            var upper = eye.UpperLid[i] * 3;
            var lower = eye.LowerLid[i] * 3;
            for (var axis = 0; axis < 2; axis++)
            {
                points[upper + axis] = points[lower + axis] + (points[upper + axis] - points[lower + axis]) * opening;
            }
        }
    }

    private static float EyeTotal(Placed face, MaskPlanes plane, bool leftHalf)
    {
        var pixels = face.Masks.Plane(plane);
        var size = face.Masks.Size;
        var total = 0f;
        for (var i = 0; i < pixels.Length; i++)
        {
            if ((i % size < size / 2) == leftHalf)
            {
                total += pixels[i];
            }
        }

        return total;
    }

    [Theory]
    [InlineData(true, 0f)]
    [InlineData(false, 0f)]
    [InlineData(true, 0.3f)]
    [InlineData(false, -0.3f)]
    public void A_blink_shortens_lashes_and_crossed_lids_do_not_reopen_the_eye(bool rightEye, float roll)
    {
        var eye = rightEye ? FaceRegions.RightEye : FaceRegions.LeftEye;
        var open = new Placed(roll: roll);
        var nearlyShut = new Placed(roll: roll, bend: p => Blink(p, eye, 0.2f));
        var shut = new Placed(roll: roll, bend: p => Blink(p, eye, 0f));
        var crossed = new Placed(roll: roll, bend: p => Blink(p, eye, -0.5f));
        var reopened = new Placed(roll: roll, bend: p => Blink(p, eye, 1f));

        Assert.True(EyeTotal(nearlyShut, MaskPlanes.Lashes, rightEye) < EyeTotal(open, MaskPlanes.Lashes, rightEye));
        Assert.True(EyeTotal(nearlyShut, MaskPlanes.Lashes, rightEye) > EyeTotal(shut, MaskPlanes.Lashes, rightEye));
        Assert.True(EyeTotal(shut, MaskPlanes.Lashes, rightEye) < EyeTotal(open, MaskPlanes.Lashes, rightEye) * 0.6f);
        Assert.True(EyeTotal(shut, MaskPlanes.Liner, rightEye) > 10f);
        Assert.InRange(EyeTotal(crossed, MaskPlanes.EyeWhites, rightEye), 0f, 0.01f);
        Assert.InRange(EyeTotal(crossed, MaskPlanes.EyeZone, rightEye), 0f, 0.01f);
        Assert.Equal(EyeTotal(open, MaskPlanes.Lashes, !rightEye), EyeTotal(shut, MaskPlanes.Lashes, !rightEye), 0.01f);
        Assert.Equal(EyeTotal(open, MaskPlanes.Lashes, rightEye), EyeTotal(reopened, MaskPlanes.Lashes, rightEye), 0.01f);
    }

    [Fact]
    public void The_lips_are_on_the_lips_and_nowhere_else()
    {
        var face = new Placed();

        Assert.True(face.At(MaskPlanes.Lips, face.Mid(0, 13)) > 0.8f, "upper lip");
        Assert.True(face.At(MaskPlanes.Lips, face.Mid(14, 17)) > 0.8f, "lower lip");
        Assert.True(face.At(MaskPlanes.Lips, face.Of(FaceRegions.NoseTip)) < 0.02f, "nose");
        Assert.True(face.At(MaskPlanes.Lips, face.Of(FaceRegions.Chin)) < 0.02f, "chin");
        Assert.True(face.At(MaskPlanes.Lips, face.Of(FaceRegions.RightEyeOuter)) < 0.02f, "eye");
    }

    [Fact]
    public void An_open_mouth_leaves_the_inside_of_it_out_of_the_lips_and_shows_the_teeth()
    {
        var shut = new Placed(bend: ShutMouth);
        var open = new Placed(bend: OpenMouth);

        var between = open.Mid(13, 14);
        Assert.True(open.At(MaskPlanes.Lips, between) < 0.1f, $"lips in the opening {open.At(MaskPlanes.Lips, between)}");
        Assert.True(open.At(MaskPlanes.Teeth, between) > 0.5f, $"teeth in the opening {open.At(MaskPlanes.Teeth, between)}");
        Assert.True(open.At(MaskPlanes.Teeth, open.Mid(0, 13)) < 0.05f, "teeth on the lip");
        Assert.True(open.Total(MaskPlanes.Teeth) > 500f, $"an open mouth shows teeth {open.Total(MaskPlanes.Teeth)}");
        Assert.True(shut.Total(MaskPlanes.Teeth) < 5f, $"a shut mouth shows none {shut.Total(MaskPlanes.Teeth)}");
        Assert.True(shut.At(MaskPlanes.Lips, shut.Mid(13, 14)) > 0.8f, "shut lips meet in the middle");
    }

    [Fact]
    public void The_average_mouth_is_a_little_open_and_so_shows_a_few_teeth()
    {
        var average = new Placed();
        var wide = new Placed(bend: OpenMouth);

        Assert.True(average.At(MaskPlanes.Teeth, average.Mid(13, 14)) > 0.5f, "teeth between the lips");
        Assert.True(wide.Total(MaskPlanes.Teeth) > average.Total(MaskPlanes.Teeth), "the wider it opens the more shows");
    }

    [Fact]
    public void The_skin_covers_the_cheeks_and_forehead_and_leaves_holes_for_the_eyes_brows_and_lips()
    {
        var face = new Placed();
        var cheek = face.Mid(FaceRegions.RightEyeOuter, FaceRegions.MouthRight);

        Assert.True(face.At(MaskPlanes.Skin, cheek) > 0.9f, "cheek");
        Assert.True(face.At(MaskPlanes.Skin, Vector2.Lerp(face.Of(FaceRegions.Forehead), face.Of(FaceRegions.NoseBridge), 0.3f)) > 0.9f, "forehead");
        Assert.True(face.At(MaskPlanes.Skin, face.Of(FaceRegions.NoseTip)) > 0.9f, "nose");
        Assert.True(face.At(MaskPlanes.Skin, face.Of(468)) < 0.05f, "right iris");
        Assert.True(face.At(MaskPlanes.Skin, face.Of(473)) < 0.05f, "left iris");
        Assert.True(face.At(MaskPlanes.Skin, face.Mid(0, 13)) < 0.05f, "lip");
        Assert.True(face.At(MaskPlanes.Skin, face.Of(105)) < 0.3f, "right brow");
        Assert.True(face.At(MaskPlanes.Skin, face.Of(334)) < 0.3f, "left brow");

        // Nothing outside the face, however close.
        var beyondTheEar = face.Of(FaceRegions.LeftEdge) + new Vector2(0.1f * FaceWidth, 0f);
        Assert.True(face.At(MaskPlanes.Skin, beyondTheEar) < 0.01f, "beyond the ear");
        Assert.Equal(0f, face.Masks.Sample(MaskPlanes.Skin, 0f, 0f));
    }

    [Fact]
    public void The_whites_of_the_eyes_are_beside_the_iris_and_not_on_it()
    {
        var face = new Placed();
        var iris = face.Of(468);
        var outer = face.Of(FaceRegions.RightEyeOuter);
        var inner = face.Of(FaceRegions.RightEyeInner);

        Assert.True(face.At(MaskPlanes.EyeWhites, iris) < 0.05f, $"on the iris {face.At(MaskPlanes.EyeWhites, iris)}");
        Assert.True(face.At(MaskPlanes.EyeWhites, Vector2.Lerp(iris, outer, 0.78f)) > 0.3f, "toward the ear");
        Assert.True(face.At(MaskPlanes.EyeWhites, Vector2.Lerp(iris, inner, 0.78f)) > 0.3f, "toward the nose");
        Assert.True(face.At(MaskPlanes.EyeZone, iris) > 0.9f, "eye zone on the iris");
        Assert.True(face.At(MaskPlanes.EyeZone, face.Of(FaceRegions.NoseTip)) < 0.02f, "eye zone on the nose");
    }

    [Fact]
    public void Blush_sits_on_both_cheeks_and_not_on_the_eyes_lips_or_ears()
    {
        var face = new Placed();

        Assert.True(face.At(MaskPlanes.Blush, face.Mid(FaceRegions.RightEyeOuter, FaceRegions.MouthRight)) > 0.4f, "right cheek");
        Assert.True(face.At(MaskPlanes.Blush, face.Mid(FaceRegions.LeftEyeOuter, FaceRegions.MouthLeft)) > 0.4f, "left cheek");
        Assert.True(face.At(MaskPlanes.Blush, face.Of(468)) < 0.01f, "iris");
        Assert.True(face.At(MaskPlanes.Blush, face.Mid(0, 13)) < 0.01f, "lip");
        Assert.True(face.At(MaskPlanes.Blush, face.Of(FaceRegions.NoseBridge)) < 0.01f, "between the eyes");
    }

    [Fact]
    public void Both_sides_of_the_face_get_the_same_amount_of_each_plane()
    {
        var face = new Placed();
        var size = face.Masks.Size;
        foreach (var plane in new[] { MaskPlanes.Blush, MaskPlanes.Contour, MaskPlanes.Lid, MaskPlanes.Crease, MaskPlanes.Liner, MaskPlanes.Lashes, MaskPlanes.Brows, MaskPlanes.UnderEye, MaskPlanes.EyeWhites })
        {
            var pixels = face.Masks.Plane(plane);
            double left = 0d, right = 0d;
            for (var i = 0; i < pixels.Length; i++)
            {
                if (i % size < size / 2)
                {
                    left += pixels[i];
                }
                else
                {
                    right += pixels[i];
                }
            }

            Assert.True(left > 0d && right > 0d, $"{plane} is missing from a side");
            Assert.InRange(left / right, 0.85d, 1.15d);
        }
    }

    [Fact]
    public void The_under_eye_is_a_crescent_below_the_lower_lid_and_not_on_the_eye_or_cheek()
    {
        var face = new Placed();
        var under = Vector2.Lerp(face.Of(145), face.Of(119), 0.25f);
        var cheekApple = face.Mid(FaceRegions.RightEyeOuter, FaceRegions.MouthRight);

        Assert.True(face.At(MaskPlanes.UnderEye, under) > 0.5f, $"under the eye {face.At(MaskPlanes.UnderEye, under)}");
        Assert.True(face.At(MaskPlanes.UnderEye, face.Of(468)) < 0.02f, "iris");
        Assert.True(face.At(MaskPlanes.UnderEye, face.Of(159)) < 0.02f, "upper lid");
        Assert.True(face.At(MaskPlanes.UnderEye, cheekApple) < 0.05f, "cheek");
    }

    [Fact]
    public void The_shadow_fills_the_lid_between_the_lashes_and_the_crease_and_stops_there()
    {
        var face = new Placed();
        var lid = Vector2.Lerp(face.Of(159), face.Of(223), 0.4f);

        Assert.True(face.At(MaskPlanes.Lid, lid) > 0.5f, $"lid {face.At(MaskPlanes.Lid, lid)}");
        Assert.True(face.At(MaskPlanes.Lid, face.Of(468)) < 0.02f, "iris");
        Assert.True(face.At(MaskPlanes.Lid, face.Of(105)) < 0.02f, "brow");
        Assert.True(face.At(MaskPlanes.Lid, face.Of(145)) < 0.02f, "lower lid");
        Assert.True(face.At(MaskPlanes.Crease, face.Of(223)) > 0.15f, $"crease {face.At(MaskPlanes.Crease, face.Of(223))}");
        Assert.True(face.At(MaskPlanes.Crease, face.Of(468)) < 0.02f, "crease on the iris");
    }

    [Fact]
    public void The_shadow_on_the_lid_fades_out_toward_the_crease_instead_of_ending_in_a_line()
    {
        var face = new Placed();
        var nearLashes = face.At(MaskPlanes.Lid, Vector2.Lerp(face.Of(159), face.Of(223), 0.2f));
        var nearCrease = face.At(MaskPlanes.Lid, Vector2.Lerp(face.Of(159), face.Of(223), 0.9f));

        Assert.True(nearCrease < nearLashes - 0.2f, $"{nearCrease} near the crease against {nearLashes} near the lashes");
    }

    [Fact]
    public void A_brow_is_lighter_at_its_head_by_the_nose_than_along_its_middle()
    {
        var face = new Placed();
        var head = face.At(MaskPlanes.Brows, face.Mid(107, 55));
        var middle = face.At(MaskPlanes.Brows, face.Mid(105, 52));

        Assert.True(middle > 0.8f, $"middle {middle}");
        Assert.True(head < middle - 0.3f, $"{head} at the head against {middle} along the middle");
    }

    [Fact]
    public void The_liner_wing_flicks_up_and_out_from_the_corner_of_the_eye()
    {
        var look = new FaceLook();
        look.SetNumber("eyeliner", "wing", 1d);
        var face = new Placed(shape: FaceShape.From(look));
        var corner = face.Of(FaceRegions.RightEye.Outer);
        var tip = face.LeftmostPoint(MaskPlanes.Liner);

        Assert.True(tip.X < corner.X - 0.03f * FaceWidth, $"the wing reaches past the corner of the eye: {tip} against {corner}");
        Assert.True(tip.Y < corner.Y - 0.005f * FaceWidth, $"the wing points up, not down: {tip} against {corner}");
    }

    [Theory]
    [InlineData(0.7f)]
    [InlineData(-0.7f)]
    public void A_head_turned_well_round_loses_the_blush_and_contour_on_the_cheek_turned_away(float yaw)
    {
        var turned = new Placed(yaw: yaw);
        var facing = new Placed();

        foreach (var plane in new[] { MaskPlanes.Blush, MaskPlanes.Contour })
        {
            var left = EyeTotal(turned, plane, true);
            var right = EyeTotal(turned, plane, false);
            Assert.True(Math.Min(left, right) < 0.35f * Math.Max(left, right), $"{plane}: {left} against {right}");

            var frontLeft = EyeTotal(facing, plane, true);
            var frontRight = EyeTotal(facing, plane, false);
            Assert.True(Math.Min(frontLeft, frontRight) > 0.5f * Math.Max(frontLeft, frontRight), $"{plane} facing: {frontLeft} against {frontRight}");
        }

        // The highlight on each cheekbone, between the corner of the eye and the ear.
        float Bone(EyeLandmarks eye, int ear, Placed face) =>
            face.At(MaskPlanes.Highlight, Vector2.Lerp(face.Of(eye.Outer), face.Of(ear), 0.55f) + new Vector2(0f, 0.06f * FaceWidth));

        var bones = new[]
        {
            Bone(FaceRegions.RightEye, FaceRegions.RightEdge, turned),
            Bone(FaceRegions.LeftEye, FaceRegions.LeftEdge, turned),
        };
        Assert.True(bones.Min() < 0.05f, $"the cheekbone turned away still shines: {bones[0]} and {bones[1]}");
        Assert.True(bones.Max() > 0.2f, $"the cheekbone turned toward you doesn't: {bones[0]} and {bones[1]}");
    }

    [Fact]
    public void A_higher_wing_angle_lifts_the_flick_steeper_without_making_it_longer()
    {
        Vector2 Tip(double angle)
        {
            var look = new FaceLook();
            look.SetNumber("eyeliner", "wing", 0.6d);
            look.SetNumber("eyeliner", "wingAngle", angle);
            var face = new Placed(shape: FaceShape.From(look));
            return face.LeftmostPoint(MaskPlanes.Liner) - face.Of(FaceRegions.RightEye.Outer);
        }

        var flat = Tip(0d);
        var steep = Tip(1d);

        Assert.True(steep.Y < flat.Y - 0.02f * FaceWidth, $"the steeper wing sits higher: {steep} against {flat}");
        Assert.True(steep.Length() < flat.Length() * 1.2f, $"and is not any longer: {steep} against {flat}");
    }

    [Fact]
    public void The_liner_runs_along_the_top_lash_line_and_the_lashes_fan_up_from_it()
    {
        var face = new Placed();
        var above = face.Of(159) + new Vector2(0f, -0.004f * FaceWidth);

        Assert.True(face.At(MaskPlanes.Liner, above) > 0.3f, $"liner {face.At(MaskPlanes.Liner, above)}");
        Assert.True(face.At(MaskPlanes.Liner, face.Of(468)) < 0.01f, "liner on the iris");
        Assert.True(face.At(MaskPlanes.Liner, face.Of(145)) < 0.01f, "liner on the lower lid");

        // The lashes stand up from the middle of the lid and there are none hanging down into the eye.
        var overTheLid = face.Of(159) + new Vector2(0f, -0.02f * FaceWidth);
        var underTheLid = face.Of(159) + new Vector2(0f, 0.02f * FaceWidth);
        Assert.True(face.At(MaskPlanes.Lashes, overTheLid) > 0.1f, $"the lashes point up from the lid {face.At(MaskPlanes.Lashes, overTheLid)}");
        Assert.True(face.At(MaskPlanes.Lashes, underTheLid) < 0.02f, "none under the lid");
        Assert.True(face.Centre(MaskPlanes.Lashes).Y < face.Of(468).Y - 0.01f * FaceWidth, "the lashes are above the middle of the eye");
        Assert.True(face.At(MaskPlanes.Lashes, face.Of(468)) < 0.01f, "lashes on the iris");
        Assert.True(face.At(MaskPlanes.Lashes, face.Of(145)) < 0.01f, "lashes on the lower lid");
    }

    [Fact]
    public void The_waterline_and_lower_lashes_sit_under_the_eye_and_a_shorter_waterline_covers_less()
    {
        var full = new Placed();
        Assert.True(full.Centre(MaskPlanes.Waterline).Y > full.Of(468).Y, "the waterline is under the iris");
        Assert.True(full.Centre(MaskPlanes.LowerLashes).Y > full.Centre(MaskPlanes.Waterline).Y, "the lower lashes hang below the waterline");
        Assert.True(full.At(MaskPlanes.Waterline, full.Of(468)) < 0.01f, "waterline on the iris");

        var look = new FaceLook();
        look.SetNumber("waterline", "length", 0.5d);
        var half = new Placed(shape: FaceShape.From(look));
        Assert.InRange(half.Total(MaskPlanes.Waterline), full.Total(MaskPlanes.Waterline) * 0.3f, full.Total(MaskPlanes.Waterline) * 0.7f);
    }

    [Theory]
    [InlineData((int)MaskPlanes.Lashes, 3f)] // Single hairs are only a texel or two wide, so most of their paint is edge.
    [InlineData((int)MaskPlanes.LowerLashes, 3f)]
    [InlineData((int)MaskPlanes.Waterline, 1.5f)]
    public void Eye_makeup_has_feathered_edges_without_losing_its_shape(int planeValue, float limit)
    {
        var plane = (MaskPlanes)planeValue;
        var face = new Placed(needs: plane);
        var pixels = face.Masks.Plane(plane);
        var size = face.Masks.Size;
        var variation = 0f;
        for (var y = 1; y < size; y++)
        {
            for (var x = 1; x < size; x++)
            {
                var at = y * size + x;
                variation += MathF.Abs(pixels[at] - pixels[at - 1]) + MathF.Abs(pixels[at] - pixels[at - size]);
            }
        }

        var total = pixels.Sum();
        Assert.True(total > 20f, $"{plane} disappeared");
        Assert.True(variation / total < limit, $"{plane} edge variation {variation / total:0.000}");
    }

    [Fact]
    public void The_brows_are_on_the_brows()
    {
        var face = new Placed();

        Assert.True(face.At(MaskPlanes.Brows, face.Mid(105, 52)) > 0.8f, "right brow");
        Assert.True(face.At(MaskPlanes.Brows, face.Mid(334, 282)) > 0.8f, "left brow");
        Assert.True(face.At(MaskPlanes.Brows, face.Of(468)) < 0.01f, "iris");
        Assert.True(face.At(MaskPlanes.Brows, face.Of(FaceRegions.NoseTip)) < 0.01f, "nose");
    }

    [Fact]
    public void The_lip_liner_is_a_thin_line_on_the_edge_of_the_lips_and_the_gloss_is_on_the_lower_lip()
    {
        var face = new Placed();

        Assert.True(face.At(MaskPlanes.LipLiner, face.Of(0)) > 0.4f, $"liner on the edge {face.At(MaskPlanes.LipLiner, face.Of(0))}");
        Assert.True(face.At(MaskPlanes.LipLiner, face.Mid(14, 17)) < 0.05f, $"liner in the middle of the lower lip {face.At(MaskPlanes.LipLiner, face.Mid(14, 17))}");
        Assert.True(face.Total(MaskPlanes.LipLiner) < face.Total(MaskPlanes.Lips) * 0.5f, "the liner is thinner than the lips");

        Assert.True(face.At(MaskPlanes.LipGloss, face.Mid(14, 17)) > 0.5f, $"gloss {face.At(MaskPlanes.LipGloss, face.Mid(14, 17))}");
        Assert.True(face.At(MaskPlanes.LipGloss, face.Of(FaceRegions.NoseTip)) < 0.01f, "gloss on the nose");
        var lips = face.Masks.Plane(MaskPlanes.Lips);
        var gloss = face.Masks.Plane(MaskPlanes.LipGloss);
        for (var i = 0; i < gloss.Length; i++)
        {
            Assert.True(gloss[i] <= lips[i] + 0.0001f, "the gloss stays on the lips");
        }
    }

    [Fact]
    public void The_highlight_and_the_contour_stay_on_the_skin_and_off_the_eyes_and_lips()
    {
        var face = new Placed();

        Assert.True(face.At(MaskPlanes.Highlight, Vector2.Lerp(face.Of(FaceRegions.NoseBridge), face.Of(FaceRegions.NoseTip), 0.45f)) > 0.3f, "down the nose");
        Assert.True(face.At(MaskPlanes.Highlight, Vector2.Lerp(face.Of(FaceRegions.Forehead), face.Of(FaceRegions.NoseBridge), 0.4f)) > 0.3f, "forehead");
        Assert.True(face.Total(MaskPlanes.Contour) > 0f, "contour");
        Assert.True(face.At(MaskPlanes.Contour, face.Of(150)) + face.At(MaskPlanes.Contour, face.Of(379)) > 0.05f, "along the jaw");

        // The hollow under each cheekbone, from near the ear toward the corner of the mouth.
        var rightHollow = Vector2.Lerp(face.Of(FaceRegions.RightEdge), face.Of(FaceRegions.MouthRight), 0.36f) + new Vector2(0f, -0.025f * FaceWidth);
        var leftHollow = Vector2.Lerp(face.Of(FaceRegions.LeftEdge), face.Of(FaceRegions.MouthLeft), 0.36f) + new Vector2(0f, -0.025f * FaceWidth);
        Assert.True(face.At(MaskPlanes.Contour, rightHollow) > 0.4f, $"right cheek hollow {face.At(MaskPlanes.Contour, rightHollow)}");
        Assert.True(face.At(MaskPlanes.Contour, leftHollow) > 0.4f, $"left cheek hollow {face.At(MaskPlanes.Contour, leftHollow)}");

        foreach (var plane in new[] { MaskPlanes.Highlight, MaskPlanes.Contour })
        {
            Assert.True(face.At(plane, face.Of(468)) < 0.01f, $"{plane} on the iris");
            Assert.True(face.At(plane, face.Mid(0, 13)) < 0.01f, $"{plane} on the lip");
            Assert.True(face.At(plane, face.Of(105)) < 0.05f, $"{plane} on the brow");
        }
    }

    [Fact]
    public void A_softer_highlight_fades_into_the_skin_instead_of_ending_in_a_clear_shape()
    {
        // Across the middle of the nose: how far the highlight takes to drop from three quarters of its strength to a quarter of it.
        static float Fade(double softness)
        {
            var look = new FaceLook();
            look.SetNumber("highlight", "softness", softness);
            var face = new Placed(shape: FaceShape.From(look));
            var middle = Vector2.Lerp(face.Of(FaceRegions.NoseBridge), face.Of(FaceRegions.NoseTip), 0.45f);
            var peak = face.At(MaskPlanes.Highlight, middle);
            Assert.True(peak > 0.3f, $"the highlight is on the nose at softness {softness}: {peak}");

            var high = -1f;
            for (var step = 0; step < 100; step++)
            {
                var distance = step * 0.002f * FaceWidth;
                var value = face.At(MaskPlanes.Highlight, middle + new Vector2(distance, 0f));
                if (high < 0f && value <= peak * 0.75f)
                {
                    high = distance;
                }

                if (value <= peak * 0.25f)
                {
                    return distance - Math.Max(high, 0f);
                }
            }

            return 0.2f * FaceWidth;
        }

        var crisp = Fade(0d);
        var soft = Fade(0.6d);

        Assert.True(crisp < 0.03f * FaceWidth, $"the crisp highlight ends in {crisp / FaceWidth} of the face's width");
        Assert.True(soft > crisp * 2f, $"fading takes {crisp / FaceWidth} of the face's width when crisp, but only {soft / FaceWidth} when soft");
    }

    [Fact]
    public void Even_the_softest_highlight_stays_on_the_skin_and_in_range()
    {
        var look = new FaceLook();
        look.SetNumber("highlight", "softness", 1d);
        var face = new Placed(shape: FaceShape.From(look));

        Assert.True(face.At(MaskPlanes.Highlight, Vector2.Lerp(face.Of(FaceRegions.NoseBridge), face.Of(FaceRegions.NoseTip), 0.45f)) > 0.3f, "down the nose");
        Assert.True(face.At(MaskPlanes.Highlight, Vector2.Lerp(face.Of(FaceRegions.Forehead), face.Of(FaceRegions.NoseBridge), 0.4f)) > 0.3f, "forehead");
        Assert.True(face.At(MaskPlanes.Highlight, face.Of(468)) < 0.01f, "on the iris");
        Assert.True(face.At(MaskPlanes.Highlight, face.Mid(0, 13)) < 0.01f, "on the lip");
        Assert.True(face.At(MaskPlanes.Highlight, face.Of(105)) < 0.05f, "on the brow");
        Assert.All(face.Masks.Plane(MaskPlanes.Highlight), v => Assert.InRange(v, 0f, 1f));
    }

    [Fact]
    public void Every_plane_draws_something_and_every_value_is_between_0_and_1()
    {
        var face = new Placed(bend: OpenMouth);

        Assert.Equal(MaskPlanes.All, face.Masks.Built);
        for (var i = 0; i < MaskNeeds.Count; i++)
        {
            var plane = (MaskPlanes)(1 << i);
            Assert.True(face.Total(plane) > 1f, $"{plane} is empty");
            Assert.All(face.Masks.Plane(i), v => Assert.InRange(v, 0f, 1.0001f));
        }
    }

    [Fact]
    public void Only_the_planes_asked_for_are_drawn_with_whatever_they_are_cut_to()
    {
        var lips = new Placed(needs: MaskPlanes.Lips);
        Assert.Equal(MaskPlanes.Lips, lips.Masks.Built);
        for (var i = 0; i < MaskNeeds.Count; i++)
        {
            if ((1 << i) != (int)MaskPlanes.Lips)
            {
                Assert.All(lips.Masks.Plane(i), v => Assert.Equal(0f, v));
            }
        }

        Assert.Equal(MaskPlanes.Blush | MaskPlanes.Skin, new Placed(needs: MaskPlanes.Blush).Masks.Built);
        Assert.Equal(MaskPlanes.UnderEye | MaskPlanes.Skin, new Placed(needs: MaskPlanes.UnderEye).Masks.Built);
        Assert.Equal(MaskPlanes.LipGloss | MaskPlanes.Lips, new Placed(needs: MaskPlanes.LipGloss).Masks.Built);
        Assert.Equal(MaskPlanes.None, new Placed(needs: MaskPlanes.None).Masks.Built);
    }

    [Fact]
    public void A_face_that_cannot_be_used_draws_nothing()
    {
        var points = new float[FaceLandmarkLayout.Length];
        MeanFace.Place(400f, 300f, FaceWidth, 0f, points);
        var cell = FaceCell.Around(points);
        var shape = FaceShape.From(new FaceLook());
        var masks = new FaceMasks();

        Assert.False(masks.Build(points.AsSpan(0, 100), cell, MaskPlanes.All, shape));
        Assert.Equal(MaskPlanes.None, masks.Built);

        Assert.True(masks.Build(points, cell, MaskPlanes.All, shape));
        points[300] = float.NaN;
        Assert.False(masks.Build(points, cell, MaskPlanes.All, shape));
        Assert.Equal(MaskPlanes.None, masks.Built);

        MeanFace.Place(50f, 50f, 3f, 0f, points);
        Assert.False(masks.Build(points, FaceCell.Around(points), MaskPlanes.All, shape));
        Assert.Equal(MaskPlanes.None, masks.Built);
    }

    [Fact]
    public void Drawing_another_face_leaves_nothing_of_the_last_one()
    {
        var first = new Placed(x: 300f, roll: 0.3f, yaw: 0.2f, bend: OpenMouth);
        var second = new Placed(x: 500f, y: 260f, width: 180f, roll: -0.2f);

        Assert.True(first.Masks.Build(second.Points, second.Cell, MaskPlanes.All, FaceShape.From(new FaceLook())));

        for (var i = 0; i < MaskNeeds.Count; i++)
        {
            Assert.Equal(second.Masks.Plane(i), first.Masks.Plane(i));
        }
    }

    [Fact]
    public void A_face_that_moves_tilts_or_comes_nearer_gets_the_same_masks()
    {
        var plain = new Placed();
        var moved = new Placed(x: 520f, y: 380f, width: 260f, roll: 0.4f);

        for (var i = 0; i < MaskNeeds.Count; i++)
        {
            var a = plain.Masks.Plane(i);
            var b = moved.Masks.Plane(i);
            var worst = 0f;
            for (var k = 0; k < a.Length; k++)
            {
                worst = Math.Max(worst, Math.Abs(a[k] - b[k]));
            }

            Assert.True(worst < 0.02f, $"{(MaskPlanes)(1 << i)} differs by {worst}");
        }
    }

    [Fact]
    public void A_head_turned_a_third_of_the_way_round_still_has_its_parts_in_place()
    {
        var face = new Placed(yaw: MathF.PI / 6f);

        Assert.True(face.At(MaskPlanes.Lips, face.Mid(0, 13)) > 0.5f, "upper lip");
        Assert.True(face.At(MaskPlanes.Lips, face.Mid(14, 17)) > 0.5f, "lower lip");
        Assert.True(face.At(MaskPlanes.Lips, face.Of(FaceRegions.NoseTip)) < 0.02f, "nose");
        Assert.True(face.At(MaskPlanes.EyeZone, face.Of(468)) > 0.8f, "right eye");
        Assert.True(face.At(MaskPlanes.EyeZone, face.Of(473)) > 0.8f, "left eye");
        Assert.True(face.At(MaskPlanes.Brows, face.Mid(105, 52)) > 0.7f, "brow");
    }

    private sealed record ShapeCheck(Func<Placed, float> Measure, Func<float, float, bool> Moved, string Says, string[]? Choices = null);

    // For each setting that changes a shape: what to measure, and how the measurement should differ between a low and
    // a high setting.
    private static readonly Dictionary<string, ShapeCheck> s_shapeChecks = new()
    {
        ["blush.size"] = new(face => face.Total(MaskPlanes.Blush), (low, high) => high > low * 1.5f, "a bigger patch of blush"),
        ["blush.lift"] = new(face => face.Centre(MaskPlanes.Blush).Y, (low, high) => high < low - 0.05f * FaceWidth, "blush higher up the cheek"),
        ["eyeshadow.spread"] = new(face => face.Total(MaskPlanes.Lid), (low, high) => high > low * 1.5f, "shadow that reaches further up the lid"),
        ["eyeliner.thickness"] = new(face => face.Total(MaskPlanes.Liner), (low, high) => high > low * 1.5f, "a thicker line"),
        ["eyeliner.wing"] = new(face => face.Leftmost(MaskPlanes.Liner), (low, high) => high < low - 0.05f * FaceWidth, "a flick that reaches further past the corner of the eye"),
        ["eyeliner.wingAngle"] = new(face => face.LeftmostPoint(MaskPlanes.Liner).Y, (low, high) => high < low - 0.005f * FaceWidth, "a flick that points higher up"),
        ["lashes.length"] = new(face => face.Total(MaskPlanes.Lashes), (low, high) => high > low * 1.5f, "longer lashes"),
        ["lashes.style"] = new(face => face.Total(MaskPlanes.Lashes), (low, high) => high > low * 1.3f, "fuller lashes", ["natural", "volume"]),
        ["lowerLashes.length"] = new(face => face.Total(MaskPlanes.LowerLashes), (low, high) => high > low * 1.5f, "longer lower lashes"),
        ["waterline.length"] = new(face => face.Total(MaskPlanes.Waterline), (low, high) => high > low * 1.5f, "a line along more of the lower lid"),
        ["brows.thickness"] = new(face => face.Total(MaskPlanes.Brows), (low, high) => high > low * 1.5f, "thicker brows"),
        ["highlight.softness"] = new(face => face.Total(MaskPlanes.Highlight), (low, high) => high > low * 1.5f, "a wider highlight that spreads further into the skin"),
    };

    public static IEnumerable<object[]> ShapeSettings => s_shapeChecks.Keys.Select(setting => new object[] { setting });

    [Theory]
    [MemberData(nameof(ShapeSettings))]
    public void A_setting_that_shapes_the_paint_moves_its_mask(string setting)
    {
        var check = s_shapeChecks[setting];
        var parts = setting.Split('.');

        float Measure(double value, int which)
        {
            var look = new FaceLook();
            if (check.Choices is null)
            {
                look.SetNumber(parts[0], parts[1], value);
            }
            else
            {
                Assert.True(look.SetText(parts[0], parts[1], check.Choices[which]));
            }

            return check.Measure(new Placed(shape: FaceShape.From(look)));
        }

        var low = Measure(0.1d, 0);
        var high = Measure(0.9d, 1);

        Assert.True(check.Moved(low, high), $"{setting} from 0.1 to 0.9 should give {check.Says}, but it went from {low} to {high}");
    }

    [Fact]
    public void Every_setting_the_shader_leaves_to_the_masks_is_checked_here()
    {
        Assert.Equal(MakeupShaderTests.ShapeSettings.Order(), s_shapeChecks.Keys.Order());
    }
}
