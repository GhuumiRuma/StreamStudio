using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Presentation.Tools;

/// <summary>Quick positions for the "Position" menu. The SafeZone* positions centre the item in the vertical safe zone.</summary>
public enum StagePosition
{
    TopLeft,
    TopCenter,
    TopRight,
    MiddleLeft,
    Center,
    MiddleRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
    SafeZoneTop,
    SafeZoneCenter,
    SafeZoneBottom,
}

public static class StagePlacement
{
    public const double DefaultMargin = 40;

    /// <summary>A copy of <paramref name="box"/> moved to a preset position. Size, rotation and Z are unchanged.</summary>
    public static LayoutBox Place(LayoutBox box, StagePosition position, double margin = DefaultMargin)
    {
        ArgumentNullException.ThrowIfNull(box);
        var result = box.Clone();
        var left = margin;
        var centerX = (Stage.Width - box.Width) / 2.0;
        var right = Stage.Width - box.Width - margin;
        var top = margin;
        var middle = (Stage.Height - box.Height) / 2.0;
        var bottom = Stage.Height - box.Height - margin;
        var safeX = Stage.VerticalSafeLeft + (Stage.VerticalSafeWidth - box.Width) / 2.0;

        (result.X, result.Y) = position switch
        {
            StagePosition.TopLeft => (left, top),
            StagePosition.TopCenter => (centerX, top),
            StagePosition.TopRight => (right, top),
            StagePosition.MiddleLeft => (left, middle),
            StagePosition.Center => (centerX, middle),
            StagePosition.MiddleRight => (right, middle),
            StagePosition.BottomLeft => (left, bottom),
            StagePosition.BottomCenter => (centerX, bottom),
            StagePosition.BottomRight => (right, bottom),
            StagePosition.SafeZoneTop => (safeX, top),
            StagePosition.SafeZoneCenter => (safeX, middle),
            StagePosition.SafeZoneBottom => (safeX, bottom),
            _ => (box.X, box.Y),
        };
        return result;
    }

    /// <summary>The preset position <paramref name="box"/> is sitting at (within a pixel), or null when it was moved by hand. The first match wins.</summary>
    public static StagePosition? CurrentPosition(LayoutBox? box)
    {
        if (box is null) return null;
        foreach (var position in Enum.GetValues<StagePosition>())
        {
            var placed = Place(box, position);
            if (Math.Abs(placed.X - box.X) < 1 && Math.Abs(placed.Y - box.Y) < 1) return position;
        }

        return null;
    }

    /// <summary>A copy of <paramref name="box"/> kept on the stage: shrunk (keeping its aspect ratio) if it is bigger than the stage, then moved inside. Rotation is ignored.</summary>
    public static LayoutBox Clamp(LayoutBox box)
    {
        ArgumentNullException.ThrowIfNull(box);
        var result = box.Clone();
        result.Width = Math.Max(1, result.Width);
        result.Height = Math.Max(1, result.Height);
        var scale = Math.Min(1, Math.Min(Stage.Width / result.Width, Stage.Height / result.Height));
        if (scale < 1)
        {
            result.Width *= scale;
            result.Height *= scale;
        }

        result.X = Math.Clamp(result.X, 0, Stage.Width - result.Width);
        result.Y = Math.Clamp(result.Y, 0, Stage.Height - result.Height);
        return result;
    }
}
