using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.Obs;

/// <summary>A one-click stream quality. Always H.264, constant bitrate (CBR) and a keyframe every 2 seconds.</summary>
/// <param name="Height">The picture's shorter side (720 or 1080). Never larger than OBS's canvas.</param>
public sealed record ObsQualityPreset(string Id, string Title, string Description, int Height, int Fps, int BitrateKbps)
{
    public const int KeyframeSeconds = 2;

    public static ObsQualityPreset Recommended { get; } = new("recommended", "Recommended", "1080p, 30 frames a second, 6000 kbps. A sharp, steady picture for most streams.", 1080, 30, 6000);

    /// <summary>
    /// The best Twitch takes from an app without Twitch's Enhanced Broadcasting: 1080p at 60 frames a second, 6000 kbps
    /// (Twitch's broadcasting guidelines).
    /// </summary>
    public static ObsQualityPreset SharpSmooth { get; } = new("sharp-smooth", "Sharp and smooth", "1080p, 60 frames a second, 6000 kbps. Sharp and smooth for games. Best with a graphics card.", 1080, 60, 6000);

    public static ObsQualityPreset Smooth { get; } = new("smooth", "Smooth motion", "720p, 60 frames a second, 4500 kbps. Smoother movement for fast games.", 720, 60, 4500);

    public static ObsQualityPreset Light { get; } = new("light", "Light", "720p, 30 frames a second, 3000 kbps. For slower internet or a busy PC.", 720, 30, 3000);

    public static IReadOnlyList<ObsQualityPreset> All { get; } = [Recommended, SharpSmooth, Smooth, Light];

    public static ObsQualityPreset? Find(string? id) => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));

    /// <summary>"1080p · 30 fps · 6000 kbps".</summary>
    public string Short => string.Create(CultureInfo.InvariantCulture, $"{Height}p · {Fps} fps · {BitrateKbps} kbps");
}

/// <summary>How a preset suits the encoder that would make it, for a small label next to it. Nothing ever switches by itself.</summary>
public enum ObsPresetFit
{
    None,

    /// <summary>A graphics card makes the video, so the sharpest, smoothest preset is easy for it.</summary>
    BestFit,

    /// <summary>The processor (x264) makes the video, and this preset is a lot of work for it.</summary>
    MayNotKeepUp,
}

public enum ObsEncoderFamily
{
    Unknown,

    /// <summary>NVIDIA graphics card.</summary>
    Nvenc,

    /// <summary>The processor (software).</summary>
    X264,

    /// <summary>Intel graphics.</summary>
    QuickSync,

    /// <summary>AMD graphics card.</summary>
    Amd,
    Other,
}

/// <summary>OBS's current stream quality, from OBS and its profile files.</summary>
/// <param name="EncoderId">The encoder: Simple mode's choice ("nvenc", "x264") or Advanced mode's encoder id ("jim_nvenc", "obs_x264").</param>
/// <param name="RateControl">"CBR", "VBR", "CQP"…; Simple mode is always CBR.</param>
/// <param name="KeyframeSeconds">Seconds between keyframes; 0 = automatic (the encoder decides).</param>
/// <param name="KeyframesFromService">Simple mode with a built-in service (not a custom server): the service sets the keyframes.</param>
public sealed record ObsQualityInfo(
    ObsVideoSettings? Video,
    bool AdvancedMode,
    string? EncoderId,
    string? RateControl,
    int? BitrateKbps,
    int KeyframeSeconds,
    bool KeyframesFromService,
    string? ObsVersion)
{
    public ObsEncoderFamily Family => ObsQuality.FamilyOf(EncoderId);

    public bool IsH264 => ObsQuality.IsH264(EncoderId, AdvancedMode);

    public bool IsCbr => string.Equals(RateControl, "CBR", StringComparison.OrdinalIgnoreCase);

    /// <summary>Seconds between keyframes as viewers get them (automatic is about 250 frames for NVENC and x264), or null when unknown.</summary>
    public double? EffectiveKeyframeSeconds => ObsQuality.EffectiveKeyframeSeconds(this);
}

