using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.History;
using StreamStudio.Core.Presentation.Tools;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Presentation.Tools;

public sealed class StudioItemListTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-items-" + Guid.NewGuid().ToString("N"));
    private readonly UndoHistory _history;
    private readonly StudioService _studio;

    public StudioItemListTests()
    {
        var time = new FakeTimeProvider();
        _history = new UndoHistory(time, NullLogger<UndoHistory>.Instance);
        _studio = new StudioService(AppPaths.ForRoot(_root), time, NullLogger<StudioService>.Instance, _history);
    }

    public void Dispose()
    {
        _studio.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void AddingPicksTheNewOneAndPutsItInFrontOfEverything()
    {
        Seed(s => s.Stickers.Add(new Sticker { Id = "s", Box = new LayoutBox { Z = 4 } }));
        var goals = new StageItemList<Goal>(_studio, StudioItemKinds.Goals);

        goals.Add(_ => new Goal { Id = "g", Title = "Subs" }, "Added a goal");

        Assert.Equal(5, _studio.Current.Goals.Single().Box.Z);
        Assert.Equal(new StageItemRef(StageItemKind.Goal, "g"), goals.Selected);
        Assert.Equal("Added a goal", _history.NextUndo?.Description);
    }

    [Fact]
    public async Task ChangesToTheSameFieldInARowAreOneUndoStep()
    {
        Seed(s => s.Goals.Add(new Goal { Id = "g", Title = "Subs", Target = 10 }));
        var goals = new StageItemList<Goal>(_studio, StudioItemKinds.Goals);

        goals.Update("g", g => g.Target = 20, field: "target");
        goals.Update("g", g => g.Target = 30, field: "target");

        Assert.Equal("Changed a goal", Assert.Single(_history.UndoItems).Description);
        await _history.UndoAsync();
        Assert.Equal(10, _studio.Current.Goals.Single().Target);
    }

    [Fact]
    public async Task ACopyIsHiddenOnAFreeSpotInFrontAndPicked()
    {
        Seed(s => s.Goals.Add(new Goal { Id = "g", Title = "Subs", Visible = true, Box = new LayoutBox { X = 700, Y = 40, Width = 560, Height = 110, Rotation = 15, Z = 2 } }));
        var goals = new StageItemList<Goal>(_studio, StudioItemKinds.Goals);

        goals.Duplicate("g");

        var copy = _studio.Current.Goals[1];
        Assert.NotEqual("g", copy.Id);
        Assert.Equal("Subs copy", copy.Title);
        Assert.False(copy.Visible);
        Assert.False(copy.Box.Overlaps(_studio.Current.Goals[0].Box));
        Assert.Equal(3, copy.Box.Z);
        Assert.Equal(0, copy.Box.Rotation);
        Assert.Equal(copy.Id, goals.SelectedId);
        Assert.Equal("Copied a goal", _history.NextUndo?.Description);
        await _history.UndoAsync();
        Assert.Single(_studio.Current.Goals);
    }

    [Fact]
    public void ACopiedTimerStartsStoppedAndACopiedStickerKeepsItsTurn()
    {
        Seed(s =>
        {
            s.Timers.Add(new StreamTimer { Id = "t", Name = "Break", State = TimerRunState.Running, RunningSince = DateTimeOffset.UnixEpoch, ElapsedMsBeforeRun = 5000 });
            s.Stickers.Add(new Sticker { Id = "s", Name = "Cat", Box = new LayoutBox { Rotation = 30 } });
        });

        new StageItemList<StreamTimer>(_studio, StudioItemKinds.Timers).Duplicate("t");
        new StageItemList<Sticker>(_studio, StudioItemKinds.Stickers).Duplicate("s");

        var timer = _studio.Current.Timers[1];
        Assert.Equal("Break copy", timer.Name);
        Assert.Equal(TimerRunState.Stopped, timer.State);
        Assert.Null(timer.RunningSince);
        Assert.Equal(0, timer.ElapsedMsBeforeRun);
        var sticker = _studio.Current.Stickers[1];
        Assert.Equal("Cat copy", sticker.Name);
        Assert.Equal(30, sticker.Box.Rotation);
    }

    [Fact]
    public void ACopiedTextLosesItsShortcutAndOnlyAvoidsTheBoxesItIsGiven()
    {
        Seed(s => s.Texts.Add(new TextItem { Id = "t", Name = "Ticker", Hotkey = "Ctrl+1", Box = new LayoutBox { X = 700, Y = 900, Width = 560, Height = 90 } }));
        var texts = new StageItemList<TextItem>(_studio, StudioItemKinds.Texts) { Occupied = static (_, _) => [] };

        texts.Duplicate("t");

        var copy = _studio.Current.Texts[1];
        Assert.Null(copy.Hotkey);
        Assert.Equal(900, copy.Box.Y);
    }

    [Fact]
    public void SoundsAndStickerGroupsAreCopiedNextToTheOriginalAndScreensAtTheEnd()
    {
        Seed(s =>
        {
            s.Soundboards[0].Sounds.AddRange([new SoundItem { Id = "a", Name = "Airhorn", Hotkey = "F1" }, new SoundItem { Id = "b", Name = "Boo" }]);
            s.StickerGroups.AddRange([new StickerGroup { Id = "g1", Name = "Party", Hotkey = "F2" }, new StickerGroup { Id = "g2", Name = "Calm" }]);
        });

        new StudioItemList<SoundItem>(_studio, StudioItemKinds.Sounds).Duplicate("a");
        new StudioItemList<StickerGroup>(_studio, StudioItemKinds.StickerGroups).Duplicate("g1");
        new StudioItemList<Screen>(_studio, StudioItemKinds.Screens).Duplicate(_studio.Current.Screens[0].Id);

        Assert.Equal(["Airhorn", "Airhorn copy", "Boo"], _studio.Current.Soundboards[0].Sounds.Select(s => s.Name));
        Assert.Null(_studio.Current.Soundboards[0].Sounds[1].Hotkey);
        Assert.Equal(["Party", "Party copy", "Calm"], _studio.Current.StickerGroups.Select(g => g.Name));
        Assert.Null(_studio.Current.StickerGroups[1].Hotkey);
        Assert.Equal("Starting soon copy", _studio.Current.Screens[^1].Name);
    }

    [Fact]
    public async Task MovingSwapsWithTheNeighbourAndStopsAtTheEnds()
    {
        Seed(s => s.Goals.AddRange([new Goal { Id = "a", Title = "One" }, new Goal { Id = "b", Title = "Two" }]));
        var goals = new StageItemList<Goal>(_studio, StudioItemKinds.Goals);

        Assert.False(goals.CanMove("a", -1));
        Assert.True(goals.CanMove("a", 1));
        goals.Move("a", 1);

        Assert.Equal(["b", "a"], _studio.Current.Goals.Select(g => g.Id));
        Assert.False(goals.CanMove("a", 1));
        Assert.Equal("Moved “One” down", _history.NextUndo?.Description);
        await _history.UndoAsync();
        Assert.Equal(["a", "b"], _studio.Current.Goals.Select(g => g.Id));
    }

    [Fact]
    public void ASoundMovesAmongTheSoundsOfItsOwnGroup()
    {
        Seed(s =>
        {
            s.Soundboards[0].Groups.Add(new SoundGroup { Id = "loud" });
            s.Soundboards[0].Sounds.AddRange(
            [
                new SoundItem { Id = "a", GroupId = "loud" },
                new SoundItem { Id = "b" },
                new SoundItem { Id = "c", GroupId = "loud" },
            ]);
        });
        var sounds = new StudioItemList<SoundItem>(_studio, StudioItemKinds.Sounds);

        Assert.False(sounds.CanMove("b", 1));
        sounds.Move("a", 1);

        Assert.Equal(["c", "b", "a"], _studio.Current.Soundboards[0].Sounds.Select(s => s.Id));
    }

    [Fact]
    public async Task DeletingAGoalOnStreamTakesItOffFirstSoUndoNeverPutsItBackOnStream()
    {
        Seed(s => s.Goals.Add(new Goal { Id = "g", Title = "Subs", Visible = true }));
        var goals = new StageItemList<Goal>(_studio, StudioItemKinds.Goals) { SelectedId = "g" };

        Assert.True(goals.Delete("g"));

        Assert.Empty(_studio.Current.Goals);
        Assert.Null(goals.SelectedId);
        Assert.Equal("Deleted “Subs”", Assert.Single(_history.UndoItems).Description);
        await _history.UndoAsync();
        var back = Assert.Single(_studio.Current.Goals);
        Assert.False(back.Visible);
    }

    [Fact]
    public void DeletingAnotherGoalKeepsThePickButAnyDeletedStickerUnpicks()
    {
        Seed(s =>
        {
            s.Goals.AddRange([new Goal { Id = "a" }, new Goal { Id = "b" }]);
            s.Stickers.AddRange([new Sticker { Id = "x" }, new Sticker { Id = "y" }]);
        });
        var goals = new StageItemList<Goal>(_studio, StudioItemKinds.Goals) { SelectedId = "a" };
        var stickers = new StageItemList<Sticker>(_studio, StudioItemKinds.Stickers) { SelectedId = "x" };

        goals.Delete("b");
        stickers.Delete("y");

        Assert.Equal("a", goals.SelectedId);
        Assert.Null(stickers.SelectedId);
        Assert.False(goals.Delete("missing"));
    }

    [Fact]
    public async Task DeletingATimerUnlinksItsScreensAndUndoLinksThemAgain()
    {
        Seed(s =>
        {
            s.Timers.Add(new StreamTimer { Id = "t", Name = "Starting in" });
            s.Screens[0].TimerId = "t";
        });

        new StageItemList<StreamTimer>(_studio, StudioItemKinds.Timers).Delete("t");

        Assert.Null(_studio.Current.Screens[0].TimerId);
        await _history.UndoAsync();
        Assert.Equal("t", _studio.Current.Screens[0].TimerId);
    }

    [Fact]
    public async Task DeletingAStickerTakesItOutOfItsGroupsAndTriggersAndUndoPutsItBack()
    {
        Seed(s =>
        {
            s.Stickers.Add(new Sticker { Id = "s", Name = "Cat", Visible = true });
            s.StickerGroups.Add(new StickerGroup { Id = "g", StickerIds = ["s"] });
            s.Goals.Add(new Goal { Id = "goal", CelebrationStickers = new StickerTrigger { StickerIds = ["s"] } });
        });

        new StageItemList<Sticker>(_studio, StudioItemKinds.Stickers).Delete("s");

        Assert.Empty(_studio.Current.StickerGroups[0].StickerIds);
        Assert.Null(_studio.Current.Goals[0].CelebrationStickers);
        await _history.UndoAsync();
        Assert.Equal(["s"], _studio.Current.StickerGroups[0].StickerIds);
        Assert.Equal(["s"], _studio.Current.Goals[0].CelebrationStickers!.StickerIds);
        Assert.False(_studio.Current.Stickers[0].Visible);
    }

    [Fact]
    public async Task DeletingTheScreenOnStreamTakesItOffFirst()
    {
        var screen = _studio.Current.Screens[0].Id;
        _studio.Update(StudioAreas.Screens, s => s.ActiveScreenId = screen);

        new StudioItemList<Screen>(_studio, StudioItemKinds.Screens).Delete(screen);

        Assert.Null(_studio.Current.ActiveScreenId);
        await _history.UndoAsync();
        Assert.Equal(screen, _studio.Current.Screens[0].Id);
        Assert.Null(_studio.Current.ActiveScreenId);
    }

    [Fact]
    public void ThePositionButtonsMoveItAndTheStageOnlyDeletesItsOwnKind()
    {
        Seed(s => s.Goals.Add(new Goal { Id = "g", Box = new LayoutBox { X = 500, Y = 500, Width = 100, Height = 50 } }));
        var goals = new StageItemList<Goal>(_studio, StudioItemKinds.Goals);

        goals.Place("g", StagePosition.TopLeft);
        goals.DeleteFromStage(new StageItemRef(StageItemKind.Sticker, "g"));

        var box = _studio.Current.Goals.Single().Box;
        Assert.Equal((StagePlacement.DefaultMargin, StagePlacement.DefaultMargin), (box.X, box.Y));
        Assert.Equal("Moved a goal", _history.NextUndo?.Description);
        goals.DeleteFromStage(new StageItemRef(StageItemKind.Goal, "g"));
        Assert.Empty(_studio.Current.Goals);
    }

    [Fact]
    public void MenuCommandsDuplicateDeleteAndMove()
    {
        Seed(s =>
        {
            s.Screens.Clear();
            s.Screens.AddRange([new Screen { Id = "a", Name = "One" }, new Screen { Id = "b", Name = "Two" }]);
        });
        var screens = new StudioItemList<Screen>(_studio, StudioItemKinds.Screens);

        screens.Command("a", "moveDown");
        screens.Command("a", "duplicate");
        screens.Command("b", "delete");
        screens.Command("a", "something else");

        Assert.Equal(["One", "One copy"], _studio.Current.Screens.Select(s => s.Name));
    }

    private void Seed(Action<StudioState> change)
    {
        _studio.Update(StudioAreas.All, change);
        _history.Clear();
    }
}
