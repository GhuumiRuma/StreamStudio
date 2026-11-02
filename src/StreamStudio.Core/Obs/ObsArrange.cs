namespace StreamStudio.Core.Obs;

/// <summary>An item's id with its (new) transform.</summary>
public sealed record ObsItemTransform(int Id, ObsTransform Transform);

/// <summary>Which edge or middle line to line items up on.</summary>
public enum ObsAlignEdge
{
    Left,
    CenterHorizontally,
    Right,
    Top,
    CenterVertically,
    Bottom,
}

/// <summary>Front-to-back moves for the selected items.</summary>
public enum ObsStackMove
{
    /// <summary>One step towards the front.</summary>
    Forward,

    /// <summary>One step towards the back.</summary>
    Backward,

    /// <summary>In front of everything (but under the alerts overlay, see <see cref="ObsArrange.Restack"/>).</summary>
    ToFront,

    /// <summary>Behind everything.</summary>
    ToBack,
}

/// <summary>
/// Arranging several items at once: lining up, spreading out evenly, centring and the front-to-back order. Works on
/// each item's upright outline (<see cref="ObsLayoutMath.AxisAlignedBounds"/>), so turned items line up by what shows.
/// Items without a size are left alone. Every method returns only the items that actually change.
/// </summary>
public static class ObsArrange
{
    private const double Epsilon = 1e-6;

    /// <summary>
    /// Lines items up on an edge or middle line: of the canvas for one item (or when <paramref name="toCanvas"/>),
    /// otherwise of the selection's outline (like design apps do).
    /// </summary>
    public static IReadOnlyList<ObsItemTransform> Align(IReadOnlyList<ObsItemTransform> items, ObsAlignEdge edge, double canvasWidth, double canvasHeight, bool toCanvas = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        var boxes = Outlines(items);
        if (boxes.Count == 0) return [];
        var reference = toCanvas || boxes.Count == 1 ? Canvas(canvasWidth, canvasHeight) : Union(boxes);
        var result = new List<ObsItemTransform>();
        foreach (var (item, outline) in boxes)
        {
            var dx = edge switch
            {
                ObsAlignEdge.Left => reference.Left - outline.Left,
                ObsAlignEdge.CenterHorizontally => (reference.Left + reference.Right) / 2 - (outline.Left + outline.Right) / 2,
                ObsAlignEdge.Right => reference.Right - outline.Right,
                _ => 0,
            };
            var dy = edge switch
            {
                ObsAlignEdge.Top => reference.Top - outline.Top,
                ObsAlignEdge.CenterVertically => (reference.Top + reference.Bottom) / 2 - (outline.Top + outline.Bottom) / 2,
                ObsAlignEdge.Bottom => reference.Bottom - outline.Bottom,
                _ => 0,
            };
            AddMove(result, item, dx, dy);
        }

        return result;
    }

    /// <summary>
    /// Spreads three or more items out with equal gaps between them, left to right (or top to bottom). The two
    /// outermost edges stay where they are.
    /// </summary>
    public static IReadOnlyList<ObsItemTransform> Distribute(IReadOnlyList<ObsItemTransform> items, bool horizontally)
    {
        ArgumentNullException.ThrowIfNull(items);
        var boxes = Outlines(items);
        if (boxes.Count < 3) return [];
        var ordered = boxes
            .OrderBy(b => horizontally ? b.Outline.Left + b.Outline.Right : b.Outline.Top + b.Outline.Bottom)
            .ThenBy(b => b.Item.Id)
            .ToList();
        var start = horizontally ? boxes.Min(b => b.Outline.Left) : boxes.Min(b => b.Outline.Top);
        var end = horizontally ? boxes.Max(b => b.Outline.Right) : boxes.Max(b => b.Outline.Bottom);
        var total = ordered.Sum(b => horizontally ? b.Outline.Right - b.Outline.Left : b.Outline.Bottom - b.Outline.Top);
        var gap = (end - start - total) / (ordered.Count - 1);
        var result = new List<ObsItemTransform>();
        var position = start;
        foreach (var (item, outline) in ordered)
        {
            var size = horizontally ? outline.Right - outline.Left : outline.Bottom - outline.Top;
            var delta = position - (horizontally ? outline.Left : outline.Top);
            AddMove(result, item, horizontally ? delta : 0, horizontally ? 0 : delta);
            position += size + gap;
        }

        return result;
    }

