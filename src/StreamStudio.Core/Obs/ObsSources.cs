using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StreamStudio.Core.Obs;

/// <summary>Maps OBS input kinds to friendly kinds, and friendly forms to OBS input settings.</summary>
public static partial class ObsSources
{
    public const string SceneSourceType = "OBS_SOURCE_TYPE_SCENE";

    /// <summary>Strips a version suffix: "text_gdiplus_v2" → "text_gdiplus".</summary>
    public static string Unversioned(string? inputKind) =>
        string.IsNullOrEmpty(inputKind) ? string.Empty : VersionSuffix().Replace(inputKind, string.Empty);

    public static ObsSourceKind KindOf(string? inputKind, string? sourceName, string overlaySourceName, string? sourceType = null, bool isGroup = false)
    {
        if (isGroup) return ObsSourceKind.Group;
        if (string.Equals(sourceType, SceneSourceType, StringComparison.Ordinal)) return ObsSourceKind.Scene;
        var kind = Unversioned(inputKind);
        return kind switch
        {
            "dshow_input" or "av_capture_input" or "macos-avcapture" or "v4l2_input" => ObsSourceKind.Camera,
            "monitor_capture" or "screen_capture" or "display_capture" or "xshm_input" or "pipewire-desktop-capture-source" => ObsSourceKind.Screen,
            "window_capture" or "xcomposite_input" or "pipewire-window-capture-source" => ObsSourceKind.Window,
            "game_capture" => ObsSourceKind.Game,
            "image_source" => ObsSourceKind.Picture,
            "slideshow" => ObsSourceKind.Slideshow,
            "ffmpeg_source" or "vlc_source" => ObsSourceKind.Video,
            "text_gdiplus" or "text_ft2_source" => ObsSourceKind.Text,
            "browser_source" when string.Equals(sourceName, overlaySourceName, StringComparison.Ordinal) => ObsSourceKind.Overlay,
            "browser_source" => ObsSourceKind.WebPage,
            "wasapi_input_capture" or "coreaudio_input_capture" or "pulse_input_capture" => ObsSourceKind.Microphone,
            "wasapi_output_capture" or "coreaudio_output_capture" or "pulse_output_capture" => ObsSourceKind.DesktopAudio,
            "wasapi_process_output_capture" => ObsSourceKind.AppAudio,
            "color_source" => ObsSourceKind.Color,
            "group" => ObsSourceKind.Group,
            "scene" => ObsSourceKind.Scene,
            _ => ObsSourceKind.Other,
        };
    }

    public static string FriendlyKind(ObsSourceKind kind) => kind switch
    {
        ObsSourceKind.Camera => "Camera",
        ObsSourceKind.Screen => "Your screen",
        ObsSourceKind.Window => "A window or app",
        ObsSourceKind.Game => "Game",
        ObsSourceKind.Picture => "Picture",
        ObsSourceKind.Slideshow => "Slideshow",
        ObsSourceKind.Video => "Video file",
        ObsSourceKind.Text => "Text",
        ObsSourceKind.WebPage => "Web page",
        ObsSourceKind.Overlay => "Stream Studio overlay",
        ObsSourceKind.Microphone => "Microphone",
        ObsSourceKind.DesktopAudio => "Desktop audio",
        ObsSourceKind.AppAudio => "App audio",
        ObsSourceKind.Color => "Colour",
        ObsSourceKind.Scene => "Another scene",
        ObsSourceKind.Group => "Group",
        _ => "Other",
    };

    public static bool IsAudioOnly(ObsSourceKind kind) => kind is ObsSourceKind.Microphone or ObsSourceKind.DesktopAudio or ObsSourceKind.AppAudio;

    /// <summary>Kinds Stream Studio has a friendly settings form for (everything else: Open in OBS).</summary>
    public static bool HasFriendlySettings(ObsSourceKind kind) => kind is ObsSourceKind.Camera or ObsSourceKind.Screen or ObsSourceKind.Window
        or ObsSourceKind.Game or ObsSourceKind.Picture or ObsSourceKind.Video or ObsSourceKind.Text or ObsSourceKind.WebPage
        or ObsSourceKind.Microphone or ObsSourceKind.DesktopAudio or ObsSourceKind.AppAudio;

