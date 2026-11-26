using System.Diagnostics;
using StreamStudio.Engine.Contracts.Preview;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

internal readonly record struct PreviewStats(
    long FramesWritten,
    long MapFailures,
    double AverageCostMs,
    double MaxCostMs,
    int Width,
    int Height,
    bool Paused);

/// <summary>
/// The live preview. After libobs draws each frame of the main canvas, this draws it again into a small RGBA
/// render target (at most the buffer's capacity, normally 960x540), copies that to the CPU one preview frame
/// later (so libobs's graphics thread never waits for the GPU) and publishes it in the shared preview buffer at
/// about 30 frames per second. It only reads what libobs already rendered, so it can't change the stream.
/// </summary>
internal sealed class PreviewRenderer : MainRenderedHook, IDisposable
{
    private const string Category = "preview";
    private const int SurfaceCount = 2;

    private readonly PreviewBufferWriter _writer;
    private readonly float _baseWidth;
    private readonly float _baseHeight;
    private readonly StagingRing _ring;
    private readonly Lock _sourceLock = new();
    private nint _source;
    private bool _failed;
    private volatile bool _paused;

    private long _costTicks;
    private long _costSamples;
    private long _maxCostTicks;

    public PreviewRenderer(PreviewBufferWriter writer, ObsVideoInfo video, double targetFps = 30)
        : base(Category, "A preview frame failed.")
    {
        ArgumentNullException.ThrowIfNull(writer);
        _writer = writer;
        _baseWidth = video.BaseWidth;
        _baseHeight = video.BaseHeight;
        (Width, Height) = PreviewBufferLayout.FitWithin((int)video.BaseWidth, (int)video.BaseHeight, writer.CapacityWidth, writer.CapacityHeight);
        Divisor = FrameDivisor(video.FpsNum, video.FpsDen, targetFps);
        _ring = new StagingRing(GsColorFormat.Rgba, SurfaceCount);
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Publish every Nth frame of the canvas (1 at 30 fps, 2 at 60 fps).</summary>
    public int Divisor { get; }

    /// <summary>While paused (no preview on screen) nothing is drawn or copied.</summary>
    public bool Paused
    {
        get => _paused;
        set => _paused = value;
    }

    /// <summary>How many canvas frames to skip between preview frames to get close to <paramref name="targetFps"/>.</summary>
    internal static int FrameDivisor(uint fpsNumerator, uint fpsDenominator, double targetFps)
    {
        if (fpsNumerator == 0 || fpsDenominator == 0 || targetFps <= 0)
        {
            return 1;
        }

        return Math.Max(1, (int)Math.Round((double)fpsNumerator / fpsDenominator / targetFps, MidpointRounding.AwayFromZero));
    }

    public void Start()
    {
        if (Attach())
        {
            EngineLog.Current.Info(Category, $"Preview started at {Width}x{Height}, every {Divisor} canvas frame(s).");
        }
    }

    /// <summary>
    /// Shows <paramref name="source"/> (a scene that isn't live, for "preview before viewers see it") instead of the
    /// live picture, or the live picture again when it's 0. The renderer keeps its own reference and keeps the source
    /// showing while it's drawn. Never call this on libobs's graphics thread.
    /// </summary>
    public void SetSource(nint source)
    {
        if (source != 0)
        {
            source = Obs.obs_source_get_ref(source);
            if (source != 0)
            {
                Obs.obs_source_inc_showing(source);
            }
        }

        nint previous;
        lock (_sourceLock)
        {
            previous = _source;
            _source = source;
        }

        StopShowing(previous);
    }

    public PreviewStats GetStats()
    {
        var samples = Interlocked.Read(ref _costSamples);
        var ticks = Interlocked.Read(ref _costTicks);
        return new PreviewStats(
            _ring.FramesWritten,
            _ring.MapFailures,
            samples == 0 ? 0 : ticks * 1000.0 / Stopwatch.Frequency / samples,
            Interlocked.Read(ref _maxCostTicks) * 1000.0 / Stopwatch.Frequency,
            Width,
            Height,
            _paused);
    }

    /// <summary>Must run before libobs shuts down.</summary>
    public void Dispose()
    {
        Detach();
        _ring.Dispose();
        nint source;
        lock (_sourceLock)
        {
            source = _source;
            _source = 0;
        }

        StopShowing(source);
        _writer.SetActive(false);
    }

    protected override void Render()
    {
        if (_failed)
        {
            return;
        }

        if (_paused)
        {
            if (_ring.Published)
            {
                _ring.Unpublish(_writer);
            }

            return;
        }

        if (MainFrame(Divisor) == 0)
        {
            return;
        }

        var started = Stopwatch.GetTimestamp();
        if (!_ring.Prepare(Width, Height))
        {
            _failed = true;
            EngineLog.Current.Error(Category, "The preview couldn't create its graphics resources; the preview is off.");
            return;
        }

        if (_ring.Begin(_baseWidth, _baseHeight))
        {
            lock (_sourceLock)
            {
                if (_source != 0)
                {
                    Obs.obs_source_video_render(_source);
                }
                else
                {
                    Obs.obs_render_main_texture_src_color_only();
                }
            }

            _ring.End();
        }

        _ring.Publish(_writer);
        var cost = Stopwatch.GetTimestamp() - started;
        Interlocked.Add(ref _costTicks, cost);
        Interlocked.Increment(ref _costSamples);
        if (cost > Interlocked.Read(ref _maxCostTicks))
        {
            Interlocked.Exchange(ref _maxCostTicks, cost);
        }
    }
}
