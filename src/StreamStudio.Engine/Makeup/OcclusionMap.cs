namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Turns the segmentation model's answer into a picture of what is in front of the face: a hand, clothes or an object.
/// The model sorts every pixel of its 256 by 256 input into background, hair, body skin, face skin, clothes or other,
/// and everything that isn't the face, hair or background is something makeup must not be painted over.
/// </summary>
internal static class OcclusionMap
{
    /// <summary>The side of the square the model reads and answers in.</summary>
    public const int ModelSize = 256;

    /// <summary>The side of the square map the shader reads: the model's answer at half the size.</summary>
    public const int Size = 128;

    /// <summary>How many classes the model tells apart.</summary>
    public const int Classes = 6;

    private const int BodySkin = 2;
    private const int Clothes = 4;
    private const int Other = 5;

    // A little chance of being in front is the model's doubt about an edge; only a clear one hides makeup.
    private const float Doubtful = 0.45f;
    private const float Sure = 0.85f;

    // How much of the way a cell goes to a new answer each time: quick to cover, a little slower to uncover, so a stray cell doesn't flash.
    private const float Attack = 0.8f;
    private const float Release = 0.55f;

    /// <summary>
    /// Fills <paramref name="input"/> with the picture the model reads: <see cref="ModelSize"/> squared pixels of red,
    /// green and blue from 0 to 1, row by row, the whole picture stretched to fit.
    /// </summary>
    public static void FillInput(TapImage image, Span<float> input)
    {
        if (input.Length < ModelSize * ModelSize * 3)
            throw new ArgumentException("There isn't room for the picture.", nameof(input));

        var level = image.Reduced(TapImage.FactorFor(Math.Max(image.Width, image.Height) / (float)ModelSize));
        var pixels = level.Pixels;
        var width = level.Width;
        var height = level.Height;
        var stepX = width / (float)ModelSize;
        var stepY = height / (float)ModelSize;
        const float scale = 1f / 255f;
        for (var y = 0; y < ModelSize; y++)
        {
            var sy = Math.Clamp((y + 0.5f) * stepY - 0.5f, 0f, height - 1f);
            var y0 = (int)sy;
            var y1 = Math.Min(y0 + 1, height - 1);
            var fy = sy - y0;
            for (var x = 0; x < ModelSize; x++)
            {
                var sx = Math.Clamp((x + 0.5f) * stepX - 0.5f, 0f, width - 1f);
                var x0 = (int)sx;
                var x1 = Math.Min(x0 + 1, width - 1);
                var fx = sx - x0;
                var a = (y0 * width + x0) * 4;
                var b = (y0 * width + x1) * 4;
                var c = (y1 * width + x0) * 4;
                var d = (y1 * width + x1) * 4;
                var o = (y * ModelSize + x) * 3;
                for (var k = 0; k < 3; k++)
                {
                    var top = pixels[a + k] + (pixels[b + k] - pixels[a + k]) * fx;
                    var bottom = pixels[c + k] + (pixels[d + k] - pixels[c + k]) * fx;
                    input[o + k] = (top + (bottom - top) * fy) * scale;
                }
            }
        }
    }

    /// <summary>
    /// Works out how much of each cell of <paramref name="map"/> is covered, from the model's
    /// <paramref name="logits"/> (<see cref="Classes"/> numbers for each of the <see cref="ModelSize"/> squared pixels).
    /// <paramref name="held"/> carries what the last answer said, so the cells ease from it to the new one.
    /// </summary>
    /// <param name="logits">The model's answer, pixel by pixel.</param>
    /// <param name="held">One number per cell of the map, kept between answers. Start it at zero.</param>
    /// <param name="map">Receives each cell's cover, 0 for none to 255 for all of it.</param>
    public static void Update(ReadOnlySpan<float> logits, float[] held, Span<byte> map)
    {
        if (logits.Length < ModelSize * ModelSize * Classes)
            throw new ArgumentException("That isn't the model's answer.", nameof(logits));
        if (held.Length < Size * Size || map.Length < Size * Size)
            throw new ArgumentException("The map is too small.");

        const int Ratio = ModelSize / Size;
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var sum = 0f;
                for (var dy = 0; dy < Ratio; dy++)
                {
                    for (var dx = 0; dx < Ratio; dx++)
                    {
                        sum += Cover(logits.Slice(((y * Ratio + dy) * ModelSize + x * Ratio + dx) * Classes, Classes));
                    }
                }

                var now = Smooth((sum / (Ratio * Ratio) - Doubtful) / (Sure - Doubtful));
                var i = y * Size + x;
                held[i] += (now - held[i]) * (now > held[i] ? Attack : Release);
                map[i] = (byte)Math.Clamp((int)MathF.Round(held[i] * 255f), 0, 255);
            }
        }
    }

    // The share of a pixel's chances that go to something in front of the face (the softmax of its class scores).
    private static float Cover(ReadOnlySpan<float> logits)
    {
        var largest = logits[0];
        for (var k = 1; k < Classes; k++)
            largest = Math.Max(largest, logits[k]);

        var total = 0f;
        var covered = 0f;
        for (var k = 0; k < Classes; k++)
        {
            var chance = MathF.Exp(logits[k] - largest);
            total += chance;
            if (k is BodySkin or Clothes or Other)
                covered += chance;
        }

        return covered / total;
    }

    private static float Smooth(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
