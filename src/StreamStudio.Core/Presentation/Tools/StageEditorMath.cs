using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Presentation.Tools;

/// <summary>Pure geometry and small editing helpers used by the stage editor and tools pages.</summary>
public static class StageEditorMath
{
    public const double MinimumSize = 24;
    public const double MinimumVisible = 40;
    public const double SnapThresholdStagePixelsAtOneToOne = 8;

    public static LayoutBox KeepVisible(LayoutBox box, double minimumVisible = MinimumVisible)
    {
        ArgumentNullException.ThrowIfNull(box);
        var result = box.Clone();
        result.Width = Math.Max(MinimumSize, result.Width);
        result.Height = Math.Max(MinimumSize, result.Height);
        var visibleX = Math.Min(minimumVisible, result.Width);
        var visibleY = Math.Min(minimumVisible, result.Height);
        result.X = Math.Clamp(result.X, -result.Width + visibleX, Stage.Width - visibleX);
        result.Y = Math.Clamp(result.Y, -result.Height + visibleY, Stage.Height - visibleY);
        return result;
    }

    public static LayoutBox Nudge(LayoutBox box, double dx, double dy) => KeepVisible(Copy(box, x: box.X + dx, y: box.Y + dy));

    /// <summary>Stage pixels the editor's name chip needs above a box (about 30 screen pixels at the usual editor size).</summary>
    public const double LabelBandHeight = 70;