/// <summary>What applying a preset changes.</summary>
/// <param name="NewVideo">The new picture size and frame rate, or null when they already match.</param>
/// <param name="EncoderChange">The encoder settings change. OBS has to be closed for that (they live in files OBS only reads at start).</param>
/// <param name="Changes">Each change in plain words, for the confirmation.</param>
public sealed record ObsQualityPlan(ObsQualityPreset Preset, ObsVideoSettings? NewVideo, bool EncoderChange, string EncoderId, IReadOnlyList<string> Changes)
{
    public bool NothingToDo => NewVideo is null && !EncoderChange;

    /// <summary>Said plainly before she agrees: the processor (x264) would make a picture that's a lot of work for it. Null otherwise.</summary>
    public string? Caution { get; init; }
}

/// <summary>The basic.ini and streamEncoder.json changes for a preset (see <see cref="ObsQuality.WriteEncoder"/>).</summary>
internal sealed record ObsEncoderWrite(IReadOnlyList<IniChange> IniChanges, string? OldStreamEncoderText, string NewStreamEncoderText);

/// <summary>Stream quality maths and OBS settings mapping. No I/O.</summary>
public static class ObsQuality
{
    public const int AutomaticKeyframeFrames = 250;
    public const int TwitchMaxBitrateKbps = 6000;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static ObsEncoderFamily FamilyOf(string? encoderId)
    {
        if (string.IsNullOrWhiteSpace(encoderId)) return ObsEncoderFamily.Unknown;
        var id = encoderId.Trim().ToLowerInvariant();
        if (id.Contains("nvenc", StringComparison.Ordinal)) return ObsEncoderFamily.Nvenc;
        if (id.Contains("x264", StringComparison.Ordinal)) return ObsEncoderFamily.X264;
        if (id.Contains("qsv", StringComparison.Ordinal)) return ObsEncoderFamily.QuickSync;
        if (id.Contains("amf", StringComparison.Ordinal) || id is "amd" or "amd_hevc" or "amd_av1") return ObsEncoderFamily.Amd;
        return ObsEncoderFamily.Other;
    }

    /// <summary>Whether the encoder makes H.264 video (what Twitch and Stream Studio's relay expect).</summary>
    public static bool IsH264(string? encoderId, bool advancedMode)
    {
        var id = encoderId?.Trim().ToLowerInvariant();
        return advancedMode
            ? id is "obs_x264" or "jim_nvenc" or "ffmpeg_nvenc" or "obs_nvenc_h264_tex" or "obs_nvenc_h264_soft" or "obs_qsv11" or "obs_qsv11_soft" or "obs_qsv11_v2" or "obs_qsv11_soft_v2"
                or "h264_texture_amf" or "h264_fallback_amf" or "amd_amf_h264"
            : id is "x264" or "x264_lowcpu" or "nvenc" or "qsv" or "amd" or "apple_h264";
    }

    /// <summary>
    /// The H.264 encoder id for Advanced output mode. OBS 31 gave NVENC a new id (obs_nvenc_h264_tex); the old one (jim_nvenc)
    /// still works there but is marked outdated, and it's the only one OBS 29 and 30 have.
    /// </summary>
    public static string EncoderIdFor(ObsEncoderFamily family, Version? obsVersion) => family switch
    {
        ObsEncoderFamily.Nvenc => obsVersion is { Major: >= 31 } ? "obs_nvenc_h264_tex" : "jim_nvenc",
        ObsEncoderFamily.QuickSync => "obs_qsv11_v2",
        ObsEncoderFamily.Amd => "h264_texture_amf",
        _ => "obs_x264",
    };

    /// <summary>The encoder to use for a preset: keep the current one when it's already a suitable H.264 encoder, else the same kind of hardware.</summary>
    public static string TargetEncoderId(ObsQualityInfo info)
    {
        if (info.AdvancedMode && info.IsH264 && !string.IsNullOrWhiteSpace(info.EncoderId)) return info.EncoderId.Trim();
        var family = info.Family is ObsEncoderFamily.Nvenc or ObsEncoderFamily.X264 or ObsEncoderFamily.QuickSync or ObsEncoderFamily.Amd ? info.Family : ObsEncoderFamily.X264;
        return EncoderIdFor(family, ObsCapabilities.ParseVersion(info.ObsVersion));
    }

