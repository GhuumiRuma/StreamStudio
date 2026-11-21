using System.Runtime.InteropServices;
using StreamStudio.Engine.Contracts.Preview;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// The camera window's picture. After libobs draws each frame of the main canvas, this draws one source (her
/// camera, even when it isn't in the live scene) or the whole picture into a BGRA render target no bigger than the
/// window, copies that to the CPU one frame later (so libobs's graphics thread never waits for the GPU), publishes it
/// in shared memory about 30 times a second and signals the app. It only reads what libobs draws, so it can't change
/// the stream. Unlike the preview, it keeps working across a video reset: only how often it publishes changes.
/// </summary>
internal sealed unsafe class FrameFeedRenderer : IDisposable
{
    private const string Category = "camera-window";
    private const int SurfaceCount = 2;
    private const double TargetFps = 30;

    private readonly PreviewBufferWriter _writer;
    private readonly nint _signal;
    private readonly nint[] _surfaces = new nint[SurfaceCount];
    private readonly bool[] _staged = new bool[SurfaceCount];
    private readonly float* _clearColor;
    private readonly Lock _sourceLock = new();
    private nint _weakSource;
    private bool _program;
    private int _maxWidth;
    private int _maxHeight;
    private GCHandle _self;
    private nint _texrender;
    private int _width;
    private int _height;
    private bool _attached;
    private bool _failed;
    private bool _published;
    private int _next;
    private long _frame;
    private volatile int _divisor;
    private long _framesWritten;
    private long _mapFailures;

    /// <param name="writer">Where frames go; the caller keeps its memory mapped until this is disposed.</param>
    /// <param name="signal">An event set after each frame. The caller owns it.</param>
    public FrameFeedRenderer(PreviewBufferWriter writer, nint signal, ObsVideoInfo video)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _writer = writer;
        _signal = signal;
        _maxWidth = writer.CapacityWidth;
        _maxHeight = writer.CapacityHeight;
        _divisor = PreviewRenderer.FrameDivisor(video.FpsNum, video.FpsDen, TargetFps);

