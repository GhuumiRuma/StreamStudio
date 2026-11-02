using System.Runtime.InteropServices;

namespace StreamStudio.Engine.Interop;

internal enum GsBlendType
{
    Zero = 0,
    One = 1,
    SrcColor = 2,
    InvSrcColor = 3,
    SrcAlpha = 4,
    InvSrcAlpha = 5,
}

internal static unsafe partial class Obs
{
    // --- Graphics context ----------------------------------------------------------------------------------

    [LibraryImport(Library)]
    internal static partial void obs_enter_graphics();

    [LibraryImport(Library)]
    internal static partial void obs_leave_graphics();

    /// <summary>
    /// Callback: <c>void (*)(void *param)</c>. Runs on the graphics thread, inside the graphics context, right
    /// after the main canvas has been drawn for a frame; the main texture is the current render target.
    /// </summary>
    [LibraryImport(Library)]
    internal static partial void obs_add_main_rendered_callback(delegate* unmanaged<nint, void> rendered, nint param);

    [LibraryImport(Library)]
    internal static partial void obs_remove_main_rendered_callback(delegate* unmanaged<nint, void> rendered, nint param);

    /// <summary>Null until the first frame has been drawn.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_get_main_texture();

    /// <summary>Draws the main canvas with alpha left untouched in the target.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_render_main_texture_src_color_only();

    // --- Render targets and staging ------------------------------------------------------------------------

    [LibraryImport(Library)]
    internal static partial nint gs_texrender_create(GsColorFormat format, GsZStencilFormat zsformat);

    [LibraryImport(Library)]
    internal static partial void gs_texrender_destroy(nint texrender);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool gs_texrender_begin_with_color_space(nint texrender, uint cx, uint cy, GsColorSpace space);

    [LibraryImport(Library)]
    internal static partial void gs_texrender_end(nint texrender);

    [LibraryImport(Library)]
    internal static partial void gs_texrender_reset(nint texrender);

    [LibraryImport(Library)]
    internal static partial nint gs_texrender_get_texture(nint texrender);

    [LibraryImport(Library)]
    internal static partial nint gs_stagesurface_create(uint width, uint height, GsColorFormat format);

    [LibraryImport(Library)]
    internal static partial void gs_stagesurface_destroy(nint stagesurf);

    [LibraryImport(Library)]
    internal static partial void gs_stage_texture(nint dst, nint src);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool gs_stagesurface_map(nint stagesurf, byte** data, uint* linesize);

    [LibraryImport(Library)]
    internal static partial void gs_stagesurface_unmap(nint stagesurf);

    // --- Drawing state -------------------------------------------------------------------------------------

    /// <summary><paramref name="color"/> points to a 16-byte aligned <c>struct vec4</c>.</summary>
    [LibraryImport(Library)]
    internal static partial void gs_clear(uint clear_flags, float* color, float depth, byte stencil);

    [LibraryImport(Library)]
    internal static partial void gs_ortho(float left, float right, float top, float bottom, float znear, float zfar);

    [LibraryImport(Library)]
    internal static partial void gs_set_viewport(int x, int y, int width, int height);

    [LibraryImport(Library)]
    internal static partial void gs_blend_state_push();

    [LibraryImport(Library)]
    internal static partial void gs_blend_state_pop();

    [LibraryImport(Library)]
    internal static partial void gs_blend_function(GsBlendType src, GsBlendType dest);

    [LibraryImport(Library)]
    internal static partial GsColorSpace gs_get_color_space();

    /// <summary>The texture currently being drawn into (inside a main-rendered callback: the mix's own texture).</summary>
    [LibraryImport(Library)]
    internal static partial nint gs_get_render_target();

    [LibraryImport(Library)]
    internal static partial uint gs_texture_get_width(nint texture);

    [LibraryImport(Library)]
    internal static partial uint gs_texture_get_height(nint texture);
}
