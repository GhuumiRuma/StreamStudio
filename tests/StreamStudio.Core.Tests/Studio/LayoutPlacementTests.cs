using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Studio;

public sealed class LayoutPlacementTests
{
    [Fact]
    public void EmptyStage_UsesThePreferredSpotCentredInTheSafeZone()
    {
        var box = LayoutBox.FreeSpotInSafeZone(420, 140, 60, []);

        var expected = LayoutBox.CenteredInSafeZone(420, 140, 60);
        Assert.Equal(expected.X, box.X);
        Assert.Equal(60, box.Y);
        Assert.Equal(420, box.Width);
        Assert.Equal(140, box.Height);
    }

    [Fact]
    public void NewItemsDoNotLandOnTopOfEachOther_AndStayInTheSafeZoneColumn()
    {
        var studio = new StudioState();
        studio.Goals.Add(new Goal { Box = LayoutBox.FreeSpotInSafeZone(560, 110, 40, studio.OccupiedBoxes()) });
        studio.Timers.Add(new StreamTimer { Box = LayoutBox.FreeSpotInSafeZone(420, 140, 60, studio.OccupiedBoxes()) });
        studio.Texts.Add(new TextItem { Box = LayoutBox.FreeSpotInSafeZone(560, 90, 60, studio.OccupiedBoxes()) });
        studio.Stickers.Add(new Sticker { Box = LayoutBox.FreeSpotInSafeZone(300, 300, 390, studio.OccupiedBoxes()) });

        var boxes = studio.OccupiedBoxes().ToList();
        Assert.Equal(4, boxes.Count);
        for (var i = 0; i < boxes.Count; i++)
        {
            for (var j = i + 1; j < boxes.Count; j++) Assert.False(boxes[i].Overlaps(boxes[j]), $"box {i} overlaps box {j}");
            var centre = boxes[i].X + boxes[i].Width / 2;
            Assert.InRange(centre, Stage.VerticalSafeLeft, Stage.VerticalSafeRight);
            Assert.InRange(boxes[i].Y, 0, Stage.Height - boxes[i].Height);
        }
    }

    [Fact]
    public void FullSafeZoneColumn_MovesTheNewItemElsewhereOnTheStage()
    {
        var column = new LayoutBox { X = Stage.VerticalSafeLeft - 100, Y = 0, Width = Stage.VerticalSafeWidth + 200, Height = Stage.Height };

        var box = LayoutBox.FreeSpotInSafeZone(300, 300, 390, [column]);

        Assert.False(box.Overlaps(column));
        Assert.InRange(box.X, 0, Stage.Width - 300);
        Assert.InRange(box.Y, 0, Stage.Height - 300);
    }

    [Fact]
    public void WhenTheBottomIsTaken_TheNewItemSlidesUpToJustAboveWhatIsInTheWay_NotToTheTopOfTheStage()
    {
        var ticker = new LayoutBox { X = 680, Y = 930, Width = 560, Height = 100 };

        var box = LayoutBox.FreeSpotInSafeZone(600, 84, 980, [ticker]);

        Assert.False(box.Overlaps(ticker, gap: 12));
        Assert.True(ticker.Y - (box.Y + box.Height) < 40, $"It should sit right above the ticker, but is at {box.Y}.");
    }

    [Fact]
    public void WhenOnlyTheTopOfTheColumnIsFree_TheNewItemTakesThatSpot()
    {
        var below = new LayoutBox { X = Stage.VerticalSafeLeft, Y = 100, Width = Stage.VerticalSafeWidth, Height = Stage.Height - 100 };

        var box = LayoutBox.FreeSpotInSafeZone(300, 80, 390, [below]);

        Assert.False(box.Overlaps(below, gap: 12));
        Assert.Equal(0, box.Y);
        Assert.Equal(LayoutBox.CenteredInSafeZone(300, 80).X, box.X);
    }

    [Fact]
    public void FullStage_FallsBackToThePreferredSpot()
    {
        var everything = new LayoutBox { X = 0, Y = 0, Width = Stage.Width, Height = Stage.Height };

        var box = LayoutBox.FreeSpotInSafeZone(300, 300, 390, [everything]);

        Assert.Equal(LayoutBox.CenteredInSafeZone(300, 300, 390).X, box.X);
        Assert.Equal(390, box.Y);
    }

    [Fact]
    public void PreferredSpotNearTheBottom_IsClampedOntoTheStage()
    {
        var box = LayoutBox.FreeSpotInSafeZone(560, 90, 1050, []);

        Assert.Equal(Stage.Height - 90, box.Y);
    }

    [Fact]
    public void ChatBoxCountsOnlyWhenTheChatOverlayIsOn()
    {
        var studio = new StudioState();
        Assert.Empty(studio.OccupiedBoxes());

        studio.Chat.Enabled = true;
        Assert.Same(studio.Chat.Box, Assert.Single(studio.OccupiedBoxes()));
    }

    [Theory]
    [InlineData("Game", "Game", new[] { 1d, 2d, 4d })]
    [InlineData("Game", "Game|Chatting", new[] { 1d, 2d, 3d, 4d })]
    [InlineData("Game", null, new[] { 1d, 2d, 3d, 4d, 6d })]
    [InlineData("Game", "", new[] { 1d, 2d, 4d })]
    [InlineData(null, "Game", new[] { 1d, 2d, 3d, 4d, 5d, 6d })]
    public void ACopyKeepsClearOfTheTextsInAllItsScenes_NotJustInTheSceneSheIsWorkingOn(string? workingOn, string? copyScenes, double[] expected)
    {
        var studio = new StudioState();
        studio.Stickers.Add(new Sticker { Box = new LayoutBox { X = 1 } });
        studio.Texts.Add(new TextItem { Scenes = ["Game"], Box = new LayoutBox { X = 2 } });
        studio.Texts.Add(new TextItem { Scenes = ["Chatting"], Box = new LayoutBox { X = 3 } });
        studio.Texts.Add(new TextItem { Scenes = null, Box = new LayoutBox { X = 4 } });
        studio.Texts.Add(new TextItem { Scenes = [], Box = new LayoutBox { X = 5 } });
        studio.Texts.Add(new TextItem { Scenes = ["Break"], Box = new LayoutBox { X = 6 } });
        var copy = new TextItem { Scenes = copyScenes is null ? null : [.. copyScenes.Split('|', StringSplitOptions.RemoveEmptyEntries)] };

        Assert.Equal(expected, studio.OccupiedBoxes(workingOn, copy).Select(box => box.X));
    }

    [Theory]
    [InlineData(0, 0, 100, 100, 100, 0, 100, 100, 0, false)]
    [InlineData(0, 0, 100, 100, 99, 0, 100, 100, 0, true)]
    [InlineData(0, 0, 100, 100, 105, 0, 100, 100, 12, true)]
    [InlineData(0, 0, 100, 100, 0, 150, 100, 100, 12, false)]
    public void OverlapsHonoursTheGap(double ax, double ay, double aw, double ah, double bx, double by, double bw, double bh, double gap, bool expected)
    {
        var a = new LayoutBox { X = ax, Y = ay, Width = aw, Height = ah };
        var b = new LayoutBox { X = bx, Y = by, Width = bw, Height = bh };

        Assert.Equal(expected, a.Overlaps(b, gap));
        Assert.Equal(expected, b.Overlaps(a, gap));
    }
}
