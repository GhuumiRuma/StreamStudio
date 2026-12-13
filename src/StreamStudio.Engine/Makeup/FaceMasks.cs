using System.Numerics;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Draws the parts of one face (skin, lips, eyelids, brows and the rest of <see cref="MaskPlanes"/>) as soft-edged
/// pictures, one number from 0 to 1 per pixel. The video effect looks up each pixel of the camera picture in these to
/// know how much of each touch-up or makeup belongs there.
/// </summary>
/// <remarks>
/// <para>
/// Everything is worked out in the face's own frame, turned with the head and measured in shares of the width from ear
/// to ear, so a shape is the same whatever the tilt and however near the camera is. The shapes follow the face mesh
/// points, which move with the lips, lids and brows, so they follow the expression too.
/// </para>
/// <para>One instance works on one face at a time and isn't thread safe.</para>
/// </remarks>
internal sealed class FaceMasks
{
    private const int MaxOutline = 160;

    private static readonly Vector2 s_up = new(0f, -1f);

    // The parts of a face are drawn at once on a few threads, each into planes of its own, after the skin they are cut
    // to. A look is only as late as its slowest part this way, and every millisecond of it is makeup trailing the face.
    private static readonly ParallelOptions s_parallel = new() { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) };

    // The eyes and cheeks have the most to draw, so their planes are split between several parts.
    private static readonly MaskPlanes[] s_eyeParts =
    [
        MaskPlanes.EyeWhites,
        MaskPlanes.EyeZone,
        MaskPlanes.UnderEye,
        MaskPlanes.InnerCorner | MaskPlanes.OuterCorner,
        MaskPlanes.Lid | MaskPlanes.Crease,
        MaskPlanes.Liner,
        MaskPlanes.Lashes,
        MaskPlanes.LowerLashes | MaskPlanes.Waterline,
    ];

    private static readonly MaskPlanes[] s_cheekParts = [MaskPlanes.Blush, MaskPlanes.Contour, MaskPlanes.Highlight];

    // How far up toward the crease each band of lid shadow reaches, and how strong it is.
    private static readonly (float ReachUp, float Strength)[] s_lidBands = [(1f, 0.4f), (0.85f, 0.6f), (0.7f, 0.8f), (0.55f, 1f)];

    // Each thread that draws has its own scratch.
    [ThreadStatic]
    private static MaskRaster? t_raster;

    [ThreadStatic]
    private static Vector2[]? t_texels;

    private readonly float[]?[] _planes = new float[]?[MaskNeeds.Count];
    private readonly Vector2[] _aligned = new Vector2[FaceLandmarkLayout.Points];
    private FaceCell _cell;

    // Turned the face's cheek away: which side (the sign of the side's Outward, 0 when facing) and how much of its makeup is left.
    private float _farSide;
    private float _farKeep = 1f;

    /// <summary>Where the head has turned so far that the cheek on the far side is hidden, the makeup on it is gone (radians).</summary>
    internal const float FarCheekFadeStart = 15f * MathF.PI / 180f;

    internal const float FarCheekFadeEnd = 35f * MathF.PI / 180f;

    /// <param name="size">How many pixels each mask is wide and tall.</param>
    public FaceMasks(int size = 256)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 8);
        Size = size;
    }

    private MaskRaster Raster => t_raster is { } raster && raster.Size == Size ? raster : t_raster = new MaskRaster(Size);

    /// <summary>The width and height of each mask, in pixels.</summary>
    public int Size { get; }

    /// <summary>The rectangle of the picture the masks were drawn for.</summary>
    public FaceCell Cell => _cell;

    /// <summary>The planes that were drawn by the last <see cref="Build"/>. Others hold nothing worth reading.</summary>
    public MaskPlanes Built { get; private set; }

    /// <summary>One plane's pixels, row by row from the top left of the cell.</summary>
    public float[] Plane(MaskPlanes plane) => Plane(System.Numerics.BitOperations.TrailingZeroCount((uint)plane));

    /// <summary>One plane's pixels by number (the bit number in <see cref="MaskPlanes"/>).</summary>
    public float[] Plane(int index) => _planes[index] ??= new float[Size * Size];

    /// <summary>The value of a plane at a place in the picture, smoothed between pixels. Outside the cell it is 0.</summary>
    public float Sample(MaskPlanes plane, float pictureX, float pictureY)
    {
        var aligned = _cell.Align(pictureX, pictureY);
        var x = (aligned.X / _cell.Width + 0.5f) * Size - 0.5f;
        var y = (aligned.Y / _cell.Height + 0.5f) * Size - 0.5f;
        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var fx = x - x0;
        var fy = y - y0;
        var pixels = Plane(plane);
        float PixelAt(int px, int py) => px < 0 || py < 0 || px >= Size || py >= Size ? 0f : pixels[py * Size + px];
        return (PixelAt(x0, y0) * (1f - fx) + PixelAt(x0 + 1, y0) * fx) * (1f - fy)
            + (PixelAt(x0, y0 + 1) * (1f - fx) + PixelAt(x0 + 1, y0 + 1) * fx) * fy;
    }

    /// <summary>
    /// Draws the planes <paramref name="needs"/> asks for. The skin is drawn too when another plane is cut to it.
    /// Returns false, having drawn nothing, if the face's points aren't usable.
    /// </summary>
    /// <param name="points">The 478 mesh points of the face in picture pixels, as x, y, depth each.</param>
    /// <param name="cell">The rectangle the masks are drawn in, usually <see cref="FaceCell.Around"/> the points.</param>
    public bool Build(ReadOnlySpan<float> points, FaceCell cell, MaskPlanes needs, in FaceShape shape)
    {
        Built = MaskPlanes.None;
        if (!cell.IsUsable || points.Length < FaceLandmarkLayout.Length)
        {
            return false;
        }

        for (var i = 0; i < FaceLandmarkLayout.Length; i++)
        {
            if (!float.IsFinite(points[i]))
            {
                return false;
            }
        }

        _cell = cell;
        SeeFarCheek(points);
        for (var i = 0; i < FaceLandmarkLayout.Points; i++)
        {
            _aligned[i] = cell.Align(points[i * 3], points[i * 3 + 1]);
        }

        var build = needs;
        if (MaskNeeds.NeedsSkin(build))
        {
            build |= MaskPlanes.Skin;
        }

        if ((build & MaskPlanes.LipGloss) != 0)
        {
            build |= MaskPlanes.Lips;
        }

        for (var i = 0; i < MaskNeeds.Count; i++)
        {
            if (((int)build & (1 << i)) != 0)
            {
                Array.Clear(Plane(i));
            }
        }

        if (Has(build, MaskPlanes.Skin))
        {
            DrawSkin();
        }

        // From here each part draws only planes of its own and reads no plane but the skin.
        var look = shape;
        var parts = new List<Action>(10);
        foreach (var planes in s_eyeParts)
        {
            var part = build & planes;
            if (part != MaskPlanes.None)
            {
                parts.Add(() => DrawEyes(part, look));
            }
        }

        if (Has(build, MaskPlanes.Brows))
        {
            parts.Add(() => DrawBrows(look.BrowThickness));
        }

        if (Has(build, MaskPlanes.BrowSide))
        {
            parts.Add(DrawBrowSides);
        }

        if (Has(build, MaskPlanes.Lips | MaskPlanes.Teeth | MaskPlanes.LipLiner | MaskPlanes.LipGloss | MaskPlanes.LipFull))
        {
            parts.Add(() => DrawMouth(build));
        }

        foreach (var planes in s_cheekParts)
        {
            var part = build & planes;
            if (part != MaskPlanes.None)
            {
                parts.Add(() => DrawCheeksAndContours(part, look));
            }
        }

        if (parts.Count == 1)
        {
            parts[0]();
        }
        else if (parts.Count > 1)
        {
            Parallel.Invoke(s_parallel, [.. parts]);
        }

        Built = build;
        return true;
    }

    private static bool Has(MaskPlanes planes, MaskPlanes any) => (planes & any) != 0;

    // The nose slides toward the ear that is turning away, and the mesh guesses that cheek: its points can land on the nose.
    private void SeeFarCheek(ReadOnlySpan<float> points)
    {
        _farSide = 0f;
        _farKeep = 1f;
        var roll = FaceGeometry.Roll(points);
        var yaw = FaceGeometry.Yaw(points, roll);
        var keep = 1f - SmoothStep(FarCheekFadeStart, FarCheekFadeEnd, yaw);
        if (keep >= 1f)
        {
            return;
        }

        var (sin, cos) = MathF.SinCos(roll);
        var right = FaceRegions.RightEdge * 3;
        var left = FaceRegions.LeftEdge * 3;
        var nose = FaceRegions.NoseTip * 3;
        var offset = (points[nose] - (points[left] + points[right]) * 0.5f) * cos
            + (points[nose + 1] - (points[left + 1] + points[right + 1]) * 0.5f) * sin;
        _farSide = offset >= 0f ? 1f : -1f;
        _farKeep = keep;
    }

    // How much of the makeup on a side of the face is drawn: all of it, unless that cheek is turned away.
    private float Keep(float outward) => outward == _farSide ? _farKeep : 1f;

    private float FaceWidth => _cell.FaceWidth;

    private Vector2 At(int index) => _aligned[index];

    private int Gather(ReadOnlySpan<int> indices, Span<Vector2> into)
    {
        for (var i = 0; i < indices.Length; i++)
        {
            into[i] = _aligned[indices[i]];
        }

        return indices.Length;
    }

    // Fills a shape given in the face's frame.
    private void Fill(float[] plane, ReadOnlySpan<Vector2> outline, MaskBlend blend, float strength = 1f)
    {
        if (outline.Length > MaxOutline)
        {
            throw new ArgumentException("A shape has more points than the masks make room for.", nameof(outline));
        }

        var toX = Size / _cell.Width;
        var toY = Size / _cell.Height;
        var texels = t_texels ??= new Vector2[MaxOutline];
        for (var i = 0; i < outline.Length; i++)
        {
            texels[i] = new Vector2(outline[i].X * toX + Size * 0.5f, outline[i].Y * toY + Size * 0.5f);
        }

        Raster.Fill(texels.AsSpan(0, outline.Length), plane, blend, strength);
    }

    // Softens by a share of the face's width, which is the same distance across and down whatever the cell's shape.
    private void Soften(float[] plane, float share)
    {
        var distance = share * FaceWidth;
        Raster.Soften(plane, distance * Size / _cell.Width, distance * Size / _cell.Height);
    }

    // A soft oval: full strength at the middle, easing to nothing at its edge.
    private void Blob(float[] plane, Vector2 centre, Vector2 axis, float along, float across, float strength)
    {
        var length = axis.Length();
        axis = length > 1e-5f ? axis / length : Vector2.UnitX;
        var side = new Vector2(-axis.Y, axis.X);
        var halfX = MathF.Sqrt(Square(along * axis.X) + Square(across * side.X));
        var halfY = MathF.Sqrt(Square(along * axis.Y) + Square(across * side.Y));
        var toX = Size / _cell.Width;
        var toY = Size / _cell.Height;
        var middleX = centre.X * toX + Size * 0.5f;
        var middleY = centre.Y * toY + Size * 0.5f;
        var x0 = Math.Max(1, (int)MathF.Floor(middleX - halfX * toX));
        var x1 = Math.Min(Size - 2, (int)MathF.Ceiling(middleX + halfX * toX));
        var y0 = Math.Max(1, (int)MathF.Floor(middleY - halfY * toY));
        var y1 = Math.Min(Size - 2, (int)MathF.Ceiling(middleY + halfY * toY));
        for (var y = y0; y <= y1; y++)
        {
            var dy = ((y + 0.5f) / Size - 0.5f) * _cell.Height - centre.Y;
            for (var x = x0; x <= x1; x++)
            {
                var dx = ((x + 0.5f) / Size - 0.5f) * _cell.Width - centre.X;
                var u = (dx * axis.X + dy * axis.Y) / along;
                var v = (dx * side.X + dy * side.Y) / across;
                var q = u * u + v * v;
                if (q >= 1f)
                {
                    continue;
                }

                var fall = 1f - q;
                var value = fall * fall * strength;
                ref var pixel = ref plane[y * Size + x];
                if (value > pixel)
                {
                    pixel = value;
                }
            }
        }
    }

    private static float Square(float v) => v * v;

    // Keeps only what lies on the skin, so makeup never lands on the eyes, lips or brows.
    private void CutToSkin(float[] plane, float gain = 1f)
    {
        var skin = Plane(MaskPlanes.Skin);
        for (var i = 0; i < plane.Length; i++)
        {
            plane[i] = Math.Min(plane[i] * skin[i] * gain, 1f);
        }
    }

    private static Vector2 Middle(ReadOnlySpan<Vector2> points)
    {
        var sum = Vector2.Zero;
        foreach (var point in points)
        {
            sum += point;
        }

        return sum / points.Length;
    }

    // Grows or shrinks a shape about its middle, by one amount along an axis and another across it.
    private static void Stretch(Span<Vector2> points, Vector2 axis, float along, float across)
    {
        var middle = Middle(points);
        var side = new Vector2(-axis.Y, axis.X);
        for (var i = 0; i < points.Length; i++)
        {
            var d = points[i] - middle;
            points[i] = middle + axis * (Vector2.Dot(d, axis) * along) + side * (Vector2.Dot(d, side) * across);
        }
    }

    private static Vector2 Direction(Vector2 from, Vector2 to)
    {
        var d = to - from;
        var length = d.Length();
        return length > 1e-5f ? d / length : Vector2.UnitX;
    }

    // Smooths a line through its points, putting `extra` more points in each gap.
    private static int Subdivide(ReadOnlySpan<Vector2> line, int extra, Span<Vector2> into)
    {
        var count = 0;
        var n = line.Length;
        for (var i = 0; i < n - 1; i++)
        {
            var before = line[Math.Max(i - 1, 0)];
            var after = line[Math.Min(i + 2, n - 1)];
            for (var k = 0; k <= extra; k++)
            {
                into[count++] = CatmullRom(before, line[i], line[i + 1], after, k / (float)(extra + 1));
            }
        }

        into[count++] = line[n - 1];
        return count;
    }

    // The curve through b and c that is shaped by the points either side of them; t is 0 at b and 1 at c.
    private static Vector2 CatmullRom(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t)
    {
        var t2 = t * t;
        var t3 = t2 * t;
        return 0.5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * t2 + (3f * b - 3f * c + d - a) * t3);
    }

    // The point a share (0 to 1) of the way along a line, counting by points.
    private static Vector2 Along(ReadOnlySpan<Vector2> line, float share)
    {
        var at = Math.Clamp(share, 0f, 1f) * (line.Length - 1);
        var i = Math.Min((int)at, line.Length - 2);
        return Vector2.Lerp(line[i], line[i + 1], at - i);
    }

    private static float Along(ReadOnlySpan<float> values, float share)
    {
        var at = Math.Clamp(share, 0f, 1f) * (values.Length - 1);
        var i = Math.Min((int)at, values.Length - 2);
        return values[i] + (values[i + 1] - values[i]) * (at - i);
    }

    // Unit vectors at right angles to a line, all on the same side, turned to point up the face.
    private static void UpwardNormals(ReadOnlySpan<Vector2> line, Span<Vector2> into)
    {
        var n = line.Length;
        var upness = 0f;
        for (var i = 0; i < n; i++)
        {
            var d = Direction(line[Math.Max(i - 1, 0)], line[Math.Min(i + 1, n - 1)]);
            into[i] = new Vector2(-d.Y, d.X);
            upness += Vector2.Dot(into[i], s_up);
        }

        if (upness < 0f)
        {
            for (var i = 0; i < n; i++)
            {
                into[i] = -into[i];
            }
        }
    }

    // The outline of a stripe that follows a line and is half[i] wide each side of point i.
    private static int Ribbon(ReadOnlySpan<Vector2> line, ReadOnlySpan<float> half, Span<Vector2> outline)
    {
        var n = line.Length;
        for (var i = 0; i < n; i++)
        {
            var d = Direction(line[Math.Max(i - 1, 0)], line[Math.Min(i + 1, n - 1)]);
            var normal = new Vector2(-d.Y, d.X);
            outline[i] = line[i] + normal * half[i];
            outline[2 * n - 1 - i] = line[i] - normal * half[i];
        }

        return 2 * n;
    }

    // A stripe that is widest in the middle and thins to nothing at both ends.
    private void Stripe(float[] plane, ReadOnlySpan<Vector2> line, float halfWidth, float strength)
    {
        Span<Vector2> smooth = stackalloc Vector2[(line.Length - 1) * 7 + 1];
        var n = Subdivide(line, 6, smooth);
        Span<float> half = stackalloc float[n];
        for (var i = 0; i < n; i++)
        {
            // The sine of the last point can come out a hair below zero, and a power of that is not a number.
            half[i] = halfWidth * MathF.Pow(MathF.Max(MathF.Sin(MathF.PI * i / (n - 1)), 0f), 0.7f);
        }

        Span<Vector2> outline = stackalloc Vector2[n * 2];
        Ribbon(smooth[..n], half, outline);
        Fill(plane, outline, MaskBlend.Strongest, strength);
    }

    private void DrawSkin()
    {
        var skin = Plane(MaskPlanes.Skin);
        Span<Vector2> face = stackalloc Vector2[FaceRegions.Oval.Length];
        Gather(FaceRegions.Oval, face);
        var middle = Middle(face);
        for (var i = 0; i < face.Length; i++)
        {
            face[i] = middle + (face[i] - middle) * 0.97f;
        }

        Fill(skin, face, MaskBlend.Strongest);

        // Not the eyes, brows or lips, with a little room round each.
        Span<Vector2> hole = stackalloc Vector2[32];
        foreach (var eye in FaceRegions.Eyes)
        {
            var n = eye.Opening.Length;
            GatherOpening(eye, hole[..n]);
            Stretch(hole[..n], Direction(At(eye.Inner), At(eye.Outer)), 1.2f, 1.7f);
            Fill(skin, hole[..n], MaskBlend.Cut);

            n = 0;
            foreach (var index in eye.BrowUpper)
            {
                hole[n++] = At(index);
            }

            for (var i = eye.BrowLower.Length - 1; i >= 0; i--)
            {
                hole[n++] = At(eye.BrowLower[i]);
            }

            Stretch(hole[..n], Direction(At(eye.BrowUpper[0]), At(eye.BrowUpper[^1])), 1.1f, 1.35f);
            Fill(skin, hole[..n], MaskBlend.Cut);
        }

        var lips = Gather(FaceRegions.LipsOuter, hole);
        Stretch(hole[..lips], Vector2.UnitX, 1.12f, 1.12f);
        Fill(skin, hole[..lips], MaskBlend.Cut);

        Soften(skin, 0.012f);
    }

    private void DrawMouth(MaskPlanes build)
    {
        Span<Vector2> outer = stackalloc Vector2[20];
        Span<Vector2> inner = stackalloc Vector2[20];
        Gather(FaceRegions.LipsOuter, outer);
        Gather(FaceRegions.LipsInner, inner);

        if (Has(build, MaskPlanes.LipFull))
        {
            // The band just past the real edge of the lips, more above and below than at the sides.
            Span<Vector2> wider = stackalloc Vector2[20];
            outer.CopyTo(wider);
            Stretch(wider, Vector2.UnitX, 1.04f, 1.35f);
            var band = Plane(MaskPlanes.LipFull);
            Fill(band, wider, MaskBlend.Strongest);
            Fill(band, outer, MaskBlend.Cut);
            Soften(band, 0.007f);
        }

        var lips = Plane(MaskPlanes.Lips);
        if (Has(build, MaskPlanes.Lips))
        {
            Fill(lips, outer, MaskBlend.Strongest);
            Fill(lips, inner, MaskBlend.Cut);
            Soften(lips, 0.008f);
        }

        if (Has(build, MaskPlanes.Teeth))
        {
            Span<Vector2> opening = stackalloc Vector2[20];
            inner.CopyTo(opening);
            Stretch(opening, Vector2.UnitX, 0.92f, 0.92f);
            var teeth = Plane(MaskPlanes.Teeth);
            Fill(teeth, opening, MaskBlend.Strongest);
            Soften(teeth, 0.003f);
        }

        if (Has(build, MaskPlanes.LipLiner))
        {
            // A thin ring along the outer edge of the lips.
            var middle = Middle(outer);
            var turning = 0f;
            for (var i = 0; i < outer.Length; i++)
            {
                var a = outer[i] - middle;
                var b = outer[(i + 1) % outer.Length] - middle;
                turning += a.X * b.Y - a.Y * b.X;
            }

            var half = 0.006f * FaceWidth;
            Span<Vector2> out1 = stackalloc Vector2[20];
            Span<Vector2> in1 = stackalloc Vector2[20];
            for (var i = 0; i < outer.Length; i++)
            {
                var d = Direction(outer[(i + outer.Length - 1) % outer.Length], outer[(i + 1) % outer.Length]);
                var normal = turning > 0f ? new Vector2(d.Y, -d.X) : new Vector2(-d.Y, d.X);
                out1[i] = outer[i] + normal * half;
                in1[i] = outer[i] - normal * half;
            }

            var liner = Plane(MaskPlanes.LipLiner);
            Fill(liner, out1, MaskBlend.Strongest);
            Fill(liner, in1, MaskBlend.Cut);
            Soften(liner, 0.003f);
        }

        if (Has(build, MaskPlanes.LipGloss))
        {
            var gloss = Plane(MaskPlanes.LipGloss);
            var corners = At(FaceRegions.MouthLeft) - At(FaceRegions.MouthRight);
            var mouthWidth = corners.Length();
            var across = Direction(At(FaceRegions.MouthRight), At(FaceRegions.MouthLeft));
            var lowerHeight = Vector2.Distance(At(FaceRegions.LowerLipMiddle), At(FaceRegions.LowerLipBottom));
            var upperHeight = Vector2.Distance(At(FaceRegions.UpperLipTop), At(FaceRegions.UpperLipMiddle));
            Blob(gloss, Vector2.Lerp(At(FaceRegions.LowerLipMiddle), At(FaceRegions.LowerLipBottom), 0.5f), across, 0.2f * mouthWidth, Math.Max(0.4f * lowerHeight, 0.008f * FaceWidth), 1f);
            Blob(gloss, Vector2.Lerp(At(FaceRegions.UpperLipTop), At(FaceRegions.UpperLipMiddle), 0.5f), across, 0.14f * mouthWidth, Math.Max(0.35f * upperHeight, 0.006f * FaceWidth), 0.5f);
            for (var i = 0; i < gloss.Length; i++)
            {
                gloss[i] *= lips[i];
            }
        }
    }

    private void DrawEyes(MaskPlanes build, in FaceShape shape)
    {
        var any = Has(build, MaskPlanes.EyeWhites | MaskPlanes.EyeZone | MaskPlanes.UnderEye | MaskPlanes.Lid | MaskPlanes.Crease | MaskPlanes.Liner | MaskPlanes.Lashes | MaskPlanes.LowerLashes | MaskPlanes.Waterline | MaskPlanes.InnerCorner | MaskPlanes.OuterCorner);
        if (!any)
        {
            return;
        }

        Span<Vector2> opening = stackalloc Vector2[16];
        Span<Vector2> disc = stackalloc Vector2[16];
        Span<Vector2> area = stackalloc Vector2[18];
        foreach (var eye in FaceRegions.Eyes)
        {
            if (Has(build, MaskPlanes.EyeWhites))
            {
                GatherOpening(eye, opening);
                Stretch(opening, Vector2.UnitX, 0.97f, 0.97f);
                var whites = Plane(MaskPlanes.EyeWhites);
                Fill(whites, opening, MaskBlend.Strongest);

                // The coloured part isn't white.
                var iris = At(eye.Iris);
                var radius = 0f;
                foreach (var ring in eye.IrisRing)
                {
                    radius += Vector2.Distance(iris, At(ring));
                }

                radius = radius / eye.IrisRing.Length * 1.2f;
                for (var k = 0; k < disc.Length; k++)
                {
                    var (sin, cos) = MathF.SinCos(k * MathF.Tau / disc.Length);
                    disc[k] = iris + new Vector2(cos, sin) * radius;
                }

                Fill(whites, disc, MaskBlend.Cut);
            }

            if (Has(build, MaskPlanes.EyeZone))
            {
                GatherOpening(eye, opening);
                Stretch(opening, Direction(At(eye.Inner), At(eye.Outer)), 1.45f, 2.3f);
                Fill(Plane(MaskPlanes.EyeZone), opening, MaskBlend.Strongest);
            }

            if (Has(build, MaskPlanes.UnderEye))
            {
                // A crescent under the lower lid, about half way to the mesh's far under-eye line and tapering at the corners.
                for (var i = 0; i < 9; i++)
                {
                    var lid = At(eye.LowerLid[i]);
                    var edge = At(eye.UnderEyeEdge[i]);
                    var depth = 0.5f * (0.3f + 0.7f * MathF.Sin(MathF.PI * i / 8f));
                    area[i] = lid;
                    area[17 - i] = lid + (edge - lid) * depth;
                }

                Fill(Plane(MaskPlanes.UnderEye), area, MaskBlend.Strongest);
            }

            if (Has(build, MaskPlanes.InnerCorner | MaskPlanes.OuterCorner))
            {
                var outer = At(eye.Outer);
                var inner = At(eye.Inner);
                var width = Vector2.Distance(outer, inner);
                var toOuter = Direction(inner, outer);
                if (Has(build, MaskPlanes.InnerCorner))
                {
                    // Next to the nose, on the lid and a little under the corner.
                    Blob(Plane(MaskPlanes.InnerCorner), inner - toOuter * (0.04f * width) + s_up * (0.03f * width), toOuter, 0.2f * width, 0.14f * width, 0.95f);
                }

                if (Has(build, MaskPlanes.OuterCorner))
                {
                    Blob(Plane(MaskPlanes.OuterCorner), outer + toOuter * (0.05f * width) + s_up * (0.06f * width), toOuter, 0.24f * width, 0.17f * width, 0.95f);
                }
            }

            if (Has(build, MaskPlanes.Lid | MaskPlanes.Crease))
            {
                DrawShadow(eye, build, shape.ShadowSpread);
            }

            if (Has(build, MaskPlanes.Liner | MaskPlanes.Lashes))
            {
                DrawLashLine(eye, build, shape);
            }

            if (Has(build, MaskPlanes.LowerLashes | MaskPlanes.Waterline))
            {
                DrawLowerEye(eye, build, shape);
            }
        }

        if (Has(build, MaskPlanes.EyeWhites))
        {
            Soften(Plane(MaskPlanes.EyeWhites), 0.003f);
        }

        if (Has(build, MaskPlanes.EyeZone))
        {
            Soften(Plane(MaskPlanes.EyeZone), 0.01f);
        }

        if (Has(build, MaskPlanes.UnderEye))
        {
            var under = Plane(MaskPlanes.UnderEye);
            Soften(under, 0.01f);
            CutToSkin(under);
        }

        if (Has(build, MaskPlanes.Lid))
        {
            Soften(Plane(MaskPlanes.Lid), 0.01f);
        }

        if (Has(build, MaskPlanes.Crease))
        {
            Soften(Plane(MaskPlanes.Crease), 0.022f);
        }

        if (Has(build, MaskPlanes.Liner))
        {
            Soften(Plane(MaskPlanes.Liner), 0.003f);
        }

        if (Has(build, MaskPlanes.Waterline))
        {
            Soften(Plane(MaskPlanes.Waterline), 0.002f);
        }

        if (Has(build, MaskPlanes.InnerCorner))
        {
            Soften(Plane(MaskPlanes.InnerCorner), 0.012f);
        }

        if (Has(build, MaskPlanes.OuterCorner))
        {
            Soften(Plane(MaskPlanes.OuterCorner), 0.018f);
        }
    }

    // Crossed lid points can otherwise reopen a closed eye as a self-intersecting mask.
    private void GatherOpening(EyeLandmarks eye, Span<Vector2> opening)
    {
        opening[0] = At(eye.Outer);
        opening[eye.LowerLid.Length - 1] = At(eye.Inner);
        var down = EyeDown(eye);
        for (var i = 1; i < eye.LowerLid.Length - 1; i++)
        {
            var lower = At(eye.LowerLid[i]);
            var upper = At(eye.UpperLid[i]);
            if (Vector2.Dot(lower - upper, down) < 0f)
            {
                lower = upper = (lower + upper) * 0.5f;
            }

            opening[i] = lower;
            opening[opening.Length - i] = upper;
        }
    }

    private Vector2 EyeDown(EyeLandmarks eye)
    {
        var across = Direction(At(eye.Outer), At(eye.Inner));
        var down = new Vector2(-across.Y, across.X);
        return down.Y < 0f ? -down : down;
    }

    private void GatherUpperLid(EyeLandmarks eye, Span<Vector2> upper)
    {
        Span<Vector2> opening = stackalloc Vector2[eye.Opening.Length];
        GatherOpening(eye, opening);
        upper[0] = opening[0];
        for (var i = 1; i < upper.Length; i++)
        {
            upper[i] = opening[opening.Length - i];
        }
    }

    private float EyeOpening(EyeLandmarks eye)
    {
        var down = EyeDown(eye);
        var gap = 0f;
        for (var i = 1; i < eye.LowerLid.Length - 1; i++)
        {
            gap += Vector2.Dot(At(eye.LowerLid[i]) - At(eye.UpperLid[i]), down);
        }

        var width = Vector2.Distance(At(eye.Outer), At(eye.Inner));
        return Math.Clamp(gap / ((eye.LowerLid.Length - 2) * Math.Max(width, 0.001f) * 0.06f), 0f, 1f);
    }

    // The skin just outside the ear end of each eyebrow, where face tints often go.
    private void DrawBrowSides()
    {
        var plane = Plane(MaskPlanes.BrowSide);
        foreach (var eye in FaceRegions.Eyes)
        {
            var end = (At(eye.BrowUpper[0]) + At(eye.BrowLower[0])) * 0.5f;
            var outward = Direction(At(eye.Inner), At(eye.Outer));
            var down = new Vector2(0f, 1f);
            Blob(plane, end + outward * (0.045f * FaceWidth) + down * (0.03f * FaceWidth), Direction(Vector2.Zero, outward * 0.5f + down), 0.07f * FaceWidth, 0.04f * FaceWidth, 0.9f);
        }

        Soften(plane, 0.015f);
        CutToSkin(plane);
    }

    private void DrawShadow(EyeLandmarks eye, MaskPlanes build, float spread)
    {
        Span<Vector2> upper = stackalloc Vector2[eye.UpperLid.Length];
        GatherUpperLid(eye, upper);

        // The crease line, pulled in or pushed out from the lash line by how far the shadow should reach.
        var reach = 0.6f + 1.0f * spread;
        var count = eye.Crease.Length;
        Span<Vector2> crease = stackalloc Vector2[count];
        Span<float> height = stackalloc float[count];
        for (var j = 0; j < count; j++)
        {
            var lash = Along(upper, j / (float)(count - 1));
            crease[j] = lash + (At(eye.Crease[j]) - lash) * reach;
            height[j] = Vector2.Distance(crease[j], lash);
        }

        if (Has(build, MaskPlanes.Lid))
        {
            // Full at the lashes and fading out as it nears the crease, the way shadow is blended up, so its top never
            // ends in a hard line: bands reaching further up are drawn fainter, and softening smooths the steps away.
            var lid = Plane(MaskPlanes.Lid);
            Span<Vector2> band = stackalloc Vector2[upper.Length + count];
            upper.CopyTo(band);
            foreach (var (reachUp, strength) in s_lidBands)
            {
                for (var j = 0; j < count; j++)
                {
                    var lash = Along(upper, (count - 1 - j) / (float)(count - 1));
                    band[upper.Length + j] = lash + (crease[count - 1 - j] - lash) * reachUp;
                }

                Fill(lid, band, MaskBlend.Strongest, strength);
            }
        }

        if (Has(build, MaskPlanes.Crease))
        {
            var plane = Plane(MaskPlanes.Crease);
            Span<Vector2> line = stackalloc Vector2[(count - 1) * 4 + 1];
            var n = Subdivide(crease, 3, line);
            Span<float> half = stackalloc float[n];
            for (var i = 0; i < n; i++)
            {
                var share = i / (float)(n - 1);
                half[i] = Math.Max(0.4f * Along(height, share) * (1f - 0.5f * share), 0.004f * FaceWidth);
            }

            Span<Vector2> outline = stackalloc Vector2[n * 2];
            Ribbon(line[..n], half, outline);
            Fill(plane, outline, MaskBlend.Strongest);

            // And the outer corner of the eye.
            var corner = At(eye.Outer);
            var wing = Math.Max(0.55f * Vector2.Distance(corner, crease[1]), 0.015f * FaceWidth);
            Blob(plane, Vector2.Lerp(corner, crease[1], 0.45f), Vector2.UnitX, wing, wing, 0.9f);
        }
    }

    private void DrawLashLine(EyeLandmarks eye, MaskPlanes build, in FaceShape shape)
    {
        Span<Vector2> upper = stackalloc Vector2[eye.UpperLid.Length];
        GatherUpperLid(eye, upper);
        Span<Vector2> line = stackalloc Vector2[(upper.Length - 1) * 4 + 1];
        var n = Subdivide(upper, 3, line);
        var lid = line[..n];
        Span<Vector2> up = stackalloc Vector2[n];
        UpwardNormals(lid, up);

        if (Has(build, MaskPlanes.Liner))
        {
            DrawLiner(eye, shape, lid, up);
        }

        if (Has(build, MaskPlanes.Lashes))
        {
            var open = 0.35f + 0.65f * EyeOpening(eye);
            DrawStrands(Plane(MaskPlanes.Lashes), lid, up, StrandsFor(shape.LashStyle), (0.025f + 0.07f * shape.LashLength) * FaceWidth * open, 1f);
        }
    }

    // One lash style: how many strands, how wide at the root, how the length varies from the outer corner (0) to the nose (1),
    // and how far they lean toward the outer corner. Fan is how many fine hairs grow from each strand's root, like a lash
    // extension, and Splay is the angle between them.
    private readonly record struct Strands(int Count, float HalfBase, float Lean, Func<int, float, float> Length, int Fan = 1, float Splay = 0.14f);

    private static Strands StrandsFor(LashStyle style) => style switch
    {
        LashStyle.Wispy => new Strands(14, 0.0026f, 1.0f, (k, share) => (k % 3 == 0 ? 1f : k % 3 == 1 ? 0.55f : 0.8f) * (0.8f + 0.2f * Bump(share))),
        LashStyle.Doll => new Strands(13, 0.0026f, 0.4f, (k, share) => (0.5f + 0.5f * Bump(share)) * (0.8f + 0.2f * Scatter(k)), 2, 0.16f),
        LashStyle.CatEye => new Strands(12, 0.0026f, 1.5f, (k, share) => (1.05f - 0.65f * share) * (0.85f + 0.15f * Scatter(k)), 2, 0.12f),
        LashStyle.Volume => new Strands(24, 0.0030f, 0.9f, (k, share) => VolumeTaper(share) * (0.75f + 0.25f * Scatter(k)), 3, 0.15f),
        _ => new Strands(16, 0.0033f, 0.9f, (_, share) => 0.7f + 0.3f * Bump(share)),
    };

    private static float Bump(float share) => MathF.Sin(MathF.PI * Math.Clamp(share, 0f, 1f));

    // Longest a little in from the outer corner, then shortening steadily to the short hairs at the nose end.
    private static float VolumeTaper(float share) =>
        share < 0.25f ? 0.8f + 0.2f * (share / 0.25f) : 1f - 0.6f * SmoothStep(0.25f, 1f, share);

    // A steady 0 to 1 that looks random from one strand to the next, so the strands are not all one length.
    private static float Scatter(int k)
    {
        var x = MathF.Sin(k * 12.9898f) * 43758.5453f;
        return x - MathF.Floor(x);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    // Separate hairs along a lid, each a fine curved blade that leans toward the outer corner, curls at its tip and tapers to
    // a point. A strand with a fan is a little cluster of hairs from nearly the same root that spread apart, the middle one
    // longest, with their lengths and angles varied so no two look alike.
    // `normals` point away from the eye; `reach` is how much of the lid they cover, from the outer corner.
    private void DrawStrands(float[] plane, ReadOnlySpan<Vector2> lid, ReadOnlySpan<Vector2> normals, in Strands strands, float longest, float reach)
    {
        const int steps = 6;
        Span<Vector2> centre = stackalloc Vector2[steps];
        Span<float> half = stackalloc float[steps];
        Span<Vector2> outline = stackalloc Vector2[steps * 2];
        var tipHalf = 0.0001f * FaceWidth;
        for (var k = 0; k < strands.Count; k++)
        {
            var share = (k + 0.5f) / strands.Count * reach;
            for (var f = 0; f < strands.Fan; f++)
            {
                var offset = f - (strands.Fan - 1) / 2f;
                var jitter = Scatter(k * 7 + f * 3 + 1) - 0.5f;
                var at = Math.Clamp(share + offset * 0.3f / strands.Count * reach, 0f, 1f);
                var root = Along(lid, at);
                var normal = Direction(Vector2.Zero, Along(normals, at));
                var outward = Direction(Along(lid, Math.Min(at + 0.03f, 1f)), Along(lid, Math.Max(at - 0.03f, 0f)));
                var lean = Direction(Vector2.Zero, normal + outward * (strands.Lean * (1f - at) * (1f - at)));

                // Fan the hairs out around the strand's own direction, with a little wobble.
                var turn = offset * strands.Splay + jitter * 0.1f;
                var (sin, cos) = MathF.SinCos(turn);
                var direction = new Vector2(lean.X * cos - lean.Y * sin, lean.X * sin + lean.Y * cos);
                var length = longest * strands.Length(k, share) * (1f - 0.14f * MathF.Abs(offset)) * (1f + 0.2f * jitter);
                var curl = Direction(Vector2.Zero, normal - outward * 0.4f);
                var width = strands.HalfBase * FaceWidth;
                for (var j = 0; j < steps; j++)
                {
                    var t = j / (steps - 1f);
                    centre[j] = root + direction * (length * t) + curl * (length * 0.2f * t * t);
                    half[j] = width * (1f - MathF.Pow(t, 1.3f)) + tipHalf;
                }

                Ribbon(centre, half, outline);
                Fill(plane, outline, MaskBlend.Strongest);
            }
        }
    }

    private void DrawLiner(EyeLandmarks eye, in FaceShape shape, ReadOnlySpan<Vector2> lid, ReadOnlySpan<Vector2> up)
    {
        const int extra = 8;
        var n = lid.Length;
        var m = n + extra;

        // Thickest near the outer corner, thinning out smoothly to nothing at the nose, sitting just above the lash line.
        var width = (0.008f + 0.014f * shape.LinerThickness) * FaceWidth;
        Span<Vector2> centre = stackalloc Vector2[m];
        Span<float> half = stackalloc float[m];
        for (var i = 0; i < n; i++)
        {
            var share = i / (float)(n - 1);
            var thick = 0.55f + 0.9f * MathF.Pow(1f - share, 1.2f);
            var fade = 1f - SmoothStep(0.3f, 1f, share);
            half[extra + i] = 0.5f * width * thick * (0.04f + 0.96f * fade);
            centre[extra + i] = lid[i] + up[i] * (0.5f * width * thick * (0.3f + 0.7f * fade));
        }

        // The wing carries on from the line itself: it leaves along the lid's own direction, then swings round to a
        // flick that is always up toward the tail of the brow, and tapers to a point.
        var outer = At(eye.Outer);
        var along = Direction(At(eye.Inner), outer);
        var lift = new Vector2(-along.Y, along.X);
        if (lift.Y > 0f)
        {
            lift = -lift;
        }

        // From a low sweep outward (about 11 degrees) to a steep one up toward the end of the eyeshadow (about 70).
        var flickAngle = float.Lerp(0.2f, 1.2f, Math.Clamp(shape.LinerWingAngle, 0f, 1f));
        var flick = Direction(Vector2.Zero, along * MathF.Cos(flickAngle) + lift * MathF.Sin(flickAngle));
        var tangent = Direction(lid[Math.Min(3, n - 1)], lid[0]);
        var length = (0.012f + 0.12f * shape.LinerWing) * FaceWidth;
        var root = half[extra];
        var position = centre[extra];
        for (var k = 1; k <= extra; k++)
        {
            var t = k / (float)extra;
            var direction = Direction(Vector2.Zero, Vector2.Lerp(tangent, flick, 0.3f + 0.7f * t));
            position += direction * (length / extra);
            centre[extra - k] = position;
            half[extra - k] = Math.Max(root * (1f - MathF.Pow(t, 1.5f)), 0.0002f * FaceWidth);
        }

        Span<Vector2> outline = stackalloc Vector2[m * 2];
        Ribbon(centre, half, outline);
        Fill(Plane(MaskPlanes.Liner), outline, MaskBlend.Strongest);
    }

    // The coloured line on the inner edge of the lower lid, and the lashes below it.
    private void DrawLowerEye(EyeLandmarks eye, MaskPlanes build, in FaceShape shape)
    {
        Span<Vector2> opening = stackalloc Vector2[eye.Opening.Length];
        GatherOpening(eye, opening);
        var lower = opening[..eye.LowerLid.Length];
        Span<Vector2> line = stackalloc Vector2[(lower.Length - 1) * 4 + 1];
        var n = Subdivide(lower, 3, line);
        var lid = line[..n];
        Span<Vector2> up = stackalloc Vector2[n];
        UpwardNormals(lid, up);
        var open = EyeOpening(eye);

        if (Has(build, MaskPlanes.Waterline) && shape.WaterlineLength > 0.05f && open > 0.02f)
        {
            // Along the lid, from the outer corner. A line that stops short fades out over the last stretch rather than
            // ending in a hard edge, and the shorter it is the longer that fade.
            var reach = Math.Clamp(shape.WaterlineLength, 0f, 1f);
            var fade = reach * float.Lerp(0.12f, 0.55f, Math.Clamp((1f - reach) * 10f, 0f, 1f));
            var halfWidth = 0.0055f * FaceWidth;
            var show = Math.Clamp(open * 2f, 0f, 1f);
            var waterline = Plane(MaskPlanes.Waterline);
            Span<Vector2> centre = stackalloc Vector2[3];
            Span<float> half = [halfWidth, halfWidth, halfWidth];
            Span<Vector2> outline = stackalloc Vector2[6];
            for (var j = 0; j + 2 < n; j++)
            {
                var strength = show * (1f - SmoothStep(reach - fade, reach, (j + 1f) / (n - 1)));
                if (strength < 0.01f)
                {
                    continue;
                }

                for (var c = 0; c < 3; c++)
                {
                    centre[c] = lid[j + c] + up[j + c] * (halfWidth * 0.9f);
                }

                Ribbon(centre, half, outline);
                Fill(waterline, outline, MaskBlend.Strongest, strength);
            }
        }

        if (Has(build, MaskPlanes.LowerLashes))
        {
            for (var i = 0; i < n; i++)
            {
                up[i] = -up[i];
            }

            var longest = (0.012f + 0.035f * shape.LowerLashLength) * FaceWidth * (0.2f + 0.8f * open);
            var sparse = new Strands(11, 0.0028f, 0.5f, (k, share) => (k % 2 == 0 ? 1f : 0.7f) * (0.75f + 0.25f * Bump(share)));
            DrawStrands(Plane(MaskPlanes.LowerLashes), lid, up, sparse, longest, 0.85f);
        }
    }

    // Each brow is a stroke along the middle of the hairs, as wide as they are: tapering to a point at the tail, and at the
    // head next to the nose lighter and a little narrower, as a filled-in brow is, so it never ends in a hard, square edge.
    private void DrawBrows(float thickness)
    {
        var brows = Plane(MaskPlanes.Brows);
        var grow = 0.7f + 0.9f * thickness;
        var count = FaceRegions.RightEye.BrowUpper.Length;
        var smooth = (count - 1) * 8 + 1;
        Span<Vector2> middle = stackalloc Vector2[count];
        Span<float> width = stackalloc float[count];
        Span<Vector2> line = stackalloc Vector2[smooth];
        Span<Vector2> piece = stackalloc Vector2[3];
        Span<float> half = stackalloc float[3];
        Span<Vector2> outline = stackalloc Vector2[6];
        foreach (var eye in FaceRegions.Eyes)
        {
            for (var i = 0; i < count; i++)
            {
                var upper = At(eye.BrowUpper[i]);
                var lower = At(eye.BrowLower[i]);
                middle[i] = (upper + lower) * 0.5f;
                width[i] = Vector2.Distance(upper, lower) * 0.5f * grow;
            }

            // From the tail (0) to the head (1).
            var n = Subdivide(middle, 7, line);
            for (var j = 0; j + 2 < n; j++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var share = (j + c) / (float)(n - 1);
                    var taper = 0.25f + 0.75f * SmoothStep(0f, 0.35f, share);
                    var head = 1f - 0.35f * SmoothStep(0.75f, 1f, share);
                    piece[c] = line[j + c];
                    half[c] = Along(width, share) * taper * head;
                }

                var along = (j + 1) / (float)(n - 1);
                Ribbon(piece, half, outline);
                Fill(brows, outline, MaskBlend.Strongest, 1f - 0.8f * SmoothStep(0.6f, 1f, along));
            }
        }

        Soften(brows, 0.006f);
    }

    // Outward is -1 on the left of the picture and 1 on the right.
    private readonly record struct Side(EyeLandmarks Eye, int Mouth, int Ear, float Outward);

    private static readonly Side[] s_sides =
    [
        new(FaceRegions.RightEye, FaceRegions.MouthRight, FaceRegions.RightEdge, -1f),
        new(FaceRegions.LeftEye, FaceRegions.MouthLeft, FaceRegions.LeftEdge, 1f),
    ];

    private void DrawCheeksAndContours(MaskPlanes build, in FaceShape shape)
    {
        var blush = Has(build, MaskPlanes.Blush) ? Plane(MaskPlanes.Blush) : null;
        var contour = Has(build, MaskPlanes.Contour) ? Plane(MaskPlanes.Contour) : null;
        var highlight = Has(build, MaskPlanes.Highlight) ? Plane(MaskPlanes.Highlight) : null;
        var fw = FaceWidth;
        var soft = Math.Clamp(shape.HighlightSoftness, 0f, 1f);
        var jawLength = FaceRegions.JawRight.Length;
        Span<Vector2> jaw = stackalloc Vector2[jawLength];
        Span<float> jawHalf = stackalloc float[jawLength];
        Span<Vector2> jawOutline = stackalloc Vector2[jawLength * 2];
        var templeLength = FaceRegions.TempleEdgeRight.Length;
        Span<Vector2> temple = stackalloc Vector2[templeLength];
        Span<float> templeWidth = stackalloc float[templeLength];
        Span<Vector2> templeShape = stackalloc Vector2[templeLength * 2];

        foreach (var side in s_sides)
        {
            var eyeCorner = At(side.Eye.Outer);
            var mouth = At(side.Mouth);
            var ear = At(side.Ear);
            var keep = Keep(side.Outward);

            if (blush is not null)
            {
                // Between the outer corner of the eye and the corner of the mouth, drifting toward the ear; higher when lifted.
                var centre = Vector2.Lerp(eyeCorner, mouth, 0.7f - 0.35f * shape.BlushLift);
                centre += (ear - centre) * 0.25f;
                var tall = (0.085f + 0.075f * shape.BlushSize) * fw;
                var tilt = 25f * MathF.PI / 180f;
                Blob(blush, centre, new Vector2(side.Outward * MathF.Cos(tilt), -MathF.Sin(tilt)), 1.3f * tall, tall, keep);
            }

            if (contour is not null)
            {
                // The hollow under the cheekbone, running from near the ear toward the corner of the mouth.
                var start = Vector2.Lerp(ear, mouth, 0.1f);
                var end = Vector2.Lerp(ear, mouth, 0.62f);
                Span<Vector2> hollow = [start, (start + end) * 0.5f + s_up * (0.025f * fw), end];
                Stripe(contour, hollow, 0.05f * fw, 0.9f * keep);

                // The side of the nose, from the inner end of the brow down toward the nostril, as wide apart as the eyes' inner corners.
                var bridgeTop = At(FaceRegions.NoseBridge);
                var noseTip = At(FaceRegions.NoseTip);
                var axis = noseTip - bridgeTop;
                var axisLength = axis.Length();
                if (axisLength > 1e-4f)
                {
                    axis /= axisLength;
                    var inner = At(side.Eye.Inner) - bridgeTop;
                    var lateral = inner - axis * Vector2.Dot(inner, axis);
                    Span<Vector2> sideOfNose =
                    [
                        bridgeTop + axis * (0.05f * axisLength) + lateral * 0.95f,
                        bridgeTop + axis * (0.5f * axisLength) + lateral * 0.9f,
                        bridgeTop + axis * (0.85f * axisLength) + lateral * 1.0f,
                    ];
                    Stripe(contour, sideOfNose, 0.02f * fw, 0.9f * keep);
                }

                // The jaw, from the ear to the chin, hugging the edge so the face is framed.
                var face = At(FaceRegions.NoseBridge);
                var jawPoints = side.Outward < 0f ? FaceRegions.JawRight : FaceRegions.JawLeft;
                for (var i = 0; i < jawPoints.Length; i++)
                {
                    var edge = At(jawPoints[i]);
                    jaw[i] = edge + Direction(edge, face) * (0.018f * fw);
                    var along = i / (float)(jawPoints.Length - 1);
                    jawHalf[i] = 0.04f * fw * (1f - 0.75f * along * along);
                }

                Ribbon(jaw, jawHalf, jawOutline);
                Fill(contour, jawOutline, MaskBlend.Strongest, 0.9f * keep);

                // The edge of the face from the ear up the temple toward the hairline, thinning as it climbs.
                var templePoints = side.Outward < 0f ? FaceRegions.TempleEdgeRight : FaceRegions.TempleEdgeLeft;
                Span<Vector2> templeLine = temple[..templePoints.Length];
                Span<float> templeHalf = templeWidth[..templePoints.Length];
                Span<Vector2> templeOutline = templeShape[..(templePoints.Length * 2)];
                for (var i = 0; i < templePoints.Length; i++)
                {
                    var edge = At(templePoints[i]);
                    templeLine[i] = edge + Direction(edge, face) * (0.018f * fw);
                    var along = i / (float)(templePoints.Length - 1);
                    templeHalf[i] = 0.04f * fw * (1f - 0.7f * along);
                }

                Ribbon(templeLine, templeHalf, templeOutline);
                Fill(contour, templeOutline, MaskBlend.Strongest, 0.8f * keep);
            }

            if (highlight is not null)
            {
                // Bigger as it gets softer, so the blur at the end spreads it rather than wearing it away.
                var grow = 1f + 0.8f * soft;
                var bone = eyeCorner + (ear - eyeCorner) * 0.55f + new Vector2(0f, 0.06f * fw);
                var tilt = 15f * MathF.PI / 180f;
                Blob(highlight, bone, new Vector2(side.Outward * MathF.Cos(tilt), -MathF.Sin(tilt)), 0.09f * fw * grow, 0.045f * fw * grow, keep);
            }
        }

        if (highlight is not null)
        {
            var grow = 1f + 0.8f * soft;
            var bridge = At(FaceRegions.NoseBridge);
            var tip = At(FaceRegions.NoseTip);
            Span<Vector2> nose = [Vector2.Lerp(bridge, tip, 0.1f), Vector2.Lerp(bridge, tip, 0.8f)];
            Stripe(highlight, nose, (0.015f + 0.03f * soft) * fw, 1f);
            Blob(highlight, Vector2.Lerp(At(FaceRegions.Forehead), bridge, 0.4f), Vector2.UnitX, 0.16f * fw * grow, 0.08f * fw * grow, 0.6f);
            Blob(highlight, Vector2.Lerp(At(FaceRegions.Chin), At(FaceRegions.LowerLipBottom), 0.3f), Vector2.UnitX, 0.07f * fw * grow, 0.04f * fw * grow, 0.7f);
            Blob(highlight, At(FaceRegions.UpperLipTop) + s_up * (0.03f * fw), Vector2.UnitX, 0.05f * fw * grow, 0.02f * fw * grow, 0.6f);
        }

        if (blush is not null)
        {
            Soften(blush, 0.035f);
            CutToSkin(blush);
        }

        if (contour is not null)
        {
            // A wide blur melts the edges into the skin; the gain keeps the middle as dark as before.
            Soften(contour, 0.06f);
            CutToSkin(contour, 1.5f);
        }

        if (highlight is not null)
        {
            // Spreading the shapes thins them out, so a softer highlight is also lifted to keep its glow.
            Soften(highlight, 0.008f + 0.05f * soft);
            CutToSkin(highlight, 1f + 0.7f * soft);
        }
    }
}
