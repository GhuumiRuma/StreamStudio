using StreamStudio.Core.Presentation.Tools;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Presentation.Tools;

public sealed class StageEditorMathTests
{
    [Fact]
    public void KeepVisibleLeavesAtLeastFortyPixelsOnStage()
    {
        var left = StageEditorMath.KeepVisible(new LayoutBox { X = -500, Y = -500, Width = 200, Height = 100 });
        Assert.Equal((-160d, -60d), (left.X, left.Y));

        var right = StageEditorMath.KeepVisible(new LayoutBox { X = 2000, Y = 1200, Width = 200, Height = 100 });
        Assert.Equal((1880d, 1040d), (right.X, right.Y));
    }

    [Fact]
    public void NameChipGoesInsideWhenTheSpaceAboveIsTaken()
    {
        var box = new LayoutBox { X = 700, Y = 300, Width = 400, Height = 100 };

        Assert.True(StageEditorMath.LabelFitsAbove(box, [box]));
        Assert.True(StageEditorMath.LabelFitsAbove(box, [new LayoutBox { X = 700, Y = 100, Width = 400, Height = 100 }]));
        Assert.True(StageEditorMath.LabelFitsAbove(box, [new LayoutBox { X = 700, Y = 420, Width = 400, Height = 100 }]));
        Assert.False(StageEditorMath.LabelFitsAbove(box, [new LayoutBox { X = 700, Y = 180, Width = 400, Height = 108 }]));
        Assert.False(StageEditorMath.LabelFitsAbove(new LayoutBox { X = 700, Y = 20, Width = 400, Height = 100 }, []));
    }

    [Fact]
    public void AutoPlacedItemsKeepTheirNameChipsClearOfEachOther()
    {
        var studio = new StudioState();
        studio.Goals.Add(new Goal { Box = LayoutBox.FreeSpotInSafeZone(560, 110, 40, studio.OccupiedBoxes()) });
        studio.Goals.Add(new Goal { Box = LayoutBox.FreeSpotInSafeZone(560, 110, 40, studio.OccupiedBoxes()) });

        var lower = studio.Goals[1].Box;
        Assert.False(StageEditorMath.LabelFitsAbove(lower, studio.OccupiedBoxes()));
    }

    [Fact]
    public void NameChipGoesAboveWhenThereIsRoom()
    {
        var box = new LayoutBox { X = 700, Y = 300, Width = 400, Height = 100 };

        Assert.Equal([StageLabelPlacement.Above], StageEditorMath.PlaceLabels([box]));
    }

    [Fact]
    public void NameChipGoesBelowAnItemAtTheTopEdge()
    {
        var top = new LayoutBox { X = 700, Y = 20, Width = 400, Height = 100 };

        Assert.Equal([StageLabelPlacement.Below], StageEditorMath.PlaceLabels([top]));
    }

    [Fact]
    public void NameChipGoesBelowWhenAnotherItemIsRightAbove()
    {
        var upper = new LayoutBox { X = 700, Y = 100, Width = 400, Height = 100 };
        var lower = new LayoutBox { X = 700, Y = 220, Width = 400, Height = 100 };

        Assert.Equal([StageLabelPlacement.Above, StageLabelPlacement.Below], StageEditorMath.PlaceLabels([upper, lower]));
    }

    [Fact]
    public void NameChipGoesInsideWhenItemsAreStackedTightly()
    {
        var first = new LayoutBox { X = 700, Y = 40, Width = 400, Height = 110 };
        var second = new LayoutBox { X = 700, Y = 180, Width = 400, Height = 110 };
        var third = new LayoutBox { X = 700, Y = 320, Width = 400, Height = 110 };

        Assert.Equal(StageLabelPlacement.Inside, StageEditorMath.PlaceLabels([first, second, third])[1]);
    }

    [Fact]
    public void NameChipGoesInsideAtTheBottomEdgeWhenAboveIsTaken()
    {
        var upper = new LayoutBox { X = 700, Y = 800, Width = 400, Height = 150 };
        var bottom = new LayoutBox { X = 700, Y = 980, Width = 400, Height = 90 };

        Assert.Equal(StageLabelPlacement.Inside, StageEditorMath.PlaceLabels([upper, bottom])[1]);
    }

