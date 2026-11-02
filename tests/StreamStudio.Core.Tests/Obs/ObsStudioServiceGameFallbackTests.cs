using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

[Collection("ObsStudioService static timing")]
public sealed class ObsStudioServiceGameFallbackTests : IDisposable
{
    private const string GameWindow = "Speedy Racer:UnityWndClass:racer.exe";
    private readonly TimeSpan _oldDebounce = ObsStudioService.RefreshDebounce;
    private readonly TimeSpan _oldCameraRecheck = ObsStudioService.CameraRecheckDelay;

    public ObsStudioServiceGameFallbackTests()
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
    public async Task GamesWindowTakesTheGamesPlaceAndUndoPutsTheGameBack()
    {
        await using var server = await StartAsync(new JsonObject
        {
            ["capture_mode"] = "window",
            ["window"] = GameWindow,
            ["priority"] = 1,
            ["capture_cursor"] = false,
            ["capture_audio"] = true,
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await BlockedStudioAsync(controller, server);
        server.ClearRequests();

        var fallback = await studio.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Window, TestContext.Current.CancellationToken);

        Assert.Equal("Game (window)", fallback.NewSourceName);
        Assert.Equal(ObsNewSourceType.Window, fallback.Type);
        var place = Assert.Single(fallback.Places);
        Assert.Equal("Scene", place.SceneName);
        Assert.True(place.GameWasEnabled);

        var standIn = server.Inputs["Game (window)"];
        Assert.Equal("window_capture", standIn.Kind);
        Assert.Equal(GameWindow, (string?)standIn.Settings["window"]);
        Assert.Equal(1, (int?)standIn.Settings["priority"]);
        Assert.Equal(ObsSources.WindowCaptureMethodWgc, (int?)standIn.Settings["method"]);
        Assert.False((bool?)standIn.Settings["cursor"]);
        Assert.True((bool?)standIn.Settings["capture_audio"]);

        Assert.Equal(["Background", "Game", "Game (window)", "Title"], BottomUp(server, "Scene"));
        var game = Item(server, "Scene", "Game");
        var shown = Item(server, "Scene", "Game (window)");
        Assert.False(game.Enabled);
        Assert.True(shown.Enabled);
        Assert.Equal(160, (double?)shown.Transform["positionX"]);
        Assert.Equal(90, (double?)shown.Transform["positionY"]);
        Assert.Equal(0.5, (double?)shown.Transform["scaleX"]);
        Assert.Equal(12, (int?)shown.Transform["cropLeft"]);

        // Viewers never see a gap: the window is shown before the game is hidden.
        var toggles = server.RequestsInOrder.Where(r => r.Type == "SetSceneItemEnabled").Select(r => r.Payload.GetProperty("sceneItemId").GetInt32()).ToArray();
        Assert.Equal([shown.Id, game.Id], toggles);
        Assert.Empty(studio.State.SourceIssues);

        await studio.PutGameBackAsync(fallback, TestContext.Current.CancellationToken);

        Assert.False(server.Inputs.ContainsKey("Game (window)"));
        Assert.True(Item(server, "Scene", "Game").Enabled);
        Assert.Equal(["Background", "Game", "Title"], BottomUp(server, "Scene"));
    }

    [Fact]
    public async Task WholeScreenPicksTheMainScreenAndKeepsTheCursorChoice()
    {
        await using var server = await StartAsync(new JsonObject { ["capture_mode"] = "any_fullscreen", ["capture_cursor"] = false });
        server.AddInput("Game (whole screen)", "image_source", new JsonObject());
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await BlockedStudioAsync(controller, server);
        server.ClearRequests();

        var fallback = await studio.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Screen, TestContext.Current.CancellationToken);

        Assert.Equal("Game (whole screen) 2", fallback.NewSourceName);
        var created = server.Payload("CreateInput");
        Assert.Equal("monitor_capture", created.GetProperty("inputKind").GetString());
        Assert.False(created.GetProperty("inputSettings").GetProperty("capture_cursor").GetBoolean());
        Assert.False(created.GetProperty("sceneItemEnabled").GetBoolean());

        var monitor = server.Payload("SetInputSettings");
        Assert.Equal("Game (whole screen) 2", monitor.GetProperty("inputName").GetString());
        Assert.Equal("value-1", monitor.GetProperty("inputSettings").GetProperty("monitor_id").GetString());
        Assert.True(monitor.GetProperty("overlay").GetBoolean());

        Assert.Equal(["Background", "Game", "Game (whole screen) 2", "Title"], BottomUp(server, "Scene"));
        Assert.False(Item(server, "Scene", "Game").Enabled);
        Assert.True(Item(server, "Scene", "Game (whole screen) 2").Enabled);
    }

