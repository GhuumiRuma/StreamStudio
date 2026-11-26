using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Changes;

namespace StreamStudio.Core.Tests.History;

public sealed class RecentLineTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_row_names_the_change_its_area_and_how_long_ago_without_repeating_the_action()
    {
        var item = new HistoryItem(Guid.NewGuid(), "Moved “Sub goal” up", "goals", Now.AddMinutes(-2), null);
        Assert.Equal("Moved “Sub goal” up · Goals · 2 min ago", HistoryWords.RecentLine(item, Now));
        Assert.StartsWith("Undo up to here: ", HistoryWords.RecentAccessibleName(item, Now));
    }

    [Fact]
    public void A_greyed_row_says_why()
    {
        var item = new HistoryItem(Guid.NewGuid(), "Moved a source", "layout", Now.AddSeconds(-5), "It's from before a reconnect.");
        Assert.Equal("Moved a source · Layout · just now: can't undo. It's from before a reconnect.", HistoryWords.RecentLine(item, Now));
    }
}