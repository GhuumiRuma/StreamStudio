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

    private static void Delete(StudioState state, string stickerId, string groupId)
    {
        state.Stickers.RemoveAll(s => s.Id == stickerId);
        state.StickerGroups.RemoveAll(g => g.Id == groupId);
        var stickers = state.Stickers.Select(s => s.Id).ToHashSet();
        var groups = state.StickerGroups.Select(g => g.Id).ToHashSet();
        foreach (var goal in state.Goals) goal.CelebrationStickers = StickerTrigger.Clean(goal.CelebrationStickers, stickers, groups);
        foreach (var rule in state.Alerts.Rules) rule.Stickers = StickerTrigger.Clean(rule.Stickers, stickers, groups);
    }

    [Fact]
    public void Restoring_a_deleted_sticker_puts_it_back_on_triggers_without_duplicating_or_overwriting()
    {
        var state = State();
        var goal = new Goal { Title = "G", CelebrationStickers = new StickerTrigger { StickerIds = ["a"], HideAfterSeconds = 5 } };
        state.Goals.Add(goal);
        state.Alerts.Rules.Add(new AlertRule { Kind = AlertKind.Follow, Stickers = new StickerTrigger { StickerIds = ["a", "c"] } });
        var refs = StickerTriggerReferences.ForSticker(state, "a");
        Delete(state, "a", "none");
        Assert.Null(goal.CelebrationStickers);
        goal.CelebrationStickers = new StickerTrigger { StickerIds = ["c"] };
        state.Stickers.Add(new Sticker { Id = "a" });

        refs.Restore(state);
        refs.Restore(state);

        Assert.Equal(["c", "a"], goal.CelebrationStickers.StickerIds);
        Assert.Equal(["c", "a"], state.Alerts.Rules.Single(r => r.Kind == AlertKind.Follow).Stickers!.StickerIds.Order().Reverse());
        Assert.Equal(2, refs.Count);
    }

    [Fact]
    public void Restoring_a_deleted_group_recreates_triggers_and_keeps_a_newer_group()
    {
        var state = State();
        var goal = new Goal { Title = "G", CelebrationStickers = new StickerTrigger { GroupId = "g", HideAfterSeconds = 7 } };
        var rule = new AlertRule { Kind = AlertKind.Raid, Stickers = new StickerTrigger { GroupId = "g", StickerIds = ["a"] } };
        state.Goals.Add(goal);
        state.Alerts.Rules.Add(rule);
        var refs = StickerTriggerReferences.ForGroup(state, "g");
        Delete(state, "none", "g");
        rule.Stickers!.GroupId = "other";
        state.StickerGroups.Add(new StickerGroup { Id = "g", Name = "Party" });

        refs.Restore(state);

        Assert.Equal("g", goal.CelebrationStickers!.GroupId);
        Assert.Equal(7, goal.CelebrationStickers.HideAfterSeconds);
        Assert.Equal("other", rule.Stickers.GroupId);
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
