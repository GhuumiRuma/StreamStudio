using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// An output's encoders: one for the picture and one or two for the sound, let go of in that order. Use on the
/// dispatcher thread.
/// </summary>
internal sealed class EncoderSet(string category)
{
    public nint Video { get; private set; }

    public nint Audio { get; set; }

    /// <summary>A second sound track (the recording's voice track), or 0.</summary>
    public nint SecondAudio { get; set; }

    /// <summary>What wasn't made, in plain words, or null when the picture's and the sound's encoders were.</summary>
    public string? Missing => Video == 0 ? "The video encoder couldn't be created." : Audio == 0 ? "The audio encoder couldn't be created." : null;

    /// <summary>
    /// Makes the picture's encoder and says which it is. When NVENC can't be made and there's a
    /// <paramref name="fallbackWarning"/>, that goes in the log and x264 is made instead.
    /// </summary>
    public string MakeVideo(string id, Func<string, IReadOnlyList<(string Name, object Value)>> settings, string name, string? fallbackWarning)
    {
        Video = Make(id, settings(id), name, audio: false);
        if (Video == 0 && id == StreamOutput.NvencEncoderId && fallbackWarning is not null)
        {
            EngineLog.Current.Warn(category, fallbackWarning);
            id = StreamOutput.X264EncoderId;
            Video = Make(id, settings(id), name, audio: false);
        }

        return id;
    }

    /// <summary>A new AAC encoder for libobs mix <paramref name="mixIndex"/>, or 0 when it couldn't be made.</summary>
    public static nint MakeAudio(int bitrateKbps, string name, int mixIndex = 0) =>
        Make(StreamOutput.AacEncoderId, [("bitrate", (long)bitrateKbps)], name, audio: true, mixIndex);

    public void Release()
    {
        Video = Release(Video);
        Audio = Release(Audio);
        SecondAudio = Release(SecondAudio);
    }

    private static nint Release(nint encoder)
    {
        if (encoder != 0)
        {
            Obs.obs_encoder_release(encoder);
        }

        return 0;
    }

    private static nint Make(string id, IReadOnlyList<(string Name, object Value)> values, string name, bool audio, int mixIndex = 0)
    {
        using var settings = new DataRef(Obs.obs_data_create());
        foreach (var (key, value) in values)
        {
            switch (value)
            {
                case string text:
                    Obs.obs_data_set_string(settings, key, text);
                    break;
                case long number:
                    Obs.obs_data_set_int(settings, key, number);
                    break;
                case bool flag:
                    Obs.obs_data_set_bool(settings, key, flag);
                    break;
                default:
                    throw new ArgumentException($"Unsupported setting type for {key}.", nameof(values));
            }
        }

        return audio
            ? Obs.obs_audio_encoder_create(id, name, settings, (nuint)mixIndex, 0)
            : Obs.obs_video_encoder_create(id, name, settings, 0);
    }
}