    [Fact]
    public async Task GameShowingAnyFullScreenGameHasNoWindowToShowInstead()
    {
        await using var server = await StartAsync(new JsonObject { ["capture_mode"] = "any_fullscreen" });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await BlockedStudioAsync(controller, server);
        server.ClearRequests();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => studio.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Window, TestContext.Current.CancellationToken));

        Assert.Contains("Add → A window or app", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("OBS", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateInput", server.RequestTypes);
        Assert.Single(studio.State.SourceIssues);
    }

    [Fact]
    public async Task GameInTwoScenesIsReplacedInBothButOnlyShownWhereTheGameWas()
    {
        await using var server = await StartAsync(new JsonObject { ["capture_mode"] = "any_fullscreen" }, s =>
        {
            s.AddScene("Just Chatting");
            s.AddInput("Chat", "browser_source", new JsonObject(), "Just Chatting");
            s.AddSceneItem("Just Chatting", "Game", enabled: false);
            s.AddInput("Frame", "image_source", new JsonObject(), "Just Chatting");
        });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await BlockedStudioAsync(controller, server);

        var fallback = await studio.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Screen, TestContext.Current.CancellationToken);

        Assert.Equal(2, fallback.Places.Count);
        Assert.Equal(["Background", "Game", "Game (whole screen)", "Title"], BottomUp(server, "Scene"));
        Assert.Equal(["Chat", "Game", "Game (whole screen)", "Frame"], BottomUp(server, "Just Chatting"));
        Assert.True(Item(server, "Scene", "Game (whole screen)").Enabled);
        Assert.False(Item(server, "Scene", "Game").Enabled);
        Assert.False(Item(server, "Just Chatting", "Game (whole screen)").Enabled);
        Assert.False(Item(server, "Just Chatting", "Game").Enabled);

        await studio.PutGameBackAsync(fallback, TestContext.Current.CancellationToken);

        Assert.False(server.Inputs.ContainsKey("Game (whole screen)"));
        Assert.True(Item(server, "Scene", "Game").Enabled);
        Assert.False(Item(server, "Just Chatting", "Game").Enabled);
        Assert.Equal(["Chat", "Game", "Frame"], BottomUp(server, "Just Chatting"));
    }

    [Fact]
    public async Task SwapThatFailsHalfwayLeavesTheGameAsItWas()
    {
        await using var server = await StartAsync(new JsonObject { ["capture_mode"] = "window", ["window"] = GameWindow });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await BlockedStudioAsync(controller, server);
        server.FailRequestType = "SetSceneItemIndex";

        await Assert.ThrowsAnyAsync<Exception>(() => studio.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Window, TestContext.Current.CancellationToken));

        Assert.False(server.Inputs.ContainsKey("Game (window)"));
        Assert.Equal(["Background", "Game", "Title"], BottomUp(server, "Scene"));
        Assert.True(Item(server, "Scene", "Game").Enabled);
        Assert.Single(studio.State.SourceIssues);
    }

    [Fact]
    public async Task OnlyGamesCanBeSwappedAndOnlyForAWindowOrTheScreen()
    {
        await using var server = await StartAsync(new JsonObject { ["capture_mode"] = "any_fullscreen" });
        await using var controller = await ObsTestFactory.ConnectedControllerAsync(server);
        using var studio = await BlockedStudioAsync(controller, server);
        server.ClearRequests();

        await Assert.ThrowsAsync<InvalidOperationException>(() => studio.ShowGameAnotherWayAsync("Background", ObsNewSourceType.Screen, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => studio.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Camera, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => studio.ShowGameAnotherWayAsync("Gone", ObsNewSourceType.Screen, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("CreateInput", server.RequestTypes);
    }

    /// <summary>"Scene" holds, bottom to top: Background, Game (moved and cropped) and Title. Game is blocked.</summary>
    private static async Task<FakeObsServer> StartAsync(JsonObject gameSettings, Action<FakeObsServer>? more = null)
    {
        var server = await FakeObsServer.StartAsync(configure: s =>
        {
            s.AddInput("Background", "image_source", new JsonObject(), "Scene");
            s.AddInput("Game", "game_capture", gameSettings, "Scene");
            s.AddInput("Title", "text_gdiplus_v3", new JsonObject { ["text"] = "Live" }, "Scene");
            var game = s.Scenes.Single(x => x.Name == "Scene").Items.Single(i => i.SourceName == "Game");
            game.Transform["positionX"] = 160;
            game.Transform["positionY"] = 90;
            game.Transform["scaleX"] = 0.5;
            game.Transform["scaleY"] = 0.5;
            game.Transform["cropLeft"] = 12;
            more?.Invoke(s);
        });
        return server;
    }

    /// <summary>A studio that has heard from the engine that "Game" is blocked.</summary>
    private static async Task<ObsStudioService> BlockedStudioAsync(ObsController controller, FakeObsServer server)
    {
        var studio = new ObsStudioService(controller, new TestSettings(), new TestOverlay(), NullLogger<ObsStudioService>.Instance);
        await studio.RefreshAsync(TestContext.Current.CancellationToken);
        await server.EmitEventAsync("StreamStudioSourceIssue", new JsonObject { ["sourceName"] = "Game", ["kind"] = ObsSourceIssue.GameBlocked });
        var until = DateTimeOffset.UtcNow.AddSeconds(3);
        while (studio.State.SourceIssues.Count == 0 && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Single(studio.State.SourceIssues);
        return studio;
    }

    private static string[] BottomUp(FakeObsServer server, string sceneName) =>
        server.Scenes.Single(s => s.Name == sceneName).Items.OrderBy(i => i.Index).Select(i => i.SourceName).ToArray();

    private static FakeObsServer.FakeSceneItem Item(FakeObsServer server, string sceneName, string sourceName) =>
        server.Scenes.Single(s => s.Name == sceneName).Items.Single(i => i.SourceName == sourceName);
}
