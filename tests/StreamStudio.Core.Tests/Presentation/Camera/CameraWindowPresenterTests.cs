using System.Reflection;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Camera;
using StreamStudio.Core.Presentation.Studio;

namespace StreamStudio.Core.Tests.Presentation.Camera;

/// <summary>The camera window page's words: how the window is doing, what to do when it can't show, and the picker.</summary>
public sealed class CameraWindowPresenterTests
{
    private static readonly FrameFeedChoice Cam = FrameFeedChoice.Source("Cam");

    [Fact]
    public void Without_the_built_in_engine_it_only_says_where_to_switch()
    {
        var busy = Busy(State("Cam"), "Cam", captureCard: false);

        Assert.Equal(new CameraWindowStatusView(StudioTone.Neutral, CameraWindowPresenter.NeedsBuiltIn), Status(Cam, busy, builtIn: false));
    }

    [Fact]
    public void It_waits_for_the_engine_before_saying_anything_else()
    {
        var waiting = new CameraWindowStatusView(StudioTone.Neutral, CameraWindowPresenter.WaitingForEngine);

        Assert.Equal(waiting, Status(Cam, Busy(State("Cam"), "Cam", captureCard: false), engineReady: false));
        Assert.Equal(waiting, Status(Cam, ObsStudioState.Disconnected("Stream Studio overlay")));
    }

