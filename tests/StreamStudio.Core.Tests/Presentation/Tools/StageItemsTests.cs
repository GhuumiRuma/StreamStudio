using StreamStudio.Core.Presentation.Tools;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Presentation.Tools;

public sealed class StageItemsTests
{
    private static StudioState Sample()
    {
        var state = new StudioState();
        state.Stickers.Add(new Sticker { Id = "s1", Name = "Cat", Box = new LayoutBox { Z = 2 }, Visible = true, LockAspect = true });
        state.Stickers.Add(new Sticker { Id = "s2", Name = "  ", Box = new LayoutBox { Z = 0 } });
        state.Goals.Add(new Goal { Id = "g1", Title = "Followers", Box = new LayoutBox { Z = 1 }, Visible = true });
        state.Timers.Add(new StreamTimer { Id = "t1", Name = "Break", Box = new LayoutBox { Z = 0 } });
        state.Texts.Add(new TextItem { Id = "x1", Name = "Ticker", Box = new LayoutBox { Z = 3 } });
        return state;
    }

    [Fact]
    public void FromStudioOrdersByZThenKindThenListAndAddsChatOnlyWhenEnabled()
    {
        var state = Sample();
        var items = StageItems.FromStudio(state);
        Assert.Equal(["s2", "t1", "g1", "s1", "x1"], items.Select(i => i.Id));
        Assert.Equal("Sticker", items[0].Label);
        Assert.True(items[3].LockAspect);
        Assert.True(items[3].Visible);
        Assert.DoesNotContain(items, i => i.Kind == StageItemKind.Chat);

        state.Chat.Enabled = true;
        state.Chat.Visible = false;
        var withChat = StageItems.FromStudio(state);
        Assert.Equal(StageItemKind.Chat, withChat[^1].Kind);
        Assert.Equal(StageItems.ChatId, withChat[^1].Id);
        Assert.False(withChat[^1].Visible);
    }

    [Fact]
    public void ASceneLeavesOutTextsThatBelongToOtherScenes()
    {
        var state = Sample();
        state.Texts.Add(new TextItem { Id = "x2", Name = "Game only", Box = new LayoutBox { Z = 4 }, Scenes = ["Game"] });
        state.Texts.Add(new TextItem { Id = "x3", Name = "Chat only", Box = new LayoutBox { Z = 5 }, Scenes = ["Chatting"] });

        Assert.Equal(["s2", "t1", "g1", "s1", "x1", "x2", "x3"], StageItems.FromStudio(state).Select(i => i.Id));
        Assert.Equal(["s2", "t1", "g1", "s1", "x1", "x2"], StageItems.FromStudio(state, "Game").Select(i => i.Id));
        Assert.NotNull(StageItems.Find(state, new StageItemRef(StageItemKind.Text, "x3")));
        Assert.Null(StageItems.Find(state, new StageItemRef(StageItemKind.Text, "x3"), "Game"));
        Assert.NotNull(StageItems.Find(state, new StageItemRef(StageItemKind.Text, "x2"), "Game"));
    }

    [Fact]
    public void ItemsAreCopiesSoEditingThemDoesNotChangeTheState()
    {
        var state = Sample();
        var item = StageItems.Find(state, new StageItemRef(StageItemKind.Goal, "g1"))!;
        item.Box.X = 999;
        Assert.NotEqual(999, state.Goals[0].Box.X);
    }

