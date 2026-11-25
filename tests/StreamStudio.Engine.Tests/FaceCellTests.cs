using System.Numerics;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class FaceCellTests
{
    private static float[] Placed(float x, float y, float width, float roll)
    {
        var points = new float[FaceLandmarkLayout.Length];
        MeanFace.Place(x, y, width, roll, points);
        return points;
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.4f)]
    [InlineData(-1.2f)]
    [InlineData(2.9f)]
    public void A_position_survives_the_trip_into_the_cell_and_back(float roll)
    {
        var cell = new FaceCell(300f, 200f, roll, 260f, 310f, 200f);

        var back = cell.Unalign(cell.Align(412f, 77f));

        Assert.Equal(412f, back.X, 0.01f);
        Assert.Equal(77f, back.Y, 0.01f);
        Assert.Equal(0f, cell.Align(300f, 200f).Length(), 0.001f);
    }

    [Fact]
    public void The_cell_turns_with_the_head()
    {
        // A head tipped right over has its top pointing along the picture's y axis, so a spot 50 pixels down the picture
        // is 50 pixels along the head and none across it.
        var cell = new FaceCell(100f, 100f, MathF.PI / 2f, 200f, 240f, 160f);

        var aligned = cell.Align(100f, 150f);

        Assert.Equal(50f, aligned.X, 0.01f);
        Assert.Equal(0f, aligned.Y, 0.01f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.5f)]
    [InlineData(-0.8f)]
    public void The_cell_holds_the_whole_face_with_room_to_spare(float roll)
    {
        var points = Placed(640f, 360f, 220f, roll);

        var cell = FaceCell.Around(points);

        Assert.Equal(roll, cell.Roll, 0.01f);
        Assert.Equal(220f, cell.FaceWidth, 1f);
        float minAlong = float.MaxValue, maxAlong = float.MinValue, minAcross = float.MaxValue, maxAcross = float.MinValue;
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var aligned = cell.Align(points[i * 3], points[i * 3 + 1]);
            minAlong = Math.Min(minAlong, aligned.X);
            maxAlong = Math.Max(maxAlong, aligned.X);
            minAcross = Math.Min(minAcross, aligned.Y);
            maxAcross = Math.Max(maxAcross, aligned.Y);
        }

        Assert.InRange(minAlong, -cell.Width * 0.5f, 0f);
        Assert.InRange(maxAlong, 0f, cell.Width * 0.5f);
        Assert.InRange(minAcross, -cell.Height * 0.5f, 0f);
        Assert.InRange(maxAcross, 0f, cell.Height * 0.5f);

        // The face is centred, with the same margin all round.
        Assert.Equal(0f, minAlong + maxAlong, 1f);
        Assert.Equal(0f, minAcross + maxAcross, 1f);
        Assert.Equal(cell.Width, (maxAlong - minAlong) * (1f + 2f * FaceCell.Margin), 1f);
        Assert.Equal(cell.Height, (maxAcross - minAcross) * (1f + 2f * FaceCell.Margin), 1f);
    }

    [Fact]
    public void A_tilted_face_gets_a_cell_of_the_same_size_as_an_upright_one()
    {
        var upright = FaceCell.Around(Placed(400f, 300f, 200f, 0f));
        var tilted = FaceCell.Around(Placed(400f, 300f, 200f, 0.6f));

        Assert.Equal(upright.Width, tilted.Width, 1f);
        Assert.Equal(upright.Height, tilted.Height, 1f);
        Assert.Equal(upright.FaceWidth, tilted.FaceWidth, 0.5f);
        Assert.Equal(0.6f, tilted.Roll, 0.01f);
    }

    [Theory]
    [InlineData(0f, 1f, 1f, 0f, 0f)]
    [InlineData(0.35f, 2f, 2.25f, 0f, 0f)]
    [InlineData(-0.6f, 2f, 2.25f, 3f, -2f)]
    public void The_rows_turn_a_position_in_the_frame_into_the_cells_spot(float roll, float scaleX, float scaleY, float shiftX, float shiftY)
    {
        var cell = new FaceCell(310f, 240f, roll, 260f, 300f, 200f);
        var rows = new float[8];

        cell.WriteRows(rows, scaleX, scaleY, shiftX, shiftY, 0.75f);

        // The effect sees the full-size frame, so a spot in the small picture is scaled up by the time it gets there.
        foreach (var (x, y) in new[] { (310f, 240f), (350f, 190f), (260f, 300f) })
        {
            var frameX = x * scaleX;
            var frameY = y * scaleY;
            var spotX = rows[0] * frameX + rows[1] * frameY + rows[2];
            var spotY = rows[4] * frameX + rows[5] * frameY + rows[6];

            var moved = cell.Align(x - shiftX, y - shiftY);
            Assert.Equal(moved.X / cell.Width + 0.5f, spotX, 0.001f);
            Assert.Equal(moved.Y / cell.Height + 0.5f, spotY, 0.001f);
        }

        Assert.Equal(0.75f, rows[3]);
        Assert.Equal(200f * MathF.Sqrt(scaleX * scaleY), rows[7], 0.01f);
    }

    [Fact]
    public void The_shift_catches_the_cell_up_with_a_moving_face()
    {
        var cell = new FaceCell(310f, 240f, 0.2f, 260f, 300f, 200f);
        var rows = new float[8];

        cell.WriteRows(rows, 2f, 2f, 12f, -7f, 1f);

        // The middle of the cell is now where the face has moved to.
        var spotX = rows[0] * (322f * 2f) + rows[1] * (233f * 2f) + rows[2];
        var spotY = rows[4] * (322f * 2f) + rows[5] * (233f * 2f) + rows[6];
        Assert.Equal(0.5f, spotX, 0.001f);
        Assert.Equal(0.5f, spotY, 0.001f);
    }

    [Fact]
    public void The_turn_swings_the_cell_round_its_own_middle_the_way_a_head_tilts_clockwise()
    {
        var cell = new FaceCell(300f, 200f, 0f, 100f, 150f, 80f);
        var rows = new float[8];

        // A quarter turn clockwise: along the head is now down the picture and across it is now to the left.
        cell.WriteRows(rows, 2f, 2f, 0f, 0f, 1f, MathF.PI / 2f);

        // 50 pixels below the middle is 50 along the head, half the cell's width, and none across it.
        var below = Spot(rows, 2f, 300f, 250f);
        Assert.Equal(1f, below.X, 0.001f);
        Assert.Equal(0.5f, below.Y, 0.001f);

        // 30 pixels to the left is 30 across the head, a fifth of the cell's height.
        var left = Spot(rows, 2f, 270f, 200f);
        Assert.Equal(0.5f, left.X, 0.001f);
        Assert.Equal(0.7f, left.Y, 0.001f);
    }

    [Theory]
    [InlineData(0f, 0.1f)]
    [InlineData(0.4f, -0.15f)]
    [InlineData(-0.7f, 0.1f)]
    public void A_cell_that_has_been_turned_holds_a_face_where_the_turned_face_would_be(float roll, float turn)
    {
        var cell = new FaceCell(310f, 240f, roll, 260f, 300f, 200f);
        var rows = new float[8];

        cell.WriteRows(rows, 2f, 2f, 5f, -3f, 1f, turn);

        // The face a moment on has its middle moved by the shift and its tilt turned by the turn.
        var later = cell with { CentreX = 315f, CentreY = 237f, Roll = roll + turn };
        foreach (var aligned in new[] { Vector2.Zero, new Vector2(60f, -40f), new Vector2(-90f, 70f) })
        {
            var at = later.Unalign(aligned);
            var spot = Spot(rows, 2f, at.X, at.Y);
            Assert.Equal(aligned.X / 260f + 0.5f, spot.X, 0.001f);
            Assert.Equal(aligned.Y / 300f + 0.5f, spot.Y, 0.001f);
        }
    }

    // Where a position in the small picture falls in the cell, from 0 to 1 each way.
    private static Vector2 Spot(float[] rows, float frameScale, float x, float y)
    {
        var frameX = x * frameScale;
        var frameY = y * frameScale;
        return new Vector2(rows[0] * frameX + rows[1] * frameY + rows[2], rows[4] * frameX + rows[5] * frameY + rows[6]);
    }

    [Fact]
    public void A_tiny_or_broken_cell_is_not_used()
    {
        Assert.True(new FaceCell(10f, 10f, 0f, 60f, 70f, 50f).IsUsable);
        Assert.False(new FaceCell(10f, 10f, 0f, 3f, 3f, 3f).IsUsable);
        Assert.False(new FaceCell(float.NaN, 10f, 0f, 60f, 70f, 50f).IsUsable);
        Assert.False(new FaceCell(10f, 10f, float.PositiveInfinity, 60f, 70f, 50f).IsUsable);
    }
}
