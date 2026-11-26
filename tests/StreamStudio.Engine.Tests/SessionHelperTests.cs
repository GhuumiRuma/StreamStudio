using System.Text.Json;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Hosting;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;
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

    [Fact]
    public async Task Built_in_engine_advertises_and_validates_scene_transition_routes()
    {
        await using var channel = new EngineChannel(new MemoryStream());
        var session = new EngineSession(channel, new EngineDispatcher(), new EngineArguments());
        var available = session.Router.AvailableRequests();

        Assert.Contains("GetSceneTransitionList", available);
        Assert.Contains("GetCurrentSceneTransition", available);
        Assert.Contains("SetCurrentSceneTransition", available);
        Assert.Contains("SetCurrentSceneTransitionDuration", available);

        session.Router.IsReady = () => true;
        var below = await session.Router.ExecuteAsync(
            "SetCurrentSceneTransitionDuration",
            Args("""{"transitionDuration":49}"""));
        var above = await session.Router.ExecuteAsync(
            "SetCurrentSceneTransitionDuration",
            Args("""{"transitionDuration":20001}"""));
        var minimum = await session.Router.ExecuteAsync(
            "SetCurrentSceneTransitionDuration",
            Args("""{"transitionDuration":50}"""));
        var maximum = await session.Router.ExecuteAsync(
            "SetCurrentSceneTransitionDuration",
            Args("""{"transitionDuration":20000}"""));

        Assert.Equal(EngineStatus.RequestFieldOutOfRange, below.Code);
        Assert.Equal(EngineStatus.RequestFieldOutOfRange, above.Code);
        Assert.Equal(EngineStatus.NotReady, minimum.Code);
        Assert.Equal(EngineStatus.NotReady, maximum.Code);
    }

    private static RequestArgs Args(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new RequestArgs(document.RootElement.Clone());
    }
}
