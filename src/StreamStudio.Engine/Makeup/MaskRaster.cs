using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>How a shape is combined with what a mask already holds.</summary>
internal enum MaskBlend
{
    /// <summary>Whichever is stronger wins.</summary>
    Strongest,

    /// <summary>The two build up, but never past full strength.</summary>
    Add,

    /// <summary>The shape is cut out of what is there.</summary>
    Cut,
}

/// <summary>
/// Draws soft-edged shapes into a square mask, one number from 0 to 1 per pixel, and softens them. A shape's edge is
/// worked out from how much of each pixel it really covers, so a thin line stays smooth and doesn't shimmer as the
/// face moves.
/// </summary>
/// <remarks>
/// Positions are in pixels from the top left corner of the mask, so the middle of the first pixel is (0.5, 0.5).
/// A mask is a plain <c>float[size * size]</c>, row by row.
/// </remarks>
internal sealed class MaskRaster
{
    // The sum of how every edge crosses each row, kept one pixel wider than the mask so an edge on its right-hand side has somewhere to land.
    private readonly float[] _edges;
    private readonly float[] _scratch;
    private readonly float[] _sums;
    private readonly int _stride;

    public MaskRaster(int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 8);
        Size = size;
        _stride = size + 2;
        _edges = new float[_stride * size + 2];
        _scratch = new float[size * size];
        _sums = new float[size];
    }

    /// <summary>The width and height of a mask in pixels.</summary>
    public int Size { get; }

    /// <summary>
    /// Fills the inside of <paramref name="polygon"/> into <paramref name="mask"/>. The points may go either way round and
    /// may run off the mask, which only cuts the shape short. A shape with a point that isn't a number is left out.
    /// </summary>
    public void Fill(ReadOnlySpan<Vector2> polygon, float[] mask, MaskBlend blend, float strength = 1f)
    {
        if (polygon.Length < 3)
        {
            return;
        }

        float top = float.MaxValue, bottom = float.MinValue, left = float.MaxValue, right = float.MinValue;
        foreach (var point in polygon)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
            {
                return;
            }

            var x = Math.Clamp(point.X, 0f, Size);
            var y = Math.Clamp(point.Y, 0f, Size);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
            left = Math.Min(left, x);
            right = Math.Max(right, x);
        }

        var firstRow = (int)MathF.Floor(top);
        var endRow = Math.Min(Size, (int)MathF.Ceiling(bottom));
        var firstColumn = (int)MathF.Floor(left);
        var lastColumn = Math.Min(Size - 1, (int)MathF.Ceiling(right));
        if (endRow <= firstRow)
        {
            return;
        }

        for (var y = firstRow; y < endRow; y++)
        {
            Array.Clear(_edges, y * _stride + firstColumn, Math.Min(_stride - firstColumn, lastColumn - firstColumn + 3));
        }

        var previous = Clamped(polygon[^1]);
        foreach (var point in polygon)
        {
            var next = Clamped(point);
            Edge(previous, next);
            previous = next;
        }

        for (var y = firstRow; y < endRow; y++)
        {
            var sum = 0f;
            var edges = y * _stride;
            var row = y * Size;
            for (var x = firstColumn; x <= lastColumn; x++)
            {
                sum += _edges[edges + x];
                var cover = Math.Min(1f, Math.Abs(sum));
                if (cover < 0.0005f)
                {
                    continue;
                }

                ref var cell = ref mask[row + x];
                switch (blend)
                {
                    case MaskBlend.Strongest:
                        cell = Math.Max(cell, cover * strength);
                        break;
                    case MaskBlend.Add:
                        cell += cover * strength * (1f - cell);
                        break;
                    default:
                        cell *= 1f - cover * strength;
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Blurs <paramref name="mask"/> by about <paramref name="sigma"/> pixels, so a shape fades out instead of ending sharply.
    /// Two passes of a box blur, which costs the same however far it reaches.
    /// </summary>
    public void Soften(float[] mask, float sigma) => Soften(mask, sigma, sigma);

    /// <summary>Blurs by one amount along each row and another down each column, for a mask that is stretched.</summary>
    public void Soften(float[] mask, float sigmaX, float sigmaY)
    {
        var radiusX = RadiusFor(sigmaX);
        var radiusY = RadiusFor(sigmaY);
        if (radiusX == 0 && radiusY == 0)
        {
            return;
        }

        BoxPass(mask, radiusX, radiusY);
        BoxPass(mask, radiusX, radiusY);
    }

    // Two box passes of radius r spread by sqrt(2/3 * r * (r + 1)), so this is the radius for the spread asked for.
    private int RadiusFor(float sigma) =>
        sigma < 0.4f ? 0 : Math.Min(Math.Max(1, (int)MathF.Round((MathF.Sqrt(1f + 6f * sigma * sigma) - 1f) / 2f)), Size / 4);

    private Vector2 Clamped(Vector2 point) => new(Math.Clamp(point.X, 0f, Size), Math.Clamp(point.Y, 0f, Size));

    // Records how one edge of a shape crosses each row it passes through (Raph Levien's accumulation method for font
    // rendering): the sum along a row, from the left, is then how much of each pixel the shape covers.
    private void Edge(Vector2 from, Vector2 to)
    {
        if (from.Y == to.Y)
        {
            return;
        }

        var direction = 1f;
        if (from.Y > to.Y)
        {
            (from, to) = (to, from);
            direction = -1f;
        }

        var slope = (to.X - from.X) / (to.Y - from.Y);
        var x = from.X;
        var endRow = Math.Min(Size, (int)MathF.Ceiling(to.Y));
        for (var y = (int)from.Y; y < endRow; y++)
        {
            var line = y * _stride;
            var height = MathF.Min(y + 1, to.Y) - MathF.Max(y, from.Y);
            var nextX = Math.Clamp(x + slope * height, 0f, Size);
            var d = height * direction;
            var near = MathF.Min(x, nextX);
            var far = MathF.Max(x, nextX);
            var nearFloor = MathF.Floor(near);
            var nearIndex = (int)nearFloor;
            var farCeiling = MathF.Ceiling(far);
            var farIndex = (int)farCeiling;
            if (farIndex <= nearIndex + 1)
            {
                var middle = 0.5f * (x + nextX) - nearFloor;
                _edges[line + nearIndex] += d - d * middle;
                _edges[line + nearIndex + 1] += d * middle;
            }
            else
            {
                var s = 1f / (far - near);
                var nearPart = near - nearFloor;
                var first = 0.5f * s * (1f - nearPart) * (1f - nearPart);
                var farPart = far - farCeiling + 1f;
                var last = 0.5f * s * farPart * farPart;
                _edges[line + nearIndex] += d * first;
                if (farIndex == nearIndex + 2)
                {
                    _edges[line + nearIndex + 1] += d * (1f - first - last);
                }
                else
                {
                    var second = s * (1.5f - nearPart);
                    _edges[line + nearIndex + 1] += d * (second - first);
                    for (var i = nearIndex + 2; i < farIndex - 1; i++)
                    {
                        _edges[line + i] += d * s;
                    }

                    var beforeLast = second + (farIndex - nearIndex - 3) * s;
                    _edges[line + farIndex - 1] += d * (1f - beforeLast - last);
                }

                _edges[line + farIndex] += d * last;
            }

            x = nextX;
        }
    }

    // A radius of 0 leaves that direction as it is.
    private void BoxPass(float[] mask, int radiusX, int radiusY)
    {
        var n = Size;
        var scaleX = 1f / (2 * radiusX + 1);
        var scaleY = 1f / (2 * radiusY + 1);

        // Along each row into the scratch picture, then down each column back.
        for (var y = 0; y < n; y++)
        {
            var row = y * n;
            var sum = 0f;
            for (var x = 0; x <= radiusX && x < n; x++)
            {
                sum += mask[row + x];
            }

            for (var x = 0; x < n; x++)
            {
                _scratch[row + x] = sum * scaleX;
                var arriving = x + radiusX + 1;
                var leaving = x - radiusX;
                if (arriving < n)
                {
                    sum += mask[row + arriving];
                }

                if (leaving >= 0)
                {
                    sum -= mask[row + leaving];
                }
            }
        }

        _scratch.AsSpan(0, n).CopyTo(_sums);
        var lanes = Vector<float>.Count;
        var vectorEnd = n - n % lanes;
        for (var y = 1; y <= radiusY && y < n; y++)
        {
            var row = y * n;
            var x = 0;
            for (; x < vectorEnd; x += lanes)
            {
                (new Vector<float>(_sums, x) + new Vector<float>(_scratch, row + x)).CopyTo(_sums, x);
            }

            for (; x < n; x++)
            {
                _sums[x] += _scratch[row + x];
            }
        }

        var scale = new Vector<float>(scaleY);
        for (var y = 0; y < n; y++)
        {
            var row = y * n;
            var arriving = y + radiusY + 1;
            var leaving = y - radiusY;
            var x = 0;
            for (; x < vectorEnd; x += lanes)
            {
                var sum = new Vector<float>(_sums, x);
                Vector.Max(Vector<float>.Zero, sum * scale).CopyTo(mask, row + x);
                if (arriving < n)
                {
                    sum += new Vector<float>(_scratch, arriving * n + x);
                }

                if (leaving >= 0)
                {
                    sum -= new Vector<float>(_scratch, leaving * n + x);
                }

                sum.CopyTo(_sums, x);
            }

            for (; x < n; x++)
            {
                var sum = _sums[x];
                mask[row + x] = Math.Max(0f, sum * scaleY);
                if (arriving < n)
                {
                    sum += _scratch[arriving * n + x];
                }

                if (leaving >= 0)
                {
                    sum -= _scratch[leaving * n + x];
                }

                _sums[x] = sum;
            }
        }
    }
}
