using StreamStudio.Engine.Session;

namespace StreamStudio.Engine.Tests;

public sealed class SessionHelperTests
{
    [Theory]
    [InlineData("rtmp://127.0.0.1:1935", true)]
    [InlineData("rtmp://127.0.0.1:19435/live", true)]
    [InlineData("RTMP://localhost:1935", true)]
    [InlineData("rtmp://[::1]:1935", true)]
    [InlineData("rtmp://127.0.0.1@evil.example/", false)]
    [InlineData("rtmp://live.twitch.tv/app", false)]
    [InlineData("rtmps://127.0.0.1:1935", false)]
    [InlineData("srt://127.0.0.1:1935", false)]
    [InlineData("127.0.0.1:1935", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_streams_to_this_pc(string? server, bool allowed) =>
        Assert.Equal(allowed, EngineSession.IsLoopbackRtmp(server));

    [Theory]
    [InlineData(0, 3, 2)]
    [InlineData(2, 3, 0)]
    [InlineData(1, 3, 1)]
    [InlineData(9, 3, 0)]
    [InlineData(-4, 3, 2)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 0, 0)]
    public void Filter_list_order_is_libobs_order_reversed(int index, int count, int flipped)
    {
        Assert.Equal(flipped, EngineSession.FlipFilterIndex(index, count));
        if (count > 0 && index >= 0 && index < count)
        {
            Assert.Equal(index, EngineSession.FlipFilterIndex(flipped, count));
        }
    }

    [Theory]
    [InlineData(1920, 1080, 0, 0, 1920, 1080)]
    [InlineData(1920, 1080, 960, 0, 960, 540)]
    [InlineData(1920, 1080, 0, 540, 960, 540)]
    [InlineData(1920, 1080, 100, 300, 100, 300)]
    [InlineData(1080, 1920, 0, 960, 540, 960)]
    [InlineData(0, 1080, 960, 0, 0, 0)]
    [InlineData(1920, 0, 0, 0, 0, 0)]
    public void Screenshot_size_follows_obs_websocket(int sourceWidth, int sourceHeight, int width, int height, int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), EngineSession.ScreenshotSize(sourceWidth, sourceHeight, width, height));
}
