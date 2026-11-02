using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsArrangeTests
{
    [Fact]
    public void OneItemLinesUpWithTheCanvas()
    {
        var item = Item(1, 100, 100, 200, 100);

        Assert.Equal(1720, Box(Assert.Single(ObsArrange.Align([item], ObsAlignEdge.Right, 1920, 1080))).X, 6);
        Assert.Equal(860, Box(Assert.Single(ObsArrange.Align([item], ObsAlignEdge.CenterHorizontally, 1920, 1080))).X, 6);
        Assert.Equal(980, Box(Assert.Single(ObsArrange.Align([item], ObsAlignEdge.Bottom, 1920, 1080))).Y, 6);
        Assert.Equal(0, Box(Assert.Single(ObsArrange.Align([item], ObsAlignEdge.Left, 0, 0))).X, 6);
    }

    [Fact]
    public void SeveralItemsLineUpWithTheSelectionAndOnlyChangedOnesComeBack()
    {
        var items = new[] { Item(1, 100, 100, 200, 100), Item(2, 400, 300, 100, 100), Item(3, 50, 500, 300, 50) };

        var left = ObsArrange.Align(items, ObsAlignEdge.Left, 1920, 1080);
        Assert.Equal([1, 2], left.Select(i => i.Id));
        Assert.All(left, i => Assert.Equal(50, Box(i).X, 6));

        var middle = ObsArrange.Align(items, ObsAlignEdge.CenterVertically, 1920, 1080);
        Assert.All(middle, i => Assert.Equal(325, Box(i).CenterY, 6));

        var toCanvas = ObsArrange.Align(items, ObsAlignEdge.Top, 1920, 1080, toCanvas: true);
        Assert.All(toCanvas, i => Assert.Equal(0, Box(i).Y, 6));
    }

    [Fact]
    public void TurnedItemsLineUpByWhatShows()
    {
        var turned = new ObsItemTransform(1, ObsLayoutMath.ApplyBox(Plain(400, 100), new ObsBox(500, 500, 400, 100, 90))!);
        var straight = Item(2, 100, 100, 100, 100);

        var result = ObsArrange.Align([turned, straight], ObsAlignEdge.Top, 1920, 1080);

        var moved = Assert.Single(result, i => i.Id == 1);
        Assert.True(ObsLayoutMath.TryGetBox(moved.Transform, out var box));
        Assert.Equal(100, ObsLayoutMath.AxisAlignedBounds(box).Top, 6);
    }

    [Fact]
    public void DistributeLeavesEqualGapsAndKeepsTheOuterEdges()
    {
        var items = new[] { Item(1, 0, 0, 100, 50), Item(2, 130, 0, 200, 50), Item(3, 900, 0, 100, 50), Item(4, 600, 0, 100, 50) };

        var result = ObsArrange.Distribute(items, horizontally: true).ToDictionary(i => i.Id);
        var boxes = items.Select(i => result.TryGetValue(i.Id, out var moved) ? Box(moved) : Box(i)).OrderBy(b => b.X).ToList();

        Assert.Equal(0, boxes[0].X, 6);
        Assert.Equal(1000, boxes[^1].X + boxes[^1].Width, 6);
        var gaps = boxes.Zip(boxes.Skip(1), (a, b) => b.X - (a.X + a.Width)).ToList();
        Assert.All(gaps, g => Assert.Equal(gaps[0], g, 6));
        Assert.Equal(500 / 3.0, gaps[0], 6);
        Assert.Empty(ObsArrange.Distribute(items.Take(2).ToList(), horizontally: true));
    }

    [Fact]
    public void CenterMovesTheGroupAsAWhole()
    {
        var items = new[] { Item(1, 0, 0, 100, 100), Item(2, 300, 200, 100, 100) };

        var result = ObsArrange.CenterOnCanvas(items, 1920, 1080);

        Assert.Equal(2, result.Count);
        Assert.Equal(760, Box(result[0]).X, 6);
        Assert.Equal(390, Box(result[0]).Y, 6);
        Assert.Equal(1060, Box(result[1]).X, 6);
        var sideways = ObsArrange.CenterOnCanvas(items, 1920, 1080, vertically: false);
        Assert.Equal(0, Box(sideways[0]).Y, 6);
    }

    [Theory]
    [InlineData(ObsStackMove.Forward, new[] { 1, 2, 3, 4, 5 }, new[] { 2 }, new[] { 1, 3, 2, 4, 5 })]
    [InlineData(ObsStackMove.Forward, new[] { 1, 2, 3, 4, 5 }, new[] { 2, 3 }, new[] { 1, 4, 2, 3, 5 })]
    [InlineData(ObsStackMove.Forward, new[] { 1, 2, 3, 4, 5 }, new[] { 4 }, new[] { 1, 2, 3, 4, 5 })]
    [InlineData(ObsStackMove.Forward, new[] { 1, 2, 3, 4, 5 }, new[] { 5 }, new[] { 1, 2, 3, 4, 5 })]
    [InlineData(ObsStackMove.Backward, new[] { 1, 2, 3, 4, 5 }, new[] { 3, 4 }, new[] { 1, 3, 4, 2, 5 })]
    [InlineData(ObsStackMove.Backward, new[] { 1, 2, 3, 4, 5 }, new[] { 1 }, new[] { 1, 2, 3, 4, 5 })]
    [InlineData(ObsStackMove.ToFront, new[] { 1, 2, 3, 4, 5 }, new[] { 1, 3 }, new[] { 2, 4, 1, 3, 5 })]
    [InlineData(ObsStackMove.ToFront, new[] { 1, 2, 5, 3, 4 }, new[] { 1, 4 }, new[] { 2, 1, 5, 3, 4 })]
    [InlineData(ObsStackMove.ToFront, new[] { 1, 2, 3, 4, 5 }, new[] { 5, 2 }, new[] { 1, 3, 4, 2, 5 })]
    [InlineData(ObsStackMove.ToBack, new[] { 1, 2, 3, 4, 5 }, new[] { 4, 2 }, new[] { 2, 4, 1, 3, 5 })]
    public void RestackKeepsTheAlertsOverlayOnTop(ObsStackMove move, int[] bottomFirst, int[] selected, int[] expected)
    {
        Assert.Equal(expected, ObsArrange.Restack(bottomFirst, selected, move, stayOnTop: 5));
    }

    [Fact]
    public void RestackWithoutAnOverlayGoesAllTheWay()
    {
        Assert.Equal([2, 3, 4, 5, 1], ObsArrange.Restack([1, 2, 3, 4, 5], [1], ObsStackMove.ToFront));
        Assert.Equal([1, 2, 3, 5, 4], ObsArrange.Restack([1, 2, 3, 4, 5], [4], ObsStackMove.Forward));
    }

    [Fact]
    public void IndexMovesReachAnyOrderLikeObsDoes()
    {
        var random = new Random(5);
        for (var round = 0; round < 300; round++)
        {
            var count = random.Next(1, 9);
            var current = Enumerable.Range(1, count).OrderBy(_ => random.Next()).ToList();
            var target = current.OrderBy(_ => random.Next()).ToList();

            var moves = ObsArrange.IndexMoves(current, target);

            var simulated = current.ToList();
            foreach (var (id, index) in moves)
            {
                simulated.Remove(id);
                simulated.Insert(Math.Min(index, simulated.Count), id);
            }

            Assert.Equal(target, simulated);
            Assert.True(moves.Count < Math.Max(1, count));
        }
    }

    [Fact]
    public void IndexMovesLeaveItemsOutsideTheTargetWhereTheyAre()
    {
        var moves = ObsArrange.IndexMoves([9, 1, 2, 3], [3, 1, 2]);

        var simulated = new List<int> { 9, 1, 2, 3 };
        foreach (var (id, index) in moves)
        {
            simulated.Remove(id);
            simulated.Insert(index, id);
        }

        Assert.Equal([9, 3, 1, 2], simulated);
        Assert.Empty(ObsArrange.IndexMoves([1, 2, 3], [1, 2, 3]));
    }

    [Fact]
    public void IndexMovesUseTheFewestCalls()
    {
        // OBS sends the whole list again after each call, so bringing one thing to the front is one call, not ten.
        var scene = Enumerable.Range(1, 11).ToList();
        var toFront = scene.Where(id => id != 1).Append(1).ToList();
        Assert.Equal([(1, 10)], ObsArrange.IndexMoves(scene, toFront));

        var toBack = scene.Where(id => id != 11).Prepend(11).ToList();
        Assert.Equal([(11, 0)], ObsArrange.IndexMoves(scene, toBack));

        Assert.Equal(2, ObsArrange.IndexMoves([1, 2, 3], [3, 2, 1]).Count);

        var random = new Random(7);
        for (var round = 0; round < 200; round++)
        {
            var count = random.Next(2, 10);
            var current = Enumerable.Range(1, count).ToList();
            var target = current.OrderBy(_ => random.Next()).ToList();
            Assert.Equal(count - LongestRisingLength(target), ObsArrange.IndexMoves(current, target).Count);
        }
    }

    private static int LongestRisingLength(IReadOnlyList<int> values)
    {
        var best = new int[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            best[i] = 1 + Enumerable.Range(0, i).Where(j => values[j] < values[i]).Select(j => best[j]).DefaultIfEmpty(0).Max();
        }

        return best.DefaultIfEmpty(0).Max();
    }

    private static ObsTransform Plain(double width, double height) => ObsTransform.Identity with { SourceWidth = width, SourceHeight = height };

    private static ObsItemTransform Item(int id, double x, double y, double width, double height) =>
        new(id, ObsLayoutMath.ApplyBox(Plain(width, height), new ObsBox(x, y, width, height, 0))!);

    private static ObsBox Box(ObsItemTransform item)
    {
        Assert.True(ObsLayoutMath.TryGetBox(item.Transform, out var box));
        return box;
    }
}
