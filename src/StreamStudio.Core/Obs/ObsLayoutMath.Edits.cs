namespace StreamStudio.Core.Obs;

/// <summary>How a picture sits in its box, in plain words (OBS calls these bounding box types).</summary>
public enum ObsFitMode
{
    /// <summary>No box: the picture is simply made bigger or smaller (OBS "No bounds").</summary>
    Free,

    /// <summary>All of the picture shows inside the box (OBS "Scale to inner bounds").</summary>
    Fit,

    /// <summary>The picture fills the box and the edges that spill over are trimmed (OBS "Scale to outer bounds" + "Crop to bounding box").</summary>
    Fill,

    /// <summary>The picture is stretched to the box's shape (OBS "Stretch to bounds").</summary>
    Stretch,

    /// <summary>One of OBS's other box types (scale to width or height, maximum size only). Left as it is.</summary>
    Other,
}

/// <summary>How far each side of an item's box can be pulled out before the whole picture shows (canvas pixels, as drawn).</summary>
public readonly record struct ObsCropRoom(double Left, double Top, double Right, double Bottom);

/// <summary>Single-item edits for the arrange editor: flip, turn, fit/fill/stretch and reset.</summary>
public static partial class ObsLayoutMath
{
    /// <summary>
    /// True when two transforms put the picture in the same place, allowing for the rounding OBS does when it stores
    /// them (floats). The picture's own size isn't compared: it isn't something an edit sets.
    /// </summary>
    public static bool SamePlace(ObsTransform? a, ObsTransform? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        static bool Near(double x, double y, double tolerance) => Math.Abs(x - y) <= tolerance;
        var boundsA = string.IsNullOrEmpty(a.BoundsType) ? ObsTransform.BoundsNone : a.BoundsType;
        var boundsB = string.IsNullOrEmpty(b.BoundsType) ? ObsTransform.BoundsNone : b.BoundsType;
        return Near(a.PositionX, b.PositionX, 0.01)
            && Near(a.PositionY, b.PositionY, 0.01)
            && SameAngle(a.Rotation, b.Rotation)
            && Near(a.ScaleX, b.ScaleX, 1e-5)
            && Near(a.ScaleY, b.ScaleY, 1e-5)
            && a.Alignment == b.Alignment
            && string.Equals(boundsA, boundsB, StringComparison.Ordinal)
            && (!a.HasBounds || (a.BoundsAlignment == b.BoundsAlignment && Near(a.BoundsWidth, b.BoundsWidth, 0.01) && Near(a.BoundsHeight, b.BoundsHeight, 0.01)))
            && a.CropLeft == b.CropLeft
            && a.CropTop == b.CropTop
            && a.CropRight == b.CropRight
            && a.CropBottom == b.CropBottom
            && (a.CropToBounds ?? false) == (b.CropToBounds ?? false);
    }

    private static bool SameAngle(double a, double b)
    {
        var difference = Math.Abs(NormalizeRotation(a) - NormalizeRotation(b));
        return Math.Min(difference, 360 - difference) <= 0.01;
    }

    public static ObsFitMode FitModeOf(ObsTransform t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return t.BoundsType switch
        {
            null or "" or ObsTransform.BoundsNone => ObsFitMode.Free,
            ObsTransform.BoundsScaleInner => ObsFitMode.Fit,
            ObsTransform.BoundsScaleOuter => ObsFitMode.Fill,
            ObsTransform.BoundsStretch => ObsFitMode.Stretch,
            _ => ObsFitMode.Other,
        };
    }

    public static bool IsFlippedHorizontally(ObsTransform t) => t?.ScaleX < 0;

    public static bool IsFlippedVertically(ObsTransform t) => t?.ScaleY < 0;

    /// <summary>
    /// Mirrors the item and keeps its box where it is. <paramref name="boxFlipStaysInPlace"/> is false for OBS 29 and
    /// older: they draw a flipped picture outside its box (and can't flip a stretched one), so a boxed item is first
    /// turned into a plain scaled picture that looks exactly the same, and that is flipped.
    /// </summary>
    public static ObsTransform Flip(ObsTransform t, bool horizontal, bool boxFlipStaysInPlace = true)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (t.HasBounds)
        {
            if (boxFlipStaysInPlace || ToFreeSize(t) is not { } free) return Mirror(t, horizontal);
            t = free;
        }