    /// <summary>The unversioned OBS input kind for each thing the wizard can add.</summary>
    public static string UnversionedKindFor(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Camera => "dshow_input",
        ObsNewSourceType.Screen => "monitor_capture",
        ObsNewSourceType.Window => "window_capture",
        ObsNewSourceType.Game => "game_capture",
        ObsNewSourceType.Picture => "image_source",
        ObsNewSourceType.Video => "ffmpeg_source",
        ObsNewSourceType.Text => "text_gdiplus",
        ObsNewSourceType.WebPage or ObsNewSourceType.Overlay => "browser_source",
        ObsNewSourceType.Microphone => "wasapi_input_capture",
        ObsNewSourceType.DesktopAudio => "wasapi_output_capture",
        ObsNewSourceType.AppAudio => "wasapi_process_output_capture",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>
    /// The newest versioned kind OBS offers for an unversioned kind (e.g. text_gdiplus → text_gdiplus_v2 on OBS 29),
    /// or null when this OBS doesn't have it. With no kind list (unknown), falls back to the kinds OBS 28–32 use.
    /// </summary>
    public static string? ResolveKind(string unversionedKind, IReadOnlyCollection<string>? availableKinds)
    {
        if (availableKinds is null || availableKinds.Count == 0)
        {
            return unversionedKind == "text_gdiplus" ? "text_gdiplus_v2" : unversionedKind;
        }

        string? best = null;
        var bestVersion = -1;
        foreach (var kind in availableKinds)
        {
            if (!string.Equals(Unversioned(kind), unversionedKind, StringComparison.Ordinal)) continue;
            var match = VersionSuffix().Match(kind);
            var version = match.Success && int.TryParse(match.Value.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 1;
            if (version > bestVersion)
            {
                best = kind;
                bestVersion = version;
            }
        }

        return best;
    }

    /// <summary>The list setting that picks the device/screen/window for a kind (used with GetInputPropertiesListPropertyItems).</summary>
    public static IReadOnlyList<string> DevicePropertyNames(ObsSourceKind kind) => kind switch
    {
        ObsSourceKind.Camera => ["video_device_id"],
        ObsSourceKind.Screen => ["monitor_id", "monitor"],
        ObsSourceKind.Window => ["window"],
        ObsSourceKind.Game => ["window"],
        ObsSourceKind.Microphone or ObsSourceKind.DesktopAudio => ["device_id"],
        ObsSourceKind.AppAudio => ["window"],
        _ => [],
    };

    public static ObsSourceKind KindFor(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Camera => ObsSourceKind.Camera,
        ObsNewSourceType.Screen => ObsSourceKind.Screen,
        ObsNewSourceType.Window => ObsSourceKind.Window,
        ObsNewSourceType.Game => ObsSourceKind.Game,
        ObsNewSourceType.Picture => ObsSourceKind.Picture,
        ObsNewSourceType.Video => ObsSourceKind.Video,
        ObsNewSourceType.Text => ObsSourceKind.Text,
        ObsNewSourceType.WebPage => ObsSourceKind.WebPage,
        ObsNewSourceType.Overlay => ObsSourceKind.Overlay,
        ObsNewSourceType.Microphone => ObsSourceKind.Microphone,
        ObsNewSourceType.DesktopAudio => ObsSourceKind.DesktopAudio,
        ObsNewSourceType.AppAudio => ObsSourceKind.AppAudio,
        _ => ObsSourceKind.Other,
    };

    /// <summary>Wizard types that need a device/screen/window picked from OBS's own list.</summary>
    public static bool NeedsDevicePicker(ObsNewSourceType type) => type is ObsNewSourceType.Camera or ObsNewSourceType.Screen
        or ObsNewSourceType.Window or ObsNewSourceType.Game or ObsNewSourceType.Microphone or ObsNewSourceType.DesktopAudio or ObsNewSourceType.AppAudio;

    public static string DefaultName(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Camera => "Camera",
        ObsNewSourceType.Screen => "My screen",
        ObsNewSourceType.Window => "Window",
        ObsNewSourceType.Game => "Game",
        ObsNewSourceType.Picture => "Picture",
        ObsNewSourceType.Video => "Video",
        ObsNewSourceType.Text => "Text",
        ObsNewSourceType.WebPage => "Web page",
        ObsNewSourceType.Overlay => "Stream Studio Overlay",
        ObsNewSourceType.Microphone => "Microphone",
        ObsNewSourceType.DesktopAudio => "Desktop audio",
        ObsNewSourceType.AppAudio => "App audio",
        _ => "Source",
    };

    /// <summary>Sensible first placement: a camera in a corner; screens, windows, games and videos fit the picture.</summary>
    public static ObsLayoutPreset? DefaultPlacement(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Camera => ObsLayoutPreset.CameraSmallBottomRight,
        ObsNewSourceType.Screen or ObsNewSourceType.Window or ObsNewSourceType.Game or ObsNewSourceType.Video => ObsLayoutPreset.Fit,
        ObsNewSourceType.Picture or ObsNewSourceType.Text => ObsLayoutPreset.Center,
        _ => null,
    };

    /// <summary>Audio is usually wanted everywhere, so the wizard offers "every scene" for it by default.</summary>
    public static bool DefaultAddToAllScenes(ObsNewSourceType type) => type is ObsNewSourceType.Microphone or ObsNewSourceType.DesktopAudio or ObsNewSourceType.AppAudio;

    /// <summary>
    /// Settings for the hidden source the wizard makes only to read OBS's device list. Nothing is opened or hooked:
    /// no microphone (OBS would open the default one), no camera and no fullscreen game.
    /// </summary>
    public static JsonObject DraftSettings(ObsNewSourceType type) => type switch
    {
        ObsNewSourceType.Camera => new JsonObject { ["video_device_id"] = string.Empty },
        ObsNewSourceType.Game => new JsonObject { ["capture_mode"] = "window", ["window"] = string.Empty },
        ObsNewSourceType.Microphone or ObsNewSourceType.DesktopAudio => new JsonObject { ["device_id"] = string.Empty },
        ObsNewSourceType.Window or ObsNewSourceType.AppAudio => new JsonObject { ["window"] = string.Empty },
        _ => new JsonObject(),
    };

    /// <summary>Every name OBS already uses: scenes and sources share one list of names.</summary>
    public static IReadOnlyCollection<string> AllNames(ObsStudioState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scene in state.Scenes)
        {
            names.Add(scene.Name);
            foreach (var item in scene.Items) names.Add(item.SourceName);
        }

        foreach (var input in state.Inputs) names.Add(input.Name);
        return names;
    }

    /// <summary>"Camera", "Camera 2", "Camera 3"... avoiding every existing source and scene name (OBS names are shared).</summary>
    public static string UniqueName(string baseName, IEnumerable<string> existingNames)
    {
        var trimmed = string.IsNullOrWhiteSpace(baseName) ? "Source" : baseName.Trim();
        var taken = new HashSet<string>(existingNames, StringComparer.Ordinal);
        if (!taken.Contains(trimmed)) return trimmed;
        for (var i = 2; i < 10_000; i++)
        {
            var candidate = $"{trimmed} {i.ToString(CultureInfo.InvariantCulture)}";
            if (!taken.Contains(candidate)) return candidate;
        }

        return $"{trimmed} {Guid.NewGuid():N}";
    }

    /// <summary>Plain-language problem with a name, or null when it's fine to use.</summary>
    public static string? NameProblem(string? name, IEnumerable<string> existingNames, string? currentName = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Give it a name.";
        var trimmed = name.Trim();
        if (trimmed.Length > 120) return "That name is too long.";
        if (string.Equals(trimmed, currentName, StringComparison.Ordinal)) return null;
        return existingNames.Contains(trimmed, StringComparer.Ordinal) ? "Something in OBS already has that name. Pick another one." : null;
    }

    /// <summary>The settings for a new input of <paramref name="source"/>'s type.</summary>
    public static JsonObject InitialSettings(ObsNewSource source, int canvasWidth, int canvasHeight, string? overlayUrl)
    {
        ArgumentNullException.ThrowIfNull(source);
        var settings = new JsonObject();
        switch (source.Type)
        {
            case ObsNewSourceType.Camera when !string.IsNullOrEmpty(source.DeviceValue):
                settings["video_device_id"] = source.DeviceValue;
                if (!string.IsNullOrWhiteSpace(source.CameraResolution))
                {
                    settings["res_type"] = 1;
                    settings["resolution"] = source.CameraResolution.Trim();
                }
                var dshow = source.DShow;
                if (dshow is not null)
                {
                    settings["use_custom_audio_device"] = dshow.UseCustomAudioDevice;
                    settings["audio_output_mode"] = 0;
                    if (dshow.UseCustomAudioDevice) settings["audio_device_id"] = dshow.AudioDeviceId;
                    settings["frame_interval"] = dshow.FrameInterval;
                    settings["video_format"] = dshow.VideoFormat;
                    settings["buffering"] = dshow.Buffering;
                    settings["deactivate_when_not_showing"] = !dshow.KeepRunningWhenHidden;
                    settings["flip_vertically"] = dshow.FlipVertically;
                    settings["color_space"] = dshow.ColorSpace;
                    settings["color_range"] = dshow.ColorRange;
                }
                break;
            case ObsNewSourceType.Screen when !string.IsNullOrEmpty(source.DeviceValue):
                settings["monitor_id"] = source.DeviceValue;
                break;
            case ObsNewSourceType.Window when !string.IsNullOrEmpty(source.DeviceValue):
                settings["window"] = source.DeviceValue;
                break;
            case ObsNewSourceType.Game:
                if (string.IsNullOrEmpty(source.DeviceValue))
                {
                    settings["capture_mode"] = "any_fullscreen";
                }
                else
                {
                    settings["capture_mode"] = "window";
                    settings["window"] = source.DeviceValue;
                }

                break;
            case ObsNewSourceType.Microphone or ObsNewSourceType.DesktopAudio:
                settings["device_id"] = string.IsNullOrEmpty(source.DeviceValue) ? "default" : source.DeviceValue;
                break;
            case ObsNewSourceType.AppAudio when !string.IsNullOrEmpty(source.DeviceValue):
                settings["window"] = source.DeviceValue;
                break;
            case ObsNewSourceType.Picture:
                settings["file"] = source.FilePath ?? string.Empty;
                break;
            case ObsNewSourceType.Video:
                settings["local_file"] = source.FilePath ?? string.Empty;
                settings["is_local_file"] = true;
                settings["looping"] = source.Loop;
                settings["restart_on_activate"] = true;
                break;
            case ObsNewSourceType.Text:
                foreach (var (key, value) in TextSettings(source.Text ?? DefaultTextStyle)) settings[key] = value?.DeepClone();
                break;
            case ObsNewSourceType.WebPage:
                settings["url"] = source.Url ?? string.Empty;
                settings["width"] = source.Width > 0 ? source.Width : canvasWidth > 0 ? canvasWidth : 1920;
                settings["height"] = source.Height > 0 ? source.Height : canvasHeight > 0 ? canvasHeight : 1080;
                break;
            case ObsNewSourceType.Overlay:
                settings["url"] = overlayUrl ?? string.Empty;
                settings["width"] = canvasWidth > 0 ? canvasWidth : 1920;
                settings["height"] = canvasHeight > 0 ? canvasHeight : 1080;
                settings["reroute_audio"] = true;
                settings["shutdown"] = false;
                settings["restart_when_active"] = false;
                break;
        }

        return settings;
    }

    public static ObsTextStyle DefaultTextStyle { get; } = new("Hello!", "Arial", 96, "#FFFFFF", true, 6, "#000000");

    /// <summary>text_gdiplus settings for a style. OBS stores colours as 0xAABBGGRR.</summary>
    public static JsonObject TextSettings(ObsTextStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        return new JsonObject
        {
            ["text"] = style.Text ?? string.Empty,
            ["font"] = new JsonObject
            {
                ["face"] = string.IsNullOrWhiteSpace(style.FontFace) ? "Arial" : style.FontFace.Trim(),
                ["size"] = Math.Clamp(style.FontSize, 8, 1000),
                ["style"] = "Regular",
                ["flags"] = 0,
            },
            ["color"] = HexToObsColor(style.Color),
            ["outline"] = style.Outline,
            ["outline_size"] = Math.Clamp(style.OutlineSize, 1, 20),
            ["outline_color"] = HexToObsColor(style.OutlineColor),
        };
    }

    /// <summary>Reads a text style back from OBS settings (merged with OBS's defaults first).</summary>
    public static ObsTextStyle ReadTextStyle(JsonElement settings)
    {
        var text = ReadString(settings, "text") ?? string.Empty;
        var face = "Arial";
        var size = 256;
        if (settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("font", out var font) && font.ValueKind == JsonValueKind.Object)
        {
            face = ReadString(font, "face") ?? face;
            size = ReadInt(font, "size") ?? size;
        }

        return new ObsTextStyle(
            text,
            face,
            size,
            ObsColorToHex(ReadLong(settings, "color") ?? 0xFFFFFFFF),
            ReadBool(settings, "outline") ?? false,
            ReadInt(settings, "outline_size") ?? 2,
            ObsColorToHex(ReadLong(settings, "outline_color") ?? 0xFF000000));
    }

    /// <summary>"#RRGGBB" → 0xFFBBGGRR (OBS's ABGR). Invalid input gives white.</summary>
    public static long HexToObsColor(string? hex)
    {
        var value = (hex ?? string.Empty).Trim().TrimStart('#');
        if (value.Length == 3) value = string.Concat(value.Select(c => new string(c, 2)));
        if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return 0xFFFFFFFF;
        var r = (rgb >> 16) & 0xFF;
        var g = (rgb >> 8) & 0xFF;
        var b = rgb & 0xFF;
        return 0xFF000000L | ((long)b << 16) | ((long)g << 8) | (long)r;
    }

    /// <summary>0xAABBGGRR → "#RRGGBB" (alpha ignored).</summary>
    public static string ObsColorToHex(long color)
    {
        var r = color & 0xFF;
        var g = (color >> 8) & 0xFF;
        var b = (color >> 16) & 0xFF;
        return string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
    }

    /// <summary>Overlays <paramref name="settings"/> on <paramref name="defaults"/> (one level deep, like OBS's own merge for the forms).</summary>
    public static JsonElement MergeDefaults(JsonElement defaults, JsonElement settings)
    {
        var merged = defaults.ValueKind == JsonValueKind.Object ? JsonNode.Parse(defaults.GetRawText())!.AsObject() : new JsonObject();
        if (settings.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in settings.EnumerateObject())
            {
                merged[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }

        return JsonSerializer.SerializeToElement(merged);
    }

    public static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => value.GetRawText(),
            }
            : null;

    public static int? ReadInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d)
            ? (int)Math.Round(Math.Clamp(d, int.MinValue, int.MaxValue))
            : null;