    /// <summary>
    /// The editor shows an item's name chip just above its box. Returns false when the stage edge or another item is in
    /// that space, so the chip can go somewhere else instead of covering its neighbour.
    /// </summary>
    public static bool LabelFitsAbove(LayoutBox box, IEnumerable<LayoutBox> others)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(others);
        return box.Y >= LabelBandHeight && BandIsFree(AboveBand(box), box, others, []);
    }

    /// <summary>
    /// Chooses where each item's name chip goes, in order: above the box, else below it, else inside it. A chip never
    /// covers another item or a chip placed earlier, so names stay readable without hiding what they label.
    /// </summary>
    public static IReadOnlyList<StageLabelPlacement> PlaceLabels(IReadOnlyList<LayoutBox> boxes)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        var chips = new List<LayoutBox>();
        var result = new StageLabelPlacement[boxes.Count];
        for (var i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            var above = AboveBand(box);
            var below = BelowBand(box);
            if (box.Y >= LabelBandHeight && BandIsFree(above, box, boxes, chips))
            {
                result[i] = StageLabelPlacement.Above;
                chips.Add(above);
            }
            else if (box.Y + box.Height + LabelBandHeight <= Stage.Height && BandIsFree(below, box, boxes, chips))
            {
                result[i] = StageLabelPlacement.Below;
                chips.Add(below);
            }
            else
            {
                result[i] = StageLabelPlacement.Inside;
            }
        }

        return result;
    }

    private static LayoutBox AboveBand(LayoutBox box) => new() { X = box.X, Y = box.Y - LabelBandHeight, Width = Math.Max(box.Width, 240), Height = LabelBandHeight };

    private static LayoutBox BelowBand(LayoutBox box) => new() { X = box.X, Y = box.Y + box.Height, Width = Math.Max(box.Width, 240), Height = LabelBandHeight };

    private static bool BandIsFree(LayoutBox band, LayoutBox owner, IEnumerable<LayoutBox> others, IEnumerable<LayoutBox> chips) =>
        !others.Any(other => !ReferenceEquals(other, owner) && other.Overlaps(band)) && !chips.Any(chip => chip.Overlaps(band));

    public static LayoutBox Rotate(LayoutBox box, double rotation, bool snap)
    {
        var value = snap ? Math.Round(rotation / 15.0) * 15.0 : rotation;
        value %= 360;
        if (value < -180) value += 360;
        if (value > 180) value -= 360;
        return Copy(box, rotation: value);
    }

    public static LayoutBox Resize(LayoutBox start, string handle, double dx, double dy, bool keepAspect)
    {
        ArgumentNullException.ThrowIfNull(start);
        var sx = handle.Contains('e', StringComparison.Ordinal) ? 1 : handle.Contains('w', StringComparison.Ordinal) ? -1 : 0;
        var sy = handle.Contains('s', StringComparison.Ordinal) ? 1 : handle.Contains('n', StringComparison.Ordinal) ? -1 : 0;
        var radians = start.Rotation * Math.PI / 180.0;
        var localDx = Math.Cos(radians) * dx + Math.Sin(radians) * dy;
        var localDy = -Math.Sin(radians) * dx + Math.Cos(radians) * dy;
        var width = sx == 0 ? start.Width : Math.Max(MinimumSize, start.Width + sx * localDx);
        var height = sy == 0 ? start.Height : Math.Max(MinimumSize, start.Height + sy * localDy);
        if (keepAspect && start.Width > 0 && start.Height > 0)
        {
            var aspect = start.Width / start.Height;
            if (sx != 0 && sy != 0)
            {
                if (Math.Abs(localDx) > Math.Abs(localDy)) height = width / aspect;
                else width = height * aspect;
            }
            else if (sx != 0)
            {
                height = width / aspect;
            }
            else if (sy != 0)
            {
                width = height * aspect;
            }
        }

        var oldCentre = (X: start.X + start.Width / 2.0, Y: start.Y + start.Height / 2.0);
        var oldAnchor = Rotate((sx == 0 ? 0 : -sx * start.Width / 2.0, sy == 0 ? 0 : -sy * start.Height / 2.0), radians);
        var anchor = (X: oldCentre.X + oldAnchor.X, Y: oldCentre.Y + oldAnchor.Y);
        var newAnchor = Rotate((sx == 0 ? 0 : -sx * width / 2.0, sy == 0 ? 0 : -sy * height / 2.0), radians);
        var centre = (X: anchor.X - newAnchor.X, Y: anchor.Y - newAnchor.Y);
        return KeepVisible(new LayoutBox { X = centre.X - width / 2.0, Y = centre.Y - height / 2.0, Width = width, Height = height, Rotation = start.Rotation, Z = start.Z });
    }

    public static SnapResult Snap(LayoutBox moving, IEnumerable<StageItem> others, bool includeSafeZone, double scale, bool disabled)
    {
        ArgumentNullException.ThrowIfNull(moving);
        if (disabled) return new SnapResult(moving.Clone(), []);
        var threshold = SnapThresholdStagePixelsAtOneToOne / Math.Max(0.05, scale);
        var xGuides = new List<double> { 0, Stage.Width / 2, Stage.Width };
        var yGuides = new List<double> { 0, Stage.Height / 2, Stage.Height };
        if (includeSafeZone)
        {
            xGuides.Add(Stage.VerticalSafeLeft);
            xGuides.Add(Stage.VerticalSafeLeft + Stage.VerticalSafeWidth / 2);
            xGuides.Add(Stage.VerticalSafeRight);
        }

        foreach (var item in others)
        {
            var b = item.Box;
            xGuides.AddRange([b.X, b.X + b.Width / 2, b.X + b.Width]);
            yGuides.AddRange([b.Y, b.Y + b.Height / 2, b.Y + b.Height]);
        }

        var result = moving.Clone();
        var lines = new List<SnapGuide>();
        var candidatesX = new[] { (Value: moving.X, Offset: 0.0), (Value: moving.X + moving.Width / 2, Offset: moving.Width / 2), (Value: moving.X + moving.Width, Offset: moving.Width) };
        var candidatesY = new[] { (Value: moving.Y, Offset: 0.0), (Value: moving.Y + moving.Height / 2, Offset: moving.Height / 2), (Value: moving.Y + moving.Height, Offset: moving.Height) };
        if (Nearest(candidatesX, xGuides, threshold) is { } sx)
        {
            result.X += sx.Guide - sx.Value;
            lines.Add(new SnapGuide(true, sx.Guide));
        }
        if (Nearest(candidatesY, yGuides, threshold) is { } sy)
        {
            result.Y += sy.Guide - sy.Value;
            lines.Add(new SnapGuide(false, sy.Guide));
        }

        return new SnapResult(KeepVisible(result), lines);
    }

    public static LayoutBox StickerBoxForNaturalSize(int? naturalWidth, int? naturalHeight, int z)
    {
        var width = Math.Max(1, naturalWidth ?? 400);
        var height = Math.Max(1, naturalHeight ?? 400);
        var scale = Math.Min(400.0 / width, 400.0 / height);
        scale = Math.Min(1, scale);
        var box = LayoutBox.CenteredInSafeZone(Math.Max(MinimumSize, width * scale), Math.Max(MinimumSize, height * scale));
        box.Z = z;
        return StagePlacement.Clamp(box);
    }

    public static string DisplayNameFromFile(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name)) return "New item";
        var chars = name.Replace('_', ' ').Replace('-', ' ').Trim().ToCharArray();
        var text = string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(text) ? "New item" : char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>Whether the studio still uses this media file anywhere, alerts included. It goes by the same list the start-up cleanup keeps (<see cref="MediaReferences"/>), so pages ask it before they delete a file straight away.</summary>
    public static bool IsMediaReferenced(StudioState state, string? mediaId)
    {
        if (string.IsNullOrWhiteSpace(mediaId)) return false;
        return MediaReferences.ReferencedIds(state).Contains(mediaId, StringComparer.Ordinal);
    }

    private static LayoutBox Copy(LayoutBox source, double? x = null, double? y = null, double? rotation = null) => new()
    {
        X = x ?? source.X,
        Y = y ?? source.Y,
        Width = source.Width,
        Height = source.Height,
        Rotation = rotation ?? source.Rotation,
        Z = source.Z,
    };

    private static (double X, double Y) Rotate((double X, double Y) point, double radians) =>
        (Math.Cos(radians) * point.X - Math.Sin(radians) * point.Y, Math.Sin(radians) * point.X + Math.Cos(radians) * point.Y);

    private static (double Value, double Guide)? Nearest(IEnumerable<(double Value, double Offset)> values, IEnumerable<double> guides, double threshold)
    {
        (double Value, double Guide)? best = null;
        var distance = double.MaxValue;
        foreach (var value in values)
        {
            foreach (var guide in guides)
            {
                var d = Math.Abs(value.Value - guide);
                if (d <= threshold && d < distance)
                {
                    distance = d;
                    best = (value.Value, guide);
                }
            }
        }
        return best;
    }
}

public sealed record SnapGuide(bool Vertical, double Position);

public sealed record SnapResult(LayoutBox Box, IReadOnlyList<SnapGuide> Guides);

/// <summary>Where the stage editor draws an item's name chip.</summary>
public enum StageLabelPlacement
{
    Above,
    Below,
    Inside,
}
