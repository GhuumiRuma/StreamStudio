using System.Runtime.InteropServices;
using StreamStudio.Engine.Contracts.Preview;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>Tightly packed RGBA pixels.</summary>
internal sealed record SnapshotImage(int Width, int Height, byte[] Rgba);

/// <summary>Renders one source on its own into CPU memory (for checks and thumbnails).</summary>
internal static unsafe class SourceSnapshot
{
    private const string Category = "snapshot";

    /// <summary>
    /// Draws <paramref name="source"/> at its own size (scaled down to fit <paramref name="maxWidth"/> x
    /// <paramref name="maxHeight"/>) on libobs's graphics thread. Completes with null when the source has no
    /// picture yet. Nothing waits on the graphics thread, so it's safe to await from the dispatcher. The caller
    /// keeps a reference to the source until the task completes.
    /// </summary>
    public static Task<SnapshotImage?> CaptureAsync(nint source, int maxWidth, int maxHeight) => Queue(new Request(source, maxWidth, maxHeight, false));

    /// <summary>
    /// Like <see cref="CaptureAsync"/> but stretched to exactly <paramref name="width"/> x <paramref name="height"/>,
    /// as obs-websocket's GetSourceScreenshot does when it is given both sizes.
    /// </summary>
    public static Task<SnapshotImage?> CaptureExactAsync(nint source, int width, int height) => Queue(new Request(source, width, height, true));

    private static Task<SnapshotImage?> Queue(Request request)
    {
        var handle = GCHandle.Alloc(request);
        Obs.obs_queue_task(ObsTaskType.Graphics, &Run, GCHandle.ToIntPtr(handle), wait: false);
        return request.Completion.Task;
    }

    [UnmanagedCallersOnly]
    private static void Run(nint param)
    {
        var handle = GCHandle.FromIntPtr(param);
        var request = (Request)handle.Target!;
        handle.Free();
        try
        {
            request.Completion.TrySetResult(Render(request.Source, request.MaxWidth, request.MaxHeight, request.Exact));
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "A snapshot failed.", ex);
            request.Completion.TrySetException(ex);
        }
    }

    /// <summary>Runs on the graphics thread, outside the graphics context.</summary>
    private static SnapshotImage? Render(nint source, int maxWidth, int maxHeight, bool exact)
    {
        var sourceWidth = Obs.obs_source_get_width(source);
        var sourceHeight = Obs.obs_source_get_height(source);
        var (width, height) = exact ? (maxWidth, maxHeight) : PreviewBufferLayout.FitWithin((int)sourceWidth, (int)sourceHeight, maxWidth, maxHeight);
        if (width <= 0 || height <= 0 || sourceWidth == 0 || sourceHeight == 0)
        {
            return null;
        }

        var clear = stackalloc float[8];
        var color = (float*)(((nint)clear + 15) & ~(nint)15);
        color[0] = color[1] = color[2] = color[3] = 0f;

        nint texrender = 0;
        nint surface = 0;
        Obs.obs_enter_graphics();
        try
        {
            texrender = Obs.gs_texrender_create(GsColorFormat.Rgba, GsZStencilFormat.None);
            surface = Obs.gs_stagesurface_create((uint)width, (uint)height, GsColorFormat.Rgba);
            if (texrender == 0 || surface == 0 || !Obs.gs_texrender_begin_with_color_space(texrender, (uint)width, (uint)height, GsColorSpace.Srgb))
            {
                return null;
            }

            Obs.gs_clear(ObsConst.GsClearColor, color, 0f, 0);
            Obs.gs_ortho(0f, sourceWidth, 0f, sourceHeight, -100f, 100f);
            Obs.gs_blend_state_push();
            Obs.gs_blend_function(GsBlendType.One, GsBlendType.Zero);
            Obs.obs_source_inc_showing(source);
            Obs.obs_source_video_render(source);
            Obs.obs_source_dec_showing(source);
            Obs.gs_blend_state_pop();
            Obs.gs_texrender_end(texrender);
            Obs.gs_stage_texture(surface, Obs.gs_texrender_get_texture(texrender));

            byte* data;
            uint linesize;
            if (!Obs.gs_stagesurface_map(surface, &data, &linesize))
            {
                return null;
            }

            try
            {
                var rowBytes = width * 4;
                var pixels = new byte[rowBytes * height];
                for (var row = 0; row < height; row++)
                {
                    new ReadOnlySpan<byte>(data + ((long)row * linesize), rowBytes).CopyTo(pixels.AsSpan(row * rowBytes, rowBytes));
                }

                return new SnapshotImage(width, height, pixels);
            }
            finally
            {
                Obs.gs_stagesurface_unmap(surface);
            }
        }
        finally
        {
            if (surface != 0)
            {
                Obs.gs_stagesurface_destroy(surface);
            }

            if (texrender != 0)
            {
                Obs.gs_texrender_destroy(texrender);
            }

            Obs.obs_leave_graphics();
        }
    }

    private sealed class Request(nint source, int maxWidth, int maxHeight, bool exact)
    {
        public bool Exact { get; } = exact;

        public nint Source { get; } = source;

        public int MaxWidth { get; } = maxWidth;

        public int MaxHeight { get; } = maxHeight;

        public TaskCompletionSource<SnapshotImage?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
