using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.Sources;

namespace StreamStudio.Core.Engine.Import;

internal enum ObsImportDeviceKind { Camera, Microphone, Speakers }

/// <summary>A camera, microphone or speakers a copied source uses, to check it's plugged in once the engine runs.</summary>
internal sealed record ObsImportDevice(string Source, ObsImportDeviceKind Kind, string DeviceId);

/// <summary>OBS's picture: canvas size, the size sent to the stream, and the frame rate.</summary>
internal sealed record ObsImportVideo(int BaseWidth, int BaseHeight, int OutputWidth, int OutputHeight, int FpsNumerator, int FpsDenominator);

/// <param name="Encoder">"nvenc" or "x264", or null to let the engine pick (the NVIDIA graphics card when there is one).</param>
internal sealed record ObsImportQuality(int VideoBitrateKbps, int AudioBitrateKbps, string? Encoder);

/// <param name="PathExists">Whether a file or folder a source shows is on this PC.</param>
internal sealed record ObsImportInput(
    JsonObject Collection,
    string CollectionName,
    IniDocument? BasicIni,
    JsonObject? StreamEncoder,
    string OverlayUrl,
    string OverlaySourceName,
    Func<string, bool> PathExists);

/// <param name="Collection">The scenes to give the engine (a changed copy; her OBS file is untouched).</param>
/// <param name="Video">Her picture settings, or null to keep the engine's (when OBS's couldn't be read).</param>
/// <param name="Quality">Her stream quality, or null to keep the engine's (when OBS's couldn't be read).</param>
internal sealed record ObsImportPlan(
    JsonObject Collection,
    string CollectionName,
    ObsImportVideo? Video,
    ObsImportQuality? Quality,
    IReadOnlyList<ObsImportNote> Notes,
    int Scenes,
    int Sources,
    IReadOnlyList<ObsImportDevice> Devices);

/// <summary>
/// Turns her OBS scene collection and profile into the engine's scenes and settings, and says in plain words what
/// changed or didn't come across. Pure: it reads nothing but what it's given (and whether files exist).
/// </summary>
internal static class ObsImportMapper
{
    /// <summary>Stream Studio always sends sound at 160 kbps, 48 kHz stereo.</summary>
    public const int AudioBitrateKbps = 160;

    /// <summary>OBS's own default video bitrate.</summary>
    public const int ObsDefaultVideoBitrateKbps = 2500;

    public const int MinVideoBitrateKbps = 500;
    public const int MaxVideoBitrateKbps = 50_000;

    private const string DefaultPicture = "1920×1080 at 30 fps";

    /// <summary>OBS's global audio sources (Settings → Audio), kept at the top level of a collection.</summary>
    internal static readonly string[] GlobalAudioKeys =
        ["DesktopAudioDevice1", "DesktopAudioDevice2", "AuxAudioDevice1", "AuxAudioDevice2", "AuxAudioDevice3", "AuxAudioDevice4"];

