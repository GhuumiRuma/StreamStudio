using System.Diagnostics;
using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// A recording to a local MP4 for editing later: a quality-based video encoder (NVENC or x264), the full sound on the
/// first audio track and, when asked, a voice-only track made from the chosen microphones (libobs mix
/// <see cref="VoiceMixIndex"/>). The file is fragmented, so a crash keeps everything recorded so far. Create, start,
/// pause and stop on the dispatcher thread. <see cref="Changed"/> is raised on libobs threads and must not block.
/// </summary>
internal sealed unsafe class RecordOutput : IDisposable
{
    /// <summary>libobs mix 6: OBS Studio's last track, the least likely to be used by an imported setup.</summary>
    public const int VoiceMixIndex = 5;
    public const uint VoiceMixBit = 1u << VoiceMixIndex;
    private const string Category = "record";

    private static readonly (string Signal, nint Callback)[] s_signals =
    [
        ("start", (nint)(delegate* unmanaged<nint, nint, void>)&OnStart),
        ("stop", (nint)(delegate* unmanaged<nint, nint, void>)&OnStop),
    ];

    private readonly Stopwatch _recorded = new();
    private GCHandle _self;
    private nint _output;
    private nint _videoEncoder;
    private nint _audioEncoder;
    private nint _voiceEncoder;
    private bool _connected;

    public event Action<StreamOutputEvent>? Changed;

    public bool HasVoiceTrack => _voiceEncoder != 0;

    public bool IsPaused => _output != 0 && Obs.obs_output_paused(_output);

    /// <summary>How long the file is so far: time spent recording, not counting pauses.</summary>
    public TimeSpan Recorded => _recorded.Elapsed;

    public ulong TotalBytes => _output == 0 ? 0 : Obs.obs_output_get_total_bytes(_output);

    /// <summary>Settings for recordings that will be edited: constant quality rather than a streaming bitrate.</summary>
    internal static IReadOnlyList<(string Name, object Value)> VideoEncoderSettings(string encoderId)
    {
        if (encoderId == StreamOutput.NvencEncoderId)
        {
            return
            [
                ("rate_control", "CQP"),
                ("cqp", 20L),
                ("keyint_sec", 2L),
                ("preset", "p5"),
                ("tune", "hq"),
                ("multipass", "qres"),
                ("profile", "high"),
                ("bf", 2L),
                ("device", -1L),
            ];
        }

        return
        [
            ("rate_control", "CRF"),
            ("crf", 20L),
            ("keyint_sec", 2L),
            ("preset", "veryfast"),
            ("profile", "high"),
            ("tune", string.Empty),
        ];
    }

    /// <summary>
    /// Puts the chosen microphones (by name) on the voice mix and takes everything else off it. Returns how many
    /// sources are on it now; no voice track is recorded when that's none.
    /// </summary>
    public static int AssignVoiceSources(IReadOnlySet<string> voiceSources, IEnumerable<(string Name, uint Flags, uint Mixers, Action<uint> SetMixers)> sources)
    {
        var count = 0;
        foreach (var (name, flags, mixers, setMixers) in sources)
        {
            if ((flags & ObsConst.SourceAudio) == 0) continue;
            var voice = voiceSources.Contains(name);
            var next = voice ? mixers | VoiceMixBit : mixers & ~VoiceMixBit;
            if (next != mixers) setMixers(next);
            if (voice) count++;
        }

        return count;
    }

