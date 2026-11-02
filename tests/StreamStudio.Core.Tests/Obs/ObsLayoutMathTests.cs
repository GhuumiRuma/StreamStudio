using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsLayoutMathTests
{
    public static IEnumerable<object[]> Canvases() => [[1920d, 1080d], [1280d, 720d]];

    [Theory]
    [MemberData(nameof(Canvases))]
    public void PresetsStayInsideExpectedCanvasRegions(double width, double height)
    {
        var source = Transform(1920, 1080);
        foreach (var preset in Enum.GetValues<ObsLayoutPreset>())
        {
            var placed = ObsLayoutMath.ApplyPreset(source, preset, width, height);
            Assert.True(ObsLayoutMath.TryGetBox(placed, out var box), preset.ToString());
            Assert.True(box.Width >= ObsLayoutMath.MinimumSize, preset.ToString());
            Assert.True(box.Height >= ObsLayoutMath.MinimumSize, preset.ToString());
            if (preset == ObsLayoutPreset.TikTokSafeZone) Assert.True(ObsLayoutMath.IsInsideTikTokZone(box, width, height), preset.ToString());
        }
    }

    [Theory]
    [InlineData(ObsLayoutPreset.TopHalf, 0d)]
    [InlineData(ObsLayoutPreset.BottomHalf, 960d)]
    public void HalvesFitTheGameIntoTheTopOrBottomOfTikToksPicture(ObsLayoutPreset preset, double top)
    {
        var placed = ObsLayoutMath.ApplyPreset(Transform(1920, 1080), preset, 1080, 1920);

        Assert.Equal(ObsTransform.BoundsScaleInner, placed.BoundsType);
        Assert.Equal((1080d, 960d), (placed.BoundsWidth, placed.BoundsHeight));
        Assert.Equal(ObsAlignment.Center, placed.BoundsAlignment);
        Assert.True(ObsLayoutMath.TryGetBox(placed, out var box));
        Assert.Equal((0d, top, 1080d, 960d), (Math.Round(box.X, 6), Math.Round(box.Y, 6), Math.Round(box.Width, 6), Math.Round(box.Height, 6)));
    }

    [Theory]
    [InlineData(0d, ObsTransform.BoundsNone)]
    [InlineData(25d, ObsTransform.BoundsNone)]
    [InlineData(0d, ObsTransform.BoundsScaleInner)]
    [InlineData(33d, ObsTransform.BoundsScaleInner)]
    public void TransformBoxRoundTrips(double rotation, string boundsType)
    {
        var transform = Transform(640, 360) with { Rotation = rotation, BoundsType = boundsType, BoundsWidth = boundsType == ObsTransform.BoundsNone ? 0 : 640, BoundsHeight = boundsType == ObsTransform.BoundsNone ? 0 : 360 };
        var target = new ObsBox(100, 80, 320, 180, rotation);
        var applied = Assert.IsType<ObsTransform>(ObsLayoutMath.ApplyBox(transform, target));

        Assert.True(ObsLayoutMath.TryGetBox(applied, out var actual));
        Assert.Equal(target.X, actual.X, 6);
        Assert.Equal(target.Y, actual.Y, 6);
        Assert.Equal(target.Width, actual.Width, 6);
        Assert.Equal(target.Height, actual.Height, 6);
        Assert.Equal(target.Rotation, actual.Rotation, 6);
    }

    [Fact]
    public void CropKeepsBoundsSafeAndSnapsPercentages()
    {
        var transform = Transform(1000, 500) with { ScaleX = 0.5, ScaleY = 0.5 };
        var cropped = ObsLayoutMath.WithCrop(transform, 100, 50, 900, 480);
        Assert.True(cropped.CropLeft + cropped.CropRight <= 998);
        Assert.True(cropped.CropTop + cropped.CropBottom <= 498);
        Assert.Equal(25, ObsLayoutMath.CropToPercent(250, 1000));
        Assert.Equal(125, ObsLayoutMath.PercentToCrop(25, 500));
    }

    [Fact]
    public void ApplyBoxEnforcesMinimumBounds()
    {
        var transform = Transform(100, 100) with { BoundsType = ObsTransform.BoundsScaleInner, BoundsWidth = 1, BoundsHeight = 1 };
        var applied = Assert.IsType<ObsTransform>(ObsLayoutMath.ApplyBox(transform, new ObsBox(0, 0, -10, double.NaN, 0)));
        Assert.True(applied.BoundsWidth >= ObsLayoutMath.MinimumSize);
        Assert.True(applied.BoundsHeight >= ObsLayoutMath.MinimumSize);
    }

    [Fact]
    public void CropToBoundsIsReadAndOnlySentWhenTheEngineReportsIt()
    {
        using var withField = System.Text.Json.JsonDocument.Parse("""{"positionX":1,"cropToBounds":true,"boundsType":"OBS_BOUNDS_SCALE_OUTER","boundsWidth":10,"boundsHeight":10}""");
        using var withoutField = System.Text.Json.JsonDocument.Parse("""{"positionX":1}""");

        var modern = ObsTransform.FromJson(withField.RootElement);
        var old = ObsTransform.FromJson(withoutField.RootElement);

        Assert.True(modern.CropToBounds);
        Assert.Null(old.CropToBounds);
        Assert.True(modern.ToRequestJson()["cropToBounds"]!.GetValue<bool>());
        Assert.False(old.ToRequestJson().ContainsKey("cropToBounds"));
        Assert.False((modern with { CropToBounds = false }).ToRequestJson()["cropToBounds"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(ObsAlignment.TopLeft, 0d)]
    [InlineData(ObsAlignment.Center, 30d)]
    [InlineData(ObsAlignment.BottomRight, 270d)]
    public void FlippingAPlainPictureKeepsItsBoxAndFlipsBack(int alignment, double rotation)
    {
        var start = Assert.IsType<ObsTransform>(ObsLayoutMath.ApplyBox(Transform(640, 360) with { Alignment = alignment }, new ObsBox(300, 200, 480, 270, rotation)));
        Assert.True(ObsLayoutMath.TryGetBox(start, out var before));

        var flipped = ObsLayoutMath.Flip(start, horizontal: true);
        var flippedTwice = ObsLayoutMath.Flip(ObsLayoutMath.Flip(flipped, horizontal: false), horizontal: false);

        Assert.True(ObsLayoutMath.IsFlippedHorizontally(flipped));
        Assert.False(ObsLayoutMath.IsFlippedVertically(flippedTwice));
        Assert.True(ObsLayoutMath.TryGetBox(flipped, out var after));
        AssertBox(before, after);
        var back = ObsLayoutMath.Flip(flippedTwice, horizontal: true);
        Assert.Equal(start.PositionX, back.PositionX, 6);
        Assert.Equal(start.PositionY, back.PositionY, 6);
        Assert.Equal(start.ScaleX, back.ScaleX, 9);
    }

    [Fact]
    public void FlippingABoxedPictureOnlyMirrorsItWhenTheEngineKeepsItInTheBox()
    {
        var boxed = Transform(1920, 1080) with { BoundsType = ObsTransform.BoundsScaleInner, BoundsAlignment = ObsAlignment.Right, BoundsWidth = 800, BoundsHeight = 800, PositionX = 100, PositionY = 50 };

        var modern = ObsLayoutMath.Flip(boxed, horizontal: true);

        Assert.Equal(boxed with { ScaleX = -1 }, modern);
    }

    [Fact]
    public void FlippingABoxedPictureOnOldObsKeepsThePictureWhereItShows()
    {
        var boxed = Transform(1920, 1080) with { BoundsType = ObsTransform.BoundsScaleInner, BoundsAlignment = ObsAlignment.Right, BoundsWidth = 800, BoundsHeight = 800, PositionX = 100, PositionY = 50 };
        Assert.True(ObsLayoutMath.TryGetPictureBox(boxed, out var picture));

        var old = ObsLayoutMath.Flip(boxed, horizontal: true, boxFlipStaysInPlace: false);

        Assert.False(old.HasBounds);
        Assert.True(ObsLayoutMath.IsFlippedHorizontally(old));
        Assert.True(ObsLayoutMath.TryGetBox(old, out var after));
        AssertBox(picture, after);
        AssertBox(new ObsBox(100, 225, 800, 450, 0), picture);
    }

    [Fact]
    public void TurningKeepsTheCentreAndGoesAllTheWayRound()
    {
        var start = Assert.IsType<ObsTransform>(ObsLayoutMath.ApplyBox(Transform(400, 200), new ObsBox(100, 100, 400, 200, 0)));

        var quarter = ObsLayoutMath.RotateBy(start, 90);
        Assert.True(ObsLayoutMath.TryGetBox(quarter, out var box));
        Assert.Equal(90, box.Rotation, 6);
        Assert.Equal(300, box.CenterX, 6);
        Assert.Equal(200, box.CenterY, 6);
        var (left, top, right, bottom) = ObsLayoutMath.AxisAlignedBounds(box);
        Assert.Equal(200, right - left, 6);
        Assert.Equal(400, bottom - top, 6);

        var full = ObsLayoutMath.RotateBy(ObsLayoutMath.RotateBy(ObsLayoutMath.RotateBy(quarter, 90), 90), 90);
        Assert.Equal(0, full.Rotation, 6);
        Assert.Equal(start.PositionX, full.PositionX, 6);
        Assert.Equal(start.PositionY, full.PositionY, 6);
        Assert.Equal(180, ObsLayoutMath.RotateBy(start, -180).Rotation, 6);
    }

    [Theory]
    [InlineData(ObsFitMode.Fit, ObsTransform.BoundsScaleInner)]
    [InlineData(ObsFitMode.Fill, ObsTransform.BoundsScaleOuter)]
    [InlineData(ObsFitMode.Stretch, ObsTransform.BoundsStretch)]
    public void FitFillAndStretchKeepTheBox(ObsFitMode mode, string boundsType)
    {
        var start = Assert.IsType<ObsTransform>(ObsLayoutMath.ApplyBox(Transform(1920, 1080) with { CropToBounds = false, Rotation = 10 }, new ObsBox(200, 100, 600, 600, 10)));
        Assert.True(ObsLayoutMath.TryGetBox(start, out var before));

        var next = ObsLayoutMath.WithFitMode(start, mode, 1920, 1080);

        Assert.Equal(boundsType, next.BoundsType);
        Assert.Equal(mode, ObsLayoutMath.FitModeOf(next));
        Assert.Equal(mode == ObsFitMode.Fill, next.CropToBounds);
        Assert.True(ObsLayoutMath.TryGetBox(next, out var after));
        AssertBox(before, after);
        Assert.Equal(0, next.CropLeft);
    }

    [Fact]
    public void FillTrimsWithCropWhenTheEngineCantCropToTheBox()
    {
        var start = Transform(1920, 1080) with { BoundsType = ObsTransform.BoundsScaleInner, BoundsWidth = 540, BoundsHeight = 540 };

        var filled = ObsLayoutMath.WithFitMode(start, ObsFitMode.Fill, 1920, 1080);

        Assert.Null(filled.CropToBounds);
        Assert.Equal(420, filled.CropLeft);
        Assert.Equal(420, filled.CropRight);
        Assert.Equal(0, filled.CropTop + filled.CropBottom);
        Assert.True(ObsLayoutMath.TryGetPictureBox(filled, out var picture));
        AssertBox(new ObsBox(0, 0, 540, 540, 0), picture);

        var wider = Assert.IsType<ObsTransform>(ObsLayoutMath.ApplyBoxKeepingFill(filled, new ObsBox(0, 0, 1080, 540, 0)));
        Assert.Equal(0, wider.CropLeft + wider.CropRight);
        Assert.Equal(960, wider.SourceHeight - wider.CropTop - wider.CropBottom, 0);
        Assert.Equal(wider.CropTop, wider.CropBottom);
    }

    [Fact]
    public void ResetIsLikeObsAndKeepsPicturelessItemsVisible()
    {
        var messy = Transform(1280, 720) with { PositionX = 500, Rotation = 45, ScaleX = -2, ScaleY = 0.5, BoundsType = ObsTransform.BoundsStretch, BoundsWidth = 300, BoundsHeight = 300, CropLeft = 10, CropToBounds = true };

        var reset = ObsLayoutMath.Reset(messy, 1920, 1080);

        Assert.Equal(ObsTransform.Identity with { SourceWidth = 1280, SourceHeight = 720, CropToBounds = false }, reset);
        var noPicture = ObsLayoutMath.Reset(messy with { SourceWidth = 0, SourceHeight = 0 }, 1920, 1080);
        Assert.True(ObsLayoutMath.TryGetBox(noPicture, out var box));
        AssertBox(new ObsBox(0, 0, 1920, 1080, 0), box);
    }

    [Fact]
    public void FreeSizeTurnsTrimmedFillIntoTheSameCroppedPicture()
    {
        var filled = Transform(1920, 1080) with { BoundsType = ObsTransform.BoundsScaleOuter, BoundsWidth = 540, BoundsHeight = 540, PositionX = 100, PositionY = 100, CropToBounds = true };

        var free = Assert.IsType<ObsTransform>(ObsLayoutMath.ToFreeSize(filled));

        Assert.False(free.HasBounds);
        Assert.False(free.CropToBounds);
        Assert.Equal(420, free.CropLeft);
        Assert.Equal(420, free.CropRight);
        Assert.True(ObsLayoutMath.TryGetBox(free, out var box));
        AssertBox(new ObsBox(100, 100, 540, 540, 0), box);
    }

    [Fact]
    public void SamePlaceAllowsForRoundingButNotForRealChanges()
    {
        var placed = Transform(1920, 1080) with { PositionX = 100, PositionY = 50, ScaleX = 0.5, ScaleY = 0.5, Rotation = 0 };

        Assert.True(ObsLayoutMath.SamePlace(placed, placed with { PositionX = 100.004, ScaleX = 0.500001 }));
        Assert.True(ObsLayoutMath.SamePlace(placed, placed with { Rotation = 359.999 }));
        Assert.True(ObsLayoutMath.SamePlace(placed, placed with { SourceWidth = 1280, SourceHeight = 720 }));
        Assert.True(ObsLayoutMath.SamePlace(placed, placed with { BoundsWidth = 300, CropToBounds = false }));

        Assert.False(ObsLayoutMath.SamePlace(placed, placed with { PositionX = 101 }));
        Assert.False(ObsLayoutMath.SamePlace(placed, placed with { ScaleX = -0.5 }));
        Assert.False(ObsLayoutMath.SamePlace(placed, placed with { Rotation = 90 }));
        Assert.False(ObsLayoutMath.SamePlace(placed, placed with { CropLeft = 2 }));
        Assert.False(ObsLayoutMath.SamePlace(placed, placed with { Alignment = ObsAlignment.Center }));
        Assert.False(ObsLayoutMath.SamePlace(placed, placed with { BoundsType = ObsTransform.BoundsScaleInner, BoundsWidth = 960, BoundsHeight = 540 }));
        Assert.False(ObsLayoutMath.SamePlace(placed, null));

        var boxed = placed with { BoundsType = ObsTransform.BoundsScaleInner, BoundsWidth = 960, BoundsHeight = 540 };
        Assert.False(ObsLayoutMath.SamePlace(boxed, boxed with { BoundsWidth = 900 }));
        Assert.False(ObsLayoutMath.SamePlace(boxed, boxed with { BoundsAlignment = ObsAlignment.TopLeft }));
        Assert.True(ObsLayoutMath.SamePlace(null, null));
    }

    private static void AssertBox(ObsBox expected, ObsBox actual)
    {
        Assert.Equal(expected.X, actual.X, 4);
        Assert.Equal(expected.Y, actual.Y, 4);
        Assert.Equal(expected.Width, actual.Width, 4);
        Assert.Equal(expected.Height, actual.Height, 4);
        Assert.Equal(expected.Rotation, actual.Rotation, 4);
    }

    [Fact]
    public void AltDragTrimsTheDraggedSideAndKeepsTheRestOfThePictureStill()
    {
        var start = Transform(1000, 500) with { ScaleX = 0.5, ScaleY = 0.5, PositionX = 100, PositionY = 50 };
        Assert.True(ObsLayoutMath.TryGetBox(start, out var before));

        // Pull the left edge 50 canvas pixels in: 100 source pixels at half size.
        var cropped = Assert.IsType<ObsTransform>(ObsLayoutMath.CropByHandle(start, "w", -50, 0));

        Assert.Equal(100, cropped.CropLeft);
        Assert.Equal(0, cropped.CropRight);
        Assert.True(ObsLayoutMath.TryGetBox(cropped, out var after));
        Assert.Equal(before.X + 50, after.X, 6);
        Assert.Equal(before.X + before.Width, after.X + after.Width, 6);
        Assert.Equal(before.Y, after.Y, 6);
        Assert.Equal(before.Height, after.Height, 6);
    }

    [Fact]
    public void AltDragOnACornerTrimsBothOfItsSidesAndCanBringTheCropBack()
    {
        var start = Transform(1000, 500) with { CropRight = 200, CropBottom = 100 };

        var more = Assert.IsType<ObsTransform>(ObsLayoutMath.CropByHandle(start, "se", -100, -50));
        Assert.Equal((300, 150), (more.CropRight, more.CropBottom));

        var back = Assert.IsType<ObsTransform>(ObsLayoutMath.CropByHandle(start, "se", 500, 500));
        Assert.Equal((0, 0), (back.CropRight, back.CropBottom));
        Assert.Equal((0, 0), (back.CropLeft, back.CropTop));
    }

    [Fact]
    public void AltDragOnAFlippedPictureTrimsTheSideThatIsDrawnThere()
    {
        var start = Transform(1000, 500) with { ScaleX = -1, PositionX = 1000 };

        var cropped = Assert.IsType<ObsTransform>(ObsLayoutMath.CropByHandle(start, "w", -100, 0));

        Assert.Equal(100, cropped.CropRight);
        Assert.Equal(0, cropped.CropLeft);
        Assert.Equal(new ObsCropRoom(100, 0, 0, 0), ObsLayoutMath.CropRoom(cropped));
    }

    [Fact]
    public void AltDragNeverMovesTheFarSideOrHidesThePicture()
    {
        var start = Transform(1000, 500) with { CropRight = 300 };

        var cropped = Assert.IsType<ObsTransform>(ObsLayoutMath.CropByHandle(start, "w", -5000, 0));

        Assert.Equal(300, cropped.CropRight);
        Assert.Equal(1000 - ObsLayoutMath.MinimumCroppedPixels - 300, cropped.CropLeft);
    }

    [Fact]
    public void AltDragDoesNothingForBoxedPictures()
    {
        var boxed = Transform(1000, 500) with { BoundsType = ObsTransform.BoundsScaleInner, BoundsWidth = 500, BoundsHeight = 250 };

        Assert.Null(ObsLayoutMath.CropByHandle(boxed, "e", -50, 0));
        Assert.Null(ObsLayoutMath.CropRoom(boxed));
        Assert.Null(ObsLayoutMath.CropByHandle(Transform(0, 0), "e", -50, 0));
    }

    [Fact]
    public void CropRoomIsTheCropInCanvasPixels()
    {
        var start = Transform(1000, 500) with { ScaleX = 0.5, ScaleY = 2, CropLeft = 10, CropTop = 20, CropRight = 30, CropBottom = 40 };

        Assert.Equal(new ObsCropRoom(5, 40, 15, 80), ObsLayoutMath.CropRoom(start));
    }

    [Fact]
    public void StretchPresetCoversTheWholePicture()
    {
        var stretched = ObsLayoutMath.ApplyPreset(Transform(640, 480) with { Rotation = 30 }, ObsLayoutPreset.Stretch, 1920, 1080);

        Assert.Equal(ObsTransform.BoundsStretch, stretched.BoundsType);
        Assert.True(ObsLayoutMath.TryGetBox(stretched, out var box));
        Assert.Equal(new ObsBox(0, 0, 1920, 1080, 0), box);
    }

    private static ObsTransform Transform(double sourceWidth, double sourceHeight) => ObsTransform.Identity with { SourceWidth = sourceWidth, SourceHeight = sourceHeight, Alignment = ObsAlignment.TopLeft };
}
