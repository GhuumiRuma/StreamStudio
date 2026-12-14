using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// The masks of every face in the picture, packed into the four small pictures the video effect reads them from. Each
/// face has a square cell of its own, and each plane of a face's masks is one channel of one picture: planes 0 to 3 are
/// the red, green, blue and alpha of the first picture, 4 to 7 of the second, and so on.
/// </summary>
/// <remarks>
/// One face has the whole picture to itself and two to four share it in a grid of two by two, so the usual case is as
/// cheap as it can be. The outermost row and column of every cell stay empty, so the video effect can read between
/// pixels without one face's mask leaking into the next. This doesn't do any locking: whoever shares one decides when it
/// is safe to read.
/// </remarks>
internal sealed class MaskAtlas
{
    /// <summary>How many pictures the planes are packed into.</summary>
    public const int Pictures = (MaskNeeds.Count + 3) / 4;

    // Two columns of two rows hold the most faces the video effect works on.
    private const int MostColumns = 2;

    // The pictures are filled on a few threads at once, one picture each.
    private static readonly ParallelOptions s_parallel = new() { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, Pictures) };

    private readonly byte[][] _pictures = new byte[Pictures][];

    public MaskAtlas(int cellSize = 256, int columns = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cellSize, 8);
        CellSize = cellSize;
        Resize(columns);
    }

    /// <summary>The width and height of one face's cell, in pixels.</summary>
    public int CellSize { get; }

    /// <summary>How many cells there are across, which is also how many there are down.</summary>
    public int Columns { get; private set; }

    /// <summary>How many faces fit.</summary>
    public int Capacity => Columns * Columns;

    public int Width => Columns * CellSize;

    public int Height => Columns * CellSize;

    /// <summary>The number of bytes in one row of a picture.</summary>
    public int LineSize => Width * 4;

    /// <summary>How many columns (and rows) hold this many faces.</summary>
    public static int ColumnsFor(int cells) => cells <= 1 ? 1 : MostColumns;

    /// <summary>One of the pictures: red, green, blue, alpha, row by row from the top, no padding.</summary>
    public byte[] Picture(int index) => _pictures[index];

    /// <summary>
    /// Where a cell is in the pictures, as the corner and the size of it in shares of the whole (the way a texture is
    /// read), so a spot in the cell from 0 to 1 is at the corner plus that much of the size.
    /// </summary>
    public Vector4 CellRect(int slot)
    {
        CheckSlot(slot);
        return RectOf(Columns, slot);
    }

    /// <summary>Where a cell is when the pictures have this many columns, the way <see cref="CellRect"/> says it.</summary>
    public static Vector4 RectOf(int columns, int slot)
    {
        var share = 1f / columns;
        return new Vector4((slot % columns) * share, (slot / columns) * share, share, share);
    }

    /// <summary>
    /// Changes the number of columns. A different number starts again with empty pictures, as the cells move; it says
    /// whether it did.
    /// </summary>
    public bool Resize(int columns)
    {
        if (columns is < 1 or > MostColumns)
        {
            throw new ArgumentOutOfRangeException(nameof(columns), columns, "The pictures hold one cell or two by two.");
        }

        if (columns == Columns)
        {
            return false;
        }

        Columns = columns;
        var bytes = Width * Height * 4;
        for (var i = 0; i < Pictures; i++)
        {
            _pictures[i] = new byte[bytes];
        }

        return true;
    }

    /// <summary>Empties every cell.</summary>
    public void Clear()
    {
        foreach (var picture in _pictures)
        {
            Array.Clear(picture);
        }
    }

    /// <summary>Empties one cell.</summary>
    public void ClearSlot(int slot)
    {
        CheckSlot(slot);
        var rowBytes = CellSize * 4;
        var stride = LineSize;
        var first = (slot / Columns) * CellSize * stride + (slot % Columns) * rowBytes;
        foreach (var picture in _pictures)
        {
            for (var y = 0; y < CellSize; y++)
            {
                Array.Clear(picture, first + y * stride, rowBytes);
            }
        }
    }

    /// <summary>
    /// Puts a face's masks into a cell, in place of what it held. Only the planes asked for that were really drawn are
    /// written; the rest of the cell is left empty, even if the masks still hold something from an earlier face.
    /// </summary>
    public void Write(int slot, FaceMasks masks, MaskPlanes planes)
    {
        CheckSlot(slot);
        if (masks.Size != CellSize)
        {
            throw new ArgumentException("The masks are not the size this has room for.", nameof(masks));
        }

        ClearSlot(slot);
        var take = (int)(planes & masks.Built);
        var stride = LineSize;
        var first = (slot / Columns) * CellSize * stride + (slot % Columns) * CellSize * 4;

        // Each picture holds four planes and is written by one thread, so no two threads write the same bytes.
        Parallel.For(0, Pictures, s_parallel, picture =>
        {
            var channels = new float[]?[4];
            var any = false;
            for (var channel = 0; channel < 4; channel++)
            {
                var plane = picture * 4 + channel;
                if (plane < MaskNeeds.Count && (take & (1 << plane)) != 0)
                {
                    channels[channel] = masks.Plane(plane);
                    any = true;
                }
            }

            if (any)
            {
                WritePicture(channels, _pictures[picture], first, stride);
            }
        });
    }

    // All four channels of a picture's cell in one pass, a pixel at a time.
    private void WritePicture(float[]?[] channels, byte[] picture, int first, int stride)
    {
        var (red, green, blue, alpha) = (channels[0], channels[1], channels[2], channels[3]);

        // The outermost ring is skipped, which is what keeps it empty.
        for (var y = 1; y < CellSize - 1; y++)
        {
            var from = y * CellSize + 1;
            var to = first + y * stride + 4;
            for (var x = 1; x < CellSize - 1; x++, from++, to += 4)
            {
                picture[to] = red is null ? (byte)0 : ToByte(red[from]);
                picture[to + 1] = green is null ? (byte)0 : ToByte(green[from]);
                picture[to + 2] = blue is null ? (byte)0 : ToByte(blue[from]);
                picture[to + 3] = alpha is null ? (byte)0 : ToByte(alpha[from]);
            }
        }
    }

    // A strength from 0 to 1 as the nearest byte. Anything past either end is held there, and a broken number is nothing.
    private static byte ToByte(float strength) => strength > 0f ? (strength >= 1f ? (byte)255 : (byte)(strength * 255f + 0.5f)) : (byte)0;

    private void CheckSlot(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, Capacity);
    }
}
