using System.Collections.Concurrent;
using System.Globalization;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

internal enum VideoEncoderChoice
{
    /// <summary>The graphics card's encoder (NVIDIA NVENC) when there is one, otherwise x264.</summary>
    Auto,
    Nvenc,
    X264,
}

/// <summary>What to stream and where. Bitrates are in kbps.</summary>
internal sealed record StreamOutputOptions(
    string Server,
    string Key,
    VideoEncoderChoice Encoder = VideoEncoderChoice.Auto,
    int VideoBitrateKbps = 6000,
    int AudioBitrateKbps = 160,
    int KeyframeIntervalSeconds = 2)
{
    /// <summary>Never prints the key.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{Server} ({Encoder}, {VideoBitrateKbps} kbps video, {AudioBitrateKbps} kbps audio, keyframes every {KeyframeIntervalSeconds} s)");
}

/// <summary>
/// A stream of another picture than the normal one, such as TikTok's: its canvas' video, the sound encoder of the
/// stream it goes with (shared, so the sound is encoded once) and how many frames to skip.
/// </summary>
/// <param name="Video">The canvas' <c>video_t</c>; borrowed.</param>
/// <param name="SharedAudioEncoder">Another stream's audio encoder; the output takes its own reference.</param>
/// <param name="FrameRateDivisor">1 sends every frame, 2 every other frame (60 fps becomes 30 fps).</param>
/// <param name="Name">Names the encoders and the output, and the stream in the log.</param>
internal sealed record StreamOutputSource(nint Video, nint SharedAudioEncoder, uint FrameRateDivisor = 1, string Name = "Stream Studio TikTok");

internal enum StreamOutputEventKind
{
    Started,
    Stopped,
    Reconnecting,
    Reconnected,
}

/// <param name="Code">For <see cref="StreamOutputEventKind.Stopped"/>: an <c>OBS_OUTPUT_*</c> code (0 = stopped normally).</param>
internal readonly record struct StreamOutputEvent(StreamOutputEventKind Kind, int Code = 0, string? Error = null);

internal readonly record struct StreamOutputStats(
    bool Active,
    bool Reconnecting,
    int TotalFrames,
    int DroppedFrames,
    ulong TotalBytes,
    int ConnectTimeMs,
    double Congestion = 0);

/// <summary>
/// One live stream: a video encoder (NVENC or x264, constant bitrate, a keyframe every 2 seconds), an AAC audio
/// encoder and an <c>rtmp_output</c> sending to Stream Studio's relay.
/// </summary>
internal sealed class StreamOutput() : ObsOutputBase("stream", reconnects: true)
{
    public const string NvencEncoderId = "obs_nvenc_h264_tex";
    public const string X264EncoderId = "obs_x264";
    public const string AacEncoderId = "ffmpeg_aac";

    private readonly ConcurrentQueue<StreamOutputEvent> _history = new();
    private string _label = "Stream";
    private nint _service;

    public string? VideoEncoderId { get; private set; }

    /// <summary>The sound encoder, for a <see cref="StreamOutputSource"/> that goes with this stream; owned by this output.</summary>
    public nint AudioEncoder => Encoders.Audio;

    /// <summary>Everything that happened to this output, oldest first.</summary>
    public IReadOnlyCollection<StreamOutputEvent> History => _history;

    /// <summary>The video encoder to use, given the encoders the loaded plugins registered.</summary>
    public static string PickVideoEncoder(IReadOnlySet<string> available, VideoEncoderChoice choice) => choice switch
    {
        VideoEncoderChoice.X264 => X264EncoderId,
        _ when available.Contains(NvencEncoderId) => NvencEncoderId,
        _ => X264EncoderId,
    };

    /// <summary>Encoder settings for <paramref name="encoderId"/>, as OBS Studio's own simple output mode sets them.</summary>
    internal static IReadOnlyList<(string Name, object Value)> VideoEncoderSettings(string encoderId, StreamOutputOptions options)
    {
        if (encoderId == NvencEncoderId)
        {
            return
            [
                // Upper-case "CBR": obs-nvenc only adds buffering-period SEI for exactly "CBR" (nvenc.c).
                ("rate_control", "CBR"),
                ("bitrate", (long)options.VideoBitrateKbps),
                ("max_bitrate", (long)options.VideoBitrateKbps),
                ("keyint_sec", (long)options.KeyframeIntervalSeconds),
                ("preset", "p5"),
                ("tune", "hq"),
                ("multipass", "qres"),
                ("profile", "high"),
                ("bf", 2L),
                ("lookahead", false),
                ("adaptive_quantization", true),
                ("device", -1L),
            ];
        }

        return
        [
            ("rate_control", "CBR"),
            ("bitrate", (long)options.VideoBitrateKbps),
            ("keyint_sec", (long)options.KeyframeIntervalSeconds),
            ("preset", "veryfast"),
            ("profile", "high"),
            ("tune", string.Empty),
            // x264 starts a new keyframe at every scene change by default, which makes the gaps between keyframes
            // uneven (1.8 s, 1.97 s, ...). Twitch and TikTok want one every 2 s exactly; NVENC already does that.
            ("x264opts", "scenecut=0"),
        ];
    }

