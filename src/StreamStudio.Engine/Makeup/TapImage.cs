namespace StreamStudio.Engine.Makeup;

/// <summary>
/// A small copy of the camera picture for the face models: tightly packed RGBA bytes, plus smaller versions made by
/// averaging blocks of pixels, so shrinking a big picture down to the model's size doesn't leave jagged edges.
/// </summary>
/// <remarks>One of these is reused for every picture, so a new one costs nothing per frame.</remarks>
internal sealed class TapImage
{
    private readonly Level _full = new(1);
    private readonly Level _half = new(2);
    private readonly Level _quarter = new(4);

    public TapImage(int maxWidth, int maxHeight)
    {
        MaxWidth = maxWidth;
        MaxHeight = maxHeight;
        _full.Allocate(maxWidth, maxHeight);
        _half.Allocate((maxWidth + 1) / 2, (maxHeight + 1) / 2);
        _quarter.Allocate((maxWidth + 3) / 4, (maxHeight + 3) / 4);
    }

    public int MaxWidth { get; }
    public int MaxHeight { get; }

    /// <summary>The picture's width in pixels.</summary>
    public int Width => _full.Width;

    /// <summary>The picture's height in pixels.</summary>
    public int Height => _full.Height;

    /// <summary>The picture's pixels: red, green, blue, alpha, row by row from the top, no padding.</summary>
    public byte[] Pixels => _full.Pixels;

    /// <summary>Starts a new picture of this size. Fill <see cref="Pixels"/> afterwards.</summary>
    public void Begin(int width, int height)
    {
        if (width < 2 || height < 2 || width > MaxWidth || height > MaxHeight)
            throw new ArgumentOutOfRangeException(nameof(width), "The picture doesn't fit.");
        _full.Width = width;
        _full.Height = height;
        _full.Fresh = true;
        _half.Fresh = false;
        _quarter.Fresh = false;
    }

    /// <summary>The picture shrunk by <paramref name="factor"/> (1, 2 or 4) in each direction.</summary>
    public Level Reduced(int factor)
    {
        switch (factor)
        {
            case 1:
                return _full;
            case 2:
                if (!_half.Fresh)
                {
                    Shrink(_full, _half, 2);
                    _half.Fresh = true;
                }

                return _half;
            case 4:
                if (!_quarter.Fresh)
                {
                    Shrink(Reduced(2), _quarter, 2);
                    _quarter.Fresh = true;
                }

                return _quarter;
            default:
                throw new ArgumentOutOfRangeException(nameof(factor));
        }
    }

    /// <summary>Picks how much to shrink so the picture ends up no more than about twice the size the model wants.</summary>
    public static int FactorFor(float ratio) => ratio >= 3.5f ? 4 : ratio >= 1.75f ? 2 : 1;

    private static void Shrink(Level from, Level to, int by)
    {
        var width = Math.Max((from.Width + by - 1) / by, 1);
        var height = Math.Max((from.Height + by - 1) / by, 1);
        to.Width = width;
        to.Height = height;
        var src = from.Pixels;
        var dst = to.Pixels;
        for (var y = 0; y < height; y++)
        {
            var y0 = y * by;
            var y1 = Math.Min(y0 + by, from.Height);
            for (var x = 0; x < width; x++)
            {
                var x0 = x * by;
                var x1 = Math.Min(x0 + by, from.Width);
                int r = 0, g = 0, b = 0, n = 0;
                for (var sy = y0; sy < y1; sy++)
                {
                    var at = (sy * from.Width + x0) * 4;
                    for (var sx = x0; sx < x1; sx++, at += 4)
                    {
                        r += src[at];
                        g += src[at + 1];
                        b += src[at + 2];
                        n++;
                    }
                }

                var o = (y * width + x) * 4;
                dst[o] = (byte)((r + n / 2) / n);
                dst[o + 1] = (byte)((g + n / 2) / n);
                dst[o + 2] = (byte)((b + n / 2) / n);
                dst[o + 3] = 255;
            }
        }
    }

    internal sealed class Level(int factor)
    {
        public int Factor { get; } = factor;
        public int Width;
        public int Height;
        public bool Fresh;
        public byte[] Pixels = [];

        public void Allocate(int width, int height)
        {
            Width = width;
            Height = height;
            Pixels = new byte[width * height * 4];
        }
    }
}
