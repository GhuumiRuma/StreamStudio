using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Studio;

public sealed class StickerTriggerTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static StudioState State()
    {
        var state = StudioState.CreateDefault();
        state.Stickers.AddRange([new Sticker { Id = "a", Name = "Heart" }, new Sticker { Id = "b", Name = "Star" }, new Sticker { Id = "c", Name = "Cat" }]);
        state.StickerGroups.Add(new StickerGroup { Id = "g", Name = "Party", StickerIds = ["b", "c"], Exclusive = true });
        return state;
    }

    [Fact]
    public void Showing_a_trigger_shows_its_group_then_its_own_stickers()
    {
        var state = State();
        state.Stickers[0].Visible = true;

        StudioActions.ShowStickerTrigger(state, new StickerTrigger { GroupId = "g", StickerIds = ["a"] }, Now);

        Assert.All(state.Stickers, s => Assert.True(s.Visible));
        Assert.All(state.Stickers, s => Assert.Equal(Now, s.ShownAt));
    }

    [Fact]
    public void Clean_drops_unknown_stickers_and_groups_and_empties_to_null()
    {
        var stickers = new HashSet<string> { "a" };
        var groups = new HashSet<string>();

        var kept = StickerTrigger.Clean(new StickerTrigger { StickerIds = ["a", "a", "gone"], GroupId = "gone", HideAfterSeconds = 99999 }, stickers, groups);

        Assert.Equal(["a"], kept!.StickerIds);
        Assert.Null(kept.GroupId);
        Assert.Equal(StickerTrigger.MaxHideAfterSeconds, kept.HideAfterSeconds);
        Assert.Null(StickerTrigger.Clean(new StickerTrigger { StickerIds = ["gone"] }, stickers, groups));
    }

    [Fact]
    public void Summary_lists_direct_and_group_triggers()
    {
        var state = State();
        state.Goals.Add(new Goal { Title = "Followers", CelebrationStickers = new StickerTrigger { StickerIds = ["b"] } });
        state.Alerts.Rules.Add(new AlertRule { Kind = AlertKind.Raid, Stickers = new StickerTrigger { GroupId = "g" } });
        state.Alerts.Rules.Add(new AlertRule { Kind = AlertKind.Follow, Stickers = new StickerTrigger { StickerIds = ["a"] } });

        Assert.Equal(["Alert: Raid", "Goal reached: Followers"], StickerTriggerSummary.For(state, "b").Order());
        Assert.Equal(["Alert: Follow"], StickerTriggerSummary.For(state, "a"));
    }
}