    /// <summary>
    /// Creates the encoders and the output and starts streaming: the normal picture, or <paramref name="source"/>'s.
    /// Returns false with a reason if it couldn't start.
    /// </summary>
    public bool Start(StreamOutputOptions options, IReadOnlySet<string> encoderTypes, out string? error, StreamOutputSource? source = null)
    {
        if (Output != 0)
        {
            throw new InvalidOperationException("This stream output was already started.");
        }

        var name = source?.Name ?? "Stream Studio";
        _label = source?.Name ?? "Stream";
        VideoEncoderId = PickVideoEncoder(encoderTypes, options.Encoder);
        if (options.Encoder == VideoEncoderChoice.Nvenc && VideoEncoderId != NvencEncoderId)
        {
            return Fail("This PC's graphics card encoder (NVENC) isn't available.", out error);
        }

        EngineLog.Current.Info(Category, $"Starting {(source is null ? "stream" : name)} to {options} with {VideoEncoderId}.");
        VideoEncoderId = Encoders.MakeVideo(VideoEncoderId, id => VideoEncoderSettings(id, options), $"{name} video",
            options.Encoder == VideoEncoderChoice.Auto ? "NVENC could not be created; falling back to x264." : null);
        Encoders.Audio = source is { SharedAudioEncoder: not 0 }
            ? Obs.obs_encoder_get_ref(source.SharedAudioEncoder)
            : EncoderSet.MakeAudio(options.AudioBitrateKbps, $"{name} audio");
        if (Encoders.Missing is { } missing)
        {
            return Fail(missing, out error);
        }

        // The divisor only takes effect when it's set before the video.
        if (source is { FrameRateDivisor: > 1 } && !Obs.obs_encoder_set_frame_rate_divisor(Encoders.Video, source.FrameRateDivisor))
        {
            EngineLog.Current.Warn(Category, $"{name} couldn't skip frames, so it sends every frame.");
        }

        Obs.obs_encoder_set_video(Encoders.Video, source is null ? Obs.obs_get_video() : source.Video);
        if (source is not { SharedAudioEncoder: not 0 })
        {
            Obs.obs_encoder_set_audio(Encoders.Audio, Obs.obs_get_audio());
        }

        _service = RelayService.Create(options.Server, options.Key);
        Output = Obs.obs_output_create("rtmp_output", $"{name} stream", 0, 0);
        if (_service == 0 || Output == 0)
        {
            return Fail("The stream output couldn't be created.", out error);
        }

        Obs.obs_output_set_video_encoder(Output, Encoders.Video);
        Obs.obs_output_set_audio_encoder(Output, Encoders.Audio, 0);
        Obs.obs_output_set_service(Output, _service);
        Obs.obs_output_set_reconnect_settings(Output, 25, 2);
        ConnectSignals();
        return StartOutput("stream", out error);
    }

    public StreamOutputStats GetStats() => Output == 0
        ? default
        : new StreamOutputStats(
            Obs.obs_output_active(Output),
            Obs.obs_output_reconnecting(Output),
            Obs.obs_output_get_total_frames(Output),
            Obs.obs_output_get_frames_dropped(Output),
            Obs.obs_output_get_total_bytes(Output),
            Obs.obs_output_get_connect_time_ms(Output),
            Obs.obs_output_get_congestion(Output));

    /// <summary>A plain explanation of an <c>OBS_OUTPUT_*</c> stop code.</summary>
    internal static string DescribeStopCode(int code) => code switch
    {
        ObsConst.OutputSuccess => "stopped normally",
        ObsConst.OutputBadPath => "the relay address is wrong",
        ObsConst.OutputConnectFailed => "couldn't connect to the relay",
        ObsConst.OutputInvalidStream => "the relay refused the stream key",
        ObsConst.OutputDisconnected => "the connection to the relay dropped",
        ObsConst.OutputUnsupported => "the relay doesn't support this stream format",
        ObsConst.OutputNoSpace => "the disk is full",
        ObsConst.OutputEncodeError => "the video encoder stopped working",
        _ => string.Create(CultureInfo.InvariantCulture, $"error {code}"),
    };

    protected override void ReleaseService()
    {
        if (_service != 0)
        {
            Obs.obs_service_release(_service);
            _service = 0;
        }
    }

    protected override void Track(StreamOutputEvent e) => _history.Enqueue(e);

    protected override string Describe(StreamOutputEvent e) => e.Kind == StreamOutputEventKind.Stopped
        ? $"{_label} stopped: {DescribeStopCode(e.Code)}{(string.IsNullOrWhiteSpace(e.Error) ? string.Empty : " (" + e.Error + ")")}"
        : $"{_label} {e.Kind}.";
}
