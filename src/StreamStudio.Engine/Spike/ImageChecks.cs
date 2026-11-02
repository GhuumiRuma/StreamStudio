using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Spike;

/// <summary>Spike only: simple pixel checks on RGBA pictures.</summary>
internal static class ImageChecks
{
    public delegate bool PixelTest(byte r, byte g, byte b, byte a);

    public static bool IsMagenta(byte r, byte g, byte b, byte a) => r > 200 && g < 70 && b > 200;

    public static bool IsNotBlack(byte r, byte g, byte b, byte a) => r + g + b > 48;

    public static bool IsOpaque(byte r, byte g, byte b, byte a) => a > 200;

    /// <summary>The share of pixels (0 to 1) that pass <paramref name="test"/>.</summary>
    public static double Fraction(SnapshotImage image, PixelTest test)
    {
        var pixels = image.Width * image.Height;
        if (pixels == 0)
        {
            return 0;
        }

        var rgba = image.Rgba;
        var hits = 0;
        for (var i = 0; i < pixels; i++)
        {
            var p = i * 4;
            if (test(rgba[p], rgba[p + 1], rgba[p + 2], rgba[p + 3]))
            {
                hits++;
            }
        }

        return (double)hits / pixels;
    }

    public static (byte R, byte G, byte B, byte A) PixelAt(SnapshotImage image, int x, int y)
    {
        var p = ((y * image.Width) + x) * 4;
        return (image.Rgba[p], image.Rgba[p + 1], image.Rgba[p + 2], image.Rgba[p + 3]);
    }

    public static bool IsNear((byte R, byte G, byte B, byte A) pixel, byte r, byte g, byte b, int tolerance) =>
        Math.Abs(pixel.R - r) <= tolerance && Math.Abs(pixel.G - g) <= tolerance && Math.Abs(pixel.B - b) <= tolerance;

    /// <summary>The share of pixels that differ noticeably between two pictures of the same size.</summary>
    public static double ChangedFraction(SnapshotImage first, SnapshotImage second)
    {
        if (first.Width != second.Width || first.Height != second.Height)
        {
            return 1;
        }

        var pixels = first.Width * first.Height;
        var changed = 0;
        for (var i = 0; i < pixels; i++)
        {
            var p = i * 4;
            if (Math.Abs(first.Rgba[p] - second.Rgba[p]) > 16
                || Math.Abs(first.Rgba[p + 1] - second.Rgba[p + 1]) > 16
                || Math.Abs(first.Rgba[p + 2] - second.Rgba[p + 2]) > 16)
            {
                changed++;
            }
        }

        return pixels == 0 ? 0 : (double)changed / pixels;
    }

    /// <summary>Copies rows of <paramref name="stride"/> bytes into tightly packed rows.</summary>
    public static void Pack(ReadOnlySpan<byte> source, int width, int height, int stride, Span<byte> destination)
    {
        var row = width * 4;
        for (var y = 0; y < height; y++)
        {
            source.Slice(y * stride, row).CopyTo(destination.Slice(y * row, row));
        }
    }
}
