using System.Text.Json;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Obs;

/// <summary>
/// Which physical device a source opens. Two sources on one camera, capture card or audio device fight over it, so
/// everything that needs to tell them apart (adding a source, importing scenes, sharing duplicates) asks here.
/// </summary>
public static class DeviceIdentity
{
    /// <param name="unversionedKind">The source kind without its version ("dshow_input", not "dshow_input_v2").</param>
    /// <param name="videoDeviceId">The camera id, for camera and capture card sources.</param>
    /// <param name="audioDeviceId">The audio device id, for the audio capture sources ("default" when none is set).</param>
    public static string? Of(string unversionedKind, string? videoDeviceId, string? audioDeviceId) => unversionedKind switch
    {
        "dshow_input" => string.IsNullOrWhiteSpace(videoDeviceId) ? null : "dshow_input|" + videoDeviceId,
        "wasapi_input_capture" or "wasapi_output_capture" => unversionedKind + "|" + (string.IsNullOrWhiteSpace(audioDeviceId) ? "default" : audioDeviceId).ToLowerInvariant(),
        _ => null,
    };

    /// <summary>The identity of a camera source from its settings, or null when it has no camera picked.</summary>
    public static string? OfCamera(JsonElement settings) =>
        Of("dshow_input", JsonRead.Text(settings, "video_device_id"), null);
}