    [Theory]
    [InlineData(false, "camera")]
    [InlineData(true, "capture card")]
    public void When_another_app_has_her_camera_it_says_so_even_while_the_window_is_closed(bool captureCard, string device)
    {
        var state = Busy(State("Cam"), "Cam", captureCard) with { MissingCameras = new HashSet<string>(StringComparer.Ordinal) { "Cam" } };

        foreach (var open in new[] { true, false })
        {
            var status = Status(Cam, state, open: open, feed: FrameFeedStatus.Running);

            Assert.Equal(StudioTone.Error, status.Tone);
            Assert.Equal("Cam", status.TryAgain);
            Assert.StartsWith($"Another app is using your {device}, so Stream Studio can't show it.", status.Text, StringComparison.Ordinal);
            Assert.Contains($"If it's TikTok LIVE Studio, remove the {device} there and add the camera window instead.", status.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Another_cameras_trouble_doesnt_change_what_it_says()
    {
        var state = State("Cam", "Capture card") with
        {
            SourceIssues = [new ObsSourceIssue("Capture card", ObsSourceIssue.CameraBusy), new ObsSourceIssue("Cam", ObsSourceIssue.GameBlocked)],
            MissingCameras = new HashSet<string>(StringComparer.Ordinal) { "Capture card" },
        };

        Assert.Equal(new CameraWindowStatusView(StudioTone.Ok, "Showing “Cam”."), Status(Cam, state));
    }

    [Fact]
    public void When_her_camera_isnt_plugged_in_it_says_what_to_check()
    {
        var state = State("Cam") with { MissingCameras = new HashSet<string>(StringComparer.Ordinal) { "Cam" } };

        Assert.Equal(
            new CameraWindowStatusView(StudioTone.Error, "Stream Studio can't find the camera for “Cam”. Check it's plugged in, or pick it again on the Studio page."),
            Status(Cam, state, open: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_her_camera_was_deleted_it_asks_her_to_pick_again(bool open)
    {
        var oldCam = FrameFeedChoice.Source("Old cam");

        Assert.Equal(
            new CameraWindowStatusView(StudioTone.Warning, "“Old cam” isn't in Stream Studio anymore. Pick what the window shows."),
            Status(oldCam, State("Cam", "Capture card"), open: open));
        Assert.Equal(
            new CameraWindowStatusView(StudioTone.Warning, "“Old cam” isn't in Stream Studio anymore. Add a camera on the Studio page, or show everything viewers see."),
            Status(oldCam, State(), open: open));
    }

    [Fact]
    public void When_the_engine_cant_find_her_camera_it_asks_her_to_pick_again()
    {
        Assert.Equal(
            new CameraWindowStatusView(StudioTone.Warning, "“Cam” isn't in Stream Studio anymore. Pick what the window shows."),
            Status(Cam, State("Cam"), feed: FrameFeedStatus.SourceMissing));
    }

    [Fact]
    public void Without_a_camera_it_suggests_adding_one_or_showing_everything()
    {
        var noCamera = new CameraWindowStatusView(StudioTone.Warning, CameraWindowPresenter.NoCamera);

        Assert.Equal(noCamera, Status(FrameFeedChoice.Nothing, State(), open: true));
        Assert.Equal(noCamera, Status(FrameFeedChoice.Nothing, State(), open: false));
    }

    [Fact]
    public void While_her_sources_are_still_loading_nothing_is_called_missing()
    {
        var loading = State() with { Loading = true };

        Assert.Equal(new CameraWindowStatusView(StudioTone.Neutral, CameraWindowPresenter.Closed), Status(Cam, loading, open: false));
        Assert.Equal(new CameraWindowStatusView(StudioTone.Neutral, CameraWindowPresenter.Closed), Status(FrameFeedChoice.Nothing, loading, open: false));
        Assert.Equal(new CameraWindowStatusView(StudioTone.Neutral, CameraWindowPresenter.Starting), Status(Cam, loading, feed: FrameFeedStatus.Starting));
    }

    [Theory]
    [InlineData(FrameFeedStatus.Running)]
    [InlineData(FrameFeedStatus.Failed)]
    public void Closed_it_says_how_to_start(FrameFeedStatus feed)
    {
        var closed = new CameraWindowStatusView(StudioTone.Neutral, CameraWindowPresenter.Closed);

        Assert.Equal(closed, Status(Cam, State("Cam"), open: false, feed: feed));
        Assert.Equal(closed, Status(FrameFeedChoice.Picture, State(), open: false, feed: feed));
    }

    [Fact]
    public void Open_it_says_what_it_shows()
    {
        Assert.Equal(new CameraWindowStatusView(StudioTone.Ok, "Showing “Cam”."), Status(Cam, State("Cam")));
        Assert.Equal(new CameraWindowStatusView(StudioTone.Ok, CameraWindowPresenter.ShowingWholePicture), Status(FrameFeedChoice.Picture, State()));
        Assert.Equal(
            new CameraWindowStatusView(StudioTone.Ok, $"Showing “{new string('a', 47)}…”."),
            Status(FrameFeedChoice.Source(new string('a', 60)), State(new string('a', 60))));
    }

    [Theory]
    [InlineData(FrameFeedStatus.Off, false)]
    [InlineData(FrameFeedStatus.Starting, false)]
    [InlineData(FrameFeedStatus.Off, true)]
    [InlineData(FrameFeedStatus.Starting, true)]
    [InlineData(FrameFeedStatus.SourceMissing, true)]
    public void Until_its_picture_comes_it_says_its_starting(FrameFeedStatus feed, bool wholePicture)
    {
        var showing = wholePicture ? FrameFeedChoice.Picture : Cam;

        Assert.Equal(new CameraWindowStatusView(StudioTone.Neutral, CameraWindowPresenter.Starting), Status(showing, State("Cam"), feed: feed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void When_it_cant_get_its_picture_it_says_to_pop_it_out_again(bool wholePicture)
    {
        var showing = wholePicture ? FrameFeedChoice.Picture : Cam;

        Assert.Equal(new CameraWindowStatusView(StudioTone.Error, CameraWindowPresenter.CouldNotStart), Status(showing, State("Cam"), feed: FrameFeedStatus.Failed));
    }

    [Fact]
    public void The_picker_lists_her_cameras_then_everything_viewers_see()
    {
        string[] cameras = ["Cam", "  Capture\n  card ", "   "];

        Assert.Equal(
            [
                new CameraWindowChoiceView("Cam", "Cam", true),
                new CameraWindowChoiceView("  Capture\n  card ", "Capture card", false),
                new CameraWindowChoiceView("   ", CameraWindowPresenter.CameraFallback, false),
                new CameraWindowChoiceView(null, CameraWindowPresenter.WholePictureLabel, false),
            ],
            CameraWindowPresenter.Choices(cameras, Cam));
        Assert.Equal([false, false, false, true], CameraWindowPresenter.Choices(cameras, FrameFeedChoice.Picture).Select(c => c.Selected));
        Assert.Equal([false, false, false, false], CameraWindowPresenter.Choices(cameras, FrameFeedChoice.Nothing).Select(c => c.Selected));
        Assert.Equal([false, false, false, false], CameraWindowPresenter.Choices(cameras, FrameFeedChoice.Source("cam")).Select(c => c.Selected));
        Assert.Equal([new CameraWindowChoiceView(null, CameraWindowPresenter.WholePictureLabel, true)], CameraWindowPresenter.Choices([], FrameFeedChoice.Picture));
    }

    [Fact]
    public void It_needs_what_to_describe()
    {
        Assert.Throws<ArgumentNullException>(() => CameraWindowPresenter.Choices(null!, Cam));
        Assert.Throws<ArgumentNullException>(() => CameraWindowPresenter.Choices([], null!));
        Assert.Throws<ArgumentNullException>(() => CameraWindowPresenter.Status(true, true, true, FrameFeedStatus.Running, null!, State("Cam")));
        Assert.Throws<ArgumentNullException>(() => CameraWindowPresenter.Status(true, true, true, FrameFeedStatus.Running, Cam, null!));
    }

    [Fact]
    public void Every_line_is_plain_words()
    {
        var words = typeof(CameraWindowPresenter)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Concat(CameraWindowPresenter.TikTokSteps)
            .Concat(CameraWindowPresenter.Sizes.Select(s => s.Label))
            .Concat(CameraWindowPresenter.Choices(["Cam"], Cam).Select(c => c.Label))
            .ToList();
        var states = new[]
        {
            State("Cam"),
            State("Capture card"),
            State(),
            State() with { Loading = true },
            Busy(State("Cam"), "Cam", captureCard: false),
            Busy(State("Cam"), "Cam", captureCard: true),
            State("Cam") with { MissingCameras = new HashSet<string>(StringComparer.Ordinal) { "Cam" } },
            ObsStudioState.Disconnected("Stream Studio overlay"),
        };
        foreach (var state in states)
        {
            foreach (var showing in new[] { Cam, FrameFeedChoice.Picture, FrameFeedChoice.Nothing })
            {
                foreach (var feed in Enum.GetValues<FrameFeedStatus>())
                {
                    foreach (var (builtIn, engineReady, open) in new[] { (true, true, true), (true, true, false), (true, false, true), (false, true, true) })
                    {
                        words.Add(CameraWindowPresenter.Status(builtIn, engineReady, open, feed, showing, state).Text);
                    }
                }
            }
        }

        Assert.Contains(CameraWindowPresenter.PopOutLabel, words);
        string[] jargon = ["error", "exception", "http", "oauth", "token", "scope", "eventsub", "websocket", "subscription", "null", "401", "403", "429", "500"];
        Assert.All(words, line =>
        {
            Assert.False(string.IsNullOrWhiteSpace(line));
            Assert.All(jargon, word => Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("OBS", line, StringComparison.Ordinal);
        });
    }

    private static CameraWindowStatusView Status(
        FrameFeedChoice showing,
        ObsStudioState state,
        bool open = true,
        FrameFeedStatus feed = FrameFeedStatus.Running,
        bool builtIn = true,
        bool engineReady = true) =>
        CameraWindowPresenter.Status(builtIn, engineReady, open, feed, showing, state);

    private static ObsStudioState State(params string[] cameras) =>
        ObsStudioState.Disconnected("Stream Studio overlay") with
        {
            Connected = true,
            Inputs = cameras.Select(c => new ObsInputInfo(c, "dshow_input", "dshow_input", ObsSourceKind.Camera)).ToArray(),
        };

    private static ObsStudioState Busy(ObsStudioState state, string camera, bool captureCard) =>
        state with { SourceIssues = [new ObsSourceIssue(camera, ObsSourceIssue.CameraBusy, captureCard)] };
}
