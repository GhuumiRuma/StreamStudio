using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Layouts;

/// <summary>What putting a saved layout back changes: new transforms, and a new stacking order (bottom first) or null.</summary>
public sealed record SavedLayoutChanges(IReadOnlyList<ObsItemTransform> Transforms, IReadOnlyList<int>? BottomFirstOrder, int Matched)
{
    public bool IsEmpty => Transforms.Count == 0 && BottomFirstOrder is null;
}

/// <summary>Saving and putting back "My layouts". Pure maths: no OBS, no files.</summary>
public static class SavedLayoutMath
{
    public const int MaxNameLength = 60;
    public const int MaxItems = 200;
    public const string DefaultName = "My layout";

    /// <summary>
    /// Saves where <paramref name="itemsTopFirst"/> sit (top of the stack first). Sounds and things with no picture
    /// size yet are left out. Null when nothing could be saved.
    /// </summary>
    public static SavedLayout? Capture(string? name, IEnumerable<ObsSceneItem> itemsTopFirst, double canvasWidth, double canvasHeight, DateTimeOffset savedAt)
    {
        ArgumentNullException.ThrowIfNull(itemsTopFirst);
        var entries = itemsTopFirst.Where(i => !IsSound(i.Kind)).Select(Describe).OfType<SavedLayoutItem>().Take(MaxItems).ToList();
        if (entries.Count == 0) return null;
        return new SavedLayout
        {
            Name = CleanName(name),
            CanvasWidth = canvasWidth > 0 ? canvasWidth : 1920,
            CanvasHeight = canvasHeight > 0 ? canvasHeight : 1080,
            SavedAt = savedAt,
            Items = entries,
        };
    }

    /// <summary>
    /// Puts a saved layout back in a scene. A one-item layout goes on the selected items; otherwise each saved item
    /// finds the scene item with the same name, then one of the same kind. Locked items stay as they are. Matched items
    /// also take the saved stacking order among themselves, using the places in the stack they already have.
    /// </summary>
    public static SavedLayoutChanges Apply(
        SavedLayout layout,
        IReadOnlyList<ObsSceneItem> sceneTopFirst,
        IReadOnlyCollection<int> selectedIds,
        double canvasWidth,
        double canvasHeight,
        bool boxFlipStaysInPlace)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(sceneTopFirst);
        ArgumentNullException.ThrowIfNull(selectedIds);
        var w = canvasWidth > 0 ? canvasWidth : 1920;
        var h = canvasHeight > 0 ? canvasHeight : 1080;
        var scaleX = layout.CanvasWidth > 0 ? w / layout.CanvasWidth : 1;
        var scaleY = layout.CanvasHeight > 0 ? h / layout.CanvasHeight : 1;
        var pairs = Match(layout, sceneTopFirst, selectedIds);

        var transforms = new List<ObsItemTransform>();
        foreach (var (entry, item, _) in pairs)
        {
            if (item.Locked) continue;
            var next = Place(item.Transform, entry, scaleX, scaleY, boxFlipStaysInPlace);
            if (next != item.Transform) transforms.Add(new ObsItemTransform(item.Id, next));
        }

