using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class GameCapturePresenterTests
{
    private static readonly string[] WinCapture = ["monitor_capture", "window_capture", "game_capture"];

    [Fact]
    public void GamesCanBeAddedWhenTheEngineLoadedScreenCapture()
    {
        var kinds = new HashSet<string>(WinCapture.Concat(["dshow_input", "image_source", "browser_source"]), StringComparer.Ordinal);

        var types = StudioPresenter.SourceTypes(kinds, builtInEngine: true);

        Assert.All(types.Where(t => t.Type is ObsNewSourceType.Screen or ObsNewSourceType.Window or ObsNewSourceType.Game), t =>
        {
            Assert.True(t.Available);
            Assert.Null(t.UnavailableReason);
        });
    }

    [Fact]
    public void WhenScreenCaptureDidntStartTheReasonSaysARestartUsuallyFixesIt()
    {
        var kinds = new HashSet<string>(["dshow_input", "image_source", "browser_source", "wasapi_input_capture"], StringComparer.Ordinal);

        var types = StudioPresenter.SourceTypes(kinds, builtInEngine: true);

        foreach (var (type, what) in new[] { (ObsNewSourceType.Screen, "Screen"), (ObsNewSourceType.Window, "Window"), (ObsNewSourceType.Game, "Game") })
        {
            var choice = types.Single(t => t.Type == type);
            Assert.False(choice.Available);
            Assert.Equal($"{what} capture didn't start this time. Restarting Stream Studio usually fixes this.", choice.UnavailableReason);
        }

        Assert.Equal("Stream Studio's video engine can't add this.", types.Single(t => t.Type == ObsNewSourceType.AppAudio).UnavailableReason);
        Assert.All(types, t => Assert.DoesNotContain("OBS", t.UnavailableReason ?? string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void BlockedGameGetsABadgeAndOtherSourcesDont()
    {
        var state = ObsStudioState.Disconnected("Overlay") with
        {
            SourceIssues = [new ObsSourceIssue("Game", ObsSourceIssue.GameBlocked)],
        };

        var game = StudioPresenter.ItemBadges(state, Item("Game", ObsSourceKind.Game));
        var picture = StudioPresenter.ItemBadges(state, Item("Picture", ObsSourceKind.Picture));

        var badge = Assert.Single(game);
        Assert.Equal(new ItemBadge("Game blocks capture", StudioTone.Error), badge);
        Assert.Empty(picture);
    }

    [Fact]
    public void BusyCameraBadgeStillOffersTryAgain()
    {
        var state = ObsStudioState.Disconnected("Overlay") with
        {
            SourceIssues = [new ObsSourceIssue("Camera", ObsSourceIssue.CameraBusy, LooksLikeCaptureCard: true)],
        };

        var badge = Assert.Single(StudioPresenter.ItemBadges(state, Item("Camera", ObsSourceKind.Camera)));

        Assert.Equal(new ItemBadge("Capture card in use", StudioTone.Error, "camera-busy"), badge);
    }

    [Theory]
    [InlineData(true, "“Fortnite” isn't showing: this game blocks game capture, which is common with anti-cheat. You can show the game's window or your whole screen instead.")]
    [InlineData(false, "“Fortnite” isn't showing: this game blocks game capture, which is common with anti-cheat. You can show your whole screen instead. To show just the game's window, add it with Add → A window or app.")]
    public void BlockedGameMessageOffersTheWindowOnlyWhenTheSourceKnowsIt(bool knowsWindow, string expected)
    {
        var message = StudioPresenter.GameBlockedMessage("Fortnite", knowsWindow);

        Assert.Equal(expected, message);
        Assert.DoesNotContain("OBS", message, StringComparison.Ordinal);
    }

    private static ObsSceneItem Item(string name, ObsSourceKind kind) =>
        new(1, name, null, kind, 0, Enabled: true, Locked: false, IsGroup: false, ObsTransform.Identity);
}
