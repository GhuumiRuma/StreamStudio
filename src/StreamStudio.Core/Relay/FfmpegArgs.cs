using System.Text;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Relay;

public sealed record FfmpegDestinationPlan(
    string DestinationId,
    string DisplayName,
    DestinationKind Kind,
    DestinationMode Mode,
    string TargetUrl,
    string Encoder,
    int VideoBitrateKbps,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<string> Warnings);

public static class FfmpegArgs
{
    public const int BestBitrateKbps = 6000;
    public const int LightBitrateKbps = 3000;

    /// <summary>The <see cref="FfmpegDestinationPlan.Encoder"/> of a plan that copies the picture without re-encoding it.</summary>
    public const string CopyEncoder = "copy";

    /// <param name="trustedRootsFile">
    /// For a secure (rtmps://) target, the certificate authorities FFmpeg trusts (see <see cref="WindowsTrustedRootsFile"/>).
    /// The relay leaves it out here and adds the current list right before each start (<see cref="WithTrustedRoots"/>),
    /// and never starts FFmpeg for a secure target without one.
    /// </param>
    public static FfmpegDestinationPlan Build(string ingestReaderUrl, DestinationSettings destination, string targetUrl, RelaySettings relay, string encoder, IngestInfo? ingest = null, string? trustedRootsFile = null)
    {
        var args = InputArgs(ingestReaderUrl);
        var warnings = new List<string>();
        var mode = destination.Mode;
        var preset = relay.VerticalPreset;
        if (IsBelow1080p(ingest))
        {
            preset = VerticalPreset.Light;
            warnings.Add("OBS is below 1080p, so vertical video will use the Light size.");
        }

        var videoBitrate = 0;
        if (mode == DestinationMode.Copy)
        {
            args.AddRange(["-map", "0", "-c", "copy"]);
        }
        else
        {
            var (width, height, presetBitrate, filter) = BuildFilter(mode, preset);
            videoBitrate = Math.Min(presetBitrate, Math.Max(500, relay.ObsVideoBitrateKbps));
            args.AddRange(["-map", "0:v:0", "-map", "0:a:0?", "-vf", filter]);
            AddEncoderArgs(args, encoder);
            args.AddRange([
                "-pix_fmt", "yuv420p",
                "-b:v", videoBitrate + "k",
                "-maxrate", videoBitrate + "k",
                "-bufsize", (videoBitrate * 2) + "k",
                "-force_key_frames", "expr:gte(t,n_forced*2)",
                "-g", "600",
                "-c:a", "aac",
                "-b:a", "160k",
                "-ar", "44100"]);
            _ = width + height;
        }

        AddOutput(args, targetUrl, trustedRootsFile);
        return new FfmpegDestinationPlan(destination.Id, destination.DisplayName, destination.Kind, mode, targetUrl, encoder, videoBitrate, args, warnings);
    }

    /// <summary>
    /// Forwards the built-in engine's own TikTok picture as it is. It's already vertical and encoded, so FFmpeg only
    /// copies it and uses no encoder.
    /// </summary>
    /// <param name="videoBitrateKbps">What the engine encodes it at, for the status.</param>
    public static FfmpegDestinationPlan BuildVerticalCopy(string verticalReaderUrl, DestinationSettings destination, string targetUrl, int videoBitrateKbps, string? trustedRootsFile = null)
    {
        var args = InputArgs(verticalReaderUrl);
        args.AddRange(["-map", "0", "-c", "copy"]);
        AddOutput(args, targetUrl, trustedRootsFile);
        return new FfmpegDestinationPlan(destination.Id, destination.DisplayName, destination.Kind, destination.Mode, targetUrl, CopyEncoder, videoBitrateKbps, args, []);
    }

    /// <summary>True for a platform address that uses a secure connection (rtmps://).</summary>
    public static bool IsSecureTarget(string? url) => url is not null && url.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What FFmpeg is given as its list of trusted certificate authorities: the list's full path when it's plain ASCII;
    /// otherwise only its name, when it's in FFmpeg's working folder. FFmpeg's TLS library (GnuTLS) opens the file with
    /// the ANSI file functions, which may not open other characters (in some Windows user names, for example). Null
    /// when there's no list, or FFmpeg couldn't open it either way: FFmpeg then isn't started.
    /// </summary>
    public static string? TrustedRootsArgument(string? path, string workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (Ascii.IsValid(path)) return path;
        var name = Path.GetFileName(path);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        return name.Length > 0 && Ascii.IsValid(name) && folder is not null && SameFolder(folder, workingDirectory) ? name : null;
    }

