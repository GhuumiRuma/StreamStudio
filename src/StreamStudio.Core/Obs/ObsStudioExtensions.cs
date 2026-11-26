using StreamStudio.Engine.Contracts.Json;
namespace StreamStudio.Core.Obs;

/// <summary>Questions about OBS's sources that need a few requests to answer.</summary>
public static class ObsStudioExtensions
{
    /// <summary>
    /// Which camera each camera source shows (OBS's camera id → the first source showing it). A camera works in only
    /// one source at a time, so this stops the same camera being opened twice. Sources removed meanwhile are skipped.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> GetCameraUsersAsync(this IObsStudio studio, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(studio);
        var users = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var input in studio.State.Inputs.Where(i => i.SourceKind == ObsSourceKind.Camera).ToArray())
        {
            try
            {
                var settings = await studio.GetInputSettingsAsync(input.Name, cancellationToken).ConfigureAwait(false);
                if (JsonRead.Text(settings, "video_device_id") is { Length: > 0 } device) users.TryAdd(device, input.Name);
            }
            catch (ObsRequestException)
            {
                // Removed meanwhile: it isn't using a camera then.
            }
        }

        return users;
    }

    /// <summary>The camera's name in OBS's camera id ("HD Webcam:\\?\usb#…" → "HD Webcam"), or null when there's none.</summary>
    public static string? CameraName(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return null;

        // OBS writes the name, a colon, then the device path; '#' and ':' inside each part are written as "#22" and "#3A".
        var colon = deviceId.IndexOf(':', StringComparison.Ordinal);
        var name = (colon >= 0 ? deviceId[..colon] : deviceId).Replace("#3A", ":", StringComparison.Ordinal).Replace("#22", "#", StringComparison.Ordinal).Trim();
        return name.Length == 0 ? null : name;
    }
}
