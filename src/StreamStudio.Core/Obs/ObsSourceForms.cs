using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Obs;

/// <summary>
/// What a source's friendly Settings form shows, read from OBS's settings. Only the fields for <see cref="Kind"/> are used.
/// </summary>
/// <param name="Device">The picked camera/screen/window/microphone as OBS's list value ("" = none, or any full-screen game).</param>
/// <param name="Resolution">A camera's size ("1280x720"), or "" for the camera's own choice.</param>
/// <param name="FilePath">A picture's or video's file.</param>
/// <param name="Loop">A video plays on repeat.</param>
/// <param name="Text">A text source's words and look.</param>
/// <param name="Url">A web page's address.</param>
/// <param name="Width">A web page's width in pixels.</param>
/// <param name="Height">A web page's height in pixels.</param>
/// <param name="DShow">DirectShow camera and capture-card picture/sound settings.</param>
public sealed record ObsSourceForm(
    ObsSourceKind Kind,
    string Device,
    string Resolution,
    string FilePath,
    bool Loop,
    ObsTextStyle? Text,
    string Url,
    int Width,
    int Height,
    ObsDShowSettings? DShow = null);

/// <summary>Friendly fields for OBS 32.2.2's Windows DirectShow source (<c>dshow_input</c>).</summary>
public sealed record ObsDShowSettings(
    bool UseCustomAudioDevice,
    string AudioDeviceId,
    long FrameInterval,
    int VideoFormat,
    int Buffering,
    bool KeepRunningWhenHidden,
    bool FlipVertically,
    string ColorSpace,
    string ColorRange)
{
    public const long FpsMatchStream = -1;
    public const int BufferingAuto = 0;
    public const int BufferingOn = 1;
    public const int BufferingOff = 2;
    public const int VideoFormatAny = 0;

    public static ObsDShowSettings Defaults(bool captureCard) => new(
        UseCustomAudioDevice: false,
        AudioDeviceId: string.Empty,
        FrameInterval: FpsMatchStream,
        VideoFormat: VideoFormatAny,
        Buffering: captureCard ? BufferingOff : BufferingAuto,
        KeepRunningWhenHidden: false,
        FlipVertically: false,
        ColorSpace: "default",
        ColorRange: "default");
}

public static partial class ObsSources
{
    /// <summary>
    /// Whether the friendly Settings form understands this OBS input kind: the kinds the wizard adds (OBS on Windows).
    /// Others, like FreeType text, VLC playlists or a Mac's camera, are changed in OBS instead.
    /// </summary>
    public static bool HasFriendlyForm(string? inputKind)
    {
        var kind = Unversioned(inputKind);
        return kind.Length > 0 && Enum.GetValues<ObsNewSourceType>()
            .Any(t => t != ObsNewSourceType.Overlay && string.Equals(UnversionedKindFor(t), kind, StringComparison.Ordinal));
    }

    /// <summary>The wizard type whose form matches an existing source's kind, or null when there's no friendly form.</summary>
    public static ObsNewSourceType? TypeFor(ObsSourceKind kind) => kind switch
    {
        ObsSourceKind.Camera => ObsNewSourceType.Camera,
        ObsSourceKind.Screen => ObsNewSourceType.Screen,
        ObsSourceKind.Window => ObsNewSourceType.Window,
        ObsSourceKind.Game => ObsNewSourceType.Game,
        ObsSourceKind.Picture => ObsNewSourceType.Picture,
        ObsSourceKind.Video => ObsNewSourceType.Video,
        ObsSourceKind.Text => ObsNewSourceType.Text,
        ObsSourceKind.WebPage => ObsNewSourceType.WebPage,
        ObsSourceKind.Overlay => ObsNewSourceType.Overlay,
        ObsSourceKind.Microphone => ObsNewSourceType.Microphone,
        ObsSourceKind.DesktopAudio => ObsNewSourceType.DesktopAudio,
        ObsSourceKind.AppAudio => ObsNewSourceType.AppAudio,
        _ => null,
    };

