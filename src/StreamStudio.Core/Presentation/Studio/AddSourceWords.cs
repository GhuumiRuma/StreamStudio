using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>What the "Add a source" window says that isn't drawn in its markup (titles, why Add it is waiting, what went wrong).</summary>
public static class AddSourceWords
{
    public const string CouldntGetList = "Couldn't get the list from OBS. ";
    public const string CouldntOpenPicker = "Couldn't open the file picker. Try again.";
    public const string CouldntAdd = "Couldn't add it. ";
    public const string CouldntDownloadGameCapture = "Couldn't download it. Check that you're online, then press Get it now again.";
    public const string AlreadyInScene = "It's already in this scene.";
    public const string NotConnected = "Connect to OBS first.";
    public const string SceneGone = "That scene isn't in OBS any more.";
    public const string GettingList = "Getting the list from OBS…";
    public const string PickCamera = "Pick your camera first.";
    public const string PickScreen = "Pick a screen first.";
    public const string PickWindow = "Pick a window first.";
    public const string PickApp = "Pick an app first.";
    public const string PickPicture = "Pick a picture first.";
    public const string ChooseVideo = "Choose a video first.";
    public const string TypeText = "Type some text first.";
    public const string TypeAddress = "Type the page's web address.";
    public const string ChooseVideoTitle = "Choose a video";

    public static string Title(ObsNewSourceType? type, string sceneName) => type switch
    {
        null => $"Add to “{sceneName}”",
        ObsNewSourceType.Camera => "Add a camera",
        ObsNewSourceType.Screen => "Add your whole screen",
        ObsNewSourceType.Window => "Add a window or app",
        ObsNewSourceType.Game => "Add a game",
        ObsNewSourceType.Picture => "Add a picture",
        ObsNewSourceType.Video => "Add a video file",
        ObsNewSourceType.Text => "Add text",
        ObsNewSourceType.WebPage => "Add a web page",
        ObsNewSourceType.Overlay => "Add the Stream Studio overlay",
        ObsNewSourceType.Microphone => "Add a microphone",
        ObsNewSourceType.DesktopAudio => "Add desktop audio",
        ObsNewSourceType.AppAudio => "Add one app's sound",
        _ => "Add a source",
    };
}