    /// <summary>
    /// The arguments with FFmpeg checking the platform's certificate against <paramref name="trustedRoots"/>, right after
    /// "-tls_verify 1", in place of any list named before.
    /// </summary>
    public static IReadOnlyList<string> WithTrustedRoots(IReadOnlyList<string> arguments, string trustedRoots)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedRoots);
        var result = new List<string>(arguments.Count + 2);
        var added = false;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "-ca_file" && i + 1 < arguments.Count)
            {
                i++;
                continue;
            }

            result.Add(arguments[i]);
            if (arguments[i] == "-tls_verify" && i + 1 < arguments.Count && !added)
            {
                result.AddRange([arguments[++i], "-ca_file", trustedRoots]);
                added = true;
            }
        }

        return added ? result : throw new ArgumentException("The arguments don't check certificates.", nameof(arguments));
    }

    private static bool SameFolder(string first, string second) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
        StringComparison.OrdinalIgnoreCase);

    // FFmpeg checks the certificate of a secure target, and refuses it (and sends nothing) when it isn't trusted or isn't
    // for that server. The options only exist for secure connections, so a plain target gets none; the relay's own
    // input on 127.0.0.1 never does.
    private static void AddOutput(List<string> args, string targetUrl, string? trustedRootsFile)
    {
        if (IsSecureTarget(targetUrl))
        {
            args.AddRange(["-tls_verify", "1"]);
            if (!string.IsNullOrWhiteSpace(trustedRootsFile)) args.AddRange(["-ca_file", trustedRootsFile]);
        }

        args.AddRange(["-flvflags", "no_duration_filesize", "-f", "flv", targetUrl]);
    }

    public static int VerticalBitrateKbps(RelaySettings relay) => Math.Min(relay.VerticalPreset == VerticalPreset.Best ? BestBitrateKbps : LightBitrateKbps, Math.Max(500, relay.ObsVideoBitrateKbps));

    /// <summary>Twitch's picture is below 1080p, so TikTok's vertical picture uses the Light size (it's never sharper than Twitch's).</summary>
    public static bool IsBelow1080p(IngestInfo? ingest) => ingest?.Height is > 0 and < 1080;

    private static List<string> InputArgs(string readerUrl) =>
    [
        "-hide_banner",
        "-loglevel", "warning",
        "-nostats",
        "-progress", "pipe:1",
        "-stats_period", "1",
        "-rw_timeout", "15000000",
        "-i", readerUrl,
    ];

    private static (int Width, int Height, int Bitrate, string Filter) BuildFilter(DestinationMode mode, VerticalPreset preset)
    {
        var width = preset == VerticalPreset.Best ? 1080 : 720;
        var height = preset == VerticalPreset.Best ? 1920 : 1280;
        var bitrate = preset == VerticalPreset.Best ? BestBitrateKbps : LightBitrateKbps;
        if (mode == DestinationMode.VerticalFit)
        {
            var fgScale = preset == VerticalPreset.Best ? "scale=1080:-2:force_original_aspect_ratio=decrease" : "scale=720:-2:force_original_aspect_ratio=decrease";
            var filter = $"split=2[bg][fg];[bg]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},boxblur=30:1[bg];[fg]{fgScale}[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2,setsar=1";
            return (width, height, bitrate, filter);
        }

        var center = $"scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},setsar=1";
        if (preset == VerticalPreset.Light)
        {
            center += ",fps=30";
        }

        return (width, height, bitrate, center);
    }

    private static void AddEncoderArgs(List<string> args, string encoder)
    {
        switch (encoder)
        {
            case "h264_nvenc":
                args.AddRange(["-c:v", "h264_nvenc", "-preset", "p4", "-rc", "cbr", "-forced-idr", "1"]);
                break;
            case "h264_qsv":
                args.AddRange(["-c:v", "h264_qsv"]);
                break;
            case "h264_amf":
                args.AddRange(["-c:v", "h264_amf", "-rc", "cbr"]);
                break;
            default:
                args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-sc_threshold", "0", "-x264-params", "nal-hrd=cbr"]);
                break;
        }
    }
}
