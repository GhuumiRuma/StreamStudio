using System.Runtime.InteropServices;
using StreamStudio.Engine.Contracts.Preview;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// A picture drawn into a render target and copied to the CPU one frame later through a ring of staging surfaces, so
/// libobs's graphics thread never waits for the graphics card, then written to a shared preview buffer. Use it on the
/// graphics thread, inside the graphics context; <see cref="Dispose"/> enters the context itself.
/// </summary>
internal sealed unsafe class StagingRing : IDisposable
{
    private readonly GsColorFormat _format;
    private readonly nint[] _surfaces;
    private readonly bool[] _staged;
    private float* _clearColor;
    private nint _texrender;
    private int _current;
    private int _next;
    private long _framesWritten;
    private long _mapFailures;

    public StagingRing(GsColorFormat format, int count)
    {
        _format = format;
        _surfaces = new nint[count];
        _staged = new bool[count];

        // Opaque black; gs_clear wants it 16-byte aligned.
        _clearColor = (float*)NativeMemory.AlignedAlloc(16, 16);
        _clearColor[0] = 0f;
        _clearColor[1] = 0f;
        _clearColor[2] = 0f;
        _clearColor[3] = 1f;
    }

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>Whether the buffer is marked active, showing this ring's pictures.</summary>
    public bool Published { get; private set; }

    public long FramesWritten => Interlocked.Read(ref _framesWritten);

    public long MapFailures => Interlocked.Read(ref _mapFailures);

    /// <summary>
    /// Makes the render target and surfaces when it has none of this size (letting go of ones of another size first).
    /// False when libobs couldn't make them; then it holds none.
    /// </summary>
    public bool Prepare(int width, int height)
    {
        if (width != Width || height != Height)
        {
            Destroy();
            Width = width;
            Height = height;
        }

        if (_texrender != 0)
        {
            return true;
        }

        _texrender = Obs.gs_texrender_create(_format, GsZStencilFormat.None);
        for (var i = 0; i < _surfaces.Length; i++)
        {
            _surfaces[i] = Obs.gs_stagesurface_create((uint)width, (uint)height, _format);
        }

        if (_texrender != 0 && Array.TrueForAll(_surfaces, s => s != 0))
        {
            return true;
        }

        Destroy();
        return false;
    }

    /// <summary>
    /// Starts drawing the next picture, cleared to black, <paramref name="width"/> x <paramref name="height"/> units
    /// across. False when libobs couldn't start it; otherwise draw it and call <see cref="End"/>.
    /// </summary>
    public bool Begin(float width, float height)
    {
        _current = _next;
        _next = (_current + 1) % _surfaces.Length;
        Obs.gs_texrender_reset(_texrender);
        if (!Obs.gs_texrender_begin_with_color_space(_texrender, (uint)Width, (uint)Height, GsColorSpace.Srgb))
        {
            return false;
        }

        Obs.gs_clear(ObsConst.GsClearColor, _clearColor, 0f, 0);
        Obs.gs_ortho(0f, width, 0f, height, -100f, 100f);
        return true;
    }

    /// <summary>Finishes the picture and stages it for copying.</summary>
    public void End()
    {
        Obs.gs_texrender_end(_texrender);
        Obs.gs_stage_texture(_surfaces[_current], Obs.gs_texrender_get_texture(_texrender));
        _staged[_current] = true;
    }

    /// <summary>
    /// Writes the picture staged a frame ago (the graphics card has finished with it, so mapping doesn't stall) to
    /// <paramref name="writer"/>, which shows the buffer from the first one on. True when a picture went out.
    /// </summary>
    public bool Publish(PreviewBufferWriter writer)
    {
        var ready = _next;
        if (!_staged[ready])
        {
            return false;
        }

        _staged[ready] = false;
        byte* data;
        uint linesize;
        if (!Obs.gs_stagesurface_map(_surfaces[ready], &data, &linesize))
        {
            Interlocked.Increment(ref _mapFailures);
            return false;
        }

        try
        {
            writer.WriteFrame(data, (int)linesize, Width, Height, PreviewClock.NowMs());
        }
        finally
        {
            Obs.gs_stagesurface_unmap(_surfaces[ready]);
        }

        Interlocked.Increment(ref _framesWritten);
        if (!Published)
        {
            Published = true;
            writer.SetActive(true);
        }

        return true;
    }

    /// <summary>Forgets what's staged and, when the buffer showed a picture, stops it showing. True when it did.</summary>
    public bool Unpublish(PreviewBufferWriter writer)
    {
        Array.Clear(_staged);
        if (!Published)
        {
            return false;
        }

        Published = false;
        writer.SetActive(false);
        return true;
    }

    public void Destroy()
    {
        if (_texrender != 0)
        {
            Obs.gs_texrender_destroy(_texrender);
            _texrender = 0;
        }

        for (var i = 0; i < _surfaces.Length; i++)
        {
            if (_surfaces[i] != 0)
            {
                Obs.gs_stagesurface_destroy(_surfaces[i]);
                _surfaces[i] = 0;
            }

            _staged[i] = false;
        }
    }

    /// <summary>Lets go of everything once nothing draws with it. Must run before libobs shuts down.</summary>
    public void Dispose()
    {
        if (_texrender != 0 || Array.Exists(_surfaces, s => s != 0))
        {
            Obs.obs_enter_graphics();
            try
            {
                Destroy();
            }
            finally
            {
                Obs.obs_leave_graphics();
            }
        }

        if (_clearColor != null)
        {
            NativeMemory.AlignedFree(_clearColor);
            _clearColor = null;
        }
    }
}