    [Fact]
    public void NameChipsDoNotCoverEachOther()
    {
        var top = new LayoutBox { X = 700, Y = 20, Width = 400, Height = 100 };
        var next = new LayoutBox { X = 700, Y = 200, Width = 400, Height = 100 };

        var placements = StageEditorMath.PlaceLabels([top, next]);

        Assert.Equal(StageLabelPlacement.Below, placements[0]);
        Assert.NotEqual(StageLabelPlacement.Above, placements[1]);
    }

    [Theory]
    [InlineData("se", 50, 0, 150, 75)]
    [InlineData("nw", -40, 0, 140, 70)]
    [InlineData("s", 0, 40, 180, 90)]
    public void ResizeCanKeepAspectFromDifferentHandles(string handle, double dx, double dy, double width, double height)
    {
        var resized = StageEditorMath.Resize(new LayoutBox { X = 100, Y = 100, Width = 100, Height = 50 }, handle, dx, dy, keepAspect: true);
        Assert.Equal(width, resized.Width, 3);
        Assert.Equal(height, resized.Height, 3);
    }

    [Fact]
    public void ResizeUsesRotatedLocalAxesAndKeepsOppositeEdgeFixed()
    {
        var resized = StageEditorMath.Resize(new LayoutBox { X = 100, Y = 100, Width = 100, Height = 50, Rotation = 90 }, "e", 0, 20, keepAspect: false);
        Assert.Equal(120, resized.Width, 3);
        Assert.Equal(50, resized.Height, 3);
        Assert.Equal(90, resized.X, 3);
        Assert.Equal(110, resized.Y, 3);
    }

    [Fact]
    public void RotationSnapsToFifteenDegrees()
    {
        var rotated = StageEditorMath.Rotate(new LayoutBox(), 22, snap: true);
        Assert.Equal(15, rotated.Rotation);
        Assert.Equal(22, StageEditorMath.Rotate(new LayoutBox(), 22, snap: false).Rotation);
    }

    [Fact]
    public void SnapAlignsToStageCenterAndReportsGuide()
    {
        var box = new LayoutBox { X = 908, Y = 100, Width = 100, Height = 100 };
        var result = StageEditorMath.Snap(box, [], includeSafeZone: false, scale: 1, disabled: false);
        Assert.Equal(910, result.Box.X);
        Assert.Contains(result.Guides, g => g.Vertical && g.Position == Stage.Width / 2);
    }

    [Fact]
    public void StickerBoxFitsNaturalSizeInsideFourHundredAndSafeZone()
    {
        var box = StageEditorMath.StickerBoxForNaturalSize(1600, 800, 7);
        Assert.Equal((400d, 200d, 7), (box.Width, box.Height, box.Z));
        Assert.True(SafeZone.Contains(box));
    }


    [Fact]
    public void NewStickerPlacementKeepsScaledSizeAndAvoidsOccupiedBoxes()
    {
        var state = new StudioState();
        var first = StageEditorMath.StickerBoxForNaturalSize(1600, 800, 1);
        state.Stickers.Add(new Sticker { Box = first });

        var second = StageEditorMath.StickerBoxForNaturalSize(1600, 800, 2);
        var z = second.Z;
        second = LayoutBox.FreeSpotInSafeZone(second.Width, second.Height, second.Y, state.OccupiedBoxes());
        second.Z = z;

        Assert.Equal((400d, 200d, 2), (second.Width, second.Height, second.Z));
        Assert.False(second.Overlaps(first, gap: 12));
    }

    [Fact]
    public void DuplicateStickerPlacementAvoidsOriginalAndKeepsRotation()
    {
        var state = new StudioState();
        var original = new Sticker { Box = new LayoutBox { X = 720, Y = 390, Width = 300, Height = 180, Rotation = 37, Z = 4 } };
        state.Stickers.Add(original);

        var duplicate = LayoutBox.FreeSpotInSafeZone(original.Box.Width, original.Box.Height, original.Box.Y, state.OccupiedBoxes());
        duplicate.Rotation = original.Box.Rotation;
        duplicate.Z = 5;

        Assert.Equal((300d, 180d, 37d, 5), (duplicate.Width, duplicate.Height, duplicate.Rotation, duplicate.Z));
        Assert.False(duplicate.Overlaps(original.Box, gap: 12));
    }

    [Theory]
    [InlineData("air_horn.mp3", "Air horn")]
    [InlineData("cute-cat-dance.gif", "Cute cat dance")]
    public void DisplayNameTidiesFileNames(string path, string expected) => Assert.Equal(expected, StageEditorMath.DisplayNameFromFile(path));

