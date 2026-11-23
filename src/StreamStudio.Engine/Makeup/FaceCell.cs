using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// The rectangle a face's masks are drawn in. It turns with the head, so a face always lands the same way up inside it
/// whatever the tilt, and it is a little roomier than the face so the soft edge of a shape has space to fade out.
/// Sizes and positions are in pixels of the small picture the face was found in.
/// </summary>
/// <param name="CentreX">The middle of the rectangle.</param>
/// <param name="CentreY">The middle of the rectangle.</param>
/// <param name="Roll">How far the head is tilted, in radians.</param>
/// <param name="Width">The rectangle's width, measured along the tilt of the head.</param>
/// <param name="Height">The rectangle's height, measured across it.</param>
/// <param name="FaceWidth">The distance from ear to ear, which every size in the masks is a share of.</param>
internal readonly record struct FaceCell(float CentreX, float CentreY, float Roll, float Width, float Height, float FaceWidth)
{
    /// <summary>The room left round the face, as a share of the face's size.</summary>
    public const float Margin = 0.12f;

    /// <summary>The smallest face worth making masks for, in pixels. Anything smaller would give a cell with nothing in it.</summary>
    public const float SmallestFace = 4f;

    /// <summary>The rectangle that holds every point of a face.</summary>
    public static FaceCell Around(ReadOnlySpan<float> points)
    {
        var roll = FaceGeometry.Roll(points);
        var (sin, cos) = MathF.SinCos(roll);
        float minAlong = float.MaxValue, maxAlong = float.MinValue, minAcross = float.MaxValue, maxAcross = float.MinValue;
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            var x = points[i * 3];
            var y = points[i * 3 + 1];
            var along = x * cos + y * sin;
            var across = -x * sin + y * cos;
            minAlong = Math.Min(minAlong, along);
            maxAlong = Math.Max(maxAlong, along);
            minAcross = Math.Min(minAcross, across);
            maxAcross = Math.Max(maxAcross, across);
        }

        var centreAlong = (minAlong + maxAlong) * 0.5f;
        var centreAcross = (minAcross + maxAcross) * 0.5f;
        return new FaceCell(
            centreAlong * cos - centreAcross * sin,
            centreAlong * sin + centreAcross * cos,
            roll,
            Math.Max(maxAlong - minAlong, 1f) * (1f + 2f * Margin),
            Math.Max(maxAcross - minAcross, 1f) * (1f + 2f * Margin),
            Math.Max(FaceGeometry.Width(points), 1f));
    }

    /// <summary>Whether the face is big enough to make masks for.</summary>
    public bool IsUsable => FaceWidth >= SmallestFace && float.IsFinite(CentreX) && float.IsFinite(CentreY) && float.IsFinite(Roll);

    /// <summary>
    /// Where a picture position is relative to the middle of the cell, in pixels along the head and across it, so a head
    /// tilted by any angle comes out the same way up.
    /// </summary>
    public Vector2 Align(float x, float y)
    {
        var (sin, cos) = MathF.SinCos(Roll);
        var dx = x - CentreX;
        var dy = y - CentreY;
        return new Vector2(dx * cos + dy * sin, -dx * sin + dy * cos);
    }

    /// <summary>The picture position that an aligned position (see <see cref="Align"/>) came from.</summary>
    public Vector2 Unalign(Vector2 aligned)
    {
        var (sin, cos) = MathF.SinCos(Roll);
        return new Vector2(CentreX + aligned.X * cos - aligned.Y * sin, CentreY + aligned.X * sin + aligned.Y * cos);
    }

    /// <summary>
    /// The first two of a face's four rows for the video effect: how to turn a position in the full picture into a spot
    /// in the cell (0 to 1 each way), the strength the face is drawn at, and the face's width in full-picture pixels.
    /// </summary>
    /// <param name="rows">Room for at least eight numbers.</param>
    /// <param name="frameScaleX">How many full-picture pixels each pixel of the small picture is, across.</param>
    /// <param name="frameScaleY">The same, down.</param>
    /// <param name="shiftX">How far to move the cell, in pixels of the small picture, to catch up with a moving face.</param>
    /// <param name="shiftY">The same, down.</param>
    /// <param name="fade">How strongly to draw the face, 0 to 1.</param>
    /// <param name="turn">How far to turn the cell, in radians, to catch up with a head that is tilting.</param>
    public void WriteRows(Span<float> rows, float frameScaleX, float frameScaleY, float shiftX, float shiftY, float fade, float turn = 0f)
    {
        var (sin, cos) = MathF.SinCos(Roll + turn);
        var centreX = CentreX + shiftX;
        var centreY = CentreY + shiftY;
        rows[0] = cos / (frameScaleX * Width);
        rows[1] = sin / (frameScaleY * Width);
        rows[2] = 0.5f - (centreX * cos + centreY * sin) / Width;
        rows[3] = fade;
        rows[4] = -sin / (frameScaleX * Height);
        rows[5] = cos / (frameScaleY * Height);
        rows[6] = 0.5f - (-centreX * sin + centreY * cos) / Height;
        rows[7] = FaceWidth * MathF.Sqrt(frameScaleX * frameScaleY);
    }
}
