namespace StreamStudio.Core.Obs;

/// <summary>
/// A scene item's box on the canvas in the arrange editor's terms: an unrotated rectangle that is then rotated
/// around its own centre (OBS itself rotates around the position point; <see cref="ObsLayoutMath"/> converts).
/// </summary>
public readonly record struct ObsBox(double X, double Y, double Width, double Height, double Rotation)
{
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;
}

/// <summary>
/// Pure maths for moving, resizing, cropping and one-click layouts of OBS scene items, in canvas pixels
/// (the "base" size from GetVideoSettings). Mirrors libobs's update_item_transform: content is scaled, offset by the
/// alignment point, rotated around the position and then moved to the position. With a bounding box, the box is
/// what's laid out (like OBS's own red box) and OBS fits the picture inside it.
/// </summary>
public static partial class ObsLayoutMath
{
    public const double CameraSmallFraction = 0.25;
    public const double CameraMediumFraction = 0.35;
    public const double MarginFraction = 0.025;
    public const double MinimumSize = 8;
    public const int MinimumCroppedPixels = 2;

    public static double AlignX(int alignment) =>
        (alignment & ObsAlignment.Right) != 0 ? 1 : (alignment & ObsAlignment.Left) != 0 ? 0 : 0.5;

    public static double AlignY(int alignment) =>
        (alignment & ObsAlignment.Bottom) != 0 ? 1 : (alignment & ObsAlignment.Top) != 0 ? 0 : 0.5;

    public static (double Width, double Height) CroppedSourceSize(ObsTransform t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return (Math.Max(0, t.SourceWidth - t.CropLeft - t.CropRight), Math.Max(0, t.SourceHeight - t.CropTop - t.CropBottom));
    }

    /// <summary>
    /// The item's box, or false when it has no size yet (e.g. a camera that isn't sending a picture and has no
    /// bounding box): such items can still use the one-click layouts, which give them a bounding box.
    /// </summary>
    public static bool TryGetBox(ObsTransform t, out ObsBox box)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (!TryLocalSize(t, out var signedWidth, out var signedHeight))
        {
            box = default;
            return false;
        }