    public static ObsImportPlan Map(ObsImportInput input)
    {
        var root = (JsonObject)input.Collection.DeepClone();
        var notes = new NoteList();
        var devices = new List<ObsImportDevice>();
        var scenes = 0;
        var sources = 0;
        var overlayFound = false;
        var hotkeys = false;
        var overlayPort = Uri.TryCreate(input.OverlayUrl, UriKind.Absolute, out var overlayUri) ? overlayUri.Port : -1;

        foreach (var source in AllSources(root))
        {
            var kind = Text(source, "id") ?? string.Empty;
            var name = Text(source, "name") ?? kind;
            hotkeys |= HasBindings(source["hotkeys"]);
            LeaveOutNetworkFilterPictures(source, name, notes);
            if (kind is "scene" or "group")
            {
                scenes += kind == "scene" ? 1 : 0;
                continue;
            }

            sources++;
            var settings = source["settings"] as JsonObject;
            switch (kind)
            {
                case "game_capture":
                    ConvertGameCapture(source, settings, name, notes);
                    break;
                case "browser_source" when IsOverlay(name, settings, input.OverlaySourceName, overlayPort):
                    overlayFound = true;
                    PointAtOverlay(source, settings, input.OverlayUrl);
                    break;
                case "browser_source" when Flag(settings, "is_local_file", false):
                    CheckFiles(name, "web page", [Setting(settings, "local_file")], input.PathExists, notes);
                    break;
                case "browser_source":
                    LeaveOutNetworkFiles(name, "web page", [Setting(settings, "url")], notes);
                    break;
                case "image_source":
                    CheckFiles(name, "picture", [Setting(settings, "file")], input.PathExists, notes);
                    break;
                case "ffmpeg_source" when Flag(settings, "is_local_file", true):
                    CheckFiles(name, "video", [Setting(settings, "local_file")], input.PathExists, notes);
                    break;
                case "ffmpeg_source":
                    LeaveOutNetworkFiles(name, "video", [Setting(settings, "input")], notes);
                    break;
                case "slideshow":
                    CheckFiles(name, "picture", SlideshowFiles(settings), input.PathExists, notes);
                    break;
                case "text_gdiplus" when Flag(settings, "read_from_file", false):
                    CheckFiles(name, "text file", [Setting(settings, "file")], input.PathExists, notes);
                    break;
                case "text_ft2_source" when Flag(settings, "from_file", false):
                    CheckFiles(name, "text file", [Setting(settings, "text_file")], input.PathExists, notes);
                    break;
                case "dshow_input" when Text(settings, "video_device_id") is { Length: > 0 } camera:
                    TurnOffCaptureCardBuffering(settings, camera, notes);
                    devices.Add(new ObsImportDevice(name, ObsImportDeviceKind.Camera, camera));
                    break;
                case "wasapi_input_capture":
                    AddAudioDevice(devices, name, settings, ObsImportDeviceKind.Microphone);
                    break;
                case "wasapi_output_capture":
                    AddAudioDevice(devices, name, settings, ObsImportDeviceKind.Speakers);
                    break;
            }

            TurnOffPushToTalk(source, name, notes);
            KeepSupportedFilters(source, name, notes);
        }

        if (!overlayFound)
        {
            notes.Add(ObsImportNoteKind.Action, "Stream Studio's overlay wasn't in your OBS scenes. Studio can add it for you.");
        }

        NoteModules(root, notes);
        NoteTransitions(root, notes);
        if (hotkeys || HasIniHotkeys(input.BasicIni))
        {
            notes.Add(ObsImportNoteKind.NotImported,
                "Your OBS hotkeys don't come across. Set the ones you need on the Shortcuts page (Stream Deck's Hotkey buttons can press them).");
        }

        var video = ReadVideo(input.BasicIni, notes);
        var quality = ReadQuality(input.BasicIni, input.StreamEncoder, notes);
        return new ObsImportPlan(root, input.CollectionName, video, quality, notes.Items, scenes, sources, devices);
    }

    /// <summary>How many scenes and sources (not counting groups) a collection has.</summary>
    internal static (int Scenes, int Sources) Count(JsonObject collection)
    {
        var scenes = 0;
        var sources = 0;
        foreach (var source in AllSources(collection))
        {
            switch (Text(source, "id"))
            {
                case "scene":
                    scenes++;
                    break;
                case "group":
                    break;
                default:
                    sources++;
                    break;
            }
        }

        return (scenes, sources);
    }

    /// <summary>Every source in the collection: scenes and inputs, groups, then the global audio sources.</summary>
    internal static IEnumerable<JsonObject> AllSources(JsonObject root)
    {
        foreach (var list in new[] { root["sources"], root["groups"] })
        {
            if (list is not JsonArray array)
            {
                continue;
            }

            foreach (var item in array)
            {
                if (item is JsonObject source)
                {
                    yield return source;
                }
            }
        }

        foreach (var key in GlobalAudioKeys)
        {
            if (root[key] is JsonObject source)
            {
                yield return source;
            }
        }
    }

    // --- Sources ---------------------------------------------------------------------------------------------

    /// <summary>Game capture works in the built-in engine; only hotkey mode changes because global hotkeys are not copied.</summary>
    private static void ConvertGameCapture(JsonObject source, JsonObject? settings, string name, NoteList notes)
    {
        source["id"] = "game_capture";
        source["versioned_id"] = "game_capture";
        if (string.Equals(Text(settings, "capture_mode"), "hotkey", StringComparison.Ordinal))
        {
            settings!["capture_mode"] = "any_fullscreen";
            notes.Add(ObsImportNoteKind.Changed, $"“{name}” used hotkey game capture, so it now captures any full-screen game.");
        }
    }