    public bool Start(string path, VideoEncoderChoice encoder, IReadOnlySet<string> encoderTypes, int audioBitrateKbps, bool voiceTrack, out string? error)
    {
        if (_output != 0) throw new InvalidOperationException("This recording was already started.");
        error = null;
        var videoEncoderId = StreamOutput.PickVideoEncoder(encoderTypes, encoder);
        _videoEncoder = StreamOutput.CreateEncoder(videoEncoderId, VideoEncoderSettings(videoEncoderId), "Stream Studio recording video", audio: false);
        if (_videoEncoder == 0 && videoEncoderId == StreamOutput.NvencEncoderId)
        {
            EngineLog.Current.Warn(Category, "NVENC could not be created for the recording; using x264.");
            videoEncoderId = StreamOutput.X264EncoderId;
            _videoEncoder = StreamOutput.CreateEncoder(videoEncoderId, VideoEncoderSettings(videoEncoderId), "Stream Studio recording video", audio: false);
        }

        _audioEncoder = StreamOutput.CreateEncoder(StreamOutput.AacEncoderId, [("bitrate", (long)audioBitrateKbps)], "Stream Studio recording sound", audio: true);
        if (voiceTrack)
        {
            _voiceEncoder = StreamOutput.CreateEncoder(StreamOutput.AacEncoderId, [("bitrate", (long)audioBitrateKbps)], "Stream Studio recording voice", audio: true, mixIndex: VoiceMixIndex);
            if (_voiceEncoder == 0) EngineLog.Current.Warn(Category, "The voice track couldn't be created; recording without it.");
        }

        if (_videoEncoder == 0 || _audioEncoder == 0)
        {
            error = _videoEncoder == 0 ? "The video encoder couldn't be created." : "The audio encoder couldn't be created.";
            Release();
            return false;
        }

        Obs.obs_encoder_set_video(_videoEncoder, Obs.obs_get_video());
        Obs.obs_encoder_set_audio(_audioEncoder, Obs.obs_get_audio());
        if (_voiceEncoder != 0) Obs.obs_encoder_set_audio(_voiceEncoder, Obs.obs_get_audio());

        var settings = Obs.obs_data_create();
        try
        {
            Obs.obs_data_set_string(settings, "path", path);
            Obs.obs_data_set_string(settings, "muxer_settings", "movflags=frag_keyframe+empty_moov+default_base_moof");
            _output = Obs.obs_output_create("ffmpeg_muxer", "Stream Studio recording", settings, 0);
        }
        finally
        {
            Obs.obs_data_release(settings);
        }

        if (_output == 0)
        {
            error = "The recording couldn't be created.";
            Release();
            return false;
        }

        Obs.obs_output_set_video_encoder(_output, _videoEncoder);
        Obs.obs_output_set_audio_encoder(_output, _audioEncoder, 0);
        if (_voiceEncoder != 0) Obs.obs_output_set_audio_encoder(_output, _voiceEncoder, 1);

        _self = GCHandle.Alloc(this);
        var handler = Obs.obs_output_get_signal_handler(_output);
        foreach (var (signal, callback) in s_signals)
        {
            Obs.signal_handler_connect(handler, signal, (delegate* unmanaged<nint, nint, void>)callback, GCHandle.ToIntPtr(_self));
        }

        _connected = true;
        EngineLog.Current.Info(Category, $"Recording with {videoEncoderId}{(_voiceEncoder != 0 ? " and a voice track" : string.Empty)}.");
        if (!Obs.obs_output_start(_output))
        {
            var lastError = Utf8.ReadOrNull(Obs.obs_output_get_last_error(_output));
            error = string.IsNullOrWhiteSpace(lastError) ? "The recording couldn't start." : lastError;
            EngineLog.Current.Warn(Category, $"The recording couldn't start: {error}");
            Release();
            return false;
        }

        return true;
    }

    /// <summary>Pauses or resumes; false when libobs refused (it isn't running, or is already in that state).</summary>
    public bool SetPaused(bool paused)
    {
        if (_output == 0 || !Obs.obs_output_active(_output) || IsPaused == paused) return false;
        if (!Obs.obs_output_pause(_output, paused)) return false;
        if (paused) _recorded.Stop();
        else _recorded.Start();
        return true;
    }

    public void Stop(bool force = false)
    {
        if (_output == 0) return;
        _recorded.Stop();
        if (force) Obs.obs_output_force_stop(_output);
        else Obs.obs_output_stop(_output);
    }

    public void Dispose() => Release();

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

        if (_self.IsAllocated) _self.Free();
        if (_videoEncoder != 0) Obs.obs_encoder_release(_videoEncoder);
        _videoEncoder = 0;
        if (_audioEncoder != 0) Obs.obs_encoder_release(_audioEncoder);
        _audioEncoder = 0;
        if (_voiceEncoder != 0) Obs.obs_encoder_release(_voiceEncoder);
        _voiceEncoder = 0;
    }

    private void Raise(StreamOutputEvent e)
    {
        if (e.Kind == StreamOutputEventKind.Started) _recorded.Start();
        else if (e.Kind == StreamOutputEventKind.Stopped) _recorded.Stop();
        EngineLog.Current.Write(e.Kind == StreamOutputEventKind.Stopped && e.Code != ObsConst.OutputSuccess ? EngineLogLevel.Warning : EngineLogLevel.Info,
            Category, e.Kind == StreamOutputEventKind.Stopped ? $"Recording stopped: {StreamOutput.DescribeStopCode(e.Code)}" : "Recording started.");
        Changed?.Invoke(e);
    }

    private static RecordOutput? From(nint data) => data == 0 ? null : GCHandle.FromIntPtr(data).Target as RecordOutput;

    [UnmanagedCallersOnly]
    private static void OnStart(nint data, nint calldata)
    {
        try { From(data)?.Raise(new StreamOutputEvent(StreamOutputEventKind.Started)); }
        catch (Exception ex) { EngineLog.Current.Error(Category, "Start signal failed.", ex); }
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
        catch (Exception ex) { EngineLog.Current.Error(Category, "Stop signal failed.", ex); }
    }
}
