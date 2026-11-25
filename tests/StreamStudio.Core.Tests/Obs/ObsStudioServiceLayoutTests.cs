using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

[Collection("ObsStudioService static timing")]
public sealed class ObsStudioServiceLayoutTests : IDisposable
{
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;

    public ObsStudioServiceLayoutTests()
    {
        ObsStudioService.RefreshDebounce = TimeSpan.FromMilliseconds(1);
        ObsStudioService.CameraRecheckDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        ObsStudioService.RefreshDebounce = _oldDebounce;
        ObsStudioService.CameraRecheckDelay = _oldCameraRecheck;
    }

    [Fact]
    public async Task SeveralMovesGoInOneBatchAndShowStraightAway()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var camera = Find(studio, "Camera");
        var title = Find(studio, "Title");
        server.ClearRequests();

        using (var hold = server.HoldNextBatch("SetSceneItemTransform"))
        {
            var moving = studio.SetTransformsAsync("Scene",
            [
                new ObsItemTransform(camera.Id, camera.Transform with { PositionX = 100, PositionY = 50 }),
                new ObsItemTransform(title.Id, title.Transform with { PositionX = 300 }),
            ], ct);

            // Both moves went in one batch: the answer to it is being held back.
            await hold.Held.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.False(moving.IsCompleted);
            hold.Release();
            await moving;
        }

