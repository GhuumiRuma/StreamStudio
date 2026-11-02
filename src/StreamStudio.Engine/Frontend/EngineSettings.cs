using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Frontend;

/// <summary>The stream's quality, read from the profile parameters.</summary>
internal readonly record struct StreamQuality(VideoEncoderChoice Encoder, int VideoBitrateKbps, int AudioBitrateKbps);

/// <summary>
/// The engine's own settings: picture size and frame rate, the stream's quality (kept as OBS profile parameters, so
/// the app reads and changes them exactly as it does with OBS), the headphones device and Studio Mode. Every change
/// is saved at once by writing a temporary file and swapping it in, so a crash never leaves half a file behind.
/// </summary>
internal sealed class EngineSettings
{
    public const int DefaultVideoBitrateKbps = 6000;
    public const int DefaultAudioBitrateKbps = 160;
    private const string Category = "settings";
    private const int FormatVersion = 1;

    private readonly string? _path;
    private readonly Dictionary<(string Category, string Name), string> _defaults = new(KeyComparer.Instance);
    private readonly Dictionary<(string Category, string Name), string> _values = new(KeyComparer.Instance);
    private VideoSettings _defaultVideo;
    private VideoSettings? _video;

    private EngineSettings(string? path, VideoSettings defaultVideo)
    {
        _path = path;
        _defaultVideo = defaultVideo;
    }

    /// <summary>The canvas and output size and frame rate.</summary>
    public VideoSettings Video => _video ?? _defaultVideo;

    /// <summary>The headphones (monitoring) device, or null for the system default.</summary>
    public MonitoringDevice? MonitoringDevice { get; private set; }

    public bool StudioMode { get; private set; }

    /// <summary>
    /// Reads the settings file. A missing file means "all defaults"; a damaged one is set aside (renamed
    /// <c>.broken</c>) and the defaults are used, so the engine always starts.
    /// </summary>
    public static EngineSettings Load(string? path, VideoSettings defaultVideo, IEnumerable<KeyValuePair<(string Category, string Name), string>>? defaults = null)
    {
        var settings = new EngineSettings(path, defaultVideo);
        foreach (var (key, value) in BuiltInDefaults)
        {
            settings._defaults[key] = value;
        }

        if (defaults is not null)
        {
            foreach (var (key, value) in defaults)
            {
                settings._defaults[key] = value;
            }
        }

        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return settings;
        }

        try
        {
            settings.Read(JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("The settings file isn't a JSON object."));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or FormatException or InvalidOperationException)
        {
            EngineLog.Current.Warn(Category, $"The engine settings file couldn't be read, so the defaults are used: {ex.Message}");
            settings._values.Clear();
            settings._video = null;
            settings.MonitoringDevice = null;
            settings.StudioMode = false;
            TrySetAside(path);
        }

