using System.Diagnostics;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// A recording to a local MP4 for editing later: a quality-based video encoder (NVENC or x264), the full sound on the
/// first audio track and, when asked, a voice-only track made from the chosen microphones (libobs mix
/// <see cref="VoiceMixIndex"/>). The file is fragmented, so a crash keeps everything recorded so far. Create, start,
/// pause and stop on the dispatcher thread.
/// </summary>
internal sealed class RecordOutput() : ObsOutputBase("record", reconnects: false)
{
    /// <summary>libobs mix 6: OBS Studio's last track, the least likely to be used by an imported setup.</summary>
    public const int VoiceMixIndex = 5;
    public const uint VoiceMixBit = 1u << VoiceMixIndex;

    private readonly Stopwatch _recorded = new();

    public bool HasVoiceTrack => Encoders.SecondAudio != 0;

    public bool IsPaused => Output != 0 && Obs.obs_output_paused(Output);

    /// <summary>How long the file is so far: time spent recording, not counting pauses.</summary>
    public TimeSpan Recorded => _recorded.Elapsed;

    public ulong TotalBytes => Output == 0 ? 0 : Obs.obs_output_get_total_bytes(Output);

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
        if (Output != 0) throw new InvalidOperationException("This recording was already started.");
        var videoEncoderId = Encoders.MakeVideo(StreamOutput.PickVideoEncoder(encoderTypes, encoder), VideoEncoderSettings, "Stream Studio recording video",
            "NVENC could not be created for the recording; using x264.");
        Encoders.Audio = EncoderSet.MakeAudio(audioBitrateKbps, "Stream Studio recording sound");
        if (voiceTrack)
        {
            Encoders.SecondAudio = EncoderSet.MakeAudio(audioBitrateKbps, "Stream Studio recording voice", VoiceMixIndex);
            if (!HasVoiceTrack) EngineLog.Current.Warn(Category, "The voice track couldn't be created; recording without it.");
        }

        if (Encoders.Missing is { } missing) return Fail(missing, out error);
        Obs.obs_encoder_set_video(Encoders.Video, Obs.obs_get_video());
        Obs.obs_encoder_set_audio(Encoders.Audio, Obs.obs_get_audio());
        if (HasVoiceTrack) Obs.obs_encoder_set_audio(Encoders.SecondAudio, Obs.obs_get_audio());

        using (var settings = new DataRef(Obs.obs_data_create()))
        {
            Obs.obs_data_set_string(settings, "path", path);
            Obs.obs_data_set_string(settings, "muxer_settings", "movflags=frag_keyframe+empty_moov+default_base_moof");
            Output = Obs.obs_output_create("ffmpeg_muxer", "Stream Studio recording", settings, 0);
        }

        if (Output == 0) return Fail("The recording couldn't be created.", out error);
        Obs.obs_output_set_video_encoder(Output, Encoders.Video);
        Obs.obs_output_set_audio_encoder(Output, Encoders.Audio, 0);
        if (HasVoiceTrack) Obs.obs_output_set_audio_encoder(Output, Encoders.SecondAudio, 1);
        ConnectSignals();
        EngineLog.Current.Info(Category, $"Recording with {videoEncoderId}{(HasVoiceTrack ? " and a voice track" : string.Empty)}.");
        return StartOutput("recording", out error);
    }

    /// <summary>Pauses or resumes; false when libobs refused (it isn't running, or is already in that state).</summary>
    public bool SetPaused(bool paused)
    {
        if (!IsActive || IsPaused == paused) return false;
        if (!Obs.obs_output_pause(Output, paused)) return false;
        if (paused) _recorded.Stop();
        else _recorded.Start();
        return true;
    }

    public override void Stop(bool force = false)
    {
        if (Output != 0) _recorded.Stop();
        base.Stop(force);
    }

    protected override void Track(StreamOutputEvent e)
    {
        if (e.Kind == StreamOutputEventKind.Started) _recorded.Start();
        else if (e.Kind == StreamOutputEventKind.Stopped) _recorded.Stop();
    }

    protected override string Describe(StreamOutputEvent e) =>
        e.Kind == StreamOutputEventKind.Stopped ? $"Recording stopped: {StreamOutput.DescribeStopCode(e.Code)}" : "Recording started.";
}
