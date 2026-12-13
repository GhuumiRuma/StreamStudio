using System.Numerics;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class MaskRasterTests
{
    private const int Size = 64;

    private static float[] Blank() => new float[Size * Size];

    private static float Total(float[] mask) => mask.Sum();

    private static Vector2[] Rectangle(float left, float top, float right, float bottom) =>
        [new(left, top), new(right, top), new(right, bottom), new(left, bottom)];

    [Fact]
    public void A_rectangle_on_whole_pixels_fills_exactly_those_pixels()
    {
        var raster = new MaskRaster(Size);
        var mask = Blank();

        raster.Fill(Rectangle(10, 5, 30, 15), mask, MaskBlend.Strongest);

        Assert.Equal(200f, Total(mask), 0.01f);
        Assert.Equal(1f, mask[5 * Size + 10], 0.001f);
        Assert.Equal(1f, mask[14 * Size + 29], 0.001f);
        Assert.Equal(0f, mask[4 * Size + 10], 0.001f);
        Assert.Equal(0f, mask[15 * Size + 10], 0.001f);
        Assert.Equal(0f, mask[5 * Size + 9], 0.001f);
        Assert.Equal(0f, mask[5 * Size + 30], 0.001f);
    }

    [Fact]
    public void An_edge_part_way_through_a_pixel_covers_that_share_of_it()
    {
        var raster = new MaskRaster(Size);
        var mask = Blank();

        raster.Fill(Rectangle(10.5f, 5.25f, 30.25f, 15.5f), mask, MaskBlend.Strongest);

        Assert.Equal(19.75f * 10.25f, Total(mask), 0.05f);
        Assert.Equal(0.5f, mask[8 * Size + 10], 0.01f);
        Assert.Equal(0.25f, mask[8 * Size + 30], 0.01f);
        Assert.Equal(0.75f, mask[5 * Size + 20], 0.01f);
        Assert.Equal(0.5f, mask[15 * Size + 20], 0.01f);
        Assert.Equal(0.375f, mask[5 * Size + 10], 0.01f);
    }

    [Fact]
    public void A_slanted_shape_has_the_area_it_should_whichever_way_round_it_is_drawn()
    {
        var raster = new MaskRaster(Size);
        Vector2[] triangle = [new(8.3f, 50.1f), new(40.7f, 12.9f), new(55.2f, 44.4f)];
        var area = 0.5f * MathF.Abs((triangle[1].X - triangle[0].X) * (triangle[2].Y - triangle[0].Y) - (triangle[2].X - triangle[0].X) * (triangle[1].Y - triangle[0].Y));

        var forwards = Blank();
        raster.Fill(triangle, forwards, MaskBlend.Strongest);
        var backwards = Blank();
        raster.Fill(triangle.Reverse().ToArray(), backwards, MaskBlend.Strongest);

        Assert.Equal(area, Total(forwards), area * 0.002f);
        Assert.Equal(Total(forwards), Total(backwards), 0.01f);
    }

    [Fact]
    public void A_round_shape_comes_out_with_the_area_of_a_circle()
    {
        var raster = new MaskRaster(Size);
        var mask = Blank();
        var circle = Enumerable.Range(0, 64).Select(i => new Vector2(32.2f + 20f * MathF.Cos(i * MathF.Tau / 64f), 31.7f + 20f * MathF.Sin(i * MathF.Tau / 64f))).ToArray();

        raster.Fill(circle, mask, MaskBlend.Strongest);

        // A 64-sided shape is a touch smaller than the circle round it.
        var expected = 0.5f * 64f * 20f * 20f * MathF.Sin(MathF.Tau / 64f);
        Assert.Equal(expected, Total(mask), expected * 0.003f);
        Assert.All(mask, v => Assert.InRange(v, 0f, 1f));
    }

    [Fact]
    public void A_shape_that_runs_off_the_mask_is_cut_short_without_trouble()
    {
        var raster = new MaskRaster(Size);
        var mask = Blank();

        raster.Fill(Rectangle(-20, -20, 10, 10), mask, MaskBlend.Strongest);
        raster.Fill(Rectangle(50, 50, 120, 120), mask, MaskBlend.Strongest);

        Assert.Equal(100f + 14f * 14f, Total(mask), 0.05f);
        Assert.Equal(1f, mask[0], 0.001f);
        Assert.Equal(1f, mask[63 * Size + 63], 0.001f);
    }

    [Fact]
    public void A_shape_wholly_off_the_mask_or_with_too_few_points_or_a_broken_one_does_nothing()
    {
        var raster = new MaskRaster(Size);
        var mask = Blank();

        raster.Fill(Rectangle(100, 100, 120, 120), mask, MaskBlend.Strongest);
        raster.Fill(Rectangle(-30, -30, -5, -5), mask, MaskBlend.Strongest);
        raster.Fill([new Vector2(1, 1), new Vector2(20, 20)], mask, MaskBlend.Strongest);
        raster.Fill([new Vector2(10, 10), new Vector2(50, 10), new Vector2(float.NaN, 50), new Vector2(10, 50)], mask, MaskBlend.Strongest);
        raster.Fill([new Vector2(10, 10), new Vector2(50, 10), new Vector2(50, float.PositiveInfinity), new Vector2(10, 50)], mask, MaskBlend.Strongest);

        Assert.Equal(0f, Total(mask));
    }

    [Fact]
    public void A_shape_that_crosses_itself_never_goes_past_full_strength()
    {
        var raster = new MaskRaster(Size);
        var mask = Blank();
        Vector2[] bowTie = [new(10, 10), new(50, 50), new(50, 10), new(10, 50), new(30, 30), new(30, 5)];

        raster.Fill(bowTie, mask, MaskBlend.Strongest);

        Assert.All(mask, v => Assert.InRange(v, 0f, 1f));
        Assert.True(Total(mask) > 100f);
    }

    [Fact]
    public void Shapes_combine_the_way_the_blend_says()
    {
        var raster = new MaskRaster(Size);
        var inside = 10 * Size + 10;

        var strongest = Blank();
        raster.Fill(Rectangle(5, 5, 20, 20), strongest, MaskBlend.Strongest, 0.4f);
        raster.Fill(Rectangle(5, 5, 20, 20), strongest, MaskBlend.Strongest, 0.7f);
        raster.Fill(Rectangle(5, 5, 20, 20), strongest, MaskBlend.Strongest, 0.5f);
        Assert.Equal(0.7f, strongest[inside], 0.001f);

        var added = Blank();
        raster.Fill(Rectangle(5, 5, 20, 20), added, MaskBlend.Add, 0.5f);
        raster.Fill(Rectangle(5, 5, 20, 20), added, MaskBlend.Add, 0.5f);
        Assert.Equal(0.75f, added[inside], 0.001f);

        var cut = Blank();
        raster.Fill(Rectangle(5, 5, 40, 40), cut, MaskBlend.Strongest);
        raster.Fill(Rectangle(15, 15, 30, 30), cut, MaskBlend.Cut);
        Assert.Equal(1f, cut[10 * Size + 10], 0.001f);
        Assert.Equal(0f, cut[20 * Size + 20], 0.001f);
        Assert.Equal(35f * 35f - 15f * 15f, Total(cut), 0.1f);
    }

    [Fact]
    public void Softening_spreads_a_shape_without_losing_any_of_it()
    {
        var raster = new MaskRaster(Size);
        var sharp = Blank();
        raster.Fill(Rectangle(24, 24, 40, 40), sharp, MaskBlend.Strongest);
        var soft = (float[])sharp.Clone();

        raster.Soften(soft, 3f);

        Assert.Equal(Total(sharp), Total(soft), Total(sharp) * 0.002f);
        Assert.True(soft[32 * Size + 32] > 0.95f);
        Assert.InRange(soft[32 * Size + 24], 0.3f, 0.7f);
        Assert.InRange(soft[32 * Size + 20], 0.01f, 0.3f);
        Assert.Equal(0f, soft[32 * Size + 4], 0.001f);
        Assert.All(soft, v => Assert.InRange(v, 0f, 1.0001f));
    }

    [Fact]
    public void A_wider_soften_reaches_further_and_the_smallest_ones_change_nothing()
    {
        var raster = new MaskRaster(Size);
        var sharp = Blank();
        raster.Fill(Rectangle(28, 28, 36, 36), sharp, MaskBlend.Strongest);

        var narrow = (float[])sharp.Clone();
        raster.Soften(narrow, 1.5f);
        var wide = (float[])sharp.Clone();
        raster.Soften(wide, 5f);
        var barely = (float[])sharp.Clone();
        raster.Soften(barely, 0.2f);

        Assert.True(wide[32 * Size + 32] < narrow[32 * Size + 32]);
        Assert.True(wide[32 * Size + 20] > narrow[32 * Size + 20]);
        Assert.Equal(sharp, barely);
    }

    [Fact]
    public void Softening_is_the_same_left_to_right_and_top_to_bottom()
    {
        var raster = new MaskRaster(Size);
        var mask = Blank();
        raster.Fill(Rectangle(20, 20, 44, 44), mask, MaskBlend.Strongest);

        raster.Soften(mask, 2.5f);

        for (var i = 0; i < Size; i++)
        {
            Assert.Equal(mask[32 * Size + i], mask[i * Size + 32], 0.0005f);
            Assert.Equal(mask[32 * Size + i], mask[32 * Size + (Size - 1 - i)], 0.0005f);
        }
    }

    [Fact]
    public void Softening_can_reach_further_down_than_across()
    {
        var raster = new MaskRaster(Size);
        var sharp = Blank();
        raster.Fill(Rectangle(24, 24, 40, 40), sharp, MaskBlend.Strongest);
        var soft = (float[])sharp.Clone();

        raster.Soften(soft, 1f, 4f);

        // Four pixels outside the edge: barely there across, a good way in down.
        Assert.True(soft[32 * Size + 20] < 0.01f);
        Assert.True(soft[20 * Size + 32] > 0.1f);
        Assert.Equal(Total(sharp), Total(soft), Total(sharp) * 0.002f);
    }

    [Theory]
    [InlineData(64, 1f, 2f, 1, 2)]
    [InlineData(67, 1f, 2f, 1, 2)]
    [InlineData(67, 0.2f, 1f, 0, 1)]
    [InlineData(67, 1f, 0.2f, 1, 0)]
    public void Softening_matches_a_two_pass_box_filter_at_edges_and_between_vector_widths(
        int size, float sigmaX, float sigmaY, int radiusX, int radiusY)
    {
        var random = new Random(7);
        var actual = Enumerable.Range(0, size * size).Select(_ => (float)random.NextDouble()).ToArray();
        var expected = (float[])actual.Clone();

        for (var pass = 0; pass < 2; pass++)
        {
            var next = new float[expected.Length];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var sum = 0f;
                    for (var dy = -radiusY; dy <= radiusY; dy++)
                    {
                        for (var dx = -radiusX; dx <= radiusX; dx++)
                        {
                            var sx = x + dx;
                            var sy = y + dy;
                            if (sx >= 0 && sx < size && sy >= 0 && sy < size)
                            {
                                sum += expected[sy * size + sx];
                            }
                        }
                    }

                    next[y * size + x] = sum / ((2 * radiusX + 1) * (2 * radiusY + 1));
                }
            }

            expected = next;
        }

        new MaskRaster(size).Soften(actual, sigmaX, sigmaY);

        for (var i = 0; i < actual.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], 0.00001f);
        }
    }
}