    public static long? ReadLong(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var l)
            ? l
            : null;

    public static double? ReadDouble(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d)
            ? d
            : null;

    public static bool? ReadBool(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    /// <summary>A list value as text (OBS list items can hold strings, integers or numbers).</summary>
    public static string ListValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => value.GetRawText(),
    };

    /// <summary>Window capture's Windows Graphics Capture method: shows a game's window without hooking into the game.</summary>
    public const int WindowCaptureMethodWgc = 2;

    /// <summary>The window a game source is set to, or null when it shows any full-screen game.</summary>
    public static string? GameWindowTarget(JsonElement gameSettings)
    {
        var window = ReadString(gameSettings, "window");
        return string.Equals(ReadString(gameSettings, "capture_mode"), "window", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(window)
            ? window
            : null;
    }

    /// <summary>
    /// Window capture settings that stand in for a game that blocks game capture: the same window, found the same way,
    /// captured by Windows itself (nothing goes into the game), with the game source's cursor and sound choices.
    /// </summary>
    public static JsonObject WindowSettingsForGame(JsonElement gameSettings, string window)
    {
        ArgumentException.ThrowIfNullOrEmpty(window);
        return new JsonObject
        {
            ["window"] = window,
            ["priority"] = ReadInt(gameSettings, "priority") ?? 2,
            ["method"] = WindowCaptureMethodWgc,
            ["cursor"] = ReadBool(gameSettings, "capture_cursor") ?? true,
            ["capture_audio"] = ReadBool(gameSettings, "capture_audio") ?? false,
        };
    }

    /// <summary>
    /// The main screen in display capture's list: the one at 0,0 (Windows always puts the main screen there) or marked
    /// primary, else the first screen that can be picked. Null when there's none.
    /// </summary>
    public static ObsListItem? PrimaryMonitor(IReadOnlyList<ObsListItem> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var pickable = monitors.Where(m => m.Enabled && !string.IsNullOrEmpty(m.Value) && !string.Equals(m.Value, "DUMMY", StringComparison.Ordinal)).ToArray();
        return pickable.FirstOrDefault(m => m.Name.EndsWith("@ 0,0", StringComparison.Ordinal) || m.Name.Contains("@ 0,0 ", StringComparison.Ordinal))
            ?? pickable.FirstOrDefault(m => m.Name.Contains("Primary", StringComparison.OrdinalIgnoreCase))
            ?? pickable.FirstOrDefault();
    }

    [GeneratedRegex("_v[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionSuffix();
}