        return new SavedLayoutChanges(transforms, Restack(pairs, sceneTopFirst), pairs.Count);
    }

    /// <summary>The item's transform for a saved entry, with the box scaled from the saved canvas to this one.</summary>
    public static ObsTransform Place(ObsTransform t, SavedLayoutItem entry, double scaleX, double scaleY, bool boxFlipStaysInPlace)
    {
        ArgumentNullException.ThrowIfNull(t);
        ArgumentNullException.ThrowIfNull(entry);
        var box = new ObsBox(
            Finite(entry.X) * scaleX,
            Finite(entry.Y) * scaleY,
            Math.Max(ObsLayoutMath.MinimumSize, Finite(entry.Width) * scaleX),
            Math.Max(ObsLayoutMath.MinimumSize, Finite(entry.Height) * scaleY),
            Finite(entry.Rotation));

        var next = t with { ScaleX = 1, ScaleY = 1 };
        if (t.SourceWidth >= 1 && t.SourceHeight >= 1)
        {
            var (left, right) = CropPair(entry.CropLeft, entry.CropRight, t.SourceWidth);
            var (top, bottom) = CropPair(entry.CropTop, entry.CropBottom, t.SourceHeight);
            next = next with { CropLeft = left, CropRight = right, CropTop = top, CropBottom = bottom };
        }

        var fit = entry.Fit;
        var (croppedWidth, croppedHeight) = ObsLayoutMath.CroppedSourceSize(next);
        if (fit == ObsFitMode.Other || (fit == ObsFitMode.Free && (croppedWidth <= 0 || croppedHeight <= 0)))
        {
            // No picture size yet (a camera that's off): a box keeps the spot, like the quick layouts do.
            fit = ObsFitMode.Fit;
        }

        next = fit == ObsFitMode.Free
            ? next with
            {
                BoundsType = ObsTransform.BoundsNone,
                BoundsWidth = 0,
                BoundsHeight = 0,
                BoundsAlignment = ObsAlignment.Center,
                CropToBounds = t.CropToBounds is null ? null : false,
            }
            : next with
            {
                BoundsType = fit switch
                {
                    ObsFitMode.Fill => ObsTransform.BoundsScaleOuter,
                    ObsFitMode.Stretch => ObsTransform.BoundsStretch,
                    _ => ObsTransform.BoundsScaleInner,
                },
                BoundsAlignment = CleanAlignment(entry.BoxAlignment),
                CropToBounds = t.CropToBounds is null ? null : fit == ObsFitMode.Fill,
            };
        next = ObsLayoutMath.ApplyBoxKeepingFill(next, box) ?? next;
        if (entry.FlipHorizontally) next = ObsLayoutMath.Flip(next, horizontal: true, boxFlipStaysInPlace);
        if (entry.FlipVertically) next = ObsLayoutMath.Flip(next, horizontal: false, boxFlipStaysInPlace);
        return next;
    }

    /// <summary>Trims and shortens a layout name; an empty one becomes <see cref="DefaultName"/>.</summary>
    public static string CleanName(string? name)
    {
        var clean = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > MaxNameLength) clean = clean[..MaxNameLength].TrimEnd();
        return clean.Length == 0 ? DefaultName : clean;
    }

    public static bool IsSound(ObsSourceKind kind) => kind is ObsSourceKind.Microphone or ObsSourceKind.DesktopAudio or ObsSourceKind.AppAudio;

    /// <summary>Only the left/right/top/bottom flags; left with right (or top with bottom) means centred on that axis.</summary>
    public static int CleanAlignment(int alignment)
    {
        var clean = alignment & (ObsAlignment.Left | ObsAlignment.Right | ObsAlignment.Top | ObsAlignment.Bottom);
        if ((clean & (ObsAlignment.Left | ObsAlignment.Right)) == (ObsAlignment.Left | ObsAlignment.Right)) clean &= ~(ObsAlignment.Left | ObsAlignment.Right);
        if ((clean & (ObsAlignment.Top | ObsAlignment.Bottom)) == (ObsAlignment.Top | ObsAlignment.Bottom)) clean &= ~(ObsAlignment.Top | ObsAlignment.Bottom);
        return clean;
    }

    private static SavedLayoutItem? Describe(ObsSceneItem item)
    {
        var t = item.Transform;
        var fit = ObsLayoutMath.FitModeOf(t);
        if (fit == ObsFitMode.Other)
        {
            if (ObsLayoutMath.ToFreeSize(t) is { } free)
            {
                t = free;
                fit = ObsFitMode.Free;
            }
            else
            {
                fit = ObsFitMode.Fit;
            }
        }

        if (!ObsLayoutMath.TryGetBox(t, out var box)) return null;

        // On OBS without "crop to bounding box" Stream Studio trims a filled picture itself; that trim is redone on apply.
        var ownTrim = fit == ObsFitMode.Fill && t.CropToBounds is null;
        return new SavedLayoutItem
        {
            SourceName = item.SourceName,
            Kind = item.Kind,
            X = box.X,
            Y = box.Y,
            Width = box.Width,
            Height = box.Height,
            Rotation = box.Rotation,
            FlipHorizontally = t.ScaleX < 0,
            FlipVertically = t.ScaleY < 0,
            Fit = fit,
            BoxAlignment = fit == ObsFitMode.Free ? ObsAlignment.Center : t.BoundsAlignment,
            CropLeft = ownTrim ? 0 : Fraction(t.CropLeft, t.SourceWidth),
            CropTop = ownTrim ? 0 : Fraction(t.CropTop, t.SourceHeight),
            CropRight = ownTrim ? 0 : Fraction(t.CropRight, t.SourceWidth),
            CropBottom = ownTrim ? 0 : Fraction(t.CropBottom, t.SourceHeight),
        };
    }

    private static List<(SavedLayoutItem Entry, ObsSceneItem Item, int EntryIndex)> Match(
        SavedLayout layout,
        IReadOnlyList<ObsSceneItem> sceneTopFirst,
        IReadOnlyCollection<int> selectedIds)
    {
        var pairs = new List<(SavedLayoutItem, ObsSceneItem, int)>();
        var candidates = sceneTopFirst.Where(i => !IsSound(i.Kind)).ToList();
        if (layout.Items.Count == 1 && selectedIds.Count > 0)
        {
            pairs.AddRange(candidates.Where(i => selectedIds.Contains(i.Id)).Select(i => (layout.Items[0], i, 0)));
            return pairs;
        }

        var waiting = new List<(SavedLayoutItem Entry, int Index)>();
        for (var index = 0; index < layout.Items.Count; index++)
        {
            var entry = layout.Items[index];
            var match = candidates.FirstOrDefault(i => string.Equals(i.SourceName, entry.SourceName, StringComparison.Ordinal));
            if (match is null)
            {
                waiting.Add((entry, index));
                continue;
            }

            candidates.Remove(match);
            pairs.Add((entry, match, index));
        }

        foreach (var (entry, index) in waiting)
        {
            var match = candidates.FirstOrDefault(i => i.Kind == entry.Kind);
            if (match is null) continue;
            candidates.Remove(match);
            pairs.Add((entry, match, index));
        }

        return pairs;
    }

    private static IReadOnlyList<int>? Restack(List<(SavedLayoutItem Entry, ObsSceneItem Item, int EntryIndex)> pairs, IReadOnlyList<ObsSceneItem> sceneTopFirst)
    {
        var bottomFirst = sceneTopFirst.Select(i => i.Id).Reverse().ToList();
        var movable = pairs.Where(p => !p.Item.Locked).ToList();
        if (movable.Count < 2) return null;

        var slots = movable.Select(p => bottomFirst.IndexOf(p.Item.Id)).Order().ToList();
        var wanted = movable
            .OrderByDescending(p => p.EntryIndex)
            .ThenBy(p => bottomFirst.IndexOf(p.Item.Id))
            .Select(p => p.Item.Id)
            .ToList();
        var target = bottomFirst.ToList();
        for (var k = 0; k < slots.Count; k++) target[slots[k]] = wanted[k];
        return target.SequenceEqual(bottomFirst) ? null : target;
    }

    private static (int Start, int End) CropPair(double start, double end, double size)
    {
        var a = (int)Math.Round(Math.Clamp(Finite(start), 0, 1) * size);
        var b = (int)Math.Round(Math.Clamp(Finite(end), 0, 1) * size);
        var excess = a + b - Math.Max(0, (int)Math.Floor(size) - ObsLayoutMath.MinimumCroppedPixels);
        if (excess > 0)
        {
            var fromStart = (int)Math.Ceiling(excess * (a / (double)(a + b)));
            a = Math.Max(0, a - fromStart);
            b = Math.Max(0, b - (excess - fromStart));
        }

        return (a, b);
    }

    private static double Fraction(int pixels, double size) => size >= 1 ? Math.Clamp(pixels / size, 0, 1) : 0;

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;
}
