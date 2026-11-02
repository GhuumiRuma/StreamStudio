namespace StreamStudio.Core.Obs;

/// <summary>
/// Maths for the TikTok (vertical) picture the built-in engine draws next to the normal one. Its canvas is always
/// 1080x1920 (the Light quality just sends it smaller), so an arrangement never changes with the quality setting.
/// </summary>
public static class ObsVerticalLayout
{
    public const int CanvasWidth = 1080;
    public const int CanvasHeight = 1920;

    /// <summary>Streamlabs' dual-output vertical canvas is 720x1280: its positions are scaled by this to fit ours.</summary>
    public const double StreamlabsScale = CanvasWidth / 720.0;

    /// <summary>
    /// The factor between the normal canvas and the vertical one when nothing has been arranged: the relay's centre crop
    /// (scale until it covers 1080x1920, then crop the middle), so a 1080p picture is scaled by 1920/1080.
    /// </summary>
    public static double CropFactor(double canvasWidth, double canvasHeight)
    {
        var (w, h) = Canvas(canvasWidth, canvasHeight);
        return Math.Max(CanvasWidth / w, CanvasHeight / h);
    }

    /// <summary>
    /// Where an item shows on the TikTok picture when it hasn't been arranged there: exactly where the relay's centre
    /// crop shows it today, so turning on the vertical layout changes nothing until she moves something.
    /// </summary>
    public static ObsTransform FromLandscape(ObsTransform t, double canvasWidth, double canvasHeight)
    {
        ArgumentNullException.ThrowIfNull(t);
        var (w, h) = Canvas(canvasWidth, canvasHeight);
        var factor = CropFactor(w, h);
        var offsetX = (w - CanvasWidth / factor) / 2;
        var offsetY = (h - CanvasHeight / factor) / 2;
        return Scale(t with { PositionX = t.PositionX - offsetX, PositionY = t.PositionY - offsetY }, factor);
    }

    /// <summary>The same arrangement on a canvas <paramref name="factor"/> times bigger (e.g. Streamlabs' 720x1280 to 1080x1920).</summary>
    public static ObsTransform Scale(ObsTransform t, double factor)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (!double.IsFinite(factor) || factor <= 0) return t;
        return t with
        {
            PositionX = t.PositionX * factor,
            PositionY = t.PositionY * factor,
            ScaleX = t.ScaleX * factor,
            ScaleY = t.ScaleY * factor,
            BoundsWidth = t.BoundsWidth * factor,
            BoundsHeight = t.BoundsHeight * factor,
        };
    }

    /// <summary>True when any part of the item shows on the TikTok picture.</summary>
    public static bool IsOnCanvas(ObsTransform t)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (!ObsLayoutMath.TryGetBox(t, out var box)) return false;
        var (left, top, right, bottom) = ObsLayoutMath.AxisAlignedBounds(box);
        return right > 0 && bottom > 0 && left < CanvasWidth && top < CanvasHeight;
    }

    private static (double Width, double Height) Canvas(double canvasWidth, double canvasHeight) =>
        (canvasWidth > 0 ? canvasWidth : 1920, canvasHeight > 0 ? canvasHeight : 1080);
}
