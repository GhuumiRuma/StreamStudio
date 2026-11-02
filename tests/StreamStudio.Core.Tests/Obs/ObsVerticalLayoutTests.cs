using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsVerticalLayoutTests
{
    [Fact]
    public void TheDefaultTikTokPictureIsTodaysCentreCrop()
    {
        var (zoneX, zoneWidth) = ObsLayoutMath.TikTokSafeZone(1920, 1080);
        var column = ObsLayoutMath.ApplyBox(Plain(400, 400), new ObsBox(zoneX, 0, zoneWidth, 1080, 0))!;

        var vertical = ObsVerticalLayout.FromLandscape(column, 1920, 1080);

        Assert.True(ObsLayoutMath.TryGetBox(vertical, out var box));
        AssertBox(new ObsBox(0, 0, 1080, 1920, 0), box);
        Assert.Equal(1920 / 1080.0, ObsVerticalLayout.CropFactor(1920, 1080), 9);
    }

    [Fact]
    public void FullScreenItemsSpillOverTheSidesLikeTheCrop()
    {
        var full = ObsLayoutMath.ApplyPreset(Plain(1920, 1080), ObsLayoutPreset.Fit, 1920, 1080);

        var vertical = ObsVerticalLayout.FromLandscape(full, 1920, 1080);

        Assert.True(ObsLayoutMath.TryGetBox(vertical, out var box));
        Assert.Equal(1920 * 1920 / 1080.0, box.Width, 6);
        Assert.Equal(1920, box.Height, 6);
        Assert.Equal(540, box.CenterX, 6);
        Assert.True(ObsVerticalLayout.IsOnCanvas(vertical));
    }

    [Theory]
    [InlineData(1280d, 720d)]
    [InlineData(2560d, 1440d)]
    public void OtherCanvasSizesMapTheSameWay(double width, double height)
    {
        var (zoneX, zoneWidth) = ObsLayoutMath.TikTokSafeZone(width, height);
        var corner = ObsLayoutMath.ApplyBox(Plain(100, 100) with { Rotation = 15 }, new ObsBox(zoneX + zoneWidth / 2, height / 2, zoneWidth / 2, height / 2, 15))!;

        var vertical = ObsVerticalLayout.FromLandscape(corner, width, height);

        Assert.True(ObsLayoutMath.TryGetBox(vertical, out var box));
        AssertBox(new ObsBox(540, 960, 540, 960, 15), box);
    }

    [Fact]
    public void ItemsOutsideTheColumnAreOffTheTikTokPicture()
    {
        var sideBar = ObsLayoutMath.ApplyBox(Plain(300, 1080), new ObsBox(1600, 0, 300, 1080, 0))!;

        Assert.False(ObsVerticalLayout.IsOnCanvas(ObsVerticalLayout.FromLandscape(sideBar, 1920, 1080)));
    }

    [Fact]
    public void StreamlabsVerticalLayoutsAreScaledUpToOurSize()
    {
        var streamlabs = Plain(1920, 1080) with { PositionX = 360, PositionY = 640, ScaleX = 0.25, ScaleY = 0.25, Alignment = ObsAlignment.Center };

        var ours = ObsVerticalLayout.Scale(streamlabs, ObsVerticalLayout.StreamlabsScale);

        Assert.True(ObsLayoutMath.TryGetBox(ours, out var box));
        AssertBox(new ObsBox(540 - 360, 960 - 202.5, 720, 405, 0), box);
        Assert.Same(streamlabs, ObsVerticalLayout.Scale(streamlabs, double.NaN));
    }

    private static ObsTransform Plain(double width, double height) => ObsTransform.Identity with { SourceWidth = width, SourceHeight = height };

    private static void AssertBox(ObsBox expected, ObsBox actual)
    {
        Assert.Equal(expected.X, actual.X, 4);
        Assert.Equal(expected.Y, actual.Y, 4);
        Assert.Equal(expected.Width, actual.Width, 4);
        Assert.Equal(expected.Height, actual.Height, 4);
        Assert.Equal(expected.Rotation, actual.Rotation, 4);
    }
}
