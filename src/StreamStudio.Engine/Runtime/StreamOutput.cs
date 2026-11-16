using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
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
/// encoder and an <c>rtmp_output</c> sending to Stream Studio's relay. Create, start and stop on the dispatcher
/// thread. <see cref="Changed"/> is raised on libobs threads and must not block.
/// </summary>
internal sealed unsafe class StreamOutput : IDisposable
{
    public const string NvencEncoderId = "obs_nvenc_h264_tex";
    public const string X264EncoderId = "obs_x264";
    public const string AacEncoderId = "ffmpeg_aac";
    private const string Category = "stream";

    private static readonly (string Signal, nint Callback)[] s_signals =
    [
        ("start", (nint)(delegate* unmanaged<nint, nint, void>)&OnStart),
        ("stop", (nint)(delegate* unmanaged<nint, nint, void>)&OnStop),
        ("reconnect", (nint)(delegate* unmanaged<nint, nint, void>)&OnReconnect),
        ("reconnect_success", (nint)(delegate* unmanaged<nint, nint, void>)&OnReconnectSuccess),
    ];

    private readonly ConcurrentQueue<StreamOutputEvent> _history = new();
    private GCHandle _self;
    private string _label = "Stream";
    private nint _output;
    private nint _service;
    private nint _videoEncoder;
    private nint _audioEncoder;
    private bool _connected;

    public event Action<StreamOutputEvent>? Changed;

    public string? VideoEncoderId { get; private set; }

    public bool IsActive => _output != 0 && Obs.obs_output_active(_output);

    /// <summary>The sound encoder, for a <see cref="StreamOutputSource"/> that goes with this stream; owned by this output.</summary>
    public nint AudioEncoder => _audioEncoder;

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
        if (_output != 0)
        {
            throw new InvalidOperationException("This stream output was already started.");
        }

        error = null;
        var name = source?.Name ?? "Stream Studio";
        _label = source?.Name ?? "Stream";
        VideoEncoderId = PickVideoEncoder(encoderTypes, options.Encoder);
        if (options.Encoder == VideoEncoderChoice.Nvenc && VideoEncoderId != NvencEncoderId)
        {
            error = "This PC's graphics card encoder (NVENC) isn't available.";
            return false;
        }

        EngineLog.Current.Info(Category, $"Starting {(source is null ? "stream" : name)} to {options} with {VideoEncoderId}.");
        _videoEncoder = CreateEncoder(VideoEncoderId, VideoEncoderSettings(VideoEncoderId, options), $"{name} video", audio: false);
        if (_videoEncoder == 0 && VideoEncoderId == NvencEncoderId && options.Encoder == VideoEncoderChoice.Auto)
        {
            EngineLog.Current.Warn(Category, "NVENC could not be created; falling back to x264.");
            VideoEncoderId = X264EncoderId;
            _videoEncoder = CreateEncoder(VideoEncoderId, VideoEncoderSettings(VideoEncoderId, options), $"{name} video", audio: false);
        }

        _audioEncoder = source is { SharedAudioEncoder: not 0 }
            ? Obs.obs_encoder_get_ref(source.SharedAudioEncoder)
            : CreateEncoder(AacEncoderId, [("bitrate", (long)options.AudioBitrateKbps)], $"{name} audio", audio: true);
        if (_videoEncoder == 0 || _audioEncoder == 0)
        {
            error = _videoEncoder == 0 ? "The video encoder couldn't be created." : "The audio encoder couldn't be created.";
            Release();
            return false;
        }

        // The divisor only takes effect when it's set before the video.
        if (source is { FrameRateDivisor: > 1 } && !Obs.obs_encoder_set_frame_rate_divisor(_videoEncoder, source.FrameRateDivisor))
        {
            EngineLog.Current.Warn(Category, $"{name} couldn't skip frames, so it sends every frame.");
        }

        Obs.obs_encoder_set_video(_videoEncoder, source is null ? Obs.obs_get_video() : source.Video);
        if (source is not { SharedAudioEncoder: not 0 })
        {
            Obs.obs_encoder_set_audio(_audioEncoder, Obs.obs_get_audio());
        }

        _service = RelayService.Create(options.Server, options.Key);
        _output = Obs.obs_output_create("rtmp_output", $"{name} stream", 0, 0);
        if (_service == 0 || _output == 0)
        {
            error = "The stream output couldn't be created.";
            Release();
            return false;
        }

        Obs.obs_output_set_video_encoder(_output, _videoEncoder);
        Obs.obs_output_set_audio_encoder(_output, _audioEncoder, 0);
        Obs.obs_output_set_service(_output, _service);
        Obs.obs_output_set_reconnect_settings(_output, 25, 2);

        _self = GCHandle.Alloc(this);
        var handler = Obs.obs_output_get_signal_handler(_output);
        foreach (var (signal, callback) in s_signals)
        {
            Obs.signal_handler_connect(handler, signal, (delegate* unmanaged<nint, nint, void>)callback, GCHandle.ToIntPtr(_self));
        }

