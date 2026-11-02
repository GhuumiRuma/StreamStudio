namespace StreamStudio.Core.Obs;

/// <summary>
/// Guesses about a video device from its name. Windows doesn't say whether a DirectShow device is an HDMI capture card
/// or a webcam, so this goes by the names the common brands use. A wrong guess only changes a default the streamer can
/// change back (buffering), or shows a note she can ignore (HDR).
/// </summary>
public static class CaptureDevices
{
    private static readonly string[] CardHints =
    [
        "avermedia", "live gamer", "gc5", "gc3", "elgato", "game capture", "cam link", "hd60", "4k60", "4k x",
        "capture", "hdmi", "magewell", "blackmagic", "decklink", "ripsaw", "hauppauge", "xr1", "startech", "usb video",
    ];

    // Virtual cameras and webcams that happen to match a hint above ("EOS Webcam Utility", "OBS Virtual Camera").
    private static readonly string[] NotCardHints = ["webcam", "virtual", "obs", "streamlabs", "nvidia broadcast", "snap camera", "eos "];

    private static readonly string[] HdrHints = ["gc573", "gc575", "gc553", "gc551g2", "4k60 pro mk.2", "4k60 s+", "4k x", "hd60 x", "4k s", "live gamer 4k", "hdr"];

    /// <summary>Whether a device looks like an HDMI capture card (for a game console or a second PC), not a webcam.</summary>
    public static bool LooksLikeCaptureCard(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return false;
        var name = deviceName.ToLowerInvariant();
        if (NotCardHints.Any(name.Contains)) return false;
        return CardHints.Any(name.Contains);
    }

    /// <summary>Whether a capture card can receive HDR, so a washed-out picture is worth a note.</summary>
    public static bool MayReceiveHdr(string? deviceName)
    {
        if (!LooksLikeCaptureCard(deviceName)) return false;
        var name = deviceName!.ToLowerInvariant();
        return HdrHints.Any(name.Contains);
    }

    /// <summary>
    /// The device name in a DirectShow device id. OBS stores <c>video_device_id</c> as "Friendly name:\\?\usb#...";
    /// the part before the first colon is the name people see.
    /// </summary>
    public static string NameFromDeviceId(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return string.Empty;
        var colon = deviceId.IndexOf(':', StringComparison.Ordinal);
        return (colon < 0 ? deviceId : deviceId[..colon]).Trim();
    }
}
