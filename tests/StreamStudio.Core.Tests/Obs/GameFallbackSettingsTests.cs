using System.Text.Json;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class GameFallbackSettingsTests
{
    [Theory]
    [InlineData("""{"capture_mode":"window","window":"Game:UnityWndClass:game.exe"}""", "Game:UnityWndClass:game.exe")]
    [InlineData("""{"capture_mode":"window","window":"  "}""", null)]
    [InlineData("""{"capture_mode":"window"}""", null)]
    [InlineData("""{"capture_mode":"any_fullscreen","window":"Game:UnityWndClass:game.exe"}""", null)]
    [InlineData("""{"capture_mode":"hotkey","window":"Game:UnityWndClass:game.exe"}""", null)]
    [InlineData("""{}""", null)]
    public void OnlyAGameSetToOneWindowHasAWindowToShowInstead(string settings, string? expected) =>
        Assert.Equal(expected, ObsSources.GameWindowTarget(Parse(settings)));

    [Fact]
    public void WindowStandInKeepsTheGamesMatchingCursorAndSound()
    {
        var game = Parse("""{"capture_mode":"window","window":"Game:UnityWndClass:game.exe","priority":1,"capture_cursor":false,"capture_audio":true}""");

        var settings = ObsSources.WindowSettingsForGame(game, "Game:UnityWndClass:game.exe");

        Assert.Equal("Game:UnityWndClass:game.exe", (string?)settings["window"]);
        Assert.Equal(1, (int?)settings["priority"]);
        Assert.Equal(ObsSources.WindowCaptureMethodWgc, (int?)settings["method"]);
        Assert.False((bool?)settings["cursor"]);
        Assert.True((bool?)settings["capture_audio"]);
    }

    [Fact]
    public void WindowStandInUsesGameCapturesDefaultsWhenTheGameHasNone()
    {
        var settings = ObsSources.WindowSettingsForGame(Parse("{}"), "Game:UnityWndClass:game.exe");

        Assert.Equal(2, (int?)settings["priority"]);
        Assert.Equal(2, (int?)settings["method"]);
        Assert.True((bool?)settings["cursor"]);
        Assert.False((bool?)settings["capture_audio"]);
    }

    [Fact]
    public void MainScreenIsTheOneAtTheTopLeftCorner()
    {
        ObsListItem[] screens =
        [
            new("DELL U2719D: 2560x1440 @ -2560,0", "\\\\?\\DISPLAY#DEL1#left", true),
            new("ASUS VG27A: 2560x1440 @ 0,0 (Primary Monitor)", "\\\\?\\DISPLAY#AUS2#main", true),
        ];

        Assert.Equal("\\\\?\\DISPLAY#AUS2#main", ObsSources.PrimaryMonitor(screens)?.Value);
    }

    [Fact]
    public void MainScreenFallsBackToTheWordPrimaryThenTheFirstScreen()
    {
        ObsListItem[] labelled = [new("Left: 1920x1080 @ -1920,0", "left", true), new("Right (Primary Monitor)", "right", true)];
        ObsListItem[] plain = [new("Left", "left", true), new("Right", "right", true)];

        Assert.Equal("right", ObsSources.PrimaryMonitor(labelled)?.Value);
        Assert.Equal("left", ObsSources.PrimaryMonitor(plain)?.Value);
    }

    [Fact]
    public void MainScreenSkipsPlaceholdersAndScreensThatCantBePicked()
    {
        ObsListItem[] screens =
        [
            new("Main: 2560x1440 @ 0,0 (Primary Monitor)", "unplugged", false),
            new("None", "DUMMY", true),
            new("Blank", "", true),
            new("Side: 1920x1080 @ 2560,0", "side", true),
        ];

        Assert.Equal("side", ObsSources.PrimaryMonitor(screens)?.Value);
        Assert.Null(ObsSources.PrimaryMonitor([new("None", "DUMMY", true)]));
        Assert.Null(ObsSources.PrimaryMonitor([]));
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