        _clearColor = (float*)NativeMemory.AlignedAlloc(16, 16);
        _clearColor[0] = 0f;
        _clearColor[1] = 0f;
        _clearColor[2] = 0f;
        _clearColor[3] = 1f;
    }

    /// <summary>Publish every Nth frame of the canvas (1 at 30 fps, 2 at 60 fps).</summary>
    public int Divisor => _divisor;

    public long FramesWritten => Interlocked.Read(ref _framesWritten);

    /// <summary>
    /// Raised once, on libobs's graphics thread, when it can't make its graphics resources and stops drawing for good
    /// (the window stays black). Handlers must return at once: libobs holds its locks while this runs.
    /// </summary>
    public event Action<FrameFeedRenderer>? Failed;

    /// <summary>
    /// The size of the picture it sends: the source's shape, as big as fits inside the window and the buffer, never
    /// bigger. A source smaller than the window is scaled up here, on the graphics card, so the window shows it pixel
    /// for pixel instead of stretching it itself. (0, 0) when there's nothing to send.
    /// </summary>
    internal static (int Width, int Height) OutputSize(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight, int capacityWidth, int capacityHeight)
    {
        var boxWidth = Math.Min(maxWidth, capacityWidth);
        var boxHeight = Math.Min(maxHeight, capacityHeight);
        if (sourceWidth <= 0 || sourceHeight <= 0 || boxWidth < 2 || boxHeight < 2)
        {
            return (0, 0);
        }

        // Whole numbers, rounded to the nearest pixel, so a 16:9 source fills a 16:9 window exactly.
        if ((long)boxWidth * sourceHeight <= (long)boxHeight * sourceWidth)
        {
            var height = ((long)boxWidth * sourceHeight * 2 + sourceWidth) / (2L * sourceWidth);
            return (boxWidth, (int)Math.Clamp(height, 2, boxHeight));
        }

        var width = ((long)boxHeight * sourceWidth * 2 + sourceHeight) / (2L * sourceHeight);
        return ((int)Math.Clamp(width, 2, boxWidth), boxHeight);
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
        EngineLog.Current.Info(Category, $"Camera window feed started, every {Divisor} canvas frame(s).");
    }

    /// <summary>After a video reset: the canvas's frame rate may have changed.</summary>
    public void UpdateVideo(ObsVideoInfo video) =>
        _divisor = PreviewRenderer.FrameDivisor(video.FpsNum, video.FpsDen, TargetFps);

    /// <summary>
    /// Shows <paramref name="source"/>, or the whole picture when <paramref name="program"/> is true, or nothing when
    /// neither. The source is kept showing (so a camera that isn't in the live scene still runs) until it's replaced,
    /// but only weakly held: removing it from its last scene still deletes it (and lets go of the camera), and the
    /// window goes black. <paramref name="maxWidth"/> and <paramref name="maxHeight"/> are the window's picture area:
    /// the picture is never sent bigger. Never call this on libobs's graphics thread.
    /// </summary>
    public void SetSource(nint source, bool program, int maxWidth, int maxHeight)
    {
        nint weak = 0;
        if (source != 0)
        {
            weak = Obs.obs_source_get_weak_source(source);
            if (weak != 0)
            {
                Obs.obs_source_inc_showing(source);
            }
        }

        nint previous;
        lock (_sourceLock)
        {
            previous = _weakSource;
            _weakSource = weak;
            _program = weak == 0 && program;
            _maxWidth = Math.Clamp(maxWidth, 2, _writer.CapacityWidth);
            _maxHeight = Math.Clamp(maxHeight, 2, _writer.CapacityHeight);
        }

        ReleaseSource(previous);
    }

    private static void ReleaseSource(nint weak)
    {
        if (weak == 0)
        {
            return;
        }

        // Gone already when it was deleted: there's nothing left to stop showing.
        var source = Obs.obs_weak_source_get_source(weak);
        if (source != 0)
        {
            Obs.obs_source_dec_showing(source);
            Obs.obs_source_release(source);
        }

        Obs.obs_weak_source_release(weak);
    }

    /// <summary>Must run before libobs shuts down.</summary>
    public void Dispose()
    {
        if (_attached)
        {
            // Waits for a callback that is running right now (libobs holds the same lock while calling it).
            Obs.obs_remove_main_rendered_callback(&OnRendered, GCHandle.ToIntPtr(_self));
            _attached = false;
            EngineLog.Current.Info(Category, $"Camera window feed stopped after {FramesWritten} frames ({Interlocked.Read(ref _mapFailures)} copies missed).");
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

        nint weak;
        lock (_sourceLock)
        {
            weak = _weakSource;
            _weakSource = 0;
            _program = false;
        }

        ReleaseSource(weak);
        _writer.SetActive(false);
        Signal();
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
            if (GCHandle.FromIntPtr(param).Target is FrameFeedRenderer renderer)
            {
                renderer.Render();
            }
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "A camera window frame failed.", ex);
        }
    }

    /// <summary>Runs on libobs's graphics thread, inside the graphics context, once per mix per frame.</summary>
    private void Render()
    {
        if (_failed)
        {
            return;
        }

        // Only react to the main canvas (other mixes exist when an encoder scales the picture).
        var main = Obs.obs_get_main_texture();
        if (main == 0 || Obs.gs_get_render_target() != main)
        {
            return;
        }

        if (_frame++ % _divisor != 0)
        {
            return;
        }

        lock (_sourceLock)
        {
            var source = _weakSource != 0 ? Obs.obs_weak_source_get_source(_weakSource) : 0;
            try
            {
                if (!Draw(main, source))
                {
                    return;
                }
            }
            finally
            {
                // libobs defers deleting a source to its own thread, so letting go here is safe even when it's the last.
                if (source != 0)
                {
                    Obs.obs_source_release(source);
                }
            }
        }

        // The surface staged one frame ago: the GPU has finished with it, so mapping doesn't stall.
        var ready = _next;
        if (!_staged[ready])
        {
            return;
        }

        _staged[ready] = false;
        byte* data;
        uint linesize;
        if (!Obs.gs_stagesurface_map(_surfaces[ready], &data, &linesize))
        {
            Interlocked.Increment(ref _mapFailures);
            return;
        }

        try
        {
            _writer.WriteFrame(data, (int)linesize, _width, _height, PreviewClock.NowMs());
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

        Signal();
    }

    /// <summary>
    /// Draws this frame's picture and stages it for copying. False when there's nothing to send: nothing chosen, a
    /// deleted or removed source, a camera with no picture yet (another app may have it), or no graphics resources.
    /// </summary>
    private bool Draw(nint main, nint source)
    {
        if (source != 0 && Obs.obs_source_removed(source))
        {
            source = 0;
        }

        uint sourceWidth = 0;
        uint sourceHeight = 0;
        if (source != 0)
        {
            sourceWidth = Obs.obs_source_get_width(source);
            sourceHeight = Obs.obs_source_get_height(source);
        }
        else if (_weakSource == 0 && _program)
        {
            sourceWidth = Obs.gs_texture_get_width(main);
            sourceHeight = Obs.gs_texture_get_height(main);
        }

        var (width, height) = OutputSize((int)sourceWidth, (int)sourceHeight, _maxWidth, _maxHeight, _writer.CapacityWidth, _writer.CapacityHeight);
        if (width == 0 || height == 0)
        {
            Unpublish();
            return false;
        }

        if (width != _width || height != _height)
        {
            DestroyResources();
            _width = width;
            _height = height;
        }

        if (_texrender == 0 && !CreateResources())
        {
            _failed = true;
            EngineLog.Current.Error(Category, "The camera window couldn't create its graphics resources; it stays black.");
            DestroyResources();
            Unpublish();
            Failed?.Invoke(this);
            return false;
        }

        var current = _next;
        _next = (current + 1) % SurfaceCount;

        Obs.gs_texrender_reset(_texrender);
        if (Obs.gs_texrender_begin_with_color_space(_texrender, (uint)width, (uint)height, GsColorSpace.Srgb))
        {
            Obs.gs_clear(ObsConst.GsClearColor, _clearColor, 0f, 0);
            Obs.gs_ortho(0f, sourceWidth, 0f, sourceHeight, -100f, 100f);
            if (source != 0)
            {
                // See-through parts (a keyed camera) show black, as they would over an empty scene.
                Obs.gs_blend_state_push();
                Obs.gs_blend_function(GsBlendType.SrcAlpha, GsBlendType.InvSrcAlpha);
                Obs.obs_source_video_render(source);
                Obs.gs_blend_state_pop();
            }
            else
            {
                Obs.obs_render_main_texture_src_color_only();
            }

            Obs.gs_texrender_end(_texrender);
            Obs.gs_stage_texture(_surfaces[current], Obs.gs_texrender_get_texture(_texrender));
            _staged[current] = true;
        }

        return true;
    }

    /// <summary>Tells the app there's nothing to show, once, so the window goes black instead of freezing.</summary>
    private void Unpublish()
    {
        Array.Clear(_staged);
        if (_published)
        {
            _published = false;
            _writer.SetActive(false);
            Signal();
        }
    }

    private void Signal()
    {
        if (_signal != 0)
        {
            Win32.SetEvent(_signal);
        }
    }

    private bool CreateResources()
    {
        _texrender = Obs.gs_texrender_create(GsColorFormat.Bgra, GsZStencilFormat.None);
        for (var i = 0; i < SurfaceCount; i++)
        {
            _surfaces[i] = Obs.gs_stagesurface_create((uint)_width, (uint)_height, GsColorFormat.Bgra);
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