    /// <summary>Moves the items together so the group is centred on the canvas (sideways, up and down, or both).</summary>
    public static IReadOnlyList<ObsItemTransform> CenterOnCanvas(IReadOnlyList<ObsItemTransform> items, double canvasWidth, double canvasHeight, bool horizontally = true, bool vertically = true)
    {
        ArgumentNullException.ThrowIfNull(items);
        var boxes = Outlines(items);
        if (boxes.Count == 0) return [];
        var canvas = Canvas(canvasWidth, canvasHeight);
        var group = Union(boxes);
        var dx = horizontally ? (canvas.Left + canvas.Right) / 2 - (group.Left + group.Right) / 2 : 0;
        var dy = vertically ? (canvas.Top + canvas.Bottom) / 2 - (group.Top + group.Bottom) / 2 : 0;
        var result = new List<ObsItemTransform>();
        foreach (var (item, _) in boxes) AddMove(result, item, dx, dy);
        return result;
    }

    /// <summary>
    /// The new front-to-back order (bottom first, like scene item indexes) after moving the selected items. A block of
    /// selected items moves together and keeps its own order. <paramref name="stayOnTop"/> (the alerts overlay) acts as a
    /// ceiling for items under it: Forward and ToFront stop just below it, so alerts and stickers keep showing on top.
    /// Items already above it, and the overlay itself when selected, move freely.
    /// </summary>
    public static IReadOnlyList<int> Restack(IReadOnlyList<int> bottomFirst, IReadOnlyCollection<int> selected, ObsStackMove move, int? stayOnTop = null)
    {
        ArgumentNullException.ThrowIfNull(bottomFirst);
        ArgumentNullException.ThrowIfNull(selected);
        var chosen = selected.ToHashSet();
        var order = bottomFirst.ToList();
        var ceiling = stayOnTop is { } top && !chosen.Contains(top) ? top : (int?)null;
        switch (move)
        {
            case ObsStackMove.Forward:
                for (var i = order.Count - 2; i >= 0; i--)
                {
                    if (chosen.Contains(order[i]) && !chosen.Contains(order[i + 1]) && order[i + 1] != ceiling)
                    {
                        (order[i], order[i + 1]) = (order[i + 1], order[i]);
                    }
                }

                break;
            case ObsStackMove.Backward:
                for (var i = 1; i < order.Count; i++)
                {
                    if (chosen.Contains(order[i]) && !chosen.Contains(order[i - 1]))
                    {
                        (order[i], order[i - 1]) = (order[i - 1], order[i]);
                    }
                }

                break;
            case ObsStackMove.ToFront:
            {
                var ceilingIndex = ceiling is { } c ? order.IndexOf(c) : -1;
                var underCeiling = ceilingIndex < 0 ? new List<int>() : order.Take(ceilingIndex).Where(chosen.Contains).ToList();
                var aboveCeiling = order.Skip(ceilingIndex + 1).Where(chosen.Contains).ToList();
                order.RemoveAll(chosen.Contains);
                order.AddRange(aboveCeiling);
                if (underCeiling.Count > 0) order.InsertRange(order.IndexOf(ceiling!.Value), underCeiling);
                break;
            }

            case ObsStackMove.ToBack:
            {
                var moving = order.Where(chosen.Contains).ToList();
                order.RemoveAll(chosen.Contains);
                order.InsertRange(0, moving);
                break;
            }
        }

        return order;
    }

