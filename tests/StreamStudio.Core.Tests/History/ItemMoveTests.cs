using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.History;

public sealed class ItemMoveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-move-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Move_SwapsWithTheNeighbourAndStopsAtTheEnds()
    {
        var list = new List<string> { "a", "b", "c" };
        Assert.True(ListMoves.Move(list, x => x == "b", 1));
        Assert.Equal(["a", "c", "b"], list);
        Assert.False(ListMoves.Move(list, x => x == "b", 1));
        Assert.False(ListMoves.Move(list, x => x == "a", -1));
        Assert.False(ListMoves.Move(list, x => x == "zzz", 1));
        Assert.True(ListMoves.CanMove(list, x => x == "a", 1));
        Assert.False(ListMoves.CanMove(list, x => x == "b", 1));
    }

    [Fact]
    public void MovingAGoal_IsOneEntry_AndUndoPutsTheOrderBack()
    {
        var time = new FakeTimeProvider();
        var history = new UndoHistory(time, NullLogger<UndoHistory>.Instance, null);
        var studio = new StudioService(AppPaths.ForRoot(_root), time, NullLogger<StudioService>.Instance, history);
        studio.Update(StudioAreas.Goals, s => { s.Goals.Add(new Goal { Id = "g1", Title = "One" }); s.Goals.Add(new Goal { Id = "g2", Title = "Two" }); });

        studio.Update(StudioAreas.Goals, s => ListMoves.Move(s.Goals, g => g.Id == "g1", 1), HistoryWords.Moved("One", false));

        Assert.Equal(["g2", "g1"], studio.Current.Goals.Select(g => g.Id));
        Assert.Equal("Moved “One” down", history.NextUndo?.Description);
        Assert.Single(history.UndoItems);
        history.UndoAsync().GetAwaiter().GetResult();
        Assert.Equal(["g1", "g2"], studio.Current.Goals.Select(g => g.Id));
    }
}