    /// <summary>Whether the encoder runs on a graphics card (NVIDIA, Intel or AMD) rather than on the processor.</summary>
    public static bool IsGraphicsCard(ObsEncoderFamily family) => family is ObsEncoderFamily.Nvenc or ObsEncoderFamily.QuickSync or ObsEncoderFamily.Amd;

    /// <summary>
    /// Whether a picture is more work to make than 1080p at 30 frames a second (1080p at 60 is twice that). A graphics
    /// card's encoder makes it easily; the processor (x264) may not keep up while she plays.
    /// </summary>
    public static bool IsHeavy(int width, int height, double fps) => (double)width * height * fps > 1920d * 1080 * 30;

    /// <summary>
    /// How a preset suits the encoder that would make it: the one the preset's plan uses (OBS keeps the same kind of
    /// encoder, and a preset never changes the built-in engine's).
    /// </summary>
    public static ObsPresetFit Fit(ObsQualityInfo info, ObsQualityPreset preset)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(preset);
        var family = FamilyOf(TargetEncoderId(info));
        if (family == ObsEncoderFamily.X264) return ProcessorCaution(info, preset) is null ? ObsPresetFit.None : ObsPresetFit.MayNotKeepUp;
        return preset == ObsQualityPreset.SharpSmooth && IsGraphicsCard(family) ? ObsPresetFit.BestFit : ObsPresetFit.None;
    }

    /// <summary>
    /// The plain caution when the processor (x264) would make a preset's picture and it's a lot of work for it, else null.
    /// The picture is the one the preset really sends (a small canvas keeps it smaller).
    /// </summary>
    public static string? ProcessorCaution(ObsQualityInfo info, ObsQualityPreset preset)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(preset);
        if (FamilyOf(TargetEncoderId(info)) != ObsEncoderFamily.X264) return null;
        var (width, height) = info.Video is { } video ? OutputSize(video.BaseWidth, video.BaseHeight, preset.Height) : (preset.Height * 16 / 9, preset.Height);
        return IsHeavy(width, height, preset.Fps) ? ProcessorCaution(PictureText(width, height, preset.Fps)) : null;
    }

    /// <summary>The plain warning when the processor (x264) makes a heavy picture, like "1080p at 60 frames a second".</summary>
    public static string ProcessorCaution(string picture) =>
        $"Your processor (x264) makes the video, and {picture} is a lot of work for it. While you play, your PC may not keep up and the stream can stutter. If it does, pick Recommended or Smooth motion.";

    /// <summary>"1080p at 60 frames a second", or "1366 × 768 at 60 frames a second" for a size without a short name.</summary>
    public static string PictureText(int width, int height, double fps)
    {
        var shorter = Math.Min(width, height);
        var name = shorter is 480 or 720 or 1080 or 1440 ? string.Create(CultureInfo.InvariantCulture, $"{shorter}p") : Size(width, height);
        return $"{name} at {FormatFps(fps)} frames a second";
    }

    public static double? EffectiveKeyframeSeconds(ObsQualityInfo info)
    {
        if (info.KeyframesFromService) return ObsQualityPreset.KeyframeSeconds;
        if (info.KeyframeSeconds > 0) return info.KeyframeSeconds;
        var fps = info.Video?.Fps ?? 0;
        return fps > 0 && info.Family is ObsEncoderFamily.Nvenc or ObsEncoderFamily.X264 ? AutomaticKeyframeFrames / fps : null;
    }

    /// <summary>
    /// The picture size for a preset: the canvas scaled so its shorter side is <paramref name="height"/>, keeping its shape,
    /// never larger than the canvas, and with even sizes (encoders need them).
    /// </summary>
    public static (int Width, int Height) OutputSize(int baseWidth, int baseHeight, int height)
    {
        if (baseWidth <= 0 || baseHeight <= 0) return (0, 0);
        var shorter = Math.Min(baseWidth, baseHeight);
        if (shorter <= height) return (Math.Max(2, baseWidth & ~1), Math.Max(2, baseHeight & ~1));
        var scale = (double)height / shorter;
        return (Even(baseWidth * scale), Even(baseHeight * scale));

        static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2, MidpointRounding.AwayFromZero) * 2);
    }

    public static ObsQualityPreset? MatchingPreset(ObsQualityInfo info) => ObsQualityPreset.All.FirstOrDefault(p => Plan(info, p).NothingToDo);

    public static ObsQualityPlan Plan(ObsQualityInfo info, ObsQualityPreset preset)
    {
        var changes = new List<string>();
        ObsVideoSettings? newVideo = null;
        if (info.Video is { } video)
        {
            var (width, height) = OutputSize(video.BaseWidth, video.BaseHeight, preset.Height);
            var fpsMatches = Math.Abs(video.Fps - preset.Fps) < 0.01;
            if (width != video.OutputWidth || height != video.OutputHeight || !fpsMatches)
            {
                newVideo = video with { OutputWidth = width, OutputHeight = height, FpsNumerator = preset.Fps, FpsDenominator = 1 };
                if (width != video.OutputWidth || height != video.OutputHeight) changes.Add($"Picture size: {Size(video.OutputWidth, video.OutputHeight)} → {Size(width, height)}");
                if (!fpsMatches) changes.Add($"Frames a second: {FormatFps(video.Fps)} → {preset.Fps}");
            }
        }

        var encoderId = TargetEncoderId(info);
        var encoderChange = !info.AdvancedMode
            || !string.Equals(encoderId, info.EncoderId?.Trim(), StringComparison.Ordinal)
            || !info.IsCbr
            || info.BitrateKbps != preset.BitrateKbps
            || info.KeyframeSeconds != ObsQualityPreset.KeyframeSeconds;
        if (encoderChange)
        {
            if (info.BitrateKbps != preset.BitrateKbps) changes.Add(string.Create(CultureInfo.InvariantCulture, $"Bitrate: {(info.BitrateKbps is { } kbps ? kbps + " kbps" : "unknown")} → {preset.BitrateKbps} kbps"));
            if (!info.IsCbr) changes.Add("Bitrate type: constant (CBR), as Twitch wants");
            if (EffectiveKeyframeSeconds(info) is not { } seconds || Math.Abs(seconds - ObsQualityPreset.KeyframeSeconds) > 0.01)
            {
                changes.Add($"Keyframes: {KeyframeText(info)} → every 2 seconds");
            }

            if (!info.AdvancedMode) changes.Add("OBS's output mode: Simple → Advanced (only Advanced can do 2-second keyframes with Stream Studio)");
            if (!info.IsH264) changes.Add($"Encoder: {EncoderName(FamilyOf(encoderId))}, making H.264 video (what Twitch needs)");
            else if (FamilyOf(encoderId) != info.Family) changes.Add($"Encoder: {EncoderName(FamilyOf(encoderId))}");
        }

        return new ObsQualityPlan(preset, newVideo, encoderChange, encoderId, changes) { Caution = ProcessorCaution(info, preset) };
    }

    /// <summary>
    /// Applies a preset's encoder settings to the profile's basic.ini (in place) and returns the new streamEncoder.json text.
    /// Moving from Simple to Advanced output mode keeps the recording choices she made in Simple mode.
    /// </summary>
    internal static ObsEncoderWrite WriteEncoder(IniDocument basic, string? streamEncoderText, ObsQualityPreset preset, string encoderId)
    {
        var changes = new List<IniChange>();
        void Track(IniChange? change)
        {
            if (change is not null) changes.Add(change);
        }

        var wasSimple = !string.Equals(basic.Get("Output", "Mode"), "Advanced", StringComparison.OrdinalIgnoreCase);
        if (wasSimple)
        {
            foreach (var (simpleKey, advancedKey) in SimpleToAdvancedKeys)
            {
                if (basic.Get("SimpleOutput", simpleKey) is { Length: > 0 } value && basic.Get("AdvOut", advancedKey) is null) Track(basic.Set("AdvOut", advancedKey, value));
            }
        }

        var oldEncoder = basic.Get("AdvOut", "Encoder");
        var sameEncoder = !wasSimple && string.Equals(oldEncoder, encoderId, StringComparison.Ordinal);
        Track(basic.Set("Output", "Mode", "Advanced"));
        Track(basic.Set("AdvOut", "Encoder", encoderId));

        // Stream at OBS's own picture size: no extra rescale in the encoder. OBS 29 keeps that as Rescale (true/false);
        // OBS 30+ as RescaleFilter (0 = off), and turns an old Rescale=true into a filter when there's no filter value yet.
        if (IsTrue(basic.Get("AdvOut", "Rescale"))) Track(basic.Set("AdvOut", "Rescale", "false"));
        if (basic.Get("AdvOut", "RescaleFilter") is { } rescaleFilter && rescaleFilter.Trim() != "0") Track(basic.Set("AdvOut", "RescaleFilter", "0"));

        JsonObject settings;
        if (sameEncoder && TryParseObject(streamEncoderText) is { } existing)
        {
            settings = existing;
        }
        else
        {
            settings = new JsonObject();
            if (wasSimple) CarrySimplePreset(basic, settings, encoderId);
        }

        settings["rate_control"] = "CBR";
        settings["bitrate"] = preset.BitrateKbps;
        settings["keyint_sec"] = ObsQualityPreset.KeyframeSeconds;
        return new ObsEncoderWrite(changes, streamEncoderText, settings.ToJsonString(Indented));
    }

    /// <summary>Simple-mode recording settings and where Advanced mode keeps them.</summary>
    internal static readonly (string Simple, string Advanced)[] SimpleToAdvancedKeys =
    [
        ("FilePath", "RecFilePath"),
        ("RecFormat", "RecFormat"),
        ("RecFormat2", "RecFormat2"),
        ("FileNameWithoutSpace", "RecFileNameWithoutSpace"),
        ("RecRB", "RecRB"),
        ("RecRBTime", "RecRBTime"),
        ("RecRBSize", "RecRBSize"),
        ("ABitrate", "Track1Bitrate"),
    ];

    /// <summary>
    /// Keeps the speed/quality preset she picked in Simple mode. OBS 31's NVENC (obs_nvenc_*) calls it "preset";
    /// the older NVENC (jim_nvenc, ffmpeg_nvenc) calls it "preset2". Both use the same values (p1 to p7).
    /// </summary>
    private static void CarrySimplePreset(IniDocument basic, JsonObject settings, string encoderId)
    {
        var family = FamilyOf(encoderId);
        if (family == ObsEncoderFamily.Nvenc && basic.Get("SimpleOutput", "NVENCPreset2") is { Length: > 0 } nvencPreset)
        {
            settings[encoderId.StartsWith("obs_nvenc", StringComparison.OrdinalIgnoreCase) ? "preset" : "preset2"] = nvencPreset;
        }
        else if (family == ObsEncoderFamily.X264 && basic.Get("SimpleOutput", "Preset") is { Length: > 0 } x264Preset)
        {
            settings["preset"] = x264Preset;
        }
    }

    /// <summary>The bitrate an encoder uses when streamEncoder.json doesn't set one: 10000 kbps for OBS 31's NVENC, else 2500.</summary>
    public static int DefaultBitrateKbps(string? encoderId) =>
        encoderId?.Trim().StartsWith("obs_nvenc", StringComparison.OrdinalIgnoreCase) == true ? 10000 : 2500;

    /// <summary>Reads Advanced mode's encoder settings from streamEncoder.json (OBS leaves out values that are still the encoder's defaults).</summary>
    public static (string? RateControl, int? BitrateKbps, int KeyframeSeconds) ReadEncoderSettings(JsonObject? settings, string? encoderId = null)
    {
        var defaultBitrate = DefaultBitrateKbps(encoderId);
        if (settings is null) return ("CBR", defaultBitrate, 0);
        var rate = settings["rate_control"] is JsonValue r && r.TryGetValue<string>(out var text) ? text : "CBR";
        var bitrate = Number(settings["bitrate"]) is { } b ? (int?)b : defaultBitrate;
        var keyint = Number(settings["keyint_sec"]) ?? 0;
        return (rate, bitrate, keyint);

        static int? Number(JsonNode? node)
        {
            if (node is not JsonValue value) return null;
            if (value.TryGetValue<int>(out var i)) return i;
            if (value.TryGetValue<long>(out var l)) return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
            if (value.TryGetValue<double>(out var d) && double.IsFinite(d)) return (int)Math.Round(d);
            return value.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        }
    }

    /// <summary>The stream quality in plain words, one line each. The built-in engine has no output modes, and draws the picture itself.</summary>
    public static IReadOnlyList<string> Describe(ObsQualityInfo info, bool builtInEngine = false)
    {
        var lines = new List<string>();
        if (info.Video is { } video)
        {
            var size = $"Picture: {Size(video.OutputWidth, video.OutputHeight)}{Label(video.OutputWidth, video.OutputHeight)}, {FormatFps(video.Fps)} frames a second";
            if (video.OutputWidth != video.BaseWidth || video.OutputHeight != video.BaseHeight) size += $" ({(builtInEngine ? "Stream Studio" : "OBS")} draws at {Size(video.BaseWidth, video.BaseHeight)} and scales it down)";
            lines.Add(size);
        }

        lines.Add("Encoder: " + EncoderName(info.Family));
        lines.Add(string.Create(CultureInfo.InvariantCulture, $"Bitrate: {(info.BitrateKbps is { } kbps ? kbps + " kbps" : "unknown")}, {(info.IsCbr ? "constant (CBR)" : "changing (" + (info.RateControl ?? "unknown") + ")")}"));
        lines.Add("Keyframes: " + KeyframeText(info));
        if (!builtInEngine) lines.Add("OBS's output mode: " + (info.AdvancedMode ? "Advanced" : "Simple"));
        return lines;
    }

    /// <summary>What's wrong for Twitch and TikTok, or may be too much for the PC, in plain words.</summary>
    public static IReadOnlyList<string> Warnings(ObsQualityInfo info)
    {
        var warnings = new List<string>();
        var keyframes = EffectiveKeyframeSeconds(info);
        if (keyframes is null || Math.Abs(keyframes.Value - ObsQualityPreset.KeyframeSeconds) > 0.01)
        {
            warnings.Add($"Twitch and TikTok want a keyframe every 2 seconds. OBS sends one {KeyframeText(info)}, which can make the stream buffer or start slowly for viewers.");
        }

        if (!info.IsCbr) warnings.Add("Twitch wants a constant bitrate (CBR).");
        if (info.BitrateKbps > TwitchMaxBitrateKbps) warnings.Add(string.Create(CultureInfo.InvariantCulture, $"Twitch recommends {TwitchMaxBitrateKbps} kbps or less. Viewers with slower internet may buffer."));
        if (!info.IsH264 && info.EncoderId is not null) warnings.Add("Twitch needs H.264 video. Pick a preset to switch OBS to H.264.");
        if (info.Family == ObsEncoderFamily.X264 && info.Video is { } video && IsHeavy(video.OutputWidth, video.OutputHeight, video.Fps))
        {
            warnings.Add(ProcessorCaution(PictureText(video.OutputWidth, video.OutputHeight, video.Fps)));
        }

        return warnings;
    }

    public static string KeyframeText(ObsQualityInfo info)
    {
        if (info.KeyframesFromService) return "every 2 seconds (set by the streaming service)";
        if (info.KeyframeSeconds > 0) return info.KeyframeSeconds == 1 ? "every second" : string.Create(CultureInfo.InvariantCulture, $"every {info.KeyframeSeconds} seconds");
        return EffectiveKeyframeSeconds(info) is { } seconds
            ? string.Create(CultureInfo.InvariantCulture, $"automatically, about every {Math.Round(seconds):0} seconds")
            : "automatically";
    }

    public static string EncoderName(ObsEncoderFamily family) => family switch
    {
        ObsEncoderFamily.Nvenc => "your NVIDIA graphics card (NVENC)",
        ObsEncoderFamily.X264 => "your processor (x264)",
        ObsEncoderFamily.QuickSync => "Intel graphics (Quick Sync)",
        ObsEncoderFamily.Amd => "your AMD graphics card",
        ObsEncoderFamily.Other => "another encoder",
        _ => "unknown",
    };

    public static string Size(int width, int height) => string.Create(CultureInfo.InvariantCulture, $"{width} × {height}");

    public static string FormatFps(double fps) => Math.Abs(fps - Math.Round(fps)) < 0.005
        ? Math.Round(fps).ToString("0", CultureInfo.InvariantCulture)
        : fps.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Label(int width, int height) => Math.Min(width, height) switch
    {
        1080 => " (1080p)",
        720 => " (720p)",
        1440 => " (1440p)",
        480 => " (480p)",
        _ => string.Empty,
    };

    internal static bool IsTrue(string? value) =>
        value is not null && (string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value.Trim(), "on", StringComparison.OrdinalIgnoreCase)
            || (long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number != 0));

    private static JsonObject? TryParseObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