        Assert.Equal(["SetSceneItemTransform", "SetSceneItemTransform"], LayoutRequests(server).Select(r => r.Type));
        Assert.Equal(100, (double?)Item(server, "Camera").Transform["positionX"]);
        Assert.Equal(50, (double?)Item(server, "Camera").Transform["positionY"]);
        Assert.Equal(300, (double?)Item(server, "Title").Transform["positionX"]);
        Assert.Equal(100, Find(studio, "Camera").Transform.PositionX);
        Assert.Equal(300, Find(studio, "Title").Transform.PositionX);
    }

    [Fact]
    public async Task OneMoveIsSentOnItsOwnAndThingsNotInTheSceneAreSkipped()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var camera = Find(studio, "Camera");
        server.ClearRequests();

        await studio.SetTransformsAsync("Scene",
        [
            new ObsItemTransform(9999, camera.Transform with { PositionX = 1 }),
            new ObsItemTransform(camera.Id, camera.Transform with { PositionX = 10 }),
            new ObsItemTransform(camera.Id, camera.Transform with { PositionX = 20 }),
        ], ct);

        var request = Assert.Single(LayoutRequests(server));
        Assert.Equal("SetSceneItemTransform", request.Type);
        Assert.Equal(camera.Id, request.Payload.GetProperty("sceneItemId").GetInt32());
        Assert.Equal(20, (double?)Item(server, "Camera").Transform["positionX"]);

        await Assert.ThrowsAsync<ObsGoneException>(() => studio.SetTransformsAsync("No such scene", [new ObsItemTransform(camera.Id, camera.Transform)], ct));
    }

    [Fact]
    public async Task MovesThatWorkStayWhenOneFails()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var camera = Find(studio, "Camera");
        var title = Find(studio, "Title");

        // The title went away in OBS, and Stream Studio hasn't heard yet.
        server.ChangeQuietly(() => server.Scenes.Single(s => s.Name == "Scene").Items.RemoveAll(i => i.SourceName == "Title"));

        var failure = await Assert.ThrowsAsync<ObsRequestException>(() => studio.SetTransformsAsync("Scene",
        [
            new ObsItemTransform(camera.Id, camera.Transform with { PositionX = 640 }),
            new ObsItemTransform(title.Id, title.Transform with { PositionX = 1 }),
        ], ct));

        Assert.Equal("SetSceneItemTransform", failure.RequestType);
        Assert.Equal(640, (double?)Item(server, "Camera").Transform["positionX"]);
        Assert.Equal(640, Find(studio, "Camera").Transform.PositionX);
    }

    [Fact]
    public async Task NewOrderIsSentAsTheFewestMovesAndShowsStraightAway()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var ids = BottomUpIds(studio);
        Assert.Equal(["Background", "Camera", "Title"], BottomUp(server));
        server.ClearRequests();

        // Background to the front: the others keep their order.
        await studio.SetItemOrderAsync("Scene", [ids[1], ids[2], ids[0]], ct);

        Assert.Equal(["Camera", "Title", "Background"], BottomUp(server));
        Assert.Equal([ids[1], ids[2], ids[0]], BottomUpIds(studio));
        Assert.Equal(["SetSceneItemIndex"], LayoutRequests(server).Select(r => r.Type));

        server.ClearRequests();
        await studio.SetItemOrderAsync("Scene", [ids[1], ids[2], ids[0]], ct);
        Assert.Empty(LayoutRequests(server));
    }

    [Fact]
    public async Task OrderOfJustSomeItemsLeavesTheOthersWhereTheyAre()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(s => s.AddInput("Logo", "image_source", new JsonObject(), "Scene"));
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var ids = BottomUpIds(studio);
        Assert.Equal(["Background", "Camera", "Title", "Logo"], BottomUp(server));

        // Swap the camera and the logo; the background and title stay in their places.
        await studio.SetItemOrderAsync("Scene", [ids[3], ids[1]], ct);

        Assert.Equal(["Background", "Logo", "Title", "Camera"], BottomUp(server));
        Assert.Equal(BottomUp(server), BottomUpNames(studio));
    }

    [Fact]
    public async Task OrderStopsAtTheFirstFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await StudioAsync(controller);
        var ids = BottomUpIds(studio);
        server.FailRequestType = "SetSceneItemIndex";

        await Assert.ThrowsAsync<ObsRequestException>(() => studio.SetItemOrderAsync("Scene", [ids[2], ids[1], ids[0]], ct));

        Assert.Equal(["Background", "Camera", "Title"], BottomUp(server));
        Assert.Single(LayoutRequests(server));
    }

    internal static async Task<FakeObsServer> StartAsync(Action<FakeObsServer>? more = null)
    {
        return await FakeObsServer.StartAsync(configure: s =>
        {
            // STREAMSTUDIO_TEST_JITTER_SEED=n runs the tests that use this server with random delays, to look for races.
            if (int.TryParse(Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_JITTER_SEED"), out var seed)) s.JitterSeed = seed;
            s.AddInput("Background", "image_source", new JsonObject(), "Scene");
            s.AddInput("Camera", "dshow_input", new JsonObject(), "Scene");
            s.AddInput("Title", "text_gdiplus_v3", new JsonObject { ["text"] = "Live" }, "Scene");
            more?.Invoke(s);
        });
    }

    internal static async Task<ObsStudioService> StudioAsync(ObsController controller)
    {
        var studio = new ObsStudioService(controller, new TestSettings(), new TestOverlay(), NullLogger<ObsStudioService>.Instance);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        // The constructor scheduled a refresh of its own; let it land so it can't read the server mid-test.
        // A debounce too long to land during a test means the caller chose to hold it back.
        if (ObsStudioService.RefreshDebounce > TimeSpan.FromSeconds(1)) return studio;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!studio.IsRefreshIdle && DateTime.UtcNow < deadline) await Task.Delay(1, TestContext.Current.CancellationToken);
        Assert.True(studio.IsRefreshIdle, "The constructor's refresh never landed.");
        return studio;
    }

    internal static ObsSceneItem Find(IObsStudio studio, string sourceName, string sceneName = "Scene") =>
        studio.State.FindScene(sceneName)!.Items.Single(i => i.SourceName == sourceName);

    internal static FakeObsServer.FakeSceneItem Item(FakeObsServer server, string sourceName, string sceneName = "Scene") =>
        server.Scenes.Single(s => s.Name == sceneName).Items.Single(i => i.SourceName == sourceName);

    internal static string[] BottomUp(FakeObsServer server, string sceneName = "Scene") =>
        server.Scenes.Single(s => s.Name == sceneName).Items.OrderBy(i => i.Index).Select(i => i.SourceName).ToArray();

    /// <summary>The moves and reorders OBS got, leaving out the camera check that runs in the background.</summary>
    internal static (string Type, System.Text.Json.JsonElement Payload)[] LayoutRequests(FakeObsServer server) =>
        server.RequestsInOrder.Where(r => r.Type is "SetSceneItemTransform" or "SetSceneItemIndex").ToArray();

    private static int[] BottomUpIds(IObsStudio studio) => studio.State.FindScene("Scene")!.Items.OrderBy(i => i.Index).Select(i => i.Id).ToArray();

    private static string[] BottomUpNames(IObsStudio studio) => studio.State.FindScene("Scene")!.Items.OrderBy(i => i.Index).Select(i => i.SourceName).ToArray();
}
