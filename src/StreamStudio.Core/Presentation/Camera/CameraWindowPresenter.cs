using StreamStudio.Core.Camera;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Sounds;
using StreamStudio.Core.Presentation.Studio;

namespace StreamStudio.Core.Presentation.Camera;

/// <summary>How the camera window is doing, in a sentence.</summary>
/// <param name="TryAgain">The camera to try again because another app has it, or null.</param>
public sealed record CameraWindowStatusView(StudioTone Tone, string Text, string? TryAgain = null);

/// <summary>One thing the camera window can show, for the page's picker.</summary>
/// <param name="Camera">The camera's name, or null for everything viewers see.</param>
public sealed record CameraWindowChoiceView(string? Camera, string Label, bool Selected);

/// <summary>A size for the window's picture, in screen pixels wide.</summary>
public sealed record CameraWindowSizeView(string Label, int Width);

/// <summary>The words of the camera window and its page.</summary>
public static class CameraWindowPresenter
{
    /// <summary>
    /// The window's title, which is what she picks in TikTok LIVE Studio. It never changes, so LIVE Studio keeps finding
    /// the window whatever it shows.
    /// </summary>
    public const string WindowTitle = "Stream Studio camera";

    public const string PageTitle = "Camera window";
    public const string PageDescription = "Put your camera in a window of its own, so TikTok LIVE Studio can show it while Stream Studio uses it too.";
    public const string Why = "Only one app can use a camera at a time. Stream Studio keeps yours and shows it in the camera window, and TikTok LIVE Studio shows that window instead of taking the camera.";
    public const string PopOutLabel = "Pop out camera window";
    public const string CloseLabel = "Close camera window";
    public const string BringToFrontLabel = "Bring to front";
    public const string TryAgainLabel = "Try again";
    public const string TryAgainFailed = "Couldn't try that camera again.";
    public const string SettingsLink = "Open Settings";
    public const string StudioLink = "Open Studio";

    /// <summary>The tray menu's item.</summary>
    public const string TrayOpen = "Pop out camera window";
    public const string TrayClose = "Close camera window";

    public const string ShowsTitle = "What it shows";
    public const string WholePictureLabel = "Everything viewers see";
    public const string WholePictureHint = "Your whole stream, with your scenes, alerts and overlays, instead of just your camera.";
    public const string SizeTitle = "Size";
    public const string SizeHint = "A bigger window looks sharper in TikTok LIVE Studio. You can also drag its edges.";
    public const string StepsTitle = "Show it in TikTok LIVE Studio";

    public const string NeedsBuiltIn = "The camera window works with the built-in video engine. You can switch to it in Settings.";
    public const string WaitingForEngine = "Waiting for the video engine to start.";
    public const string Closed = "The camera window is closed. Pop it out, then add it in TikTok LIVE Studio.";
    public const string Starting = "Starting the camera window…";
    public const string ShowingWholePicture = "Showing everything viewers see.";
    public const string NoCamera = "You don't have a camera in Stream Studio yet. Add one on the Studio page, or show everything viewers see.";
    public const string CouldNotStart = "The camera window couldn't get its picture. Close it and pop it out again.";

    /// <summary>What a camera is called when its name is empty or only spaces.</summary>
    public const string CameraFallback = "Your camera";

    /// <summary>How to show the window in TikTok LIVE Studio, one step per line.</summary>
    public static IReadOnlyList<string> TikTokSteps { get; } =
    [
        "Pop out the camera window and leave it open while you're live. Other windows can cover it, but don't minimize it.",
        "In TikTok LIVE Studio, add a Window capture source.",
        "Pick “" + WindowTitle + "” as its window. If there's a Capture cursor box, untick it.",
        "Don't add your camera in TikTok LIVE Studio as well. It would take the camera away from Stream Studio.",
    ];

    /// <summary>The page's size buttons.</summary>
    public static IReadOnlyList<CameraWindowSizeView> Sizes { get; } =
    [
        new("Small", 640),
        new("Medium", 1280),
        new("Large", 1920),
    ];