    private static void TurnOffCaptureCardBuffering(JsonObject? settings, string deviceId, NoteList notes)
    {
        if (settings is null)
        {
            return;
        }

        var buffering = settings["buffering"] is JsonValue value ? JsonInt(value) ?? 0 : 0;
        if (buffering != 0)
        {
            return;
        }

        if (!CaptureDevices.LooksLikeCaptureCard(CaptureDevices.NameFromDeviceId(deviceId)))
        {
            return;
        }

        settings["buffering"] = 2;
        notes.Add(ObsImportNoteKind.Changed, "Turned off buffering for your capture card so its picture and sound stay in sync.");
    }

    private static void KeepSupportedFilters(JsonObject source, string sourceName, NoteList notes)
    {
        if (source["filters"] is not JsonArray filters)
        {
            return;
        }

        var kept = new JsonArray();
        foreach (var entry in filters.OfType<JsonObject>())
        {
            var displayKind = Text(entry, "id") ?? Text(entry, "versioned_id") ?? string.Empty;
            if (ImportableFilters.Contains(displayKind))
            {
                kept.Add(entry.DeepClone());
            }
            else
            {
                var kind = ImportableFilters.Unversioned(displayKind);
                var name = Text(entry, "name") is { Length: > 0 } n ? n : FriendlyFilter(kind);
                notes.Add(ObsImportNoteKind.NotImported, $"The “{name}” filter on “{sourceName}” needs {FriendlyFilter(kind)}, which Stream Studio doesn't include, so it's skipped.");
            }
        }

        source["filters"] = kept;
    }

    /// <summary>Stream Studio's overlay: the browser source with the overlay's name, or one showing this PC's overlay page.</summary>
    private static bool IsOverlay(string name, JsonObject? settings, string overlayName, int overlayPort)
    {
        if (string.Equals(name, overlayName, StringComparison.Ordinal))
        {
            return true;
        }

        return WebPageSources.IsOverlayPage(Text(settings, "url"), Flag(settings, "is_local_file", false), overlayPort);
    }

    private static void PointAtOverlay(JsonObject source, JsonObject? settings, string overlayUrl)
    {
        if (settings is null)
        {
            settings = [];
            source["settings"] = settings;
        }

        settings["url"] = overlayUrl;
        settings["is_local_file"] = false;
    }

    /// <summary>A file or address a source shows, and how to leave it empty.</summary>
    private readonly record struct FileSlot(string? Value, Action Clear);

    private static FileSlot Setting(JsonObject? settings, string key) =>
        new(Text(settings, key), () => settings![key] = string.Empty);

    private static IEnumerable<FileSlot> SlideshowFiles(JsonObject? settings)
    {
        if (settings?["files"] is not JsonArray files)
        {
            yield break;
        }

        // Taking the entries out of the list as we go, so we walk a copy.
        foreach (var file in files.ToList())
        {
            if (file is JsonObject entry)
            {
                yield return new FileSlot(Text(entry, "value"), () => files.Remove(entry));
            }
        }
    }

    /// <summary>
    /// True for a path or address on another computer (\\server\share, //server/share, file://server/share) or a
    /// Windows device (\\.\pipe\name). Merely looking one up makes Windows sign in to that computer, so a scene file
    /// from someone else must never get this PC (or the engine) to open one.
    /// </summary>
    internal static bool IsNetworkPath(string? value)
    {
        // Browsers ignore tabs and line breaks inside an address, so spaces and control characters are dropped first.
        var text = string.Concat((value ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)));
        if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            text = text[5..];