    [Fact]
    public void MediaReferenceChecksEveryToolArea()
    {
        var sticker = MediaIds.New(".png");
        var sound = MediaIds.New(".mp3");
        var goal = MediaIds.New(".wav");
        var timer = MediaIds.New(".ogg");
        var background = MediaIds.New(".jpg");
        var music = MediaIds.New(".mp3");
        var alertSound = MediaIds.New(".wav");
        var alertPicture = MediaIds.New(".gif");
        var state = new StudioState();
        state.Stickers.Add(new Sticker { MediaId = sticker });
        state.Soundboards.Add(new Soundboard { Sounds = [new SoundItem { MediaId = sound }] });
        state.Goals.Add(new Goal { CelebrationSoundMediaId = goal });
        state.Timers.Add(new StreamTimer { EndSoundMediaId = timer });
        state.Screens.Add(new Screen { Background = new ScreenBackground { MediaId = background }, MusicMediaId = music });
        state.Alerts.Rules.Add(new AlertRule { Kind = AlertKind.Follow, SoundMediaId = alertSound, ImageMediaId = alertPicture });

        foreach (var id in new[] { sticker, sound, goal, timer, background, music, alertSound, alertPicture })
        {
            Assert.True(StageEditorMath.IsMediaReferenced(state, id), id);
        }
        Assert.False(StageEditorMath.IsMediaReferenced(state, MediaIds.New(".png")));
    }

    [Fact]
    public void AnAlertsSoundStaysReferencedWhenItIsReplacedOrDeletedOnTheSoundboard()
    {
        var kept = MediaIds.New(".mp3");
        var replacement = MediaIds.New(".mp3");
        var state = StudioState.CreateDefault();
        var sound = new SoundItem { Name = "Boom", MediaId = kept };
        state.Soundboards[0].Sounds.Add(sound);
        state.Alerts.Rules.Add(new AlertRule { Kind = AlertKind.Cheer, SoundMediaId = kept, SoundName = "Boom" });

        // Replacing swaps in the new file, then the page asks about the old one before deleting it.
        sound.MediaId = replacement;
        Assert.True(StageEditorMath.IsMediaReferenced(state, kept));

        // Deleting takes the sound off the board, then the page asks about its file.
        state.Soundboards[0].Sounds.Remove(sound);
        Assert.True(StageEditorMath.IsMediaReferenced(state, kept));
        Assert.False(StageEditorMath.IsMediaReferenced(state, replacement));

        state.Alerts.Rules[0].SoundMediaId = null;
        Assert.False(StageEditorMath.IsMediaReferenced(state, kept));
    }

    [Fact]
    public void MediaReferenceSaysNoForMissingBlankAndUnknownIds()
    {
        var state = new StudioState { Stickers = [new Sticker { MediaId = " " }] };
        state.Alerts.Rules.Add(new AlertRule { Kind = AlertKind.Follow, SoundMediaId = null, ImageMediaId = "" });

        Assert.False(StageEditorMath.IsMediaReferenced(state, null));
        Assert.False(StageEditorMath.IsMediaReferenced(state, ""));
        Assert.False(StageEditorMath.IsMediaReferenced(state, "   "));
        Assert.False(StageEditorMath.IsMediaReferenced(state, "not-a-media-id"));
        Assert.False(StageEditorMath.IsMediaReferenced(state, MediaIds.New(".mp3")));
    }

    [Fact]
    public void MediaReferenceToleratesMissingAlertSettingsAndEmptyRules()
    {
        var used = MediaIds.New(".png");
        var alertSound = MediaIds.New(".wav");
        var state = new StudioState { Alerts = null!, Stickers = [new Sticker { MediaId = used }] };

        Assert.True(StageEditorMath.IsMediaReferenced(state, used));
        Assert.False(StageEditorMath.IsMediaReferenced(state, alertSound));

        state.Alerts = new AlertSettings { Rules = null! };
        Assert.True(StageEditorMath.IsMediaReferenced(state, used));

        state.Alerts = new AlertSettings { Rules = [null!, new AlertRule { Kind = AlertKind.Follow, SoundMediaId = alertSound }] };
        Assert.True(StageEditorMath.IsMediaReferenced(state, alertSound));
        Assert.True(StageEditorMath.IsMediaReferenced(state, used));
    }
}