    /// <summary>
    /// The SetSceneItemIndex calls (item id, new index, bottom = 0) that turn <paramref name="currentBottomFirst"/> into
    /// <paramref name="targetBottomFirst"/>, in order. Each call moves one item, like libobs's
    /// obs_sceneitem_set_order_position. Ids missing from either list are ignored: the listed items take the listed
    /// items' places, and the others end up where they were. Uses the fewest calls (bringing one thing to the front is
    /// one call), because OBS sends the whole list again after each one.
    /// </summary>
    public static IReadOnlyList<(int Id, int Index)> IndexMoves(IReadOnlyList<int> currentBottomFirst, IReadOnlyList<int> targetBottomFirst)
    {
        ArgumentNullException.ThrowIfNull(currentBottomFirst);
        ArgumentNullException.ThrowIfNull(targetBottomFirst);
        var current = currentBottomFirst.Distinct().ToList();
        var present = current.ToHashSet();
        var target = targetBottomFirst.Where(present.Contains).Distinct().ToList();
        if (target.Count < 2) return [];

        var listed = target.ToHashSet();
        var wanted = new List<int>(current.Count);
        var next = 0;
        foreach (var id in current)
        {
            wanted.Add(listed.Contains(id) ? target[next++] : id);
        }

        var rank = new Dictionary<int, int>(wanted.Count);
        for (var i = 0; i < wanted.Count; i++) rank[wanted[i]] = i;

        // The longest run already in the right order stays put; each of the others moves once, to just above the item
        // that belongs below it (which is in its final place by then).
        var settled = LongestRising(current.Select(id => rank[id]).ToArray()).Select(i => current[i]).ToHashSet();
        var order = current.ToList();
        var moves = new List<(int Id, int Index)>();
        for (var place = 0; place < wanted.Count; place++)
        {
            var id = wanted[place];
            if (!settled.Add(id)) continue;
            order.Remove(id);
            var index = place == 0 ? 0 : order.IndexOf(wanted[place - 1]) + 1;
            order.Insert(index, id);
            moves.Add((id, index));
        }

        return moves;
    }

    /// <summary>The positions of a longest strictly rising run in <paramref name="values"/> (not necessarily next to each other).</summary>
    private static IEnumerable<int> LongestRising(IReadOnlyList<int> values)
    {
        var length = new int[values.Count];
        var previous = new int[values.Count];
        var best = -1;
        for (var i = 0; i < values.Count; i++)
        {
            length[i] = 1;
            previous[i] = -1;
            for (var j = 0; j < i; j++)
            {
                if (values[j] < values[i] && length[j] + 1 > length[i])
                {
                    length[i] = length[j] + 1;
                    previous[i] = j;
                }
            }

            if (best < 0 || length[i] > length[best]) best = i;
        }

        for (var i = best; i >= 0; i = previous[i])
        {
            yield return i;
        }
    }

    private static List<(ObsItemTransform Item, (double Left, double Top, double Right, double Bottom) Outline)> Outlines(IReadOnlyList<ObsItemTransform> items)
    {
        var result = new List<(ObsItemTransform, (double, double, double, double))>(items.Count);
        foreach (var item in items)
        {
            if (item?.Transform is { } transform && ObsLayoutMath.TryGetBox(transform, out var box))
            {
                result.Add((item, ObsLayoutMath.AxisAlignedBounds(box)));
            }
        }

        return result;
    }

    private static (double Left, double Top, double Right, double Bottom) Canvas(double canvasWidth, double canvasHeight) =>
        (0, 0, canvasWidth > 0 ? canvasWidth : 1920, canvasHeight > 0 ? canvasHeight : 1080);

    private static (double Left, double Top, double Right, double Bottom) Union(IEnumerable<(ObsItemTransform Item, (double Left, double Top, double Right, double Bottom) Outline)> boxes)
    {
        var list = boxes.Select(b => b.Outline).ToList();
        return (list.Min(o => o.Left), list.Min(o => o.Top), list.Max(o => o.Right), list.Max(o => o.Bottom));
    }

    private static void AddMove(List<ObsItemTransform> result, ObsItemTransform item, double dx, double dy)
    {
        if (Math.Abs(dx) < Epsilon && Math.Abs(dy) < Epsilon) return;
        result.Add(item with { Transform = ObsLayoutMath.Move(item.Transform, dx, dy) });
    }
}
