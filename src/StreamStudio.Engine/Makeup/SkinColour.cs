using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Reads the colour of a face's skin from the picture, so the video effect can tell skin from what its mask covers by
/// mistake, such as a fringe, a beard or the rim of a pair of glasses.
/// </summary>
internal static class SkinColour
{
    /// <summary>The fewest spots of skin that make an honest guess.</summary>
    public const int FewestSpots = 12;

    /// <summary>How many spots across and down the cell are looked at. A thousand or so is plenty, and costs next to nothing.</summary>
    public const int Grid = 32;

    /// <summary>The most spots <see cref="Gather"/> finds.</summary>
    public const int MostSpots = Grid * Grid;

    // Only spots the mask is sure about count, so the soft edge of the face is left out.
    private const float Sure = 0.95f;

    // How far a spot can be from the colour so far, in red, green and blue together (each 0 to 1), and still count as skin.
    private const float Reach = 0.15f;

    private const int Passes = 2;

    /// <summary>
    /// Works out the colour and brightness of the skin of the face whose masks were just drawn, as seen in
    /// <paramref name="picture"/>. It takes the middle colour of the spots on the skin mask, then the average of the
    /// ones close to it, so a stretch of hair or shadow doesn't pull it off. Returns false when too little of the skin
    /// is in the picture to say.
    /// </summary>
    /// <param name="colour">Red, green and blue as the picture has them, 0 to 1.</param>
    /// <param name="luma">How bright that colour looks, 0 to 1.</param>
    public static bool Estimate(FaceMasks masks, TapImage picture, out Vector3 colour, out float luma)
    {
        colour = default;
        luma = 0f;
        Span<Vector3> found = stackalloc Vector3[MostSpots];
        var count = Gather(masks, picture, found);
        if (count < FewestSpots)
        {
            return false;
        }

        var spots = found[..count];
        var estimate = Middle(spots);
        for (var pass = 0; pass < Passes; pass++)
        {
            var sum = Vector3.Zero;
            var kept = 0;
            foreach (var spot in spots)
            {
                if (Vector3.DistanceSquared(spot, estimate) <= Reach * Reach)
                {
                    sum += spot;
                    kept++;
                }
            }

            if (kept == 0)
            {
                break;
            }

            estimate = sum / kept;
        }

        colour = estimate;
        luma = 0.2126f * estimate.X + 0.7152f * estimate.Y + 0.0722f * estimate.Z;
        return true;
    }

    /// <summary>
    /// Reads the picture at an even grid of spots across the cell, keeping the ones the skin mask is sure of and that are
    /// in the picture. Returns how many it found.
    /// </summary>
    /// <param name="into">Room for <see cref="MostSpots"/> colours, each 0 to 1.</param>
    public static int Gather(FaceMasks masks, TapImage picture, Span<Vector3> into)
    {
        if (into.Length < MostSpots)
        {
            throw new ArgumentException("There is not room for every spot.", nameof(into));
        }

        if ((masks.Built & MaskPlanes.Skin) == 0)
        {
            return 0;
        }

        var skin = masks.Plane(MaskPlanes.Skin);
        var size = masks.Size;
        var cell = masks.Cell;
        var pixels = picture.Pixels;
        var count = 0;
        for (var gy = 0; gy < Grid; gy++)
        {
            var row = Math.Min((int)((gy + 0.5f) * size / Grid), size - 1);
            for (var gx = 0; gx < Grid; gx++)
            {
                var column = Math.Min((int)((gx + 0.5f) * size / Grid), size - 1);
                if (skin[row * size + column] < Sure)
                {
                    continue;
                }

                var at = cell.Unalign(new Vector2(
                    ((column + 0.5f) / size - 0.5f) * cell.Width,
                    ((row + 0.5f) / size - 0.5f) * cell.Height));
                var x = (int)MathF.Floor(at.X);
                var y = (int)MathF.Floor(at.Y);
                if (x < 0 || y < 0 || x >= picture.Width || y >= picture.Height)
                {
                    continue;
                }

                var from = (y * picture.Width + x) * 4;
                into[count++] = new Vector3(pixels[from], pixels[from + 1], pixels[from + 2]) * (1f / 255f);
            }
        }

        return count;
    }

    // The middle value of each of red, green and blue, which outliers don't shift until they are half of the spots.
    private static Vector3 Middle(ReadOnlySpan<Vector3> spots)
    {
        Span<float> channel = stackalloc float[spots.Length];
        for (var i = 0; i < spots.Length; i++)
        {
            channel[i] = spots[i].X;
        }

        var red = Median(channel);
        for (var i = 0; i < spots.Length; i++)
        {
            channel[i] = spots[i].Y;
        }

        var green = Median(channel);
        for (var i = 0; i < spots.Length; i++)
        {
            channel[i] = spots[i].Z;
        }

        return new Vector3(red, green, Median(channel));
    }

    private static float Median(Span<float> values)
    {
        values.Sort();
        return values[values.Length / 2];
    }
}