        if (!TryGetBox(t, out var box)) return Mirror(t, horizontal);
        var mirrored = Mirror(t, horizontal);
        return ApplyBox(mirrored, box) ?? mirrored;
    }

    /// <summary>Turns the item by <paramref name="degrees"/> around its centre.</summary>
    public static ObsTransform RotateBy(ObsTransform t, double degrees)
    {
        ArgumentNullException.ThrowIfNull(t);
        return SetRotation(t, t.Rotation + Finite(degrees, 0));
    }

    /// <summary>Sets the item's turn (degrees clockwise) and keeps its centre where it is.</summary>
    public static ObsTransform SetRotation(ObsTransform t, double degrees)
    {
        ArgumentNullException.ThrowIfNull(t);
        var rotation = NormalizeRotation(degrees);
        if (!TryGetBox(t, out var box)) return t with { Rotation = rotation };
        return ApplyBox(t, box with { Rotation = rotation }) ?? t with { Rotation = rotation };
    }

    /// <summary>
    /// Fit, fill or stretch the picture in its current box (the box stays put). Items without a box get one the size
    /// of their picture, or of the whole canvas when they have no picture yet. <see cref="ObsFitMode.Free"/> removes
    /// the box and keeps the picture exactly where it shows.
    /// </summary>
    public static ObsTransform WithFitMode(ObsTransform t, ObsFitMode mode, double canvasWidth, double canvasHeight)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (mode == ObsFitMode.Other) return t;
        if (mode == ObsFitMode.Free) return ToFreeSize(t) ?? t;
        var w = canvasWidth > 0 ? canvasWidth : 1920;
        var h = canvasHeight > 0 ? canvasHeight : 1080;
        var box = TryGetBox(t, out var current) ? current : new ObsBox(0, 0, w, h, 0);
        var next = t with
        {
            BoundsType = mode switch
            {
                ObsFitMode.Fit => ObsTransform.BoundsScaleInner,
                ObsFitMode.Fill => ObsTransform.BoundsScaleOuter,
                _ => ObsTransform.BoundsStretch,
            },
            BoundsAlignment = t.HasBounds ? t.BoundsAlignment : ObsAlignment.Center,
            ScaleX = t.ScaleX < 0 ? -1 : 1,
            ScaleY = t.ScaleY < 0 ? -1 : 1,
            CropToBounds = t.CropToBounds is null ? null : mode == ObsFitMode.Fill,
        };
        next = ApplyBox(next, box) ?? next;
        return RetrimFill(next);
    }

    /// <summary>
    /// <see cref="ApplyBox"/> for the editor: also keeps a filled picture trimmed to its box on engines that can't crop
    /// to the box themselves (see <see cref="RetrimFill"/>).
    /// </summary>
    public static ObsTransform? ApplyBoxKeepingFill(ObsTransform t, ObsBox box)
    {
        ArgumentNullException.ThrowIfNull(t);
        return ApplyBox(t, box) is { } next ? RetrimFill(next) : null;
    }

    /// <summary>
    /// For OBS without "crop to bounding box" (obs-websocket before 5.5): a filled picture is trimmed with the item's own
    /// crop instead. The biggest part of the picture with the box's shape is kept, centred where the visible part is now.
    /// Anything else is returned unchanged.
    /// </summary>
    public static ObsTransform RetrimFill(ObsTransform t)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (t.CropToBounds is not null || FitModeOf(t) != ObsFitMode.Fill) return t;
        var sourceWidth = t.SourceWidth;
        var sourceHeight = t.SourceHeight;
        if (sourceWidth < 1 || sourceHeight < 1 || t.BoundsWidth < 1 || t.BoundsHeight < 1) return t;

        var scaleRatio = t.ScaleX != 0 && t.ScaleY != 0 ? Math.Abs(t.ScaleY / t.ScaleX) : 1;
        var aspect = t.BoundsWidth / t.BoundsHeight * scaleRatio;
        var (croppedWidth, croppedHeight) = CroppedSourceSize(t);
        var centerX = croppedWidth > 0 ? t.CropLeft + croppedWidth / 2 : sourceWidth / 2;
        var centerY = croppedHeight > 0 ? t.CropTop + croppedHeight / 2 : sourceHeight / 2;
        var width = sourceWidth;
        var height = sourceWidth / aspect;
        if (height > sourceHeight)
        {
            height = sourceHeight;
            width = sourceHeight * aspect;
        }

        var left = Math.Clamp(centerX - width / 2, 0, sourceWidth - width);
        var top = Math.Clamp(centerY - height / 2, 0, sourceHeight - height);
        var cropLeft = (int)Math.Round(left);
        var cropTop = (int)Math.Round(top);
        var cropRight = Math.Max(0, (int)Math.Round(sourceWidth - left - width));
        var cropBottom = Math.Max(0, (int)Math.Round(sourceHeight - top - height));
        return t with { CropLeft = cropLeft, CropTop = cropTop, CropRight = cropRight, CropBottom = cropBottom };
    }

    /// <summary>
    /// Like OBS's Reset Transform: its own size at the top-left, no turn, flip, box or crop. Items with no picture yet
    /// are fitted to the canvas instead, so they don't vanish.
    /// </summary>
    public static ObsTransform Reset(ObsTransform t, double canvasWidth, double canvasHeight)
    {
        ArgumentNullException.ThrowIfNull(t);
        var reset = t with
        {
            PositionX = 0,
            PositionY = 0,
            Rotation = 0,
            ScaleX = 1,
            ScaleY = 1,
            Alignment = ObsAlignment.TopLeft,
            BoundsType = ObsTransform.BoundsNone,
            BoundsAlignment = ObsAlignment.Center,
            BoundsWidth = 0,
            BoundsHeight = 0,
            CropLeft = 0,
            CropTop = 0,
            CropRight = 0,
            CropBottom = 0,
            CropToBounds = t.CropToBounds is null ? null : false,
        };
        return reset.SourceWidth >= 1 && reset.SourceHeight >= 1 ? reset : ApplyPreset(reset, ObsLayoutPreset.Fit, canvasWidth, canvasHeight);
    }

    /// <summary>
    /// Alt+drag on a handle: trims (or brings back) the picture on the sides that handle touches, by how much the box
    /// changed size (canvas pixels, box-local; smaller trims more). The rest of the picture stays exactly where it is,
    /// and the far side never moves. Null for boxed items (the picture is fitted inside the box, so there's nothing to
    /// trim by dragging) and items without a known size.
    /// </summary>
    public static ObsTransform? CropByHandle(ObsTransform t, string handle, double widthChange, double heightChange)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (t.HasBounds || string.IsNullOrEmpty(handle) || t.SourceWidth < 1 || t.SourceHeight < 1) return null;
        if (Math.Abs(t.ScaleX) < 1e-9 || Math.Abs(t.ScaleY) < 1e-9 || !TryGetBox(t, out _)) return null;

        double left = 0, top = 0, right = 0, bottom = 0;
        var trimWidth = -Finite(widthChange, 0);
        var trimHeight = -Finite(heightChange, 0);
        if (handle.Contains('w', StringComparison.Ordinal)) left = trimWidth;
        else if (handle.Contains('e', StringComparison.Ordinal)) right = trimWidth;
        if (handle.Contains('n', StringComparison.Ordinal)) top = trimHeight;
        else if (handle.Contains('s', StringComparison.Ordinal)) bottom = trimHeight;

        // Crop is in the source's own pixels, and a flipped picture's left edge is drawn on the right.
        if (t.ScaleX < 0) (left, right) = (right, left);
        if (t.ScaleY < 0) (top, bottom) = (bottom, top);
        var scaleX = Math.Abs(t.ScaleX);
        var scaleY = Math.Abs(t.ScaleY);
        var cropLeft = TrimSide(t.CropLeft, left / scaleX, t.CropRight, t.SourceWidth);
        var cropRight = TrimSide(t.CropRight, right / scaleX, cropLeft, t.SourceWidth);
        var cropTop = TrimSide(t.CropTop, top / scaleY, t.CropBottom, t.SourceHeight);
        var cropBottom = TrimSide(t.CropBottom, bottom / scaleY, cropTop, t.SourceHeight);
        if (cropLeft == t.CropLeft && cropRight == t.CropRight && cropTop == t.CropTop && cropBottom == t.CropBottom) return t;
        return WithCrop(t, cropLeft, cropTop, cropRight, cropBottom);
    }

    /// <summary>
    /// How far each side of the item's box (box-local, as drawn) can be pulled out with Alt+drag before the whole picture
    /// shows again, in canvas pixels. Null for boxed items, which can't be cropped by dragging.
    /// </summary>
    public static ObsCropRoom? CropRoom(ObsTransform t)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (t.HasBounds || t.SourceWidth < 1 || t.SourceHeight < 1 || !TryGetBox(t, out _)) return null;
        var scaleX = Math.Abs(t.ScaleX);
        var scaleY = Math.Abs(t.ScaleY);
        var (left, right) = t.ScaleX < 0 ? (t.CropRight, t.CropLeft) : (t.CropLeft, t.CropRight);
        var (top, bottom) = t.ScaleY < 0 ? (t.CropBottom, t.CropTop) : (t.CropTop, t.CropBottom);
        return new ObsCropRoom(left * scaleX, top * scaleY, right * scaleX, bottom * scaleY);
    }

    private static int TrimSide(int current, double change, int opposite, double sourceSize)
    {
        if (Math.Abs(change) < 1e-9) return current;
        var most = Math.Max(0, (int)sourceSize - MinimumCroppedPixels - opposite);
        return Math.Clamp((int)Math.Round(current + change), 0, Math.Max(current, most));
    }

    /// <summary>
    /// Where the picture itself shows: inside its box for boxed items (a fitted picture can leave empty bars; a filled
    /// one is trimmed when <see cref="ObsTransform.CropToBounds"/> is on), else the same as <see cref="TryGetBox"/>.
    /// </summary>
    public static bool TryGetPictureBox(ObsTransform t, out ObsBox picture)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (!TryGetBox(t, out var box))
        {
            picture = default;
            return false;
        }

        if (!t.HasBounds || !TryContentRect(t, out _, out _, out var left, out var top, out var width, out var height))
        {
            picture = box;
            return true;
        }

        if (t.CropToBounds == true)
        {
            (left, width) = Intersect(left, width, t.BoundsWidth);
            (top, height) = Intersect(top, height, t.BoundsHeight);
        }

        picture = SubBox(box, t.BoundsWidth, t.BoundsHeight, left, top, width, height);
        return true;
    }

    /// <summary>
    /// The same picture without a box: a plain scaled item exactly where the boxed picture shows (anything trimmed by
    /// "crop to bounding box" becomes the item's own crop). Null when the picture's size isn't known yet.
    /// </summary>
    public static ObsTransform? ToFreeSize(ObsTransform t)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (!t.HasBounds) return t;
        if (!TryGetBox(t, out var box) || !TryContentRect(t, out var scaleX, out var scaleY, out var left, out var top, out var width, out var height)) return null;

        int cropLeft = t.CropLeft, cropTop = t.CropTop, cropRight = t.CropRight, cropBottom = t.CropBottom;
        if (t.CropToBounds == true)
        {
            var overLeft = Math.Max(0, -left);
            var overRight = Math.Max(0, left + width - t.BoundsWidth);
            var overTop = Math.Max(0, -top);
            var overBottom = Math.Max(0, top + height - t.BoundsHeight);
            if (overLeft + overRight + overTop + overBottom > 0.01)
            {
                // Crop is in the source's own pixels, and a flipped picture's left edge is drawn on the right.
                var (sourceLeft, sourceRight) = scaleX < 0 ? (overRight, overLeft) : (overLeft, overRight);
                var (sourceTop, sourceBottom) = scaleY < 0 ? (overBottom, overTop) : (overTop, overBottom);
                cropLeft += (int)Math.Round(sourceLeft / Math.Abs(scaleX));
                cropRight += (int)Math.Round(sourceRight / Math.Abs(scaleX));
                cropTop += (int)Math.Round(sourceTop / Math.Abs(scaleY));
                cropBottom += (int)Math.Round(sourceBottom / Math.Abs(scaleY));
                (left, width) = Intersect(left, width, t.BoundsWidth);
                (top, height) = Intersect(top, height, t.BoundsHeight);
            }
        }

        var free = t with
        {
            BoundsType = ObsTransform.BoundsNone,
            BoundsWidth = 0,
            BoundsHeight = 0,
            ScaleX = scaleX,
            ScaleY = scaleY,
            CropLeft = cropLeft,
            CropTop = cropTop,
            CropRight = cropRight,
            CropBottom = cropBottom,
            CropToBounds = t.CropToBounds is null ? null : false,
        };
        return ApplyBox(free, SubBox(box, t.BoundsWidth, t.BoundsHeight, left, top, width, height));
    }

    /// <summary>
    /// The picture's rectangle inside its box (box-local pixels, may spill outside) and the signed scale libobs draws
    /// it with, mirroring libobs's calculate_bounds_data. False without a box or a known picture size.
    /// </summary>
    private static bool TryContentRect(ObsTransform t, out double scaleX, out double scaleY, out double left, out double top, out double width, out double height)
    {
        var (croppedWidth, croppedHeight) = CroppedSourceSize(t);
        scaleX = t.ScaleX < 0 ? -Math.Max(Math.Abs(t.ScaleX), 1e-9) : Math.Max(Math.Abs(t.ScaleX), 1e-9);
        scaleY = t.ScaleY < 0 ? -Math.Max(Math.Abs(t.ScaleY), 1e-9) : Math.Max(Math.Abs(t.ScaleY), 1e-9);
        left = top = width = height = 0;
        if (!t.HasBounds || croppedWidth < 1 || croppedHeight < 1 || t.BoundsWidth < 1 || t.BoundsHeight < 1) return false;

        var boundsWidth = t.BoundsWidth;
        var boundsHeight = t.BoundsHeight;
        var naturalWidth = croppedWidth * Math.Abs(scaleX);
        var naturalHeight = croppedHeight * Math.Abs(scaleY);
        var type = t.BoundsType;
        if (type == ObsTransform.BoundsMaxOnly && (naturalWidth > boundsWidth || naturalHeight > boundsHeight)) type = ObsTransform.BoundsScaleInner;
        switch (type)
        {
            case ObsTransform.BoundsScaleInner:
            case ObsTransform.BoundsScaleOuter:
                var useWidth = boundsWidth / boundsHeight < naturalWidth / naturalHeight;
                if (t.BoundsType == ObsTransform.BoundsScaleOuter) useWidth = !useWidth;
                var mul = useWidth ? boundsWidth / naturalWidth : boundsHeight / naturalHeight;
                scaleX *= mul;
                scaleY *= mul;
                break;
            case ObsTransform.BoundsScaleToWidth:
                scaleX *= boundsWidth / naturalWidth;
                scaleY *= boundsWidth / naturalWidth;
                break;
            case ObsTransform.BoundsScaleToHeight:
                scaleX *= boundsHeight / naturalHeight;
                scaleY *= boundsHeight / naturalHeight;
                break;
            case ObsTransform.BoundsStretch:
                scaleX = Math.CopySign(boundsWidth / croppedWidth, scaleX);
                scaleY = Math.CopySign(boundsHeight / croppedHeight, scaleY);
                break;
        }

        width = croppedWidth * Math.Abs(scaleX);
        height = croppedHeight * Math.Abs(scaleY);
        left = AlignX(t.BoundsAlignment) * (boundsWidth - width);
        top = AlignY(t.BoundsAlignment) * (boundsHeight - height);
        return true;
    }

    /// <summary>A rectangle given in a box's own (unrotated, top-left origin) pixels, as a canvas box with the same turn.</summary>
    private static ObsBox SubBox(ObsBox box, double boxWidth, double boxHeight, double left, double top, double width, double height)
    {
        var (offsetX, offsetY) = Rotate(left + width / 2 - boxWidth / 2, top + height / 2 - boxHeight / 2, box.Rotation);
        return new ObsBox(box.CenterX + offsetX - width / 2, box.CenterY + offsetY - height / 2, width, height, box.Rotation);
    }

    private static (double Start, double Length) Intersect(double start, double length, double limit)
    {
        var from = Math.Max(0, start);
        var to = Math.Min(limit, start + length);
        return to > from ? (from, to - from) : (start, length);
    }

    private static ObsTransform Mirror(ObsTransform t, bool horizontal) =>
        horizontal ? t with { ScaleX = -t.ScaleX } : t with { ScaleY = -t.ScaleY };
}
