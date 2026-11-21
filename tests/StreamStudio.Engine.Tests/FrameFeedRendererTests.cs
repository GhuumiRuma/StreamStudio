using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// How big a picture the engine sends the camera window: the source's shape, as big as fits in the window and the
/// shared memory, so the window shows it pixel for pixel.
/// </summary>
public sealed class FrameFeedRendererTests
{
    [Theory]
    [InlineData(1920, 1080, 1280, 720, 1920, 1080, 1280, 720)]
    [InlineData(640, 360, 1280, 720, 1920, 1080, 1280, 720)]
    [InlineData(1920, 1080, 4000, 4000, 1920, 1080, 1920, 1080)]
    [InlineData(1920, 1080, int.MaxValue, int.MaxValue, 1920, 1080, 1920, 1080)]
    [InlineData(1920, 1080, 4000, 4000, 1280, 720, 1280, 720)]
    [InlineData(640, 480, 1280, 720, 1920, 1080, 960, 720)]
    [InlineData(1080, 1920, 1280, 720, 1920, 1080, 405, 720)]
    [InlineData(1919, 1079, 1280, 720, 1920, 1080, 1280, 720)]
    [InlineData(100000, 1, 1280, 720, 1920, 1080, 1280, 2)]
    public void OutputSize_keeps_the_sources_shape_as_big_as_the_window_and_memory_allow(
        int sourceWidth, int sourceHeight, int maxWidth, int maxHeight, int capacityWidth, int capacityHeight, int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), FrameFeedRenderer.OutputSize(sourceWidth, sourceHeight, maxWidth, maxHeight, capacityWidth, capacityHeight));

    [Theory]
    [InlineData(0, 1080, 1280, 720)]
    [InlineData(1920, 0, 1280, 720)]
    [InlineData(1920, 1080, 1, 720)]
    [InlineData(1920, 1080, 1280, 1)]
    public void OutputSize_is_nothing_without_a_picture_or_room_for_one(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight) =>
        Assert.Equal((0, 0), FrameFeedRenderer.OutputSize(sourceWidth, sourceHeight, maxWidth, maxHeight, 1920, 1080));
}
