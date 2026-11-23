namespace StreamStudio.Engine.Makeup;

/// <summary>Turns a patch of the picture into the inputs the face models want.</summary>
internal static class FaceImageWarp
{
    /// <summary>
    /// Samples <paramref name="source"/> through an affine map into three planes of <paramref name="size"/> by
    /// <paramref name="size"/> numbers (red, then green, then blue), each pixel becoming <c>value * scale + offset</c>.
    /// Outside the picture is black. Pixel centres sit at half pixels, the same as everywhere else here.
    /// </summary>
    /// <remarks>
    /// The map takes a destination point to a source point: <c>sx = a·x + b·y + tx</c> and <c>sy = c·x + d·y + ty</c>.
    /// </remarks>
    public static void Sample(
        TapImage.Level source,
        float a, float b, float tx, float c, float d, float ty,
        int size, Span<float> planes, float scale, float offset)
    {
        var pixels = source.Pixels;
        var sw = source.Width;
        var sh = source.Height;
        var plane = size * size;
        var black = offset;
        for (var y = 0; y < size; y++)
        {
            var px = 0.5f;
            var py = y + 0.5f;
            var sx = a * px + b * py + tx - 0.5f;
            var sy = c * px + d * py + ty - 0.5f;
            var row = y * size;
            for (var x = 0; x < size; x++, sx += a, sy += c)
            {
                var x0 = (int)MathF.Floor(sx);
                var y0 = (int)MathF.Floor(sy);
                var fx = sx - x0;
                var fy = sy - y0;
                var o = row + x;
                if (x0 < -1 || y0 < -1 || x0 >= sw || y0 >= sh)
                {
                    planes[o] = black;
                    planes[plane + o] = black;
                    planes[2 * plane + o] = black;
                    continue;
                }

                var w00 = (1f - fx) * (1f - fy);
                var w10 = fx * (1f - fy);
                var w01 = (1f - fx) * fy;
                var w11 = fx * fy;
                float r = 0f, g = 0f, bl = 0f;
                if (x0 >= 0 && x0 + 1 < sw && y0 >= 0 && y0 + 1 < sh)
                {
                    var i00 = (y0 * sw + x0) * 4;
                    var i01 = i00 + sw * 4;
                    r = w00 * pixels[i00] + w10 * pixels[i00 + 4] + w01 * pixels[i01] + w11 * pixels[i01 + 4];
                    g = w00 * pixels[i00 + 1] + w10 * pixels[i00 + 5] + w01 * pixels[i01 + 1] + w11 * pixels[i01 + 5];
                    bl = w00 * pixels[i00 + 2] + w10 * pixels[i00 + 6] + w01 * pixels[i01 + 2] + w11 * pixels[i01 + 6];
                }
                else
                {
                    Add(pixels, sw, sh, x0, y0, w00, ref r, ref g, ref bl);
                    Add(pixels, sw, sh, x0 + 1, y0, w10, ref r, ref g, ref bl);
                    Add(pixels, sw, sh, x0, y0 + 1, w01, ref r, ref g, ref bl);
                    Add(pixels, sw, sh, x0 + 1, y0 + 1, w11, ref r, ref g, ref bl);
                }

                planes[o] = r * scale + offset;
                planes[plane + o] = g * scale + offset;
                planes[2 * plane + o] = bl * scale + offset;
            }
        }
    }

    private static void Add(byte[] pixels, int sw, int sh, int x, int y, float weight, ref float r, ref float g, ref float b)
    {
        if (x < 0 || y < 0 || x >= sw || y >= sh)
            return;
        var i = (y * sw + x) * 4;
        r += weight * pixels[i];
        g += weight * pixels[i + 1];
        b += weight * pixels[i + 2];
    }
}