        _connected = true;
        if (!Obs.obs_output_start(_output))
        {
            var lastError = Utf8.ReadOrNull(Obs.obs_output_get_last_error(_output));
            error = string.IsNullOrWhiteSpace(lastError) ? "The stream couldn't start." : lastError;
            EngineLog.Current.Warn(Category, $"The stream couldn't start: {error}");
            Release();
            return false;
        }

        return true;
    }

    /// <summary>Asks the output to stop; <see cref="StreamOutputEventKind.Stopped"/> follows once it has.</summary>
    public void Stop(bool force = false)
    {
        if (_output == 0)
        {
            return;
        }

        if (force)
        {
            Obs.obs_output_force_stop(_output);
        }
        else
        {
            Obs.obs_output_stop(_output);
        }
    }

    public StreamOutputStats GetStats() => _output == 0
        ? default
        : new StreamOutputStats(
            Obs.obs_output_active(_output),
            Obs.obs_output_reconnecting(_output),
            Obs.obs_output_get_total_frames(_output),
            Obs.obs_output_get_frames_dropped(_output),
            Obs.obs_output_get_total_bytes(_output),
            Obs.obs_output_get_connect_time_ms(_output),
            Obs.obs_output_get_congestion(_output));

    public void Dispose() => Release();

    internal static nint CreateEncoder(string id, IReadOnlyList<(string Name, object Value)> values, string encoderName, bool audio, int mixIndex = 0)
    {
        var settings = Obs.obs_data_create();
        try
        {
            foreach (var (name, value) in values)
            {
                switch (value)
                {
                    case string text:
                        Obs.obs_data_set_string(settings, name, text);
                        break;
                    case long number:
                        Obs.obs_data_set_int(settings, name, number);
                        break;
                    case bool flag:
                        Obs.obs_data_set_bool(settings, name, flag);
                        break;
                    default:
                        throw new ArgumentException($"Unsupported setting type for {name}.", nameof(values));
                }
            }

            return audio
                ? Obs.obs_audio_encoder_create(id, encoderName, settings, (nuint)mixIndex, 0)
                : Obs.obs_video_encoder_create(id, encoderName, settings, 0);
        }
        finally
        {
            Obs.obs_data_release(settings);
        }
    }

    private void Release()
    {
        if (_output != 0)
        {
            if (_connected)
            {
                var handler = Obs.obs_output_get_signal_handler(_output);
                foreach (var (signal, callback) in s_signals)
                {
                    Obs.signal_handler_disconnect(handler, signal, (delegate* unmanaged<nint, nint, void>)callback, GCHandle.ToIntPtr(_self));
                }

                _connected = false;
            }

            Obs.obs_output_release(_output);
            _output = 0;
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }

        if (_service != 0)
        {
            Obs.obs_service_release(_service);
            _service = 0;
        }

        if (_videoEncoder != 0)
        {
            Obs.obs_encoder_release(_videoEncoder);
            _videoEncoder = 0;
        }

        if (_audioEncoder != 0)
        {
            Obs.obs_encoder_release(_audioEncoder);
            _audioEncoder = 0;
        }
    }

    private void Raise(StreamOutputEvent e)
    {
        _history.Enqueue(e);
        EngineLog.Current.Write(
            e.Kind == StreamOutputEventKind.Stopped && e.Code != ObsConst.OutputSuccess ? EngineLogLevel.Warning : EngineLogLevel.Info,
            Category,
            e.Kind == StreamOutputEventKind.Stopped ? $"{_label} stopped: {DescribeStopCode(e.Code)}{(string.IsNullOrWhiteSpace(e.Error) ? string.Empty : " (" + e.Error + ")")}" : $"{_label} {e.Kind}.");
        Changed?.Invoke(e);
    }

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

    private static StreamOutput? From(nint data) => data == 0 ? null : GCHandle.FromIntPtr(data).Target as StreamOutput;

    [UnmanagedCallersOnly]
    private static void OnStart(nint data, nint calldata)
    {
        try
        {
            From(data)?.Raise(new StreamOutputEvent(StreamOutputEventKind.Started));
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Start signal failed.", ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnStop(nint data, nint calldata)
    {
        try
        {
            nint error = 0;
            Obs.calldata_get_string(calldata, "last_error", &error);
            From(data)?.Raise(new StreamOutputEvent(StreamOutputEventKind.Stopped, (int)Obs.CalldataInt(calldata, "code"), Utf8.ReadOrNull(error)));
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Stop signal failed.", ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnReconnect(nint data, nint calldata)
    {
        try
        {
            From(data)?.Raise(new StreamOutputEvent(StreamOutputEventKind.Reconnecting));
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Reconnect signal failed.", ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnReconnectSuccess(nint data, nint calldata)
    {
        try
        {
            From(data)?.Raise(new StreamOutputEvent(StreamOutputEventKind.Reconnected));
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Reconnected signal failed.", ex);
        }
    }
}
