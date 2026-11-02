using System.Globalization;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>What TikTok's own stream sends: its size, bitrate, frame rate and encoder. Never prints the key.</summary>
/// <param name="MaxFps">The most frames a second it sends, or 0 for every frame of the normal picture.</param>
/// <param name="Encoder">
/// <see cref="VideoEncoderChoice.Auto"/> is the graphics card's encoder when there is one (and then never x264 in its
/// place, which would load the processor), otherwise x264.
/// </param>
internal sealed record VerticalStreamPlan(string Key, int Width, int Height, int VideoBitrateKbps, int MaxFps = 0, VideoEncoderChoice Encoder = VideoEncoderChoice.Auto)
{
    /// <summary>
    /// How many of the normal picture's frames make one of TikTok's: 1 sends every frame, 2 every other one, so 60 fps
    /// (or 59.94) becomes 30 when the most is 30.
    /// </summary>
    public uint DivisorFor(uint fpsNumerator, uint fpsDenominator)
    {
        if (MaxFps <= 0 || fpsNumerator == 0 || fpsDenominator == 0)
        {
            return 1;
        }

        var fps = (double)fpsNumerator / fpsDenominator;
        return (uint)Math.Clamp(Math.Ceiling(fps / MaxFps - 0.01), 1, 10);
    }

    /// <summary>The encoder to ask for, given the encoders the loaded plugins registered.</summary>
    public VideoEncoderChoice EncoderFor(IReadOnlySet<string> encoderTypes) => Encoder switch
    {
        VideoEncoderChoice.Auto => encoderTypes.Contains(StreamOutput.NvencEncoderId) ? VideoEncoderChoice.Nvenc : VideoEncoderChoice.X264,
        var chosen => chosen,
    };

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{Width}x{Height}, {VideoBitrateKbps} kbps, {(MaxFps > 0 ? $"up to {MaxFps} fps" : "every frame")}, {Encoder} encoder");
}

/// <summary>
/// TikTok's own stream: a private 1080x1920 canvas showing the TikTok picture of the scene on the air (through its own
/// fade, so scene changes look the way they do on Twitch), encoded once and sent to the relay. It shares the normal
/// stream's sound encoder, so it adds one video encoder and nothing else: the relay forwards it as it is instead of
/// cropping and encoding the normal picture again. Use on the dispatcher thread; <see cref="Changed"/> is raised on
/// libobs threads.
/// </summary>
internal sealed unsafe class VerticalOutput : IDisposable
{
    public const string Name = "Stream Studio TikTok";

    private nint _canvas;
    private nint _transition;
    private StreamOutput? _output;

    public event Action<StreamOutputEvent>? Changed;

    public bool IsActive => _output?.IsActive == true;

    public StreamOutputStats GetStats() => _output?.GetStats() ?? default;

    /// <summary>
    /// Makes the canvas, shows <paramref name="picture"/> on it and starts streaming next to <paramref name="main"/>,
    /// with the same kind of video encoder. Returns false with a reason when it couldn't, leaving nothing behind.
    /// </summary>
    public bool Start(VerticalStreamPlan plan, string server, StreamOutput main, nint picture, IReadOnlySet<string> encoderTypes, out string? error)
    {
        if (_output is not null || _canvas != 0)
        {
            throw new InvalidOperationException("TikTok's stream was already started.");
        }

        ObsVideoInfo info;
        if (!Obs.obs_get_video_info(&info))
        {
            error = "The video engine isn't running.";
            return false;
        }

        var divisor = plan.DivisorFor(info.FpsNum, info.FpsDen);

        // Same frame rate, colours and scaling as the normal picture; TikTok's size.
        info.BaseWidth = VerticalPicture.Width;
        info.BaseHeight = VerticalPicture.Height;
        info.OutputWidth = (uint)plan.Width;
        info.OutputHeight = (uint)plan.Height;
        _canvas = Obs.obs_canvas_create_private(Name, &info, ObsCanvasFlags.Ephemeral);
        var video = _canvas == 0 ? 0 : Obs.obs_canvas_get_video(_canvas);
        _transition = Obs.obs_source_create_private("fade_transition", Name + " fade", 0);
        if (video == 0 || _transition == 0)
        {
            error = video == 0 ? "TikTok's picture couldn't be made." : "TikTok's fade couldn't be made.";
            Release();
            return false;
        }

        Obs.obs_transition_set_size(_transition, VerticalPicture.Width, VerticalPicture.Height);
        Obs.obs_transition_set(_transition, picture);
        Obs.obs_canvas_set_channel(_canvas, 0, _transition);

        // The encoder the relay's crop would use: the graphics card's when there is one, whatever Twitch uses.
        var encoder = plan.EncoderFor(encoderTypes);
        var output = new StreamOutput();
        output.Changed += e => Changed?.Invoke(e);
        _output = output;
        if (!output.Start(new StreamOutputOptions(server, plan.Key, encoder, plan.VideoBitrateKbps), encoderTypes, out error,
            new StreamOutputSource(video, main.AudioEncoder, divisor, Name)))
        {
            Release();
            return false;
        }

        return true;
    }

    /// <summary>Shows another scene's TikTok picture, at once or fading over <paramref name="durationMs"/> like Twitch.</summary>
    public void Show(nint picture, bool instant, int durationMs)
    {
        if (_transition == 0)
        {
            return;
        }

        if (instant || durationMs <= 0 || picture == 0)
        {
            Obs.obs_transition_set(_transition, picture);
        }
        else
        {
            Obs.obs_transition_start(_transition, ObsTransitionMode.Auto, (uint)durationMs, picture);
        }
    }

    /// <summary>Ends the stream at once and lets go of everything.</summary>
    public void Dispose() => Release();

    private void Release()
    {
        // The output and its encoders go first: the canvas' video goes away with the canvas.
        _output?.Dispose();
        _output = null;
        if (_canvas != 0)
        {
            Obs.obs_canvas_set_channel(_canvas, 0, 0);
            Obs.obs_canvas_release(_canvas);
            _canvas = 0;
        }

        if (_transition != 0)
        {
            Obs.obs_transition_set(_transition, 0);
            Obs.obs_source_release(_transition);
            _transition = 0;
        }
    }
}
