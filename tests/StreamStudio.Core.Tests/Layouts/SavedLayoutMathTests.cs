using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Layouts;

public sealed class SavedLayoutMathTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 20, 0, 0, TimeSpan.FromHours(-7));

    [Fact]
    public void SavingAndPuttingBackRestoresEveryItem()
    {
        var camera = Plain(1280, 720) with { CropLeft = 100, CropRight = 100, ScaleX = -0.5, ScaleY = 0.5, Rotation = 10, PositionX = 1500, PositionY = 800 };
        var game = ObsLayoutMath.ApplyBox(ObsLayoutMath.ApplyPreset(Plain(1920, 1080), ObsLayoutPreset.Fit, 1920, 1080), new ObsBox(0, 0, 1440, 810, 0))!;
        var frame = ObsLayoutMath.ApplyBox(ObsLayoutMath.ApplyPreset(Plain(1920, 1080) with { CropToBounds = false }, ObsLayoutPreset.Fill, 1920, 1080), new ObsBox(100, 100, 400, 400, 0))!;
        var scene = Scene(Item(3, "Frame", ObsSourceKind.Picture, frame), Item(2, "Camera", ObsSourceKind.Camera, camera), Item(1, "Game", ObsSourceKind.Game, game));

        var layout = SavedLayoutMath.Capture("Just chatting", scene, 1920, 1080, Now)!;
        var messed = Scene(
            Item(3, "Frame", ObsSourceKind.Picture, ObsLayoutMath.Move(frame, 300, -40)),
            Item(2, "Camera", ObsSourceKind.Camera, ObsLayoutMath.Reset(camera, 1920, 1080)),
            Item(1, "Game", ObsSourceKind.Game, ObsLayoutMath.ApplyPreset(game, ObsLayoutPreset.Fill, 1920, 1080)));
        var changes = SavedLayoutMath.Apply(layout, messed, [], 1920, 1080, boxFlipStaysInPlace: true);

        Assert.Equal(3, changes.Matched);
        Assert.Null(changes.BottomFirstOrder);
        var restored = changes.Transforms.ToDictionary(c => c.Id, c => c.Transform);
        AssertSameLook(camera, restored[2]);
        AssertSameLook(game, restored[1]);
        AssertSameLook(frame, restored[3]);
        Assert.True(restored[3].CropToBounds);
        Assert.Equal((100, 100), (restored[2].CropLeft, restored[2].CropRight));
    }

    [Fact]
    public void PuttingBackTheSameLayoutChangesNothing()
    {
        var scene = Scene(
            Item(2, "Cam", ObsSourceKind.Camera, Box(1440, 810, 480, 270)),
            Item(1, "Game", ObsSourceKind.Game, ObsLayoutMath.ApplyPreset(Plain(1920, 1080), ObsLayoutPreset.Fit, 1920, 1080)));
        var layout = SavedLayoutMath.Capture("Same", scene, 1920, 1080, Now)!;

        Assert.True(SavedLayoutMath.Apply(layout, scene, [], 1920, 1080, true).IsEmpty);
    }

    [Fact]
    public void SoundsAndThingsWithoutAPictureAreLeftOut()
    {
        var scene = Scene(
            Item(1, "Mic", ObsSourceKind.Microphone, Plain(0, 0)),
            Item(2, "Camera (off)", ObsSourceKind.Camera, Plain(0, 0)),
            Item(3, "Logo", ObsSourceKind.Picture, Plain(200, 200)));

        var layout = SavedLayoutMath.Capture("  Logo   only  ", scene, 1920, 1080, Now)!;

        Assert.Equal("Logo only", layout.Name);
        Assert.Equal("Logo", Assert.Single(layout.Items).SourceName);
        Assert.Null(SavedLayoutMath.Capture("Nothing", scene.Take(2), 1920, 1080, Now));
    }

    [Fact]
    public void ItemsAreMatchedByNameThenByKind()
    {
        var saved = Scene(
            Item(1, "Cam A", ObsSourceKind.Camera, Box(1440, 810, 480, 270)),
            Item(2, "Game capture", ObsSourceKind.Game, Box(0, 0, 1440, 810)));
        var layout = SavedLayoutMath.Capture(null, saved, 1920, 1080, Now)!;
        var other = Scene(
            Item(7, "Facecam", ObsSourceKind.Camera, Box(0, 0, 640, 360)),
            Item(8, "Logo", ObsSourceKind.Picture, Box(10, 10, 100, 100)),
            Item(9, "Game capture", ObsSourceKind.Game, Box(0, 0, 1920, 1080)));

        var changes = SavedLayoutMath.Apply(layout, other, [], 1920, 1080, true);

        Assert.Equal("My layout", layout.Name);
        Assert.Equal(2, changes.Matched);
        var moved = changes.Transforms.ToDictionary(c => c.Id, c => BoxOf(c.Transform));
        Assert.Equal([7, 9], moved.Keys.Order());
        AssertBox(new ObsBox(1440, 810, 480, 270, 0), moved[7]);
        AssertBox(new ObsBox(0, 0, 1440, 810, 0), moved[9]);
    }

    [Fact]
    public void AOneItemLayoutGoesOnTheSelectedItems()
    {
        var layout = SavedLayoutMath.Capture("Corner", Scene(Item(1, "Cam", ObsSourceKind.Camera, Box(1440, 810, 480, 270))), 1920, 1080, Now)!;
        var scene = Scene(
            Item(5, "Picture 1", ObsSourceKind.Picture, Box(0, 0, 100, 100)),
            Item(6, "Picture 2", ObsSourceKind.Picture, Box(200, 0, 100, 100)),
            Item(7, "Cam", ObsSourceKind.Camera, Box(0, 0, 640, 360)));

        var changes = SavedLayoutMath.Apply(layout, scene, [5, 6], 1920, 1080, true);

        Assert.Equal([5, 6], changes.Transforms.Select(c => c.Id).Order());
        Assert.All(changes.Transforms, c => AssertBox(new ObsBox(1440, 810, 480, 270, 0), BoxOf(c.Transform)));
        Assert.Null(changes.BottomFirstOrder);
    }

    [Fact]
    public void TheStackingOrderFollowsTheLayoutInTheSamePlaces()
    {
        var layout = SavedLayoutMath.Capture("Cam over game", Scene(
            Item(1, "Cam", ObsSourceKind.Camera, Box(0, 0, 100, 100)),
            Item(2, "Game", ObsSourceKind.Game, Box(0, 0, 1920, 1080))), 1920, 1080, Now)!;
        var scene = Scene(
            Item(5, "Stream Studio overlay", ObsSourceKind.Overlay, Box(0, 0, 1920, 1080)),
            Item(2, "Game", ObsSourceKind.Game, Box(0, 0, 1920, 1080)),
            Item(7, "Logo", ObsSourceKind.Picture, Box(0, 0, 50, 50)),
            Item(4, "Cam", ObsSourceKind.Camera, Box(0, 0, 100, 100)),
            Item(1, "Background", ObsSourceKind.Picture, Box(0, 0, 1920, 1080)));

        var changes = SavedLayoutMath.Apply(layout, scene, [], 1920, 1080, true);

        Assert.Equal([1, 2, 7, 4, 5], changes.BottomFirstOrder);
        Assert.Empty(changes.Transforms);
    }

    [Fact]
    public void LockedItemsStayExactlyAsTheyAre()
    {
        var layout = SavedLayoutMath.Capture("Two", Scene(
            Item(1, "Cam", ObsSourceKind.Camera, Box(10, 10, 100, 100)),
            Item(2, "Game", ObsSourceKind.Game, Box(0, 0, 1920, 1080))), 1920, 1080, Now)!;
        var scene = Scene(
            Item(2, "Game", ObsSourceKind.Game, Box(0, 0, 960, 540)) with { Locked = true },
            Item(1, "Cam", ObsSourceKind.Camera, Box(500, 500, 100, 100)));

        var changes = SavedLayoutMath.Apply(layout, scene, [], 1920, 1080, true);

        Assert.Equal(1, Assert.Single(changes.Transforms).Id);
        Assert.Null(changes.BottomFirstOrder);
    }

    [Fact]
    public void BoxesScaleWithTheCanvas()
    {
        var layout = SavedLayoutMath.Capture("Big", Scene(Item(1, "Cam", ObsSourceKind.Camera, Box(1920, 1080, 640, 360))), 2560, 1440, Now)!;

        var changes = SavedLayoutMath.Apply(layout, Scene(Item(1, "Cam", ObsSourceKind.Camera, Box(0, 0, 100, 100))), [], 1920, 1080, true);

        AssertBox(new ObsBox(1440, 810, 480, 270, 0), BoxOf(Assert.Single(changes.Transforms).Transform));
    }

    [Fact]
    public void OldObsGetsAFilledAndFlippedPictureItCanShow()
    {
        var entry = new SavedLayoutItem { SourceName = "Game", Kind = ObsSourceKind.Game, X = 0, Y = 0, Width = 1080, Height = 1080, Fit = ObsFitMode.Fill, FlipHorizontally = true };

        var placed = SavedLayoutMath.Place(Plain(1920, 1080), entry, 1, 1, boxFlipStaysInPlace: false);

        Assert.False(placed.HasBounds);
        Assert.True(placed.ScaleX < 0);
        Assert.Equal((420, 420), (placed.CropLeft, placed.CropRight));
        AssertBox(new ObsBox(0, 0, 1080, 1080, 0), BoxOf(placed));
    }

    [Fact]
    public void NewObsKeepsTheBoxAndFlipsInsideIt()
    {
        var entry = new SavedLayoutItem { X = 100, Y = 50, Width = 640, Height = 360, Fit = ObsFitMode.Stretch, FlipVertically = true, BoxAlignment = ObsAlignment.TopLeft };

        var placed = SavedLayoutMath.Place(Plain(1920, 1080) with { CropToBounds = false }, entry, 1, 1, boxFlipStaysInPlace: true);

        Assert.Equal(ObsFitMode.Stretch, ObsLayoutMath.FitModeOf(placed));
        Assert.Equal(ObsAlignment.TopLeft, placed.BoundsAlignment);
        Assert.False(placed.CropToBounds);
        Assert.True(placed.ScaleY < 0);
        AssertBox(new ObsBox(100, 50, 640, 360, 0), BoxOf(placed));
    }

    [Fact]
    public void ACameraThatIsOffGetsABoxInTheSavedSpot()
    {
        var entry = new SavedLayoutItem { SourceName = "Cam", Kind = ObsSourceKind.Camera, X = 100, Y = 100, Width = 320, Height = 180, Fit = ObsFitMode.Free, CropLeft = 0.2 };

        var placed = SavedLayoutMath.Place(Plain(0, 0), entry, 1, 1, true);

        Assert.Equal(ObsFitMode.Fit, ObsLayoutMath.FitModeOf(placed));
        Assert.Equal(0, placed.CropLeft);
        AssertBox(new ObsBox(100, 100, 320, 180, 0), BoxOf(placed));
    }

    [Fact]
    public void CropNeverLeavesLessThanTwoPixels()
    {
        var entry = new SavedLayoutItem { X = 0, Y = 0, Width = 100, Height = 100, Fit = ObsFitMode.Fit, CropLeft = 0.8, CropRight = 0.8, CropTop = double.NaN, CropBottom = 2 };

        var placed = SavedLayoutMath.Place(Plain(100, 50), entry, 1, 1, true);

        Assert.Equal(98, placed.CropLeft + placed.CropRight);
        Assert.Equal((0, 48), (placed.CropTop, placed.CropBottom));
    }

    [Theory]
    [InlineData("  Just   chatting ", "Just chatting")]
    [InlineData("", "My layout")]
    [InlineData(null, "My layout")]
    public void NamesAreTidied(string? name, string expected) => Assert.Equal(expected, SavedLayoutMath.CleanName(name));

    [Fact]
    public void LongNamesAreShortened() => Assert.Equal(SavedLayoutMath.MaxNameLength, SavedLayoutMath.CleanName(new string('a', 80)).Length);

    internal static ObsTransform Plain(double width, double height) => ObsTransform.Identity with { SourceWidth = width, SourceHeight = height };

    internal static ObsTransform Box(double x, double y, double width, double height) =>
        ObsLayoutMath.ApplyBox(Plain(1920, 1080), new ObsBox(x, y, width, height, 0))!;

    internal static ObsSceneItem Item(int id, string name, ObsSourceKind kind, ObsTransform transform) =>
        new(id, name, null, kind, 0, true, false, false, transform);

    internal static ObsSceneItem[] Scene(params ObsSceneItem[] topFirst) =>
        topFirst.Select((item, i) => item with { Index = topFirst.Length - 1 - i }).ToArray();

    private static ObsBox BoxOf(ObsTransform t)
    {
        Assert.True(ObsLayoutMath.TryGetBox(t, out var box));
        return box;
    }

    private static void AssertSameLook(ObsTransform expected, ObsTransform actual)
    {
        AssertBox(BoxOf(expected), BoxOf(actual));
        Assert.Equal(ObsLayoutMath.FitModeOf(expected), ObsLayoutMath.FitModeOf(actual));
        Assert.Equal(expected.ScaleX < 0, actual.ScaleX < 0);
        Assert.Equal(expected.ScaleY < 0, actual.ScaleY < 0);
        Assert.Equal((expected.CropLeft, expected.CropTop, expected.CropRight, expected.CropBottom), (actual.CropLeft, actual.CropTop, actual.CropRight, actual.CropBottom));
    }

    private static void AssertBox(ObsBox expected, ObsBox actual)
    {
        Assert.Equal(expected.X, actual.X, 4);
        Assert.Equal(expected.Y, actual.Y, 4);
        Assert.Equal(expected.Width, actual.Width, 4);
        Assert.Equal(expected.Height, actual.Height, 4);
        Assert.Equal(expected.Rotation, actual.Rotation, 4);
    }
}
