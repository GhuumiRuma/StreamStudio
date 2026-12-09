namespace StreamStudio.Core.Presentation.GoLive;

/// <summary>The sentences the Go Live page builds in code (the ones that depend on what's happening).</summary>
public static class GoLiveWords
{
    public const string StreamlabsOpen = "Streamlabs is open. It can hold your camera and your graphics card's video encoder, which can make your stream stutter. Close it before you go live if you can.";
    public const string ObsStudioOpen = "OBS Studio is open. It can hold your camera and your graphics card's video encoder, which can make your stream stutter. Close it before you go live if you can.";
    public const string ToolsNeeded = "Install the streaming tools once, then Stream Studio can send OBS to your platforms.";
    public const string ToolsDownloading = "Downloading the streaming tools and the video engine. You can keep using Stream Studio while it does.";
    public const string ToolsNeededBuiltIn = "Download the streaming tools and the video engine once, then Stream Studio can go live on your platforms.";
    public const string OneClick = "One click starts your stream on every platform that's turned on.";
    public const string EngineStarting = "Starting the video engine…";
    public const string StopBuiltIn = "Press Stop streaming when you're done.";
    public const string StopInObs = "To stop, press Stop Streaming in OBS.";
    public const string StopStreaming = "Stop streaming";
    public const string GoLive = "Go live";
    public const string ObsConnected = "OBS connected";
    public const string ObsConnecting = "Connecting…";
    public const string ConnectObs = "Connect OBS";
    public const string TurnOnPlatform = "Turn on a platform to see how much upload speed you need.";
    public const string CouldntStopBuiltIn = "Couldn't stop streaming. ";
    public const string CouldntGoLiveBuiltIn = "Couldn't go live. ";
    public const string CouldntStopInObs = "Couldn't stop streaming in OBS. Check OBS and try again.";
    public const string CouldntStartInObs = "Couldn't start streaming in OBS. Check OBS is open and try again.";
    public const string CouldntApply = "Couldn't apply that platform change. Check the platform details and try again.";
    public const string CameraChanging = "Wait for the camera to finish changing.";
    public const string CameraStarting = "Wait while Stream Studio turns the cameras off.";
    public const string CouldntTurnCameraOn = "Couldn't turn the camera on. Try again.";
    public const string CouldntTurnCameraOff = "Couldn't turn the camera off. Try again.";

    public static string LiveFor(string duration) => $"Live for {duration} · ";

    public static string UploadEstimate(double totalKbps, string parts) =>
        $"About {totalKbps / 1000.0:0.#} Mbps upload needed ({parts}). Keep this under about 75% of your upload speed.";

    public static string LandscapePart(int kbps, int count) => $"{kbps:N0} kbps × {count} landscape";

    public static string VerticalPart(int kbps, int count) => $"{kbps:N0} kbps × {count} vertical";
}