    /// <summary>Her cameras, then everything viewers see, with the one showing picked.</summary>
    public static IReadOnlyList<CameraWindowChoiceView> Choices(IReadOnlyList<string> cameras, FrameFeedChoice showing)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(showing);
        var choices = cameras
            .Select(c => new CameraWindowChoiceView(c, Name(c), !showing.WholePicture && string.Equals(showing.SourceName, c, StringComparison.Ordinal)))
            .ToList();
        choices.Add(new CameraWindowChoiceView(null, WholePictureLabel, showing.WholePicture));
        return choices;
    }

    /// <summary>The page's sentence about the window: whether it's showing, and what to do when it can't.</summary>
    /// <param name="builtIn">She uses the built-in video engine, which is the only one that can draw the window.</param>
    /// <param name="engineReady">The built-in engine is running and connected.</param>
    /// <param name="open">The window is open.</param>
    /// <param name="feed">Whether the engine draws into it.</param>
    /// <param name="showing">What it shows (<see cref="ICameraWindow.Showing"/>).</param>
    public static CameraWindowStatusView Status(bool builtIn, bool engineReady, bool open, FrameFeedStatus feed, FrameFeedChoice showing, ObsStudioState state)
    {
        ArgumentNullException.ThrowIfNull(showing);
        ArgumentNullException.ThrowIfNull(state);
        if (!builtIn)
        {
            return new(StudioTone.Neutral, NeedsBuiltIn);
        }

        if (!engineReady || !state.Connected)
        {
            return new(StudioTone.Neutral, WaitingForEngine);
        }

        var cameras = CameraWindowChoice.Cameras(state);
        var name = Name(showing.SourceName);
        if (showing.SourceName is { } camera)
        {
            if (state.SourceIssues.FirstOrDefault(i => i.Kind == ObsSourceIssue.CameraBusy && string.Equals(i.SourceName, camera, StringComparison.Ordinal)) is { } busy)
            {
                var device = busy.LooksLikeCaptureCard ? "capture card" : "camera";
                return new(
                    StudioTone.Error,
                    $"Another app is using your {device}, so Stream Studio can't show it. If it's TikTok LIVE Studio, remove the {device} there and add the camera window instead. Then press Try again.",
                    camera);
            }

            if (state.MissingCameras.Contains(camera))
            {
                return new(StudioTone.Error, $"Stream Studio can't find the camera for “{name}”. Check it's plugged in, or pick it again on the Studio page.");
            }

            if (!state.Loading && !cameras.Contains(camera, StringComparer.Ordinal))
            {
                return Gone(name, cameras);
            }
        }
        else if (!showing.WholePicture && !state.Loading)
        {
            return new(StudioTone.Warning, NoCamera);
        }

        if (!open)
        {
            return new(StudioTone.Neutral, Closed);
        }

        return feed switch
        {
            FrameFeedStatus.Running when showing.WholePicture => new(StudioTone.Ok, ShowingWholePicture),
            FrameFeedStatus.Running when showing.SourceName is not null => new(StudioTone.Ok, $"Showing “{name}”."),
            FrameFeedStatus.SourceMissing when showing.SourceName is not null => Gone(name, cameras),
            FrameFeedStatus.Failed => new(StudioTone.Error, CouldNotStart),
            _ => new(StudioTone.Neutral, Starting),
        };
    }

    /// <summary>A camera's name on one line, cut short when it's long.</summary>
    public static string Name(string? camera) => SoundboardWindowPresenter.Plain(camera, CameraFallback);

    private static CameraWindowStatusView Gone(string name, IReadOnlyList<string> cameras) =>
        new(
            StudioTone.Warning,
            cameras.Count == 0
                ? $"“{name}” isn't in Stream Studio anymore. Add a camera on the Studio page, or show everything viewers see."
                : $"“{name}” isn't in Stream Studio anymore. Pick what the window shows.");
}