            // file:///C:/page.html is on this PC; file://server/share/page.html and file:////server/share/page.html aren't.
            if (text.Length >= 5 && IsSeparator(text[0]) && IsSeparator(text[1]) && IsSeparator(text[2]) && char.IsAsciiLetter(text[3]) && text[4] == ':')
            {
                return false;
            }
        }

        return text.Length >= 2 && IsSeparator(text[0]) && IsSeparator(text[1]);
    }

    private static bool IsSeparator(char c) => c is '\\' or '/';

    /// <summary>Leaves empty any file or address on another computer, says so, and returns what's left to look for on this PC.</summary>
    private static List<string> LeaveOutNetworkFiles(string name, string what, IEnumerable<FileSlot> files, NoteList notes)
    {
        var onThisPc = new List<string>();
        var elsewhere = new List<string>();
        foreach (var (value, clear) in files)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (IsNetworkPath(value))
            {
                elsewhere.Add(FileName(value));
                clear();
            }
            else
            {
                onThisPc.Add(value);
            }
        }

        var names = elsewhere.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 1)
        {
            notes.Add(ObsImportNoteKind.Action, $"“{name}” shows a {what} from another computer ({names[0]}), so Stream Studio left it empty for safety. Pick it again in Studio if you trust it.");
        }
        else if (names.Count > 1)
        {
            notes.Add(ObsImportNoteKind.Action, $"“{name}” shows {what}s from other computers ({string.Join(", ", names)}), so Stream Studio left them empty for safety. Pick them again in Studio if you trust them.");
        }

        return onThisPc;
    }

    /// <summary>A mask or colour-lookup picture on another computer is left empty, on scenes and groups too.</summary>
    private static void LeaveOutNetworkFilterPictures(JsonObject source, string sourceName, NoteList notes)
    {
        if (source["filters"] is not JsonArray filters)
        {
            return;
        }

        foreach (var filter in filters.OfType<JsonObject>())
        {
            var settings = filter["settings"] as JsonObject;
            if (Text(settings, "image_path") is { } picture && IsNetworkPath(picture))
            {
                settings!["image_path"] = string.Empty;
                var filterName = Text(filter, "name") is { Length: > 0 } n ? n : "A";
                notes.Add(ObsImportNoteKind.Action, $"The “{filterName}” filter on “{sourceName}” uses a picture from another computer ({FileName(picture)}), so Stream Studio left it empty for safety. Pick it again in Studio if you trust it.");
            }
        }
    }

    /// <summary>
    /// Notes files a source shows that aren't on this PC (by file name only). One on another computer is never looked
    /// up (see <see cref="IsNetworkPath"/>); it's left empty instead.
    /// </summary>
    private static void CheckFiles(string name, string what, IEnumerable<FileSlot> files, Func<string, bool> exists, NoteList notes)
    {
        var missing = LeaveOutNetworkFiles(name, what, files, notes)
            .Where(p => !exists(p))
            .Select(FileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missing.Count == 1)
        {
            notes.Add(ObsImportNoteKind.Action, $"“{name}” shows a {what} that isn't on this PC any more ({missing[0]}). Pick it again in Studio.");
        }
        else if (missing.Count > 1)
        {
            notes.Add(ObsImportNoteKind.Action, $"“{name}” shows {what}s that aren't on this PC any more ({string.Join(", ", missing)}). Pick them again in Studio.");
        }
    }

    private static string FileName(string path)
    {
        var name = Path.GetFileName(path.Replace('/', '\\').TrimEnd('\\'));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private static void AddAudioDevice(List<ObsImportDevice> devices, string name, JsonObject? settings, ObsImportDeviceKind kind)
    {
        if (Text(settings, "device_id") is { Length: > 0 } id && !string.Equals(id, "default", StringComparison.OrdinalIgnoreCase))
        {
            devices.Add(new ObsImportDevice(name, kind, id));
        }
    }

    /// <summary>
    /// Push-to-talk needs OBS's hotkeys, which don't run in the engine, so the mic would stay muted for good: it's
    /// turned off (and push-to-mute with it), and the report says so.
    /// </summary>
    private static void TurnOffPushToTalk(JsonObject source, string name, NoteList notes)
    {
        var talk = Flag(source, "push-to-talk", false);
        var mute = Flag(source, "push-to-mute", false);
        if (talk)
        {
            source["push-to-talk"] = false;
        }

        if (mute)
        {
            source["push-to-mute"] = false;
        }

        if (talk)
        {
            notes.Add(ObsImportNoteKind.Changed,
                $"“{name}” used push-to-talk, which only works in OBS, so it's always on now. Mute it with its mute button or a hotkey instead.");
        }
        else if (mute)
        {
            notes.Add(ObsImportNoteKind.Changed,
                $"“{name}” used push-to-mute, which only works in OBS. Mute it with its mute button or a hotkey instead.");
        }
    }

    // --- The rest of the collection ---------------------------------------------------------------------------

    private static void NoteModules(JsonObject root, NoteList notes)
    {
        if (root["modules"] is not JsonObject modules)
        {
            return;
        }

        if (modules["auto-scene-switcher"] is JsonObject switcher && Flag(switcher, "active", false))
        {
            notes.Add(ObsImportNoteKind.NotImported, "OBS's Automatic Scene Switcher doesn't come across. Switch scenes in Studio or with hotkeys.");
        }

        if (modules["scripts-tool"] is JsonArray { Count: > 0 } scripts)
        {
            var names = scripts
                .Select(s => s is JsonObject script ? Text(script, "path") : null)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => FileName(p!))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            notes.Add(ObsImportNoteKind.NotImported, names.Count > 0
                ? $"OBS's scripts ({string.Join(", ", names)}) don't come across: Stream Studio doesn't run OBS scripts."
                : "OBS's scripts don't come across: Stream Studio doesn't run OBS scripts.");
        }

        if (modules["output-timer"] is JsonObject timer && (Flag(timer, "autoStartStreamTimer", false) || Flag(timer, "autoStartRecordTimer", false)))
        {
            notes.Add(ObsImportNoteKind.NotImported, "OBS's Output Timer (stopping after a set time) doesn't come across.");
        }

        if (modules["captions"] is JsonObject captions && Flag(captions, "enabled", false))
        {
            notes.Add(ObsImportNoteKind.NotImported, "OBS's captions don't come across.");
        }
    }

    private static void NoteTransitions(JsonObject root, NoteList notes)
    {
        var current = Text(root, "current_transition");
        var extra = (root["transitions"] as JsonArray ?? [])
            .Select(t => t is JsonObject transition ? Text(transition, "name") : null)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var cut = string.Equals(current, "Cut", StringComparison.OrdinalIgnoreCase);
        if (current is not null && !cut && !string.Equals(current, "Fade", StringComparison.OrdinalIgnoreCase))
        {
            notes.Add(ObsImportNoteKind.Changed, $"Scenes change with a fade instead of OBS's “{current}” transition.");
        }
        else if (extra.Count > 0)
        {
            notes.Add(ObsImportNoteKind.NotImported,
                $"OBS's other transitions ({string.Join(", ", extra.Select(n => $"“{n}”"))}) don't come across. Scenes change with a {(cut ? "cut" : "fade")}.");
        }
    }

    // --- Picture and quality ----------------------------------------------------------------------------------

    internal static ObsImportVideo? ReadVideo(IniDocument? basic, NoteList notes)
    {
        if (basic is null)
        {
            notes.Add(ObsImportNoteKind.Changed, $"Stream Studio couldn't read OBS's picture settings, so it uses {DefaultPicture}.");
            return null;
        }

        var baseWidth = Int(basic.Get("Video", "BaseCX"));
        var baseHeight = Int(basic.Get("Video", "BaseCY"));
        if (baseWidth is null && baseHeight is null)
        {
            (baseWidth, baseHeight) = (1920, 1080);
        }

        var outputWidth = Int(basic.Get("Video", "OutputCX"));
        var outputHeight = Int(basic.Get("Video", "OutputCY"));
        if (outputWidth is null && outputHeight is null && baseWidth is { } w && baseHeight is { } h)
        {
            (outputWidth, outputHeight) = DefaultOutput(w, h);
        }

        var fps = ReadFps(basic);
        if (baseWidth is not (>= 8 and <= 4096) || baseHeight is not (>= 8 and <= 4096) ||
            outputWidth is not (>= 8 and <= 4096) || outputHeight is not (>= 8 and <= 4096) || fps is null)
        {
            notes.Add(ObsImportNoteKind.Changed, $"OBS's picture size or frame rate doesn't work here, so Stream Studio uses {DefaultPicture}.");
            return null;
        }

        return new ObsImportVideo(baseWidth.Value, baseHeight.Value, outputWidth.Value, outputHeight.Value, fps.Value.Numerator, fps.Value.Denominator);
    }

    /// <summary>OBS's default output size: the canvas scaled down (by OBS's own steps) until it has no more pixels than 1280×720.</summary>
    internal static (int Width, int Height) DefaultOutput(int baseWidth, int baseHeight)
    {
        double[] scales = [1.0, 1.25, 1.0 / 0.75, 1.5, 1.0 / 0.6, 1.75, 2.0, 2.25, 2.5, 2.75, 3.0];
        var (width, height) = (baseWidth, baseHeight);
        for (var i = 0; (long)width * height > 1280L * 720 && i < scales.Length; i++)
        {
            (width, height) = ((int)(baseWidth / scales[i]), (int)(baseHeight / scales[i]));
        }

        return (width, height);
    }

    /// <summary>OBS's frame rate: a common value (FPSType 0), a whole number (1) or a fraction (2).</summary>
    private static (int Numerator, int Denominator)? ReadFps(IniDocument basic)
    {
        (int, int)? fps = basic.Get("Video", "FPSType")?.Trim() switch
        {
            "1" => Int(basic.Get("Video", "FPSInt")) is { } whole ? (whole, 1) : null,
            "2" => Int(basic.Get("Video", "FPSNum")) is { } num && Int(basic.Get("Video", "FPSDen")) is { } den ? (num, den) : null,
            _ => (basic.Get("Video", "FPSCommon")?.Trim() ?? "30") switch
            {
                "10" => (10, 1),
                "20" => (20, 1),
                "24" => (24, 1),
                "24 NTSC" => (24000, 1001),
                "25" or "25 PAL" => (25, 1),
                "29.97" => (30000, 1001),
                "48" => (48, 1),
                "50" or "50 PAL" => (50, 1),
                "59.94" => (60000, 1001),
                "60" => (60, 1),
                _ => (30, 1),
            },
        };

        return fps is ({ } n, { } d) && n >= 1 && d >= 1 && (double)n / d is >= 1 and <= 240 ? fps : null;
    }

    internal static ObsImportQuality? ReadQuality(IniDocument? basic, JsonObject? streamEncoder, NoteList notes)
    {
        if (basic is null)
        {
            return null;
        }

        var advanced = string.Equals(basic.Get("Output", "Mode")?.Trim(), "Advanced", StringComparison.OrdinalIgnoreCase);
        string encoderId;
        int? videoKbps;
        int? audioKbps;
        if (advanced)
        {
            encoderId = basic.Get("AdvOut", "Encoder")?.Trim() is { Length: > 0 } id ? id : "obs_x264";
            videoKbps = streamEncoder?["bitrate"] is JsonValue bitrate ? JsonInt(bitrate) : null;
            var track = Int(basic.Get("AdvOut", "TrackIndex")) is { } index and >= 1 and <= 6 ? index : 1;
            audioKbps = Int(basic.Get("AdvOut", $"Track{track.ToString(CultureInfo.InvariantCulture)}Bitrate"));
        }
        else
        {
            encoderId = basic.Get("SimpleOutput", "StreamEncoder")?.Trim() is { Length: > 0 } id ? id : "x264";
            videoKbps = Int(basic.Get("SimpleOutput", "VBitrate"));
            audioKbps = Int(basic.Get("SimpleOutput", "ABitrate"));
        }

        var video = videoKbps ?? ObsDefaultVideoBitrateKbps;
        if (video is < MinVideoBitrateKbps or > MaxVideoBitrateKbps)
        {
            var clamped = Math.Clamp(video, MinVideoBitrateKbps, MaxVideoBitrateKbps);
            notes.Add(ObsImportNoteKind.Changed,
                string.Create(CultureInfo.InvariantCulture, $"Video is sent at {clamped} kbps (OBS used {video} kbps, which Stream Studio doesn't support)."));
            video = clamped;
        }

        var family = ObsQuality.FamilyOf(encoderId);
        var lower = encoderId.ToLowerInvariant();
        string? encoder = family switch
        {
            ObsEncoderFamily.Nvenc => "nvenc",
            ObsEncoderFamily.X264 => "x264",
            _ => null,
        };

        if (encoder is null)
        {
            var name = family switch
            {
                ObsEncoderFamily.QuickSync => "Intel graphics",
                ObsEncoderFamily.Amd => "an AMD graphics card",
                _ => "an encoder Stream Studio doesn't have",
            };
            notes.Add(ObsImportNoteKind.Changed, $"OBS used {name} to make the video. Stream Studio uses your NVIDIA graphics card when there is one, otherwise the processor.");
        }
        else if (lower.Contains("hevc", StringComparison.Ordinal) || lower.Contains("h265", StringComparison.Ordinal) || lower.Contains("av1", StringComparison.Ordinal))
        {
            notes.Add(ObsImportNoteKind.Changed, "Video is sent as H.264, what Twitch and TikTok expect (OBS used HEVC or AV1).");
        }

        if (audioKbps is { } audio && audio != AudioBitrateKbps)
        {
            notes.Add(ObsImportNoteKind.Changed, string.Create(CultureInfo.InvariantCulture, $"Sound is sent at {AudioBitrateKbps} kbps (OBS used {audio} kbps)."));
        }

        if (Int(basic.Get("Audio", "SampleRate")) is { } rate && rate != 48_000)
        {
            notes.Add(ObsImportNoteKind.Changed, string.Create(CultureInfo.InvariantCulture, $"Sound runs at 48 kHz (OBS used {rate / 1000.0:0.#} kHz)."));
        }

        if (basic.Get("Audio", "ChannelSetup")?.Trim() is { Length: > 0 } channels && !string.Equals(channels, "Stereo", StringComparison.OrdinalIgnoreCase))
        {
            notes.Add(ObsImportNoteKind.Changed, $"Sound is stereo (OBS used {channels}).");
        }

        return new ObsImportQuality(video, AudioBitrateKbps, encoder);
    }

    // --- Hotkeys ----------------------------------------------------------------------------------------------

    /// <summary>True when a source's or scene's hotkeys have any key bound.</summary>
    private static bool HasBindings(JsonNode? hotkeys)
    {
        if (hotkeys is not JsonObject bindings)
        {
            return false;
        }

        foreach (var (_, value) in bindings)
        {
            if (value is JsonArray { Count: > 0 })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the profile binds any of OBS's own hotkeys (start streaming and so on).</summary>
    private static bool HasIniHotkeys(IniDocument? basic)
    {
        if (basic is null)
        {
            return false;
        }

        foreach (var (_, value) in basic.Keys("Hotkeys"))
        {
            try
            {
                if (JsonNode.Parse(value) is JsonObject entry && entry["bindings"] is JsonArray { Count: > 0 })
                {
                    return true;
                }
            }
            catch (JsonException)
            {
                // Not a binding.
            }
        }

        return false;
    }

    // --- Reading values ---------------------------------------------------------------------------------------

    private static string? Text(JsonObject? obj, string name) =>
        obj?[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static bool Flag(JsonObject? obj, string name, bool fallback) =>
        obj?[name] is JsonValue value ? value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback,
        } : fallback;

    private static int? Int(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static int? JsonInt(JsonValue value) => value.GetValueKind() switch
    {
        JsonValueKind.Number when value.TryGetValue(out int whole) => whole,
        JsonValueKind.Number when value.TryGetValue(out double number) && number is >= int.MinValue and <= int.MaxValue => (int)number,
        JsonValueKind.String => Int(value.GetValue<string>()),
        _ => null,
    };

    private static string FriendlyFilter(string kind) => kind switch
    {
        "vst_filter" => "a VST plugin",
        "face_mask_filter" => "Streamlabs face masks",
        "streamfx-filter-blur" => "the StreamFX plugin",
        "shader_filter" => "the Shaderfilter plugin",
        "move_source_filter" => "the Move plugin",
        _ => kind.Replace('_', ' '),
    };

    /// <summary>The report's notes, each once, in the order they were found.</summary>
    internal sealed class NoteList
    {
        private readonly List<ObsImportNote> _items = [];
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

        public IReadOnlyList<ObsImportNote> Items => _items;

        public void Add(ObsImportNoteKind kind, string text)
        {
            if (_seen.Add(text))
            {
                _items.Add(new ObsImportNote(kind, text));
            }
        }
    }
}
