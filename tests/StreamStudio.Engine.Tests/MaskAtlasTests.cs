using System.Numerics;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class MaskAtlasTests
{
    private const int Cell = 64;

    // Where each plane has to be so the video effect finds it: the picture (A to F) and the channel (red, green, blue,
    // alpha) it reads the plane from. This is MakeupEffect's own list, not worked out from the plane numbers.
    private static readonly (MaskPlanes Plane, int Picture, int Channel)[] Contract =
    [
        (MaskPlanes.Skin, 0, 0), (MaskPlanes.Lips, 0, 1), (MaskPlanes.EyeWhites, 0, 2), (MaskPlanes.Teeth, 0, 3),
        (MaskPlanes.Blush, 1, 0), (MaskPlanes.Contour, 1, 1), (MaskPlanes.Highlight, 1, 2), (MaskPlanes.UnderEye, 1, 3),
        (MaskPlanes.Lid, 2, 0), (MaskPlanes.Crease, 2, 1), (MaskPlanes.Liner, 2, 2), (MaskPlanes.Lashes, 2, 3),
        (MaskPlanes.Brows, 3, 0), (MaskPlanes.LipLiner, 3, 1), (MaskPlanes.EyeZone, 3, 2), (MaskPlanes.LipGloss, 3, 3),
        (MaskPlanes.BrowSide, 4, 0), (MaskPlanes.InnerCorner, 4, 1), (MaskPlanes.OuterCorner, 4, 2), (MaskPlanes.LipFull, 4, 3),
        (MaskPlanes.LowerLashes, 5, 0), (MaskPlanes.Waterline, 5, 1),
    ];

    // Masks drawn for the average face, of the size the atlas has cells for.
    private static FaceMasks Drawn(MaskPlanes planes = MaskPlanes.All)
    {
        var points = new float[FaceLandmarkLayout.Length];
        MeanFace.Place(Cell * 0.5f, Cell * 0.4f, Cell * 0.5f, 0f, points);
        var masks = new FaceMasks(Cell);
        Assert.True(masks.Build(points, FaceCell.Around(points), planes, FaceShape.From(new FaceLook())));
        return masks;
    }

    private static void FillEvery(FaceMasks masks, float strength)
    {
        for (var plane = 0; plane < MaskNeeds.Count; plane++)
        {
            masks.Plane(plane).AsSpan().Fill(strength);
        }
    }

    private static int ByteAt(MaskAtlas atlas, int picture, int x, int y, int channel) =>
        atlas.Picture(picture)[(y * atlas.Width + x) * 4 + channel];

    // The numbers of the planes that have anything in them anywhere.
    private static int[] Lit(MaskAtlas atlas)
    {
        var lit = new SortedSet<int>();
        for (var picture = 0; picture < MaskAtlas.Pictures; picture++)
        {
            var bytes = atlas.Picture(picture);
            for (var at = 0; at < bytes.Length; at++)
            {
                if (bytes[at] != 0)
                {
                    lit.Add(picture * 4 + at % 4);
                }
            }
        }

        return [.. lit];
    }

    [Fact]
    public void One_face_has_the_picture_to_itself_and_up_to_four_share_it_two_by_two()
    {
        Assert.Equal(1, MaskAtlas.ColumnsFor(0));
        Assert.Equal(1, MaskAtlas.ColumnsFor(1));
        Assert.Equal(2, MaskAtlas.ColumnsFor(2));
        Assert.Equal(2, MaskAtlas.ColumnsFor(4));

        var atlas = new MaskAtlas(Cell);
        Assert.Equal((Cell, Cell, 1, Cell * 4), (atlas.Width, atlas.Height, atlas.Capacity, atlas.LineSize));
        Assert.True(atlas.Resize(2));
        Assert.Equal((Cell * 2, Cell * 2, 4, Cell * 8), (atlas.Width, atlas.Height, atlas.Capacity, atlas.LineSize));
        Assert.False(atlas.Resize(2));
        Assert.Equal(MakeupEffect.FaceLimit, atlas.Capacity);
        for (var picture = 0; picture < MaskAtlas.Pictures; picture++)
        {
            Assert.Equal(atlas.Width * atlas.Height * 4, atlas.Picture(picture).Length);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(-1)]
    public void Only_one_cell_or_two_by_two_are_made(int columns) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaskAtlas(Cell).Resize(columns));

    [Fact]
    public void A_cell_is_found_by_its_place_in_the_pictures()
    {
        var atlas = new MaskAtlas(Cell);
        Assert.Equal(new Vector4(0f, 0f, 1f, 1f), atlas.CellRect(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => atlas.CellRect(1));

        atlas.Resize(2);
        Assert.Equal(new Vector4(0f, 0f, 0.5f, 0.5f), atlas.CellRect(0));
        Assert.Equal(new Vector4(0.5f, 0f, 0.5f, 0.5f), atlas.CellRect(1));
        Assert.Equal(new Vector4(0f, 0.5f, 0.5f, 0.5f), atlas.CellRect(2));
        Assert.Equal(new Vector4(0.5f, 0.5f, 0.5f, 0.5f), atlas.CellRect(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => atlas.CellRect(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => atlas.CellRect(-1));
    }

    [Fact]
    public void Every_plane_lands_in_the_channel_the_video_effect_reads_it_from()
    {
        Assert.Equal(MaskNeeds.Count, Contract.Length);
        Assert.Equal((int)MaskPlanes.All, Contract.Aggregate(0, (all, entry) => all | (int)entry.Plane));

        var masks = Drawn();
        foreach (var (plane, picture, channel) in Contract)
        {
            FillEvery(masks, 0f);
            masks.Plane(plane).AsSpan().Fill(1f);
            var atlas = new MaskAtlas(Cell);
            atlas.Write(0, masks, MaskPlanes.All);

            for (var p = 0; p < MaskAtlas.Pictures; p++)
            {
                for (var c = 0; c < 4; c++)
                {
                    var expected = p == picture && c == channel ? 255 : 0;
                    Assert.True(
                        expected == ByteAt(atlas, p, Cell / 2, Cell / 2, c),
                        $"{plane} should be in channel {channel} of picture {picture}, and what is in channel {c} of picture {p} is not that");
                }
            }
        }
    }

    [Fact]
    public void Every_pixel_of_every_plane_goes_to_its_own_place()
    {
        var masks = Drawn();
        for (var plane = 0; plane < MaskNeeds.Count; plane++)
        {
            // Each pixel of a plane holds a different number, so a mix-up between planes or places shows.
            var values = masks.Plane(plane);
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = ((plane * 37 + i) % 255) / 255f;
            }
        }

        var atlas = new MaskAtlas(Cell);
        atlas.Write(0, masks, MaskPlanes.All);

        string? wrong = null;
        for (var plane = 0; plane < MaskNeeds.Count; plane++)
        {
            for (var y = 1; y < Cell - 1; y++)
            {
                for (var x = 1; x < Cell - 1; x++)
                {
                    var expected = (plane * 37 + y * Cell + x) % 255;
                    var actual = ByteAt(atlas, plane / 4, x, y, plane % 4);
                    if (actual != expected)
                    {
                        wrong ??= $"plane {plane} at {x},{y} is {actual}, not {expected}";
                    }
                }
            }
        }

        Assert.Null(wrong);
    }

    [Fact]
    public void The_outer_ring_of_every_cell_stays_empty_so_one_face_never_bleeds_into_the_next()
    {
        var masks = Drawn();
        FillEvery(masks, 1f);
        var atlas = new MaskAtlas(Cell, columns: 2);
        for (var slot = 0; slot < atlas.Capacity; slot++)
        {
            atlas.Write(slot, masks, MaskPlanes.All);
        }

        string? wrong = null;
        for (var picture = 0; picture < MaskAtlas.Pictures; picture++)
        {
            for (var y = 0; y < atlas.Height; y++)
            {
                for (var x = 0; x < atlas.Width; x++)
                {
                    var inX = x % Cell;
                    var inY = y % Cell;
                    var ring = inX == 0 || inY == 0 || inX == Cell - 1 || inY == Cell - 1;
                    for (var channel = 0; channel < 4 && picture * 4 + channel < MaskNeeds.Count; channel++)
                    {
                        var expected = ring ? 0 : 255;
                        var actual = ByteAt(atlas, picture, x, y, channel);
                        if (actual != expected)
                        {
                            wrong ??= $"picture {picture}, channel {channel} at {x},{y} is {actual}, not {expected}";
                        }
                    }
                }
            }
        }

        Assert.Null(wrong);
    }

    [Fact]
    public void Planes_that_are_not_wanted_are_left_empty_even_though_they_were_drawn()
    {
        var masks = Drawn();
        FillEvery(masks, 1f);
        var atlas = new MaskAtlas(Cell);

        atlas.Write(0, masks, MaskPlanes.Lips | MaskPlanes.Brows);
        Assert.Equal([1, 12], Lit(atlas));

        // The same cell again for a face that needs nothing leaves nothing behind.
        atlas.Write(0, masks, MaskPlanes.None);
        Assert.Empty(Lit(atlas));
    }

    [Fact]
    public void Planes_that_were_not_drawn_are_left_empty_even_if_they_are_wanted()
    {
        var masks = Drawn(MaskPlanes.Lips);
        Assert.Equal(MaskPlanes.Lips, masks.Built);

        // What the other planes hold is left over from some other face, or nothing at all.
        FillEvery(masks, 1f);
        var atlas = new MaskAtlas(Cell);
        atlas.Write(0, masks, MaskPlanes.All);
        Assert.Equal([1], Lit(atlas));
    }

    [Fact]
    public void Each_face_keeps_to_its_own_cell()
    {
        var masks = Drawn();
        var atlas = new MaskAtlas(Cell, columns: 2);
        var skin = masks.Plane(MaskPlanes.Skin);

        skin.AsSpan().Fill(1f);
        atlas.Write(1, masks, MaskPlanes.Skin);
        skin.AsSpan().Fill(0.5f);
        atlas.Write(2, masks, MaskPlanes.Skin);

        int Middle(int slot) => ByteAt(atlas, 0, (slot % 2) * Cell + Cell / 2, (slot / 2) * Cell + Cell / 2, 0);
        Assert.Equal([0, 255, 128, 0], [Middle(0), Middle(1), Middle(2), Middle(3)]);

        // Doing one cell again, or emptying one, leaves the others as they were.
        skin.AsSpan().Fill(0.25f);
        atlas.Write(1, masks, MaskPlanes.Skin);
        Assert.Equal([0, 64, 128, 0], [Middle(0), Middle(1), Middle(2), Middle(3)]);
        atlas.ClearSlot(2);
        Assert.Equal([0, 64, 0, 0], [Middle(0), Middle(1), Middle(2), Middle(3)]);
    }

    [Fact]
    public void A_strength_becomes_the_nearest_byte_held_between_nothing_and_full()
    {
        var masks = Drawn();
        var skin = masks.Plane(MaskPlanes.Skin);
        skin.AsSpan().Clear();
        float[] strengths = [0f, 1f, 0.5f, 1f / 255f, 0.2f, 0.999f, 1.5f, 1000f, -0.3f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0.0019f];
        int[] expected = [0, 255, 128, 1, 51, 255, 255, 255, 0, 0, 255, 0, 0];
        for (var i = 0; i < strengths.Length; i++)
        {
            skin[Cell + 1 + i] = strengths[i];
        }

        var atlas = new MaskAtlas(Cell);
        atlas.Write(0, masks, MaskPlanes.Skin);
        for (var i = 0; i < strengths.Length; i++)
        {
            Assert.True(expected[i] == ByteAt(atlas, 0, 1 + i, 1, 0), $"{strengths[i]} should be {expected[i]}, not {ByteAt(atlas, 0, 1 + i, 1, 0)}");
        }
    }

    [Fact]
    public void Clearing_empties_everything_and_a_new_size_starts_again_with_empty_pictures()
    {
        var masks = Drawn();
        FillEvery(masks, 1f);
        var atlas = new MaskAtlas(Cell);

        atlas.Write(0, masks, MaskPlanes.All);
        Assert.Equal(MaskNeeds.Count, Lit(atlas).Length);
        atlas.Clear();
        Assert.Empty(Lit(atlas));

        atlas.Write(0, masks, MaskPlanes.All);
        Assert.True(atlas.Resize(2));
        Assert.Empty(Lit(atlas));
    }

    [Fact]
    public void A_cell_that_isnt_there_or_masks_of_another_size_are_refused()
    {
        var atlas = new MaskAtlas(Cell);
        var masks = Drawn();
        Assert.Throws<ArgumentOutOfRangeException>(() => atlas.Write(1, masks, MaskPlanes.All));
        Assert.Throws<ArgumentOutOfRangeException>(() => atlas.Write(-1, masks, MaskPlanes.All));
        Assert.Throws<ArgumentOutOfRangeException>(() => atlas.ClearSlot(1));
        Assert.Throws<ArgumentException>(() => atlas.Write(0, new FaceMasks(Cell * 2), MaskPlanes.All));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaskAtlas(4));
    }
}
