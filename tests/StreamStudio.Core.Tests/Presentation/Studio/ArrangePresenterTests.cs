using System.Text.RegularExpressions;
using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class ArrangePresenterTests
{
    private static readonly ArrangeContext Picture = new(1920, 1080);

    [Fact]
    public void BringingToTheFrontStaysUnderTheAlertsOverlay()
    {
        var scene = Scene(Item(1, "Camera", 0, 0, 0), Item(2, "Game", 1, 0, 0), Item(3, "Alerts", 2, 0, 0));

        var change = Assert.IsType<LayoutChange>(ArrangePresenter.Plan(ArrangeCommand.BringToFront, scene, LayoutSelection.One(1), Picture with { StayOnTop = 3 }));

        Assert.Equal([2, 1, 3], change.BottomFirst);
        Assert.Empty(change.Transforms);
        Assert.Equal("Bring “Camera” to the front", change.Description);
        Assert.Null(ArrangePresenter.Plan(ArrangeCommand.SendToBack, scene, LayoutSelection.One(1), Picture));
        Assert.Equal([1, 3, 2], ArrangePresenter.Plan(ArrangeCommand.BringForward, scene, LayoutSelection.One(2), Picture)!.BottomFirst);
        Assert.Equal([2, 1, 3], ArrangePresenter.Plan(ArrangeCommand.SendBackward, scene, LayoutSelection.One(2), Picture)!.BottomFirst);
    }

    [Fact]
    public void LockedThingsAreNeverMovedButCanStillChangePlaces()
    {
        var scene = Scene(Item(1, "Frame", 0, 100, 100, locked: true), Item(2, "Camera", 1, 300, 300));
        var both = LayoutSelection.Of([1, 2]);

        var fitted = Assert.IsType<LayoutChange>(ArrangePresenter.Plan(ArrangeCommand.FitToPicture, scene, both, Picture));
        Assert.Equal([2], fitted.Transforms.Select(t => t.Id));
        Assert.Equal("Fit “Camera” to the whole picture", fitted.Description);

        Assert.Null(ArrangePresenter.Plan(ArrangeCommand.TurnRight, scene, LayoutSelection.One(1), Picture));
        Assert.Null(ArrangePresenter.PlanNudge(1, 0, scene, LayoutSelection.One(1)));
        Assert.Null(ArrangePresenter.PlanBox(new ObsBox(0, 0, 10, 10, 0), scene, LayoutSelection.One(1)));
        Assert.Equal([2, 1], ArrangePresenter.Plan(ArrangeCommand.BringToFront, scene, LayoutSelection.One(1), Picture)!.BottomFirst);
    }

    [Fact]
    public void SaysWhyNothingChangedInPlainWords()
    {
        var scene = Scene(Item(1, "Frame", 0, 100, 100, locked: true), Item(2, "Camera", 1, 300, 300), Item(3, "Logo", 2, 0, 0, locked: true));

        Assert.Equal("Select something on the picture first.", ArrangePresenter.NothingDone(scene, LayoutSelection.None));
        Assert.Equal("Select something on the picture first.", ArrangePresenter.NothingDone(scene, LayoutSelection.One(99)));
        Assert.Equal("Select something on the picture first.", ArrangePresenter.NothingDone(null, LayoutSelection.One(2)));
        Assert.Equal("“Frame” is locked. Unlock it to move it.", ArrangePresenter.NothingDone(scene, LayoutSelection.One(1)));
        Assert.Equal("They're locked. Unlock them to move them.", ArrangePresenter.NothingDone(scene, LayoutSelection.Of([1, 3])));
        Assert.Equal("That's already done.", ArrangePresenter.NothingDone(scene, LayoutSelection.Of([1, 2])));
        Assert.Equal([3, 2], ArrangePresenter.Picked(scene, LayoutSelection.Of([3, 99, 2])).Select(i => i.Id));
    }

    [Fact]
    public void LiningUpOneThingMovesItToThePictureEdge()
    {
        var scene = Scene(Item(1, "Camera", 0, 100, 100));

        var change = Assert.IsType<LayoutChange>(ArrangePresenter.Plan(ArrangeCommand.LineUpRight, scene, LayoutSelection.One(1), Picture));

        Assert.Equal(1920 - 200, change.Transforms.Single().Transform.PositionX, 6);
        Assert.Equal(100, change.Transforms.Single().Transform.PositionY, 6);
        Assert.Equal("Move “Camera” to the right edge", change.Description);
        Assert.Equal(1080 - 100, ArrangePresenter.Plan(ArrangeCommand.LineUpBottoms, scene, LayoutSelection.One(1), Picture)!.Transforms.Single().Transform.PositionY, 6);
    }

    [Fact]
    public void LiningUpSeveralThingsUsesTheirOutlineAndLockedOnesStayPut()
    {
        var scene = Scene(Item(1, "Frame", 0, 100, 50, locked: true), Item(2, "Camera", 1, 400, 300), Item(3, "Chat", 2, 700, 600));

        var change = Assert.IsType<LayoutChange>(ArrangePresenter.Plan(ArrangeCommand.LineUpLeft, scene, LayoutSelection.Of([1, 2, 3]), Picture));

        Assert.Equal([2, 3], change.Transforms.Select(t => t.Id).Order());
        Assert.All(change.Transforms, t => Assert.Equal(100, t.Transform.PositionX, 6));
        Assert.Equal("Line up 3 things", change.Description);
    }

    [Fact]
    public void SpreadingOutNeedsThreeThingsThatCanMove()
    {
        var scene = Scene(Item(1, "A", 0, 0, 0), Item(2, "B", 1, 300, 0), Item(3, "C", 2, 1000, 0), Item(4, "D", 3, 1200, 0, locked: true));

        Assert.Null(ArrangePresenter.Plan(ArrangeCommand.SpreadAcross, scene, LayoutSelection.Of([1, 2]), Picture));
        Assert.Null(ArrangePresenter.Plan(ArrangeCommand.SpreadAcross, scene, LayoutSelection.Of([1, 2, 4]), Picture));

        var change = Assert.IsType<LayoutChange>(ArrangePresenter.Plan(ArrangeCommand.SpreadAcross, scene, LayoutSelection.Of([1, 2, 3]), Picture));
        Assert.Equal(500, change.Transforms.Single(t => t.Id == 2).Transform.PositionX, 6);
        Assert.Equal("Spread out 3 things", change.Description);
    }

    [Fact]
    public void CenterMovesTheGroupTogether()
    {
        var scene = Scene(Item(1, "A", 0, 0, 0), Item(2, "B", 1, 300, 100));

        var change = Assert.IsType<LayoutChange>(ArrangePresenter.Plan(ArrangeCommand.Center, scene, LayoutSelection.Of([1, 2]), Picture));

        // The group is 500x200, so its top-left lands at (710, 440).
        Assert.Equal((710, 440), Position(change, 1));
        Assert.Equal((1010, 540), Position(change, 2));
        Assert.Equal("Center 2 things", change.Description);
    }

    [Fact]
    public void TurningFlippingAndStretchingChangeEachThing()
    {
        var scene = Scene(Item(1, "Camera", 0, 100, 100));
        var one = LayoutSelection.One(1);

        Assert.Equal(90, ArrangePresenter.Plan(ArrangeCommand.TurnRight, scene, one, Picture)!.Transforms.Single().Transform.Rotation, 6);
        Assert.Equal(270, ArrangePresenter.Plan(ArrangeCommand.TurnLeft, scene, one, Picture)!.Transforms.Single().Transform.Rotation, 6);
        Assert.True(ArrangePresenter.Plan(ArrangeCommand.FlipHorizontally, scene, one, Picture)!.Transforms.Single().Transform.ScaleX < 0);
        Assert.True(ArrangePresenter.Plan(ArrangeCommand.FlipVertically, scene, one, Picture)!.Transforms.Single().Transform.ScaleY < 0);

        var stretched = ArrangePresenter.Plan(ArrangeCommand.StretchToPicture, scene, one, Picture)!.Transforms.Single().Transform;
        Assert.Equal(ObsTransform.BoundsStretch, stretched.BoundsType);
        Assert.Equal((1920, 1080), (stretched.BoundsWidth, stretched.BoundsHeight));

        var filled = ArrangePresenter.Plan(ArrangeCommand.FillBox, scene, one, Picture)!.Transforms.Single().Transform;
        Assert.Equal(ObsFitMode.Fill, ObsLayoutMath.FitModeOf(filled));
    }

    [Fact]
    public void RemovingTheCropOnlyChangesCroppedThings()
    {
        var plain = Item(1, "Camera", 0, 100, 100);
        var cropped = plain with { Id = 2, SourceName = "Game", Index = 1, Transform = plain.Transform with { CropLeft = 20 } };
        var scene = Scene(plain, cropped);

        Assert.Null(ArrangePresenter.Plan(ArrangeCommand.RemoveCrop, scene, LayoutSelection.One(1), Picture));
        var change = Assert.IsType<LayoutChange>(ArrangePresenter.Plan(ArrangeCommand.RemoveCrop, scene, LayoutSelection.Of([1, 2]), Picture));
        Assert.Equal([2], change.Transforms.Select(t => t.Id));
        Assert.Equal(0, change.Transforms.Single().Transform.CropLeft);
    }

    [Fact]
    public void QuickLayoutsRotationAndExactBoxesAreUndoableChanges()
    {
        var scene = Scene(Item(1, "Camera", 0, 100, 100), Item(2, "Game", 1, 0, 0));

        var preset = Assert.IsType<LayoutChange>(ArrangePresenter.PlanPreset(ObsLayoutPreset.Fill, "Cover the whole picture", scene, LayoutSelection.One(1), Picture));
        Assert.Equal("Cover the whole picture: “Camera”", preset.Description);

        Assert.Equal(45, ArrangePresenter.PlanRotation(45, scene, LayoutSelection.One(1))!.Transforms.Single().Transform.Rotation, 6);
        Assert.Null(ArrangePresenter.PlanRotation(double.NaN, scene, LayoutSelection.One(1)));

        var exact = Assert.IsType<LayoutChange>(ArrangePresenter.PlanBox(new ObsBox(10, 20, 400, 200, 0), scene, LayoutSelection.Of([2, 1])));
        Assert.Equal([1], exact.Transforms.Select(t => t.Id));
        Assert.True(ObsLayoutMath.TryGetBox(exact.Transforms.Single().Transform, out var box));
        Assert.Equal(new ObsBox(10, 20, 400, 200, 0), box);
    }

    [Fact]
    public void BoxAlignmentOnlyChangesThingsInABox()
    {
        var free = Item(1, "Camera", 0, 100, 100);
        var boxed = free with { Id = 2, Index = 1, Transform = free.Transform with { BoundsType = ObsTransform.BoundsScaleInner, BoundsWidth = 400, BoundsHeight = 400 } };
        var scene = Scene(free, boxed);

        var change = Assert.IsType<LayoutChange>(ArrangePresenter.PlanBoxAlignment(ObsAlignment.TopLeft, scene, LayoutSelection.Of([1, 2])));

        Assert.Equal([2], change.Transforms.Select(t => t.Id));
        Assert.Equal(ObsAlignment.TopLeft, change.Transforms.Single().Transform.BoundsAlignment);
    }

    [Fact]
    public void ArrowKeyNudgesMergeIntoOneStepPerSelection()
    {
        var scene = Scene(Item(2, "A", 0, 100, 100), Item(5, "B", 1, 300, 300));

        var change = Assert.IsType<LayoutChange>(ArrangePresenter.PlanNudge(1, -10, scene, LayoutSelection.Of([5, 2])));

        Assert.Equal("nudge:2,5", change.MergeKey);
        Assert.Equal((101, 90), Position(change, 2));
        Assert.Equal("Move 2 things", change.Description);
        Assert.Null(ArrangePresenter.PlanNudge(0, 0, scene, LayoutSelection.One(2)));
        Assert.Null(ArrangePresenter.PlanNudge(double.NaN, 0, scene, LayoutSelection.One(2)));
        Assert.Null(ArrangePresenter.PlanNudge(1, 0, scene, LayoutSelection.None));
    }

    [Fact]
    public void ArrowKeysMoveOnePixelOrTenWithShift()
    {
        Assert.Equal((-1, 0), ArrangePresenter.NudgeForKey("ArrowLeft", shift: false));
        Assert.Equal((10, 0), ArrangePresenter.NudgeForKey("ArrowRight", shift: true));
        Assert.Equal((0, -10), ArrangePresenter.NudgeForKey("ArrowUp", shift: true));
        Assert.Equal((0, 1), ArrangePresenter.NudgeForKey("ArrowDown", shift: false));
        Assert.Null(ArrangePresenter.NudgeForKey("a", shift: false));
        Assert.Null(ArrangePresenter.NudgeForKey(null, shift: false));
    }

    [Theory]
    [InlineData("a", true, false, false, ArrangeCommand.SelectAll)]
    [InlineData("F", true, false, false, ArrangeCommand.FitToPicture)]
    [InlineData("s", true, false, false, ArrangeCommand.StretchToPicture)]
    [InlineData("d", true, false, false, ArrangeCommand.Center)]
    [InlineData("r", true, false, false, ArrangeCommand.Reset)]
    [InlineData("Home", true, false, false, ArrangeCommand.BringToFront)]
    [InlineData("ArrowUp", true, false, false, ArrangeCommand.BringForward)]
    [InlineData("ArrowDown", true, false, false, ArrangeCommand.SendBackward)]
    [InlineData("End", true, false, false, ArrangeCommand.SendToBack)]
    [InlineData("Escape", false, false, false, ArrangeCommand.Unselect)]
    [InlineData("z", true, false, false, null)]
    [InlineData("f", false, false, false, null)]
    [InlineData("f", true, true, false, null)]
    [InlineData("f", true, false, true, null)]
    [InlineData("ArrowUp", false, false, false, null)]
    [InlineData("", true, false, false, null)]
    public void KeysPickCommandsLikeOtherStreamingApps(string key, bool ctrl, bool shift, bool alt, ArrangeCommand? expected)
    {
        Assert.Equal(expected, ArrangePresenter.CommandForKey(key, ctrl, shift, alt));
    }

    [Fact]
    public void RightClickingEmptySpaceOffersSelectAllAndSnapping()
    {
        var scene = Scene(Item(1, "Camera", 0, 0, 0));

        var menu = ArrangePresenter.Menu(scene, LayoutSelection.None, snap: true);

        Assert.Equal([[ArrangeCommand.SelectAll], [ArrangeCommand.ToggleSnap]], Commands(menu));
        Assert.True(menu[1][0].Checked);
        Assert.Equal("Ctrl+A", menu[0][0].Shortcut);
        Assert.False(ArrangePresenter.Menu(Scene(), LayoutSelection.None, snap: false)[0][0].Enabled);
        Assert.False(ArrangePresenter.Menu(Scene(), LayoutSelection.None, snap: false)[1][0].Checked);
    }

    [Fact]
    public void RightClickingOneThingOffersItsOwnActions()
    {
        var item = Item(1, "Camera", 0, 0, 0);
        var scene = Scene(item with { Transform = item.Transform with { CropTop = 4 } });

        var menu = ArrangePresenter.Menu(scene, LayoutSelection.One(1), snap: true);

        Assert.Equal(
        [
            [ArrangeCommand.FitToPicture, ArrangeCommand.StretchToPicture, ArrangeCommand.Center, ArrangeCommand.Reset],
            [ArrangeCommand.TurnRight, ArrangeCommand.TurnLeft, ArrangeCommand.FlipHorizontally, ArrangeCommand.FlipVertically],
            [ArrangeCommand.BringToFront, ArrangeCommand.BringForward, ArrangeCommand.SendBackward, ArrangeCommand.SendToBack],
            [ArrangeCommand.RemoveCrop],
        ], Commands(menu));
        Assert.All(menu.SelectMany(g => g), i => Assert.True(i.Enabled));
        Assert.Equal("Ctrl+F", menu[0][0].Shortcut);
        Assert.Equal("Ctrl+Home", menu[2][0].Shortcut);
    }

    [Fact]
    public void RightClickingALockedThingOffersToUnlockIt()
    {
        var scene = Scene(Item(1, "Frame", 0, 0, 0, locked: true));

        var menu = ArrangePresenter.Menu(scene, LayoutSelection.One(1), snap: true);

        Assert.All(menu[0].Concat(menu[1]), i => Assert.False(i.Enabled));
        Assert.All(menu[2], i => Assert.True(i.Enabled));
        Assert.Equal(new ArrangeMenuItem(ArrangeCommand.Unlock, "Unlock it"), menu[^1].Single());
    }

    [Fact]
    public void RightClickingSeveralThingsOffersLiningUpAndSpreadingOut()
    {
        var scene = Scene(Item(1, "A", 0, 0, 0), Item(2, "B", 1, 300, 0), Item(3, "C", 2, 600, 0, locked: true));

        var two = ArrangePresenter.Menu(scene, LayoutSelection.Of([1, 2]), snap: true);
        Assert.Equal(
        [
            [ArrangeCommand.LineUpLeft, ArrangeCommand.LineUpCenters, ArrangeCommand.LineUpRight, ArrangeCommand.LineUpTops, ArrangeCommand.LineUpMiddles, ArrangeCommand.LineUpBottoms],
            [ArrangeCommand.SpreadAcross, ArrangeCommand.SpreadDown, ArrangeCommand.Center],
            [ArrangeCommand.TurnRight, ArrangeCommand.TurnLeft, ArrangeCommand.FlipHorizontally, ArrangeCommand.FlipVertically],
            [ArrangeCommand.BringToFront, ArrangeCommand.BringForward, ArrangeCommand.SendBackward, ArrangeCommand.SendToBack],
        ], Commands(two));
        Assert.All(two[0], i => Assert.True(i.Enabled));
        Assert.False(two[1][0].Enabled);
        Assert.True(two[1][2].Enabled);

        var three = ArrangePresenter.Menu(scene, LayoutSelection.Of([1, 2, 3]), snap: true);
        Assert.False(three[1][0].Enabled);
        Assert.Equal("Unlock them", three[^1].Single().Label);
    }

    [Fact]
    public void EverythingSheReadsIsInPlainWords()
    {
        var item = Item(1, "Camera", 0, 100, 100);
        var scene = Scene(item with { Transform = item.Transform with { CropLeft = 10 } }, Item(2, "Game", 1, 500, 500), Item(3, "Chat", 2, 900, 900, locked: true));
        var selections = new[] { LayoutSelection.None, LayoutSelection.One(1), LayoutSelection.One(3), LayoutSelection.Of([1, 2, 3]) };

        var words = new List<string>();
        foreach (var selection in selections)
        {
            words.AddRange(ArrangePresenter.Menu(scene, selection, snap: true).SelectMany(g => g).SelectMany(i => new[] { i.Label, i.Shortcut ?? "" }));
            foreach (var command in Enum.GetValues<ArrangeCommand>())
            {
                if (ArrangePresenter.Plan(command, scene, selection, Picture) is { } change) words.Add(change.Description);
            }
        }

        words.AddRange(ArrangePresenter.FitModes.SelectMany(m => new[] { m.Label, m.Description }));
        Assert.NotEmpty(words);
        foreach (var jargon in new[] { "OBS", "transform", "bounds", "source", "z-order", "scene item", "canvas", "align" })
        {
            Assert.DoesNotContain(words, w => w.Contains(jargon, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void ContextFollowsThePictureSizeTheEngineAndTheOverlay()
    {
        var scene = Scene(Item(1, "Camera", 0, 0, 0), Item(2, "Stream Studio overlay", 1, 0, 0));
        static ObsStudioState State(string? version, ObsVideoSettings? video) =>
            ObsStudioState.Disconnected("Stream Studio overlay") with
            {
                Video = video,
                Capabilities = ObsCapabilities.None with { ObsVersion = version },
            };

        var builtIn = ArrangePresenter.ContextFor(State("32.2.2", new ObsVideoSettings(2560, 1440, 1920, 1080, 60, 1)), scene);
        Assert.Equal((2560d, 1440d, true, (int?)2), (builtIn.CanvasWidth, builtIn.CanvasHeight, builtIn.BoxFlipStaysInPlace, builtIn.StayOnTop));

        var oldObs = ArrangePresenter.ContextFor(State("29.1.3", null), scene);
        Assert.Equal((1920d, 1080d, false), (oldObs.CanvasWidth, oldObs.CanvasHeight, oldObs.BoxFlipStaysInPlace));
        Assert.True(ArrangePresenter.ContextFor(State("30.0.0", null), scene).BoxFlipStaysInPlace);
        Assert.False(ArrangePresenter.ContextFor(State(null, null), scene).BoxFlipStaysInPlace);

        Assert.Null(ArrangePresenter.ContextFor(State("32.0.1", null), scene, keepOverlayOnTop: false).StayOnTop);
        Assert.Null(ArrangePresenter.ContextFor(State("32.0.1", null), Scene(Item(1, "Camera", 0, 0, 0))).StayOnTop);
        Assert.Null(ArrangePresenter.ContextFor(State("32.0.1", null), null).StayOnTop);
    }

    [Fact]
    public void SavedLayoutsGoBackAsOneStepAndDoNothingTheSecondTime()
    {
        var scene = Scene(Item(1, "Camera", 0, 100, 100), Item(2, "Chat", 1, 300, 300));
        var layout = new SavedLayout
        {
            Name = "Corner cam",
            CanvasWidth = 1920,
            CanvasHeight = 1080,
            Items = [new SavedLayoutItem { SourceName = "Camera", Kind = ObsSourceKind.Picture, X = 1600, Y = 900, Width = 200, Height = 100 }],
        };

        var change = Assert.IsType<LayoutChange>(ArrangePresenter.PlanSavedLayout(layout, scene, LayoutSelection.One(2), Picture));

        Assert.Equal("Use the layout “Corner cam”", change.Description);
        Assert.Equal([2], change.Transforms.Select(t => t.Id));
        Assert.Equal((1600d, 900d), Position(change, 2));
        Assert.Null(change.BottomFirst);

        var moved = Scene(Item(1, "Camera", 0, 100, 100), Item(2, "Chat", 1, 1600, 900));
        Assert.Null(ArrangePresenter.PlanSavedLayout(layout, moved, LayoutSelection.One(2), Picture));
        Assert.Null(ArrangePresenter.PlanSavedLayout(layout, null, LayoutSelection.One(2), Picture));
    }

    [Fact]
    public void RightClickingInTikToksPictureOffersMatchTwitchAndHidingInsteadOfTheOrder()
    {
        var scene = Scene(Item(1, "Camera", 0, 0, 0), Item(2, "Chat", 1, 300, 0), Item(3, "Frame", 2, 600, 0, locked: true));
        var view = TikTok(scene, hidden: [2], following: [1, 3]);

        var camera = ArrangePresenter.Menu(view.Scene, LayoutSelection.One(1), snap: true, view);
        Assert.Equal(
        [
            [ArrangeCommand.FitToPicture, ArrangeCommand.StretchToPicture, ArrangeCommand.Center, ArrangeCommand.Reset],
            [ArrangeCommand.TurnRight, ArrangeCommand.TurnLeft, ArrangeCommand.FlipHorizontally, ArrangeCommand.FlipVertically],
            [ArrangeCommand.MatchMain, ArrangeCommand.ToggleTikTok],
        ], Commands(camera));

        // It already follows Twitch's picture, so there's nothing to match.
        Assert.Equal(new ArrangeMenuItem(ArrangeCommand.MatchMain, "Match Twitch", Enabled: false), camera[2][0]);
        Assert.Equal("Hide on TikTok", camera[2][1].Label);

        var chat = TikTokGroup(ArrangePresenter.Menu(view.Scene, LayoutSelection.One(2), snap: true, view));
        Assert.True(chat[0].Enabled);
        Assert.Equal("Show on TikTok", chat[1].Label);

        var both = ArrangePresenter.Menu(view.Scene, LayoutSelection.Of([1, 2]), snap: true, view);
        Assert.Equal("Hide on TikTok", TikTokGroup(both)[1].Label);
        Assert.DoesNotContain(both.SelectMany(g => g), i => i.Command is ArrangeCommand.BringToFront or ArrangeCommand.SendToBack);
        Assert.False(TikTokGroup(ArrangePresenter.Menu(view.Scene, LayoutSelection.One(3), snap: true, view))[0].Enabled);
        Assert.Equal(2, ArrangePresenter.Menu(view.Scene, LayoutSelection.None, snap: true, view).Count);
    }

    [Fact]
    public void HidingOnTikTokKeepsTwitchAndShowsAgainOnlyWhenAllAreHidden()
    {
        var scene = Scene(Item(1, "Camera", 0, 0, 0), Item(2, "Chat", 1, 300, 0), Item(3, "Frame", 2, 600, 0, locked: true));
        var view = TikTok(scene, hidden: [2, 3], following: [1, 2, 3]);

        var hide = Assert.IsType<TikTokToggle>(ArrangePresenter.PlanTikTokToggle(view, LayoutSelection.One(1)));
        Assert.Equal(("Gaming", false), (hide.SceneName, hide.Show));
        Assert.Equal("“Camera” hidden on TikTok. Twitch still shows it.", hide.Description);
        Assert.Equal([new TikTokItemChange(1) { Shown = false }], hide.Changes);

        var some = Assert.IsType<TikTokToggle>(ArrangePresenter.PlanTikTokToggle(view, LayoutSelection.Of([1, 2])));
        Assert.False(some.Show);
        Assert.Equal("2 things hidden on TikTok. Twitch still shows them.", some.Description);

        // Locked things can be hidden and shown too: that isn't moving them.
        var show = Assert.IsType<TikTokToggle>(ArrangePresenter.PlanTikTokToggle(view, LayoutSelection.Of([2, 3])));
        Assert.True(show.Show);
        Assert.Equal("2 things shown on TikTok again.", show.Description);
        Assert.Equal([2, 3], show.Changes.Select(c => c.Id).Order());
        Assert.All(show.Changes, c => Assert.Equal((true, false, null), (c.Shown, c.Reset, c.Transform)));

        Assert.Null(ArrangePresenter.PlanTikTokToggle(null, LayoutSelection.One(1)));
        Assert.Null(ArrangePresenter.PlanTikTokToggle(view, LayoutSelection.None));
        Assert.Null(ArrangePresenter.PlanTikTokToggle(view, LayoutSelection.One(99)));
    }

    [Fact]
    public void MatchTwitchLeavesLockedThingsAlone()
    {
        var scene = Scene(Item(1, "Camera", 0, 0, 0), Item(3, "Frame", 2, 600, 0, locked: true));

        var change = Assert.IsType<LayoutChange>(ArrangePresenter.Plan(ArrangeCommand.MatchMain, scene, LayoutSelection.Of([1, 3]), Picture));

        Assert.Equal("Match Twitch: “Camera”", change.Description);
        Assert.Equal([1], change.MatchMain);
        Assert.Empty(change.Transforms);
        Assert.Null(change.BottomFirst);
        Assert.Null(ArrangePresenter.Plan(ArrangeCommand.MatchMain, scene, LayoutSelection.One(3), Picture));
    }

    [Fact]
    public void OnlyTheFrontToBackCommandsChangeTheOrder()
    {
        var order = Enum.GetValues<ArrangeCommand>().Where(ArrangePresenter.ChangesOrder).ToArray();

        Assert.Equal([ArrangeCommand.BringToFront, ArrangeCommand.BringForward, ArrangeCommand.SendBackward, ArrangeCommand.SendToBack], order.Order());
    }

    [Fact]
    public void TikTokWordsArePlainToo()
    {
        var scene = Scene(Item(1, "Camera", 0, 0, 0), Item(2, "Chat", 1, 300, 0));
        var view = TikTok(scene, hidden: [2], following: [1]);
        var words = new List<string>();
        foreach (var selection in new[] { LayoutSelection.One(1), LayoutSelection.One(2), LayoutSelection.Of([1, 2]) })
        {
            words.AddRange(ArrangePresenter.Menu(view.Scene, selection, snap: true, view).SelectMany(g => g).Select(i => i.Label));
            words.Add(ArrangePresenter.PlanTikTokToggle(view, selection)!.Description);
            if (ArrangePresenter.Plan(ArrangeCommand.MatchMain, view.Scene, selection, Picture) is { } change) words.Add(change.Description);
        }

        foreach (var jargon in new[] { "OBS", "transform", "bounds", "source", "canvas", "9:16", "portrait" })
        {
            Assert.DoesNotContain(words, w => w.Contains(jargon, StringComparison.OrdinalIgnoreCase));
        }

        // "Flip vertically" is plain; "the vertical picture" isn't how she talks about TikTok.
        Assert.DoesNotContain(words, w => Regex.IsMatch(w, @"\bvertical\b", RegexOptions.IgnoreCase));
    }

    [Fact]
    public void AChatBoxFromAnotherSiteGetsAPlainNoteOnTikTok()
    {
        var scene = Scene(Item(1, "Camera", 0, 0, 0), Item(2, "Chat box", 1, 300, 0), Item(3, "Big chat", 2, 600, 0));
        var hidden = TikTok(scene, hidden: [2, 3], following: [1, 2, 3]) with { ChatBoxes = new HashSet<int> { 2, 3 } };
        var oneShown = TikTok(scene, hidden: [2], following: [1, 2, 3]) with { ChatBoxes = new HashSet<int> { 2, 3 } };
        var item = (int id) => scene.Items.Single(i => i.Id == id);

        Assert.Equal(
            "Chat from other sites stays off TikTok, because TikTok's rules for going live don't allow it. Twitch still shows it.",
            ArrangePresenter.TikTokChatNote(hidden, [item(1), item(2)]));
        Assert.Equal(
            "You chose to show chat from another site on TikTok. TikTok's rules for going live don't allow that, so hiding it on TikTok is the safer choice.",
            ArrangePresenter.TikTokChatNote(oneShown, [item(2), item(3)]));

        Assert.Null(ArrangePresenter.TikTokChatNote(hidden, [item(1)]));
        Assert.Null(ArrangePresenter.TikTokChatNote(hidden, []));
        Assert.Null(ArrangePresenter.TikTokChatNote(null, [item(2)]));
        Assert.Null(ArrangePresenter.TikTokChatNote(TikTok(scene, hidden: [], following: [1, 2, 3]), [item(2)]));
    }

    private static IReadOnlyList<ArrangeMenuItem> TikTokGroup(IReadOnlyList<IReadOnlyList<ArrangeMenuItem>> menu) =>
        menu.Single(g => g.Any(i => i.Command == ArrangeCommand.ToggleTikTok));

    private static TikTokLayoutView TikTok(ObsScene scene, int[] hidden, int[] following) =>
        new(scene.Name, 1080, 1920, false, scene with { Items = scene.Items.Select(i => i with { Enabled = !hidden.Contains(i.Id) }).ToArray() }, hidden.ToHashSet(), following.ToHashSet());

    private static (double X, double Y) Position(LayoutChange change, int id)
    {
        var t = change.Transforms.Single(i => i.Id == id).Transform;
        return (Math.Round(t.PositionX, 6), Math.Round(t.PositionY, 6));
    }

    private static List<List<ArrangeCommand>> Commands(IReadOnlyList<IReadOnlyList<ArrangeMenuItem>> menu) =>
        menu.Select(g => g.Select(i => i.Command).ToList()).ToList();

    private static ObsSceneItem Item(int id, string name, int index, double x, double y, bool locked = false) =>
        new(id, name, "image_source", ObsSourceKind.Picture, index, Enabled: true, locked, IsGroup: false,
            ObsTransform.Identity with { SourceWidth = 200, SourceHeight = 100, PositionX = x, PositionY = y, Alignment = ObsAlignment.TopLeft });

    private static ObsScene Scene(params ObsSceneItem[] items) => new("Gaming", 0, items.OrderByDescending(i => i.Index).ToArray());
}