        var (offsetX, offsetY) = Rotate(
            signedWidth * (0.5 - AlignX(t.Alignment)),
            signedHeight * (0.5 - AlignY(t.Alignment)),
            t.Rotation);
        var width = Math.Abs(signedWidth);
        var height = Math.Abs(signedHeight);
        var centerX = t.PositionX + offsetX;
        var centerY = t.PositionY + offsetY;
        box = new ObsBox(centerX - width / 2, centerY - height / 2, width, height, NormalizeRotation(t.Rotation));
        return true;
    }

    /// <summary>
    /// The transform that puts the item exactly in <paramref name="box"/>, keeping its alignment, bounds type,
    /// crop and flips. Null when the item has no size and no bounding box (nothing to scale).
    /// </summary>
    public static ObsTransform? ApplyBox(ObsTransform t, ObsBox box)
    {
        ArgumentNullException.ThrowIfNull(t);
        var width = Math.Max(MinimumSize, Finite(box.Width, MinimumSize));
        var height = Math.Max(MinimumSize, Finite(box.Height, MinimumSize));
        double signedWidth;
        double signedHeight;
        ObsTransform next;
        if (t.HasBounds)
        {
            signedWidth = width;
            signedHeight = height;
            next = t with { BoundsWidth = width, BoundsHeight = height };
        }
        else
        {
            var (croppedWidth, croppedHeight) = CroppedSourceSize(t);
            if (croppedWidth <= 0 || croppedHeight <= 0) return null;
            signedWidth = t.ScaleX < 0 ? -width : width;
            signedHeight = t.ScaleY < 0 ? -height : height;
            next = t with { ScaleX = signedWidth / croppedWidth, ScaleY = signedHeight / croppedHeight };
        }

        var rotation = NormalizeRotation(Finite(box.Rotation, 0));
        var (offsetX, offsetY) = Rotate(
            signedWidth * (0.5 - AlignX(t.Alignment)),
            signedHeight * (0.5 - AlignY(t.Alignment)),
            rotation);
        var centerX = Finite(box.X, 0) + Finite(box.Width, width) / 2;
        var centerY = Finite(box.Y, 0) + Finite(box.Height, height) / 2;
        return next with { PositionX = centerX - offsetX, PositionY = centerY - offsetY, Rotation = rotation };
    }

    /// <summary>Moves the item by a canvas offset (works for any alignment, rotation or bounds).</summary>
    public static ObsTransform Move(ObsTransform t, double dx, double dy)
    {
        ArgumentNullException.ThrowIfNull(t);
        return t with { PositionX = t.PositionX + Finite(dx, 0), PositionY = t.PositionY + Finite(dy, 0) };
    }

    /// <summary>One-click layouts. Everything except Center and the TikTok zone gives the item a bounding box, like OBS's own Fit to screen.</summary>
    public static ObsTransform ApplyPreset(ObsTransform t, ObsLayoutPreset preset, double canvasWidth, double canvasHeight)
    {
        ArgumentNullException.ThrowIfNull(t);
        var w = canvasWidth > 0 ? canvasWidth : 1920;
        var h = canvasHeight > 0 ? canvasHeight : 1080;
        return preset switch
        {
            ObsLayoutPreset.Fill => Bounded(t, 0, 0, w, h, ObsTransform.BoundsScaleOuter, ObsAlignment.Center),
            ObsLayoutPreset.Fit => Bounded(t, 0, 0, w, h, ObsTransform.BoundsScaleInner, ObsAlignment.Center),
            ObsLayoutPreset.Center => Center(t, w, h),
            ObsLayoutPreset.CameraSmallBottomRight => Corner(t, w, h, CameraSmallFraction, right: true, bottom: true),
            ObsLayoutPreset.CameraSmallBottomLeft => Corner(t, w, h, CameraSmallFraction, right: false, bottom: true),
            ObsLayoutPreset.CameraSmallTopRight => Corner(t, w, h, CameraSmallFraction, right: true, bottom: false),
            ObsLayoutPreset.CameraSmallTopLeft => Corner(t, w, h, CameraSmallFraction, right: false, bottom: false),
            ObsLayoutPreset.CameraMediumBottomRight => Corner(t, w, h, CameraMediumFraction, right: true, bottom: true),
            ObsLayoutPreset.CameraMediumBottomLeft => Corner(t, w, h, CameraMediumFraction, right: false, bottom: true),
            ObsLayoutPreset.LeftHalf => Bounded(t, 0, 0, w / 2, h, ObsTransform.BoundsScaleInner, ObsAlignment.Center),
            ObsLayoutPreset.RightHalf => Bounded(t, w / 2, 0, w / 2, h, ObsTransform.BoundsScaleInner, ObsAlignment.Center),
            ObsLayoutPreset.TikTokSafeZone => KeepInsideTikTokZone(t, w, h),
            ObsLayoutPreset.Stretch => Bounded(t, 0, 0, w, h, ObsTransform.BoundsStretch, ObsAlignment.Center),
            ObsLayoutPreset.TopHalf => Bounded(t, 0, 0, w, h / 2, ObsTransform.BoundsScaleInner, ObsAlignment.Center),
            ObsLayoutPreset.BottomHalf => Bounded(t, 0, h / 2, w, h / 2, ObsTransform.BoundsScaleInner, ObsAlignment.Center),
            _ => t,
        };
    }

    /// <summary>Centres the item and shrinks anything bigger than <paramref name="maxFraction"/> of the picture (new pictures and text).</summary>
    public static ObsTransform CenterAndShrink(ObsTransform t, double canvasWidth, double canvasHeight, double maxFraction)
    {
        ArgumentNullException.ThrowIfNull(t);
        var w = canvasWidth > 0 ? canvasWidth : 1920;
        var h = canvasHeight > 0 ? canvasHeight : 1080;
        if (!TryGetBox(t, out var box)) return Center(t, w, h);
        var fraction = Math.Clamp(maxFraction, 0.05, 1);
        var shrink = Math.Min(1, Math.Min(w * fraction / box.Width, h * fraction / box.Height));
        var width = box.Width * shrink;
        var height = box.Height * shrink;
        return ApplyBox(t, new ObsBox((w - width) / 2, (h - height) / 2, width, height, box.Rotation)) ?? Center(t, w, h);
    }

    /// <summary>The centre 9:16 column the vertical (TikTok) version shows: full height, centred.</summary>
    public static (double X, double Width) TikTokSafeZone(double canvasWidth, double canvasHeight)
    {
        var width = Math.Min(canvasWidth, canvasHeight * 9.0 / 16.0);
        return ((canvasWidth - width) / 2, width);
    }

    /// <summary>True when the item's box (including rotation) is entirely inside the TikTok column.</summary>
    public static bool IsInsideTikTokZone(ObsBox box, double canvasWidth, double canvasHeight, double tolerance = 1)
    {
        var (zoneX, zoneWidth) = TikTokSafeZone(canvasWidth, canvasHeight);
        var (left, top, right, bottom) = AxisAlignedBounds(box);
        return left >= zoneX - tolerance && right <= zoneX + zoneWidth + tolerance && top >= -tolerance && bottom <= canvasHeight + tolerance;
    }

    /// <summary>The smallest upright rectangle around a (possibly rotated) box.</summary>
    public static (double Left, double Top, double Right, double Bottom) AxisAlignedBounds(ObsBox box)
    {
        var corners = Corners(box);
        return (corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y));
    }

    /// <summary>The four corners of a box after rotation, clockwise from the top-left.</summary>
    public static IReadOnlyList<(double X, double Y)> Corners(ObsBox box)
    {
        var halfWidth = box.Width / 2;
        var halfHeight = box.Height / 2;
        var result = new List<(double X, double Y)>(4);
        foreach (var (lx, ly) in new[] { (-halfWidth, -halfHeight), (halfWidth, -halfHeight), (halfWidth, halfHeight), (-halfWidth, halfHeight) })
        {
            var (rx, ry) = Rotate(lx, ly, box.Rotation);
            result.Add((box.CenterX + rx, box.CenterY + ry));
        }

        return result;
    }

    /// <summary>
    /// Changes the crop (in source pixels) and keeps the part of the picture that stays exactly where it was on the
    /// canvas. Items with a bounding box keep their box and OBS refits the picture inside it.
    /// </summary>
    public static ObsTransform WithCrop(ObsTransform t, int left, int top, int right, int bottom)
    {
        ArgumentNullException.ThrowIfNull(t);
        (left, right) = ClampCropPair(left, right, t.SourceWidth);
        (top, bottom) = ClampCropPair(top, bottom, t.SourceHeight);
        var cropped = t with { CropLeft = left, CropTop = top, CropRight = right, CropBottom = bottom };
        if (t.HasBounds || !TryGetBox(t, out var box)) return cropped;

        var scaleX = Math.Abs(t.ScaleX);
        var scaleY = Math.Abs(t.ScaleY);
        var dl = (left - t.CropLeft) * scaleX;
        var dr = (right - t.CropRight) * scaleX;
        var dt = (top - t.CropTop) * scaleY;
        var db = (bottom - t.CropBottom) * scaleY;
        if (t.ScaleX < 0) (dl, dr) = (dr, dl);
        if (t.ScaleY < 0) (dt, db) = (db, dt);
        var width = box.Width - dl - dr;
        var height = box.Height - dt - db;
        if (width <= 0 || height <= 0) return cropped;
        var (shiftX, shiftY) = Rotate((dl - dr) / 2, (dt - db) / 2, box.Rotation);
        var centerX = box.CenterX + shiftX;
        var centerY = box.CenterY + shiftY;
        return ApplyBox(cropped, new ObsBox(centerX - width / 2, centerY - height / 2, width, height, box.Rotation)) ?? cropped;
    }

    /// <summary>Crop as a whole-number percentage of the source size, for friendly sliders.</summary>
    public static int CropToPercent(int cropPixels, double sourceSize) =>
        sourceSize <= 0 ? 0 : (int)Math.Round(Math.Clamp(cropPixels / sourceSize * 100, 0, 100));

    public static int PercentToCrop(double percent, double sourceSize) =>
        sourceSize <= 0 ? 0 : (int)Math.Round(Math.Clamp(percent, 0, 100) / 100 * sourceSize);

    public static (double X, double Y) Rotate(double x, double y, double degrees)
    {
        if (degrees == 0) return (x, y);
        var radians = degrees * Math.PI / 180.0;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        return (x * cos - y * sin, x * sin + y * cos);
    }

    public static double NormalizeRotation(double degrees)
    {
        if (!double.IsFinite(degrees)) return 0;
        var value = degrees % 360;
        if (value < 0) value += 360;
        return Math.Abs(value - 360) < 1e-9 ? 0 : value;
    }

    private static ObsTransform Bounded(ObsTransform t, double x, double y, double width, double height, string boundsType, int boundsAlignment) => t with
    {
        PositionX = x,
        PositionY = y,
        Rotation = 0,
        ScaleX = t.ScaleX < 0 ? -1 : 1,
        ScaleY = t.ScaleY < 0 ? -1 : 1,
        Alignment = ObsAlignment.TopLeft,
        BoundsType = boundsType,
        BoundsAlignment = boundsAlignment,
        BoundsWidth = Math.Max(1, width),
        BoundsHeight = Math.Max(1, height),
        CropToBounds = t.CropToBounds is null ? null : string.Equals(boundsType, ObsTransform.BoundsScaleOuter, StringComparison.Ordinal),
    };

    private static ObsTransform Corner(ObsTransform t, double canvasWidth, double canvasHeight, double fraction, bool right, bool bottom)
    {
        var width = Math.Round(canvasWidth * fraction);
        var height = Math.Round(width * 9.0 / 16.0);
        var margin = Math.Round(canvasWidth * MarginFraction);
        var x = right ? canvasWidth - margin - width : margin;
        var y = bottom ? canvasHeight - margin - height : margin;
        var alignment = (right ? ObsAlignment.Right : ObsAlignment.Left) | (bottom ? ObsAlignment.Bottom : ObsAlignment.Top);
        return Bounded(t, x, y, width, height, ObsTransform.BoundsScaleInner, alignment);
    }

    private static ObsTransform Center(ObsTransform t, double canvasWidth, double canvasHeight)
    {
        if (!TryGetBox(t, out var box))
        {
            return t with { Alignment = ObsAlignment.Center, PositionX = canvasWidth / 2, PositionY = canvasHeight / 2 };
        }

        return Move(t, canvasWidth / 2 - box.CenterX, canvasHeight / 2 - box.CenterY);
    }

    private static ObsTransform KeepInsideTikTokZone(ObsTransform t, double canvasWidth, double canvasHeight)
    {
        var (zoneX, zoneWidth) = TikTokSafeZone(canvasWidth, canvasHeight);
        if (!TryGetBox(t, out var box))
        {
            return Bounded(t, zoneX, 0, zoneWidth, canvasHeight, ObsTransform.BoundsScaleInner, ObsAlignment.Center);
        }

        if (IsInsideTikTokZone(box, canvasWidth, canvasHeight)) return t;
        var shrink = Math.Min(1, Math.Min(zoneWidth / box.Width, canvasHeight / box.Height));
        var width = box.Width * shrink;
        var height = box.Height * shrink;
        var centerX = Math.Clamp(box.CenterX, zoneX + width / 2, zoneX + zoneWidth - width / 2);
        var centerY = Math.Clamp(box.CenterY, height / 2, canvasHeight - height / 2);
        return ApplyBox(t, new ObsBox(centerX - width / 2, centerY - height / 2, width, height, 0)) ?? t;
    }

    private static bool TryLocalSize(ObsTransform t, out double signedWidth, out double signedHeight)
    {
        if (t.HasBounds)
        {
            signedWidth = t.BoundsWidth;
            signedHeight = t.BoundsHeight;
            return signedWidth >= 1 && signedHeight >= 1;
        }

        var (croppedWidth, croppedHeight) = CroppedSourceSize(t);
        signedWidth = croppedWidth * t.ScaleX;
        signedHeight = croppedHeight * t.ScaleY;
        return Math.Abs(signedWidth) >= 0.5 && Math.Abs(signedHeight) >= 0.5;
    }

    private static (int A, int B) ClampCropPair(int a, int b, double size)
    {
        a = Math.Max(0, a);
        b = Math.Max(0, b);
        if (size <= 0) return (a, b);
        var max = Math.Max(0, (int)size - MinimumCroppedPixels);
        if (a + b <= max) return (a, b);
        var excess = a + b - max;
        var takeFromA = Math.Min(a, (excess + 1) / 2);
        a -= takeFromA;
        b = Math.Max(0, b - (excess - takeFromA));
        if (a + b > max) a = Math.Max(0, max - b);
        return (a, b);
    }

    private static double Finite(double value, double fallback) => double.IsFinite(value) ? value : fallback;
}