    [Fact]
    public void SetBoxUpdatesEveryKindWithACopyAndReportsMissingItems()
    {
        var state = Sample();
        var box = new LayoutBox { X = 10, Y = 20, Width = 30, Height = 40, Rotation = 5, Z = 7 };
        Assert.True(StageItems.SetBox(state, new StageItemRef(StageItemKind.Sticker, "s1"), box));
        Assert.True(StageItems.SetBox(state, new StageItemRef(StageItemKind.Goal, "g1"), box));
        Assert.True(StageItems.SetBox(state, new StageItemRef(StageItemKind.Timer, "t1"), box));
        Assert.True(StageItems.SetBox(state, new StageItemRef(StageItemKind.Text, "x1"), box));
        Assert.True(StageItems.SetBox(state, new StageItemRef(StageItemKind.Chat, StageItems.ChatId), box));
        foreach (var stored in new[] { state.Stickers[0].Box, state.Goals[0].Box, state.Timers[0].Box, state.Texts[0].Box, state.Chat.Box })
        {
            Assert.NotSame(box, stored);
            Assert.Equal((10d, 20d, 30d, 40d, 5d, 7), (stored.X, stored.Y, stored.Width, stored.Height, stored.Rotation, stored.Z));
        }

        Assert.False(StageItems.SetBox(state, new StageItemRef(StageItemKind.Goal, "s1"), box));
        Assert.False(StageItems.SetBox(state, new StageItemRef(StageItemKind.Chat, "other"), box));
        Assert.Null(StageItems.Find(state, new StageItemRef(StageItemKind.Timer, "missing")));
    }

    [Fact]
    public void MoveLayerReordersTheSharedItemLayerAndRenumbersZ()
    {
        var state = Sample();
        var cat = new StageItemRef(StageItemKind.Sticker, "s1");
        Assert.True(StageItems.MoveLayer(state, cat, 1));
        Assert.Equal(["s2", "t1", "g1", "x1", "s1"], StageItems.FromStudio(state).Select(i => i.Id));
        Assert.Equal([0, 1, 2, 3, 4], StageItems.FromStudio(state).Select(i => i.Box.Z));

        Assert.False(StageItems.MoveLayer(state, cat, 1));
        Assert.True(StageItems.MoveLayer(state, cat, int.MinValue));
        Assert.Equal("s1", StageItems.FromStudio(state)[0].Id);
        Assert.True(StageItems.MoveLayer(state, new StageItemRef(StageItemKind.Timer, "t1"), int.MaxValue));
        Assert.Equal("t1", StageItems.FromStudio(state)[^1].Id);

        Assert.False(StageItems.MoveLayer(state, new StageItemRef(StageItemKind.Chat, StageItems.ChatId), 1));
        Assert.False(StageItems.MoveLayer(state, new StageItemRef(StageItemKind.Goal, "missing"), 1));
        Assert.False(StageItems.MoveLayer(state, cat, 0));
    }

    [Fact]
    public void NextZIsInFrontOfEverythingOnTheItemLayer()
    {
        Assert.Equal(0, StageItems.NextZ(new StudioState()));
        Assert.Equal(4, StageItems.NextZ(Sample()));
    }

    [Fact]
    public void AreaOfMapsEachKindToItsStudioArea()
    {
        Assert.Equal(StudioAreas.Stickers, StageItems.AreaOf(StageItemKind.Sticker));
        Assert.Equal(StudioAreas.Goals, StageItems.AreaOf(StageItemKind.Goal));
        Assert.Equal(StudioAreas.Timers, StageItems.AreaOf(StageItemKind.Timer));
        Assert.Equal(StudioAreas.Texts, StageItems.AreaOf(StageItemKind.Text));
        Assert.Equal(StudioAreas.Chat, StageItems.AreaOf(StageItemKind.Chat));
    }

    [Fact]
    public void SafeZoneShowsOnlyForAnEnabledVerticalCropPlatform()
    {
        var settings = new AppSettings();
        foreach (var d in settings.Destinations) { d.Enabled = false; d.Mode = DestinationMode.Copy; }
        Assert.False(SafeZone.ShouldShow(settings));

        settings.Destinations[1].Mode = DestinationMode.Vertical;
        Assert.False(SafeZone.ShouldShow(settings));
        settings.Destinations[1].Enabled = true;
        Assert.True(SafeZone.ShouldShow(settings));
        settings.Destinations[1].Mode = DestinationMode.VerticalFit;
        Assert.False(SafeZone.ShouldShow(settings));
    }

