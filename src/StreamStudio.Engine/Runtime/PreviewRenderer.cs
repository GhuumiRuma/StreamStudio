using System.Diagnostics;
using System.Runtime.InteropServices;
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
internal sealed unsafe class PreviewRenderer : IDisposable
{
    private const string Category = "preview";
    private const int SurfaceCount = 2;

    private readonly PreviewBufferWriter _writer;
    private readonly float _baseWidth;
    private readonly float _baseHeight;
    private readonly nint[] _surfaces = new nint[SurfaceCount];
    private readonly bool[] _staged = new bool[SurfaceCount];
    private readonly float* _clearColor;
    private readonly Lock _sourceLock = new();
    private nint _source;
    private GCHandle _self;
    private nint _texrender;
    private bool _attached;
    private bool _failed;
    private bool _published;
    private int _next;
    private long _frame;
    private volatile bool _paused;

    private long _framesWritten;
    private long _mapFailures;
    private long _costTicks;
    private long _costSamples;
    private long _maxCostTicks;

    public PreviewRenderer(PreviewBufferWriter writer, ObsVideoInfo video, double targetFps = 30)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _writer = writer;
        _baseWidth = video.BaseWidth;
        _baseHeight = video.BaseHeight;
        (Width, Height) = PreviewBufferLayout.FitWithin((int)video.BaseWidth, (int)video.BaseHeight, writer.CapacityWidth, writer.CapacityHeight);
        Divisor = FrameDivisor(video.FpsNum, video.FpsDen, targetFps);

        _clearColor = (float*)NativeMemory.AlignedAlloc(16, 16);
        _clearColor[0] = 0f;
        _clearColor[1] = 0f;
        _clearColor[2] = 0f;
        _clearColor[3] = 1f;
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
        if (_attached)
        {
            return;
        }

        _self = GCHandle.Alloc(this);
        Obs.obs_add_main_rendered_callback(&OnRendered, GCHandle.ToIntPtr(_self));
        _attached = true;
        EngineLog.Current.Info(Category, $"Preview started at {Width}x{Height}, every {Divisor} canvas frame(s).");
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

        ReleaseSource(previous);
    }

    private static void ReleaseSource(nint source)
    {
        if (source != 0)
        {
            Obs.obs_source_dec_showing(source);
            Obs.obs_source_release(source);
        }
    }

    public PreviewStats GetStats()
    {
        var samples = Interlocked.Read(ref _costSamples);
        var ticks = Interlocked.Read(ref _costTicks);
        return new PreviewStats(
            Interlocked.Read(ref _framesWritten),
            Interlocked.Read(ref _mapFailures),
            samples == 0 ? 0 : ticks * 1000.0 / Stopwatch.Frequency / samples,
            Interlocked.Read(ref _maxCostTicks) * 1000.0 / Stopwatch.Frequency,
            Width,
            Height,
            _paused);
    }

    /// <summary>Must run before libobs shuts down.</summary>
    public void Dispose()
    {
        if (_attached)
        {
            // Waits for a callback that is running right now (libobs holds the same lock while calling it).
            Obs.obs_remove_main_rendered_callback(&OnRendered, GCHandle.ToIntPtr(_self));
            _attached = false;
        }

        if (_texrender != 0 || Array.Exists(_surfaces, s => s != 0))
        {
            Obs.obs_enter_graphics();
            try
            {
                DestroyResources();
            }
            finally
            {
                Obs.obs_leave_graphics();
            }
        }

        nint source;
        lock (_sourceLock)
        {
            source = _source;
            _source = 0;
        }

        ReleaseSource(source);
        _writer.SetActive(false);
        if (_self.IsAllocated)
        {
            _self.Free();
        }

        if (_clearColor != null)
        {
            NativeMemory.AlignedFree(_clearColor);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnRendered(nint param)
    {
        try
        {
            if (GCHandle.FromIntPtr(param).Target is PreviewRenderer renderer)
            {
                renderer.Render();
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "A preview frame failed.", ex);
        }
    }

    /// <summary>Runs on libobs's graphics thread, inside the graphics context, once per mix per frame.</summary>
    private void Render()
    {
        if (_failed)
        {
            return;
        }

        if (_paused)
        {
            if (_published)
            {
                _published = false;
                _writer.SetActive(false);
                Array.Clear(_staged);
            }

            return;
        }

        // Only react to the main canvas (other mixes exist when an encoder scales the picture).
        var main = Obs.obs_get_main_texture();
        if (main == 0 || Obs.gs_get_render_target() != main)
        {
            return;
        }

        if (_frame++ % Divisor != 0)
        {
            return;
        }

        var started = Stopwatch.GetTimestamp();
        if (_texrender == 0 && !CreateResources())
        {
            _failed = true;
            EngineLog.Current.Error(Category, "The preview couldn't create its graphics resources; the preview is off.");
            DestroyResources();
            return;
        }

        var current = _next;
        _next = (current + 1) % SurfaceCount;

        Obs.gs_texrender_reset(_texrender);
        if (Obs.gs_texrender_begin_with_color_space(_texrender, (uint)Width, (uint)Height, GsColorSpace.Srgb))
        {
            Obs.gs_clear(ObsConst.GsClearColor, _clearColor, 0f, 0);
            Obs.gs_ortho(0f, _baseWidth, 0f, _baseHeight, -100f, 100f);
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

            Obs.gs_texrender_end(_texrender);
            Obs.gs_stage_texture(_surfaces[current], Obs.gs_texrender_get_texture(_texrender));
            _staged[current] = true;
        }

        // The surface staged one preview frame ago: the GPU has finished with it, so mapping doesn't stall.
        var ready = _next;
        if (_staged[ready])
        {
            _staged[ready] = false;
            byte* data;
            uint linesize;
            if (Obs.gs_stagesurface_map(_surfaces[ready], &data, &linesize))
            {
                try
                {
                    _writer.WriteFrame(data, (int)linesize, Width, Height, PreviewClock.NowMs());
                }
                finally
                {
                    Obs.gs_stagesurface_unmap(_surfaces[ready]);
                }

                Interlocked.Increment(ref _framesWritten);
                if (!_published)
                {
                    _published = true;
                    _writer.SetActive(true);
                }
            }
            else
            {
                Interlocked.Increment(ref _mapFailures);
            }
        }

        var cost = Stopwatch.GetTimestamp() - started;
        Interlocked.Add(ref _costTicks, cost);
        Interlocked.Increment(ref _costSamples);
        if (cost > Interlocked.Read(ref _maxCostTicks))
        {
            Interlocked.Exchange(ref _maxCostTicks, cost);
        }
    }

    private bool CreateResources()
    {
        _texrender = Obs.gs_texrender_create(GsColorFormat.Rgba, GsZStencilFormat.None);
        for (var i = 0; i < SurfaceCount; i++)
        {
            _surfaces[i] = Obs.gs_stagesurface_create((uint)Width, (uint)Height, GsColorFormat.Rgba);
        }

        return _texrender != 0 && Array.TrueForAll(_surfaces, s => s != 0);
    }

    private void DestroyResources()
    {
        if (_texrender != 0)
        {
            Obs.gs_texrender_destroy(_texrender);
            _texrender = 0;
        }

        for (var i = 0; i < SurfaceCount; i++)
        {
            if (_surfaces[i] != 0)
            {
                Obs.gs_stagesurface_destroy(_surfaces[i]);
                _surfaces[i] = 0;
            }

            _staged[i] = false;
        }
    }
}
