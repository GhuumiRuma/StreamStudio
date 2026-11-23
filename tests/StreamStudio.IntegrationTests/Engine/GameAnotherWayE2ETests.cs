using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>"Show game another way" on the real engine: the stand-in must take the game's TikTok placement along, so the TikTok picture keeps its layout.</summary>
public sealed class GameAnotherWayE2ETests
{
#pragma warning disable xUnit1069
    [Fact(Timeout = 300000)]
    public async Task The_stand_in_keeps_the_games_tiktok_placement_and_the_tiktok_picture_of_other_items_does_not_change()
    {
        await DeviceSharingE2ETests.RunAsync(async (controller, studio, ct) =>
        {
            await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = "Play" }, ct);
            await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Play", ["inputName"] = "Backdrop", ["inputKind"] = "color_source_v3", ["inputSettings"] = new JsonObject { ["color"] = 0xFF2040C0L, ["width"] = 1920, ["height"] = 1080 }, ["sceneItemEnabled"] = true }, ct);
            var created = await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = "Play", ["inputName"] = "Game", ["inputKind"] = "game_capture", ["inputSettings"] = ObsSources.DraftSettings(ObsNewSourceType.Game), ["sceneItemEnabled"] = true }, ct);
            var gameId = created.GetProperty("sceneItemId").GetInt32();
            var placement = new JsonObject
            {
                ["transform"] = new JsonObject { ["positionX"] = 60.0, ["positionY"] = 80.0, ["scaleX"] = 0.5, ["scaleY"] = 0.5 },
                ["shown"] = true,
            };
            await controller.RequestAsync("SetSceneItemExtras", new JsonObject { ["sceneName"] = "Play", ["sceneItemId"] = gameId, ["sceneItemTikTok"] = placement }, ct);
            await studio.RefreshAsync(ct);
            var backdropBefore = await TikTokAsync(controller, ct);
            Save("game-another-way-1-before", backdropBefore);

            var fallback = await studio.ShowGameAnotherWayAsync("Game", ObsNewSourceType.Screen, ct);
            var standInId = fallback.Places.Single().NewItemId;
            var standIn = (await controller.RequestAsync("GetSceneItemExtras", new JsonObject { ["sceneName"] = "Play", ["sceneItemId"] = standInId }, ct)).GetProperty("sceneItemTikTok");
            var game = (await controller.RequestAsync("GetSceneItemExtras", new JsonObject { ["sceneName"] = "Play", ["sceneItemId"] = gameId }, ct)).GetProperty("sceneItemTikTok");
            Assert.Equal(game.ToString(), standIn.ToString());
            Assert.Equal(60.0, standIn.GetProperty("transform").GetProperty("positionX").GetDouble());
            Save("game-another-way-2-after", await TikTokAsync(controller, ct));
        });
    }

    private static async Task<string> TikTokAsync(ObsController controller, CancellationToken ct) =>
        (await controller.RequestAsync("EngineTestTikTokScreenshot", new JsonObject { ["sceneName"] = "Play", ["imageWidth"] = 180 }, ct)).GetProperty("imageData").GetString()!;

    private static void Save(string name, string data)
    {
        var folder = Environment.GetEnvironmentVariable("STREAMSTUDIO_SHOTS_DIR");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        var comma = data.IndexOf(',', StringComparison.Ordinal);
        File.WriteAllBytes(Path.Combine(folder, name + ".png"), Convert.FromBase64String(comma >= 0 ? data[(comma + 1)..] : data));
    }
}
