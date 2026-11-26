namespace StreamStudio.Core.Presentation.Settings;

/// <summary>Words the Settings page builds in code, kept in one place.</summary>
public static class SettingsPageWords
{
    public const string ToolsReady = "Streaming tools are ready.";
    public const string ToolsImported = "Imported and checked the tools.";
    public const string UsingDownloadedFfmpeg = "Using the downloaded FFmpeg.";
    public const string EncoderChecking = "Checking…";
    public const string EncoderAutoLater = "Auto will choose when you go live.";
    public const string LanNameProblem = "Type the PC's name (letters, numbers and dashes) or its address, like 192.168.1.20.";
    public const string LanAllowed = "OBS on another PC is allowed. If Windows asks, allow Stream Studio through the firewall.";
    public const string LanOnlyThisPc = "Only OBS on this PC can send to Stream Studio.";
    public const string PortSavedBuiltIn = "Port saved.";
    public const string PortSavedOwnObs = "Port saved. OBS must use the new server.";
    public const string LanNameHintOtherPc = "On that PC, its name is in Windows Settings → System → About (Device name).";
    public const string LanNameHintSamePc = "Stream Studio already allows the PC where it controls OBS. Add a name here only for a different PC.";
    public const string CloseQuitHint = "Closes Stream Studio and everything it started.";
    public const string CloseTrayHint = "Shortcuts, alerts and overlays keep working. To quit, right-click the Stream Studio icon next to the clock and choose Quit.";
    public const string CloseAskHint = "Stream Studio asks the next time you close the window.";

    public static string UsingFfmpeg(string? version) => $"Using FFmpeg {version}.";

    public static string AppliesAfterStop(string saved) => saved + " It applies after you stop.";
}
