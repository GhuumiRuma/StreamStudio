using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>What a source's settings window says that isn't drawn in its markup (what went wrong, why Save is waiting, notes).</summary>
public static class SourceSettingsWords
{
    public const string CouldntGetSettings = "Couldn't get its settings from OBS. ";
    public const string CouldntGetList = "Couldn't get the list from OBS. ";
    public const string CouldntOpenPicker = "Couldn't open the file picker. Try again.";
    public const string CouldntSave = "Couldn't save it. ";
    public const string CouldntOpenObs = "Couldn't open OBS. ";
    public const string ConnectFirst = "Connect to OBS first.";
    public const string GoneFromObs = "It isn't in OBS any more.";
    public const string PickCamera = "Pick your camera first.";
    public const string PickScreen = "Pick a screen first.";
    public const string PickWindow = "Pick a window first.";
    public const string PickApp = "Pick an app first.";
    public const string PickPicture = "Pick a picture first.";
    public const string TypeText = "Type some text first.";
    public const string TypeAddress = "Type the page's web address.";
    public const string NotAnAddress = "That doesn't look like a web address. It usually starts with https://";
    public const string Saving = "Saving…";
    public const string Saved = "Saved.";
    public const string SavedPickSize = "Saved. You can pick the picture size for this camera now.";
    public const string OpenInObs = "Its settings are open in OBS. Press OK there when you're done.";
    public const string ObsIsOpen = "OBS is open. ";
    public const string YourCamera = "your camera";
    public const string MatchTheStream = "Match the stream";
    public const string Highest = "Highest";
    public const string Any = "Any";

    public static string Title(string? inputName) => inputName is null ? "Settings" : $"Settings for “{inputName}”";

    public static string FileTextNote(string? file) =>
        (file is { Length: > 0 }
            ? $"These words come from a file on your PC (“{System.IO.Path.GetFileName(file)}”), so change them in that file."
            : "These words come from a file on your PC, so change them in that file.")
        + " The font and colours can be changed here.";

    public static string PrivateLink(string? label) => $"{label} · private link hidden";

    /// <summary>How the saved choice is listed when OBS can't see it now (an unplugged camera, a closed window).</summary>
    public static string MissingDevice(ObsSourceKind kind, string device, string? known) => kind switch
    {
        ObsSourceKind.Camera => $"{ObsStudioExtensions.CameraName(device) ?? known ?? "The camera picked before"} (not found)",
        ObsSourceKind.Window or ObsSourceKind.Game or ObsSourceKind.AppAudio => $"{known ?? "The window picked before"} (not open now)",
        ObsSourceKind.Screen => "The screen picked before (not found now)",
        ObsSourceKind.Microphone => $"{known ?? "The microphone picked before"} (not found now)",
        ObsSourceKind.DesktopAudio => $"{known ?? "The speakers or headphones picked before"} (not found now)",
        _ => "The one picked before (not found now)",
    };
}
