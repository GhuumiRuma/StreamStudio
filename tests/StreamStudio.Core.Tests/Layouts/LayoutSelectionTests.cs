using StreamStudio.Core.Layouts;

namespace StreamStudio.Core.Tests.Layouts;

public sealed class LayoutSelectionTests
{
    [Fact]
    public void NoneIsEmptyAndHasNoMainItem()
    {
        Assert.True(LayoutSelection.None.IsEmpty);
        Assert.Equal(0, LayoutSelection.None.Count);
        Assert.Null(LayoutSelection.None.Primary);
        Assert.Null(LayoutSelection.None.Single);
        Assert.Same(LayoutSelection.None, LayoutSelection.One(null));
        Assert.Same(LayoutSelection.None, LayoutSelection.Of([]));
    }

    [Fact]
    public void TheLastPickIsTheMainOne()
    {
        var selection = LayoutSelection.One(4).Add(7).Add(2);

        Assert.Equal([4, 7, 2], selection.Ids);
        Assert.Equal(2, selection.Primary);
        Assert.Null(selection.Single);
        Assert.Equal(7, selection.Add(7).Primary);
        Assert.Equal(3, selection.Add(7).Count);
    }

    [Fact]
    public void ToggleAddsOrRemoves()
    {
        var selection = LayoutSelection.One(1).Toggle(2);
        Assert.Equal([1, 2], selection.Ids);

        selection = selection.Toggle(1);
        Assert.Equal([2], selection.Ids);
        Assert.Equal(2, selection.Single);

        Assert.True(selection.Toggle(2).IsEmpty);
    }

    [Fact]
    public void OfKeepsTheLastPositionOfRepeatedIds()
    {
        Assert.Equal([2, 1], LayoutSelection.Of([1, 2, 1]).Ids);
    }

    [Fact]
    public void PruneDropsMissingItemsAndKeepsTheSameInstanceWhenNothingChanged()
    {
        var selection = LayoutSelection.Of([1, 2, 3]);

        Assert.Same(selection, selection.Prune([1, 2, 3, 4]));
        Assert.Equal([1, 3], selection.Prune([1, 3]).Ids);
        Assert.True(selection.Prune([9]).IsEmpty);
    }

    [Fact]
    public void EqualityComparesIdsInOrder()
    {
        Assert.Equal(LayoutSelection.Of([1, 2]), LayoutSelection.One(1).Add(2));
        Assert.True(LayoutSelection.Of([1, 2]) == LayoutSelection.Of([1, 2]));
        Assert.True(LayoutSelection.Of([1, 2]) != LayoutSelection.Of([2, 1]));
        Assert.Equal(LayoutSelection.Of([1, 2]).GetHashCode(), LayoutSelection.Of([1, 2]).GetHashCode());
        Assert.False(LayoutSelection.None.Equals(null));
    }
}