    [Fact]
    public void SafeZoneContainsAccountsForRotation()
    {
        Assert.True(SafeZone.Contains(new LayoutBox { X = Stage.VerticalSafeLeft, Width = Stage.VerticalSafeWidth, Height = 100 }));
        Assert.True(SafeZone.Contains(LayoutBox.CenteredInSafeZone(300, 300)));
        Assert.False(SafeZone.Contains(new LayoutBox { X = 600, Width = 300, Height = 100 }));
        Assert.False(SafeZone.Contains(new LayoutBox { X = 1200, Width = 300, Height = 100 }));

        var wide = new LayoutBox { Width = 1000, Height = 100 };
        wide.X = 960 - wide.Width / 2;
        Assert.False(SafeZone.Contains(wide));
        wide.Rotation = 90;
        Assert.True(SafeZone.Contains(wide));
    }
}

public sealed class StagePlacementTests
{
    [Theory]
    [InlineData(StagePosition.TopLeft, 40, 40)]
    [InlineData(StagePosition.TopCenter, 860, 40)]
    [InlineData(StagePosition.TopRight, 1680, 40)]
    [InlineData(StagePosition.MiddleLeft, 40, 490)]
    [InlineData(StagePosition.Center, 860, 490)]
    [InlineData(StagePosition.MiddleRight, 1680, 490)]
    [InlineData(StagePosition.BottomLeft, 40, 940)]
    [InlineData(StagePosition.BottomCenter, 860, 940)]
    [InlineData(StagePosition.BottomRight, 1680, 940)]
    [InlineData(StagePosition.SafeZoneTop, 860, 40)]
    [InlineData(StagePosition.SafeZoneCenter, 860, 490)]
    [InlineData(StagePosition.SafeZoneBottom, 860, 940)]
    public void PlaceMovesToThePresetAndKeepsSizeRotationAndZ(StagePosition position, double x, double y)
    {
        var box = new LayoutBox { X = 1, Y = 2, Width = 200, Height = 100, Rotation = 12, Z = 3 };
        var placed = StagePlacement.Place(box, position);
        Assert.Equal((x, y), (placed.X, placed.Y));
        Assert.Equal((200d, 100d, 12d, 3), (placed.Width, placed.Height, placed.Rotation, placed.Z));
        Assert.Equal((1d, 2d), (box.X, box.Y));
        if (position.ToString().StartsWith("SafeZone", StringComparison.Ordinal))
        {
            Assert.True(SafeZone.Contains(placed));
        }
    }

    [Fact]
    public void CurrentPositionNamesThePresetABoxSitsAtAndNothingForAHandPlacedBox()
    {
        var box = new LayoutBox { Width = 200, Height = 100 };
        Assert.Equal(StagePosition.BottomRight, StagePlacement.CurrentPosition(StagePlacement.Place(box, StagePosition.BottomRight)));
        Assert.Equal(StagePosition.TopLeft, StagePlacement.CurrentPosition(new LayoutBox { X = 40.5, Y = 39.6, Width = 200, Height = 100 }));
        Assert.Null(StagePlacement.CurrentPosition(new LayoutBox { X = 300, Y = 300, Width = 200, Height = 100 }));
        Assert.Null(StagePlacement.CurrentPosition(null));
    }

    [Fact]
    public void ClampKeepsTheBoxOnStageAndShrinksOversizedBoxesProportionally()
    {
        var moved = StagePlacement.Clamp(new LayoutBox { X = -50, Y = 1000, Width = 200, Height = 100 });
        Assert.Equal((0d, 980d, 200d, 100d), (moved.X, moved.Y, moved.Width, moved.Height));

        var huge = StagePlacement.Clamp(new LayoutBox { X = 10, Y = 10, Width = 3840, Height = 1080 });
        Assert.Equal((1920d, 540d), (huge.Width, huge.Height));
        Assert.Equal((0d, 10d), (huge.X, huge.Y));

        var degenerate = StagePlacement.Clamp(new LayoutBox { Width = 0, Height = -5 });
        Assert.Equal((1d, 1d), (degenerate.Width, degenerate.Height));
    }
}