        return settings;
    }

    /// <summary>What OBS Studio's profile holds for a new profile, as far as the engine uses it.</summary>
    internal static IReadOnlyDictionary<(string Category, string Name), string> BuiltInDefaults { get; } =
        new Dictionary<(string Category, string Name), string>(KeyComparer.Instance)
        {
            [("Output", "Mode")] = "Simple",
            [("SimpleOutput", "VBitrate")] = DefaultVideoBitrateKbps.ToString(CultureInfo.InvariantCulture),
            [("SimpleOutput", "ABitrate")] = DefaultAudioBitrateKbps.ToString(CultureInfo.InvariantCulture),
            [("SimpleOutput", "StreamEncoder")] = "nvenc",
            [("AdvOut", "Encoder")] = StreamOutput.NvencEncoderId,
            [("AdvOut", "ApplyServiceSettings")] = "true",
        };

    /// <summary>Says which video encoder the defaults name, once the loaded encoders are known.</summary>
    public void SetEncoderDefaults(bool nvencAvailable)
    {
        _defaults[("SimpleOutput", "StreamEncoder")] = nvencAvailable ? "nvenc" : "x264";
        _defaults[("AdvOut", "Encoder")] = nvencAvailable ? StreamOutput.NvencEncoderId : StreamOutput.X264EncoderId;
    }

    public void SetDefaultVideo(VideoSettings video) => _defaultVideo = video;

    public string? GetProfileValue(string category, string name) => _values.GetValueOrDefault((category, name));

    public string? GetProfileDefault(string category, string name) => _defaults.GetValueOrDefault((category, name));

    public bool HasProfileValue(string category, string name) => _values.ContainsKey((category, name));

    /// <summary>The value, or the default when there is no value.</summary>
    public string? GetProfile(string category, string name) => GetProfileValue(category, name) ?? GetProfileDefault(category, name);

    /// <summary>Sets a profile parameter; null removes it (so the default applies again). Saves at once.</summary>
    public void SetProfileValue(string category, string name, string? value)
    {
        if (value is null)
        {
            _values.Remove((category, name));
        }
        else
        {
            _values[(category, name)] = value;
        }

        Save();
    }

    public void SetVideo(VideoSettings video)
    {
        _video = video;
        Save();
    }

    public void SetMonitoringDevice(MonitoringDevice? device)
    {
        MonitoringDevice = device;
        Save();
    }

    public void SetStudioMode(bool enabled)
    {
        StudioMode = enabled;
        Save();
    }

    /// <summary>The encoder and bitrates the stream should use.</summary>
    public StreamQuality Quality
    {
        get
        {
            var advanced = string.Equals(GetProfile("Output", "Mode"), "Advanced", StringComparison.OrdinalIgnoreCase);
            var encoder = MapEncoder(advanced ? GetProfile("AdvOut", "Encoder") : GetProfile("SimpleOutput", "StreamEncoder"));
            var video = ParseKbps(GetProfile("SimpleOutput", "VBitrate"), DefaultVideoBitrateKbps);
            var audio = ParseKbps(GetProfile("SimpleOutput", "ABitrate"), DefaultAudioBitrateKbps);
            return new StreamQuality(encoder, video, audio);
        }
    }

    /// <summary>Maps OBS's simple-mode encoder names and encoder ids to the engine's choice.</summary>
    internal static VideoEncoderChoice MapEncoder(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "nvenc" or "jim_nvenc" or "ffmpeg_nvenc" or "obs_nvenc_h264_tex" or "obs_nvenc_h264_soft" => VideoEncoderChoice.Nvenc,
        "x264" or "x264_lowcpu" or "obs_x264" => VideoEncoderChoice.X264,
        _ => VideoEncoderChoice.Auto,
    };

    private static int ParseKbps(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kbps) && kbps is >= 100 and <= 100_000 ? kbps : fallback;

    /// <summary>Writes the settings file (atomic). Failures are logged; the settings stay in memory.</summary>
    public void Save()
    {
        if (string.IsNullOrEmpty(_path))
        {
            return;
        }

        try
        {
            AtomicFile.WriteAllText(_path, ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EngineLog.Current.Warn(Category, $"The engine settings couldn't be saved: {ex.Message}");
        }
    }

    internal JsonObject ToJson()
    {
        var profile = new JsonObject();
        foreach (var ((category, name), value) in _values.OrderBy(p => p.Key.Category, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Key.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (profile[category] is not JsonObject section)
            {
                section = [];
                profile[category] = section;
            }

            section[name] = value;
        }

        var root = new JsonObject
        {
            ["version"] = FormatVersion,
            ["profile"] = profile,
            ["studioMode"] = StudioMode,
        };

        if (_video is { } video)
        {
            root["video"] = VideoToJson(video);
        }

        if (MonitoringDevice is { } device)
        {
            root["monitoringDevice"] = new JsonObject { ["id"] = device.Id, ["name"] = device.Name };
        }

        return root;
    }

    internal static JsonObject VideoToJson(VideoSettings video) => new()
    {
        ["baseWidth"] = video.BaseWidth,
        ["baseHeight"] = video.BaseHeight,
        ["outputWidth"] = video.OutputWidth,
        ["outputHeight"] = video.OutputHeight,
        ["fpsNumerator"] = video.FpsNumerator,
        ["fpsDenominator"] = video.FpsDenominator,
    };

    /// <summary>Reads a video object; returns null unless every value is present and sensible.</summary>
    internal static VideoSettings? VideoFromJson(JsonNode? node)
    {
        if (node is not JsonObject video)
        {
            return null;
        }

        var baseWidth = ReadInt(video, "baseWidth");
        var baseHeight = ReadInt(video, "baseHeight");
        var outputWidth = ReadInt(video, "outputWidth");
        var outputHeight = ReadInt(video, "outputHeight");
        var fpsNumerator = ReadInt(video, "fpsNumerator");
        var fpsDenominator = ReadInt(video, "fpsDenominator");
        if (baseWidth is not (>= 8 and <= 4096) || baseHeight is not (>= 8 and <= 4096) ||
            outputWidth is not (>= 8 and <= 4096) || outputHeight is not (>= 8 and <= 4096) ||
            fpsNumerator is not >= 1 || fpsDenominator is not >= 1)
        {
            return null;
        }

        return new VideoSettings(baseWidth.Value, baseHeight.Value, outputWidth.Value, outputHeight.Value, (uint)fpsNumerator.Value, (uint)fpsDenominator.Value);
    }

    private void Read(JsonObject root)
    {
        _video = VideoFromJson(root["video"]);
        if (root["profile"] is JsonObject profile)
        {
            foreach (var (category, section) in profile)
            {
                if (section is not JsonObject values)
                {
                    continue;
                }

                foreach (var (name, value) in values)
                {
                    if (value is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                    {
                        _values[(category, name)] = v.GetValue<string>();
                    }
                }
            }
        }

        if (root["monitoringDevice"] is JsonObject device &&
            device["id"] is JsonValue deviceId && deviceId.GetValueKind() == JsonValueKind.String &&
            device["name"] is JsonValue deviceName && deviceName.GetValueKind() == JsonValueKind.String)
        {
            MonitoringDevice = new MonitoringDevice(deviceId.GetValue<string>(), deviceName.GetValue<string>());
        }

        StudioMode = root["studioMode"] is JsonValue studio && studio.GetValueKind() == JsonValueKind.True;
    }

    private static int? ReadInt(JsonObject obj, string name)
    {
        if (obj[name] is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        if (value.TryGetValue(out int whole))
        {
            return whole;
        }

        if (value.TryGetValue(out uint unsigned) && unsigned <= int.MaxValue)
        {
            return (int)unsigned;
        }

        if (value.TryGetValue(out long wide) && wide is >= int.MinValue and <= int.MaxValue)
        {
            return (int)wide;
        }

        return value.TryGetValue(out double number) && number >= int.MinValue && number <= int.MaxValue && Math.Floor(number) == number
            ? (int)number
            : null;
    }

    private static void TrySetAside(string path)
    {
        try
        {
            File.Move(path, path + ".broken", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EngineLog.Current.Debug(Category, $"The damaged settings file couldn't be set aside: {ex.Message}");
        }
    }

    private sealed class KeyComparer : IEqualityComparer<(string Category, string Name)>
    {
        public static readonly KeyComparer Instance = new();

        public bool Equals((string Category, string Name) x, (string Category, string Name) y) =>
            string.Equals(x.Category, y.Category, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Category, string Name) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Category), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }
}

/// <summary>An audio output device for monitoring (headphones). The id "default" means the system default.</summary>
internal sealed record MonitoringDevice(string Id, string Name);

/// <summary>Writes files so that readers see either the old or the new content, never half of it.</summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string contents)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
        {
            writer.Write(contents);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }
}