    /// <summary>The setting holding the picked device/screen/window: the first name this source has, or null for kinds without one.</summary>
    public static string? DeviceProperty(ObsSourceKind kind, JsonElement settings)
    {
        var names = DevicePropertyNames(kind);
        if (names.Count == 0) return null;
        if (settings.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in names)
            {
                if (settings.TryGetProperty(name, out _)) return name;
            }
        }

        return names[0];
    }

    /// <summary>Reads a form from a source's settings (merged with OBS's defaults).</summary>
    public static ObsSourceForm ReadForm(ObsSourceKind kind, JsonElement settings)
    {
        var device = string.Empty;
        if (kind == ObsSourceKind.Game && !string.Equals(JsonRead.Text(settings, "capture_mode"), "window", StringComparison.Ordinal))
        {
            device = string.Empty;
        }
        else if (DeviceProperty(kind, settings) is { } property && settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(property, out var value))
        {
            device = ListValue(value);
        }

        return new ObsSourceForm(
            kind,
            device,
            kind == ObsSourceKind.Camera && JsonRead.RoundedInt(settings, "res_type") == 1 ? JsonRead.Text(settings, "resolution") ?? string.Empty : string.Empty,
            kind switch
            {
                ObsSourceKind.Picture => JsonRead.Text(settings, "file") ?? string.Empty,
                ObsSourceKind.Video => JsonRead.Text(settings, "local_file") ?? string.Empty,
                _ => string.Empty,
            },
            kind == ObsSourceKind.Video && (JsonRead.Bool(settings, "looping") ?? false),
            kind == ObsSourceKind.Text ? ReadTextStyle(settings) : null,
            kind == ObsSourceKind.WebPage ? JsonRead.Text(settings, "url") ?? string.Empty : string.Empty,
            kind == ObsSourceKind.WebPage ? JsonRead.RoundedInt(settings, "width") ?? 800 : 0,
            kind == ObsSourceKind.WebPage ? JsonRead.RoundedInt(settings, "height") ?? 600 : 0,
            kind == ObsSourceKind.Camera ? ReadDShowSettings(settings, CaptureDevices.LooksLikeCaptureCard(CaptureDevices.NameFromDeviceId(device))) : null);
    }

    /// <summary>
    /// The settings to send for what was changed on a form, and nothing else, so anything set in OBS itself
    /// (a font's bold, a camera's frame rate, a game's hotkey mode) stays as it was.
    /// </summary>
    public static JsonObject FormChanges(ObsSourceForm before, ObsSourceForm after, JsonElement current)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var kind = before.Kind;
        var changes = new JsonObject();
        if (DevicePropertyNames(kind).Count > 0 && !string.Equals(before.Device, after.Device, StringComparison.Ordinal))
        {
            foreach (var (key, value) in DeviceSettings(kind, current, after.Device)) changes[key] = value?.DeepClone();
        }

        switch (kind)
        {
            case ObsSourceKind.Camera:
                if (!string.Equals(before.Resolution, after.Resolution, StringComparison.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(after.Resolution))
                    {
                        changes["res_type"] = 0;
                    }
                    else
                    {
                        changes["res_type"] = 1;
                        changes["resolution"] = after.Resolution.Trim();
                    }
                }

                AddDShowChanges(before.DShow, after.DShow, changes);
                break;
            case ObsSourceKind.Picture when !string.Equals(before.FilePath, after.FilePath, StringComparison.Ordinal):
                changes["file"] = after.FilePath;
                break;
            case ObsSourceKind.Video:
                if (!string.Equals(before.FilePath, after.FilePath, StringComparison.Ordinal))
                {
                    changes["local_file"] = after.FilePath;
                    changes["is_local_file"] = true;
                }

                if (before.Loop != after.Loop) changes["looping"] = after.Loop;
                break;
            case ObsSourceKind.Text when before.Text is { } was && after.Text is { } now:
                AddTextChanges(was, now, current, changes);
                break;
            case ObsSourceKind.WebPage:
                if (!string.Equals(before.Url, after.Url, StringComparison.Ordinal))
                {
                    changes["url"] = after.Url;
                    // A web page that showed a file from the PC shows the new address instead.
                    if (JsonRead.Bool(current, "is_local_file") == true) changes["is_local_file"] = false;
                }

                if (before.Width != after.Width) changes["width"] = Math.Clamp(after.Width, 16, 7680);
                if (before.Height != after.Height) changes["height"] = Math.Clamp(after.Height, 16, 4320);
                break;
        }

        return changes;
    }

    /// <summary>
    /// A typed web address made ready for OBS ("example.com/alerts" becomes "https://example.com/alerts"), or null when
    /// it isn't a web page address: only http and https, and the name needs a dot unless it's this PC.
    /// </summary>
    public static string? WebAddress(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return null;
        var typedScheme = trimmed.Contains("://", StringComparison.Ordinal);
        if (!Uri.TryCreate(typedScheme ? trimmed : "https://" + trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        if (uri.IsLoopback)
        {
            // Pages served from this PC (like Stream Studio's own overlay) are almost always plain http.
            return typedScheme ? uri.AbsoluteUri : new UriBuilder(uri) { Scheme = Uri.UriSchemeHttp, Port = uri.IsDefaultPort ? -1 : uri.Port }.Uri.AbsoluteUri;
        }

        return uri.Host.Contains('.', StringComparison.Ordinal) ? uri.AbsoluteUri : null;
    }

    /// <summary>What to send to put <paramref name="changes"/> back the way <paramref name="current"/> had them (for undo).</summary>
    public static JsonObject UndoSettings(JsonElement current, JsonObject changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var undo = new JsonObject();
        if (current.ValueKind != JsonValueKind.Object) return undo;
        foreach (var (key, _) in changes)
        {
            if (current.TryGetProperty(key, out var old)) undo[key] = JsonNode.Parse(old.GetRawText());
        }

        return undo;
    }

    /// <summary>
    /// The choices that can be picked from an OBS list. OBS adds a nameless, disabled entry for a saved device it can't
    /// find (a camera that was unplugged or renamed); that's shown as "not found" instead.
    /// </summary>
    public static IReadOnlyList<ObsListItem> PickableChoices(IReadOnlyList<ObsListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Where(i => i.Enabled && !string.IsNullOrEmpty(i.Value)).ToArray();
    }

    /// <summary>
    /// OBS opens a camera only when its saved device id (name and USB path) exactly matches one OBS can see now;
    /// otherwise it logs "data.GetDevice failed" and shows nothing.
    /// </summary>
    public static bool IsCameraMissing(string? configuredDevice, IReadOnlyList<ObsListItem> available)
    {
        ArgumentNullException.ThrowIfNull(available);
        return string.IsNullOrEmpty(configuredDevice) || !available.Any(a => a.Enabled && string.Equals(a.Value, configuredDevice, StringComparison.Ordinal));
    }

    /// <summary>
    /// The camera to suggest when a camera source can't find its camera: the only camera on the list that no other source
    /// uses (OBS's own virtual camera doesn't count), or null when there isn't exactly one.
    /// </summary>
    /// <param name="cameras">OBS's camera list for the source.</param>
    /// <param name="users">Which source uses each camera (camera id → source name).</param>
    /// <param name="inputName">The camera source being fixed.</param>
    public static string? SuggestCamera(IReadOnlyList<ObsListItem> cameras, IReadOnlyDictionary<string, string> users, string inputName)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(users);
        var candidates = PickableChoices(cameras)
            .Where(c => !IsObsVirtualCamera(c.Name))
            .Where(c => !users.TryGetValue(c.Value, out var user) || string.Equals(user, inputName, StringComparison.Ordinal))
            .Select(c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static bool IsObsVirtualCamera(string name) =>
        name.Contains("OBS Virtual Camera", StringComparison.OrdinalIgnoreCase) || name.Contains("OBS-Camera", StringComparison.OrdinalIgnoreCase);

    /// <summary>A camera's sizes from OBS ("1920x1080"), biggest first, each once.</summary>
    public static IReadOnlyList<ObsListItem> CameraSizes(IReadOnlyList<ObsListItem> sizes)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        return PickableChoices(sizes)
            .DistinctBy(s => s.Value, StringComparer.OrdinalIgnoreCase)
            .Select(s => (Item: s, Size: ParseSize(s.Value)))
            .OrderByDescending(s => (long)s.Size.Width * s.Size.Height)
            .ThenByDescending(s => s.Size.Width)
            .Select(s => s.Item)
            .ToArray();

        static (int Width, int Height) ParseSize(string value)
        {
            var parts = value.Split('x', 'X');
            return parts.Length == 2
                && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var width)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var height)
                ? (width, height)
                : (0, 0);
        }
    }

    /// <summary>
    /// After a camera source is switched to another camera: the settings that go back to the camera's own size when the
    /// new camera can't do the size picked before (OBS would show nothing), or null when nothing needs changing.
    /// </summary>
    /// <param name="resolution">The custom size saved before ("1280x720"), or "" for the camera's own choice.</param>
    /// <param name="sizes">The sizes OBS lists for the new camera. An empty list means "unknown", so nothing is changed.</param>
    public static JsonObject? CameraSizeFallback(string? resolution, IReadOnlyList<ObsListItem> sizes)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        var wanted = resolution?.Trim() ?? string.Empty;
        if (wanted.Length == 0 || sizes.Count == 0) return null;
        return sizes.Any(s => s.Enabled && string.Equals(s.Value, wanted, StringComparison.OrdinalIgnoreCase))
            ? null
            : new JsonObject { ["res_type"] = 0 };
    }

    /// <summary>The settings that pick <paramref name="value"/> (a list value from OBS) for a source of this kind.</summary>
    public static JsonObject DeviceSettings(ObsSourceKind kind, JsonElement current, string? value)
    {
        var property = DeviceProperty(kind, current) ?? throw new ArgumentOutOfRangeException(nameof(kind), kind, "This kind of source has no device to pick.");
        var picked = value ?? string.Empty;
        var settings = new JsonObject();
        switch (kind)
        {
            case ObsSourceKind.Game when picked.Length == 0:
                settings["capture_mode"] = "any_fullscreen";
                return settings;
            case ObsSourceKind.Game:
                settings["capture_mode"] = "window";
                break;
            case ObsSourceKind.Microphone or ObsSourceKind.DesktopAudio when picked.Length == 0:
                picked = "default";
                break;
        }

        // Older OBS keeps some choices as numbers (a screen's index): keep the type the setting already has.
        var isNumber = current.ValueKind == JsonValueKind.Object && current.TryGetProperty(property, out var existing) && existing.ValueKind == JsonValueKind.Number;
        settings[property] = isNumber && long.TryParse(picked, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? JsonValue.Create(number)
            : JsonValue.Create(picked);
        return settings;
    }


    private static ObsDShowSettings ReadDShowSettings(JsonElement settings, bool captureCard)
    {
        var defaults = ObsDShowSettings.Defaults(captureCard);
        return defaults with
        {
            UseCustomAudioDevice = JsonRead.Bool(settings, "use_custom_audio_device") ?? defaults.UseCustomAudioDevice,
            AudioDeviceId = JsonRead.Text(settings, "audio_device_id") ?? defaults.AudioDeviceId,
            FrameInterval = JsonRead.Long(settings, "frame_interval") ?? defaults.FrameInterval,
            VideoFormat = JsonRead.RoundedInt(settings, "video_format") ?? defaults.VideoFormat,
            Buffering = JsonRead.RoundedInt(settings, "buffering") ?? defaults.Buffering,
            KeepRunningWhenHidden = !(JsonRead.Bool(settings, "deactivate_when_not_showing") ?? !defaults.KeepRunningWhenHidden),
            FlipVertically = JsonRead.Bool(settings, "flip_vertically") ?? defaults.FlipVertically,
            ColorSpace = JsonRead.Text(settings, "color_space") ?? defaults.ColorSpace,
            ColorRange = JsonRead.Text(settings, "color_range") ?? defaults.ColorRange,
        };
    }

    private static void AddDShowChanges(ObsDShowSettings? before, ObsDShowSettings? after, JsonObject changes)
    {
        if (before is null || after is null) return;
        var audioChanged = before.UseCustomAudioDevice != after.UseCustomAudioDevice || !string.Equals(before.AudioDeviceId, after.AudioDeviceId, StringComparison.Ordinal);
        if (before.UseCustomAudioDevice != after.UseCustomAudioDevice) changes["use_custom_audio_device"] = after.UseCustomAudioDevice;
        if (!string.Equals(before.AudioDeviceId, after.AudioDeviceId, StringComparison.Ordinal)) changes["audio_device_id"] = after.AudioDeviceId;
        if (before.FrameInterval != after.FrameInterval) changes["frame_interval"] = after.FrameInterval;
        if (before.VideoFormat != after.VideoFormat) changes["video_format"] = after.VideoFormat;
        if (before.Buffering != after.Buffering) changes["buffering"] = after.Buffering;
        if (before.KeepRunningWhenHidden != after.KeepRunningWhenHidden) changes["deactivate_when_not_showing"] = !after.KeepRunningWhenHidden;
        if (before.FlipVertically != after.FlipVertically) changes["flip_vertically"] = after.FlipVertically;
        if (!string.Equals(before.ColorSpace, after.ColorSpace, StringComparison.Ordinal)) changes["color_space"] = after.ColorSpace;
        if (!string.Equals(before.ColorRange, after.ColorRange, StringComparison.Ordinal)) changes["color_range"] = after.ColorRange;
        if (audioChanged)
        {
            changes["audio_output_mode"] = 0;
        }
        if (before.UseCustomAudioDevice && !after.UseCustomAudioDevice)
        {
            changes["audio_device_id"] = string.Empty;
        }
    }

    private static void AddTextChanges(ObsTextStyle before, ObsTextStyle after, JsonElement current, JsonObject changes)
    {
        var wanted = TextSettings(after);
        if (!string.Equals(before.Text, after.Text, StringComparison.Ordinal)) changes["text"] = wanted["text"]!.DeepClone();
        if (!string.Equals(before.FontFace, after.FontFace, StringComparison.Ordinal) || before.FontSize != after.FontSize)
        {
            // Keep the font's style and flags (bold, italic, underline) as OBS has them.
            var font = current.ValueKind == JsonValueKind.Object && current.TryGetProperty("font", out var existing) && existing.ValueKind == JsonValueKind.Object
                ? JsonNode.Parse(existing.GetRawText())!.AsObject()
                : wanted["font"]!.DeepClone().AsObject();
            font["face"] = wanted["font"]!["face"]!.DeepClone();
            font["size"] = wanted["font"]!["size"]!.DeepClone();
            changes["font"] = font;
        }

        if (!string.Equals(before.Color, after.Color, StringComparison.OrdinalIgnoreCase)) changes["color"] = wanted["color"]!.DeepClone();
        if (before.Outline != after.Outline) changes["outline"] = after.Outline;
        if (before.OutlineSize != after.OutlineSize) changes["outline_size"] = wanted["outline_size"]!.DeepClone();
        if (!string.Equals(before.OutlineColor, after.OutlineColor, StringComparison.OrdinalIgnoreCase)) changes["outline_color"] = wanted["outline_color"]!.DeepClone();
    }
}
