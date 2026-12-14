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

    // --- Effects and textures (graphics thread only) ---------------------------------------------------------

    /// <summary>
    /// Compiles an effect. Returns null on failure, with <paramref name="error_string"/> pointing at a message to
    /// free with <see cref="bfree"/>.
    /// </summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint gs_effect_create(string effect_string, string? filename, nint* error_string);

    [LibraryImport(Library)]
    internal static partial void gs_effect_destroy(nint effect);

    /// <summary>Borrowed from the effect; null if the effect has no such parameter.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint gs_effect_get_param_by_name(nint effect, string name);

    [LibraryImport(Library)]
    internal static partial void gs_effect_set_float(nint param, float val);

    [LibraryImport(Library)]
    internal static partial void gs_effect_set_int(nint param, int val);

    [LibraryImport(Library)]
    internal static partial void gs_effect_set_vec2(nint param, float* val);

    [LibraryImport(Library)]
    internal static partial void gs_effect_set_vec3(nint param, float* val);

    [LibraryImport(Library)]
    internal static partial void gs_effect_set_vec4(nint param, float* val);

    [LibraryImport(Library)]
    internal static partial void gs_effect_set_texture(nint param, nint texture);

    /// <summary>Begins or advances a technique's passes; draw while it returns true. Graphics thread only.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool gs_effect_loop(nint effect, string name);

    /// <summary>Draws a texture as a rectangle at the origin; 0 for a size means the texture's own.</summary>
    [LibraryImport(Library)]
    internal static partial void gs_draw_sprite(nint texture, uint flip, uint width, uint height);

    /// <summary>Returns what it was before.</summary>
    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool gs_set_linear_srgb([MarshalAs(UnmanagedType.U1)] bool linear);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool gs_framebuffer_srgb_enabled();

    [LibraryImport(Library)]
    internal static partial void gs_enable_framebuffer_srgb([MarshalAs(UnmanagedType.U1)] bool enable);

    /// <summary>Copies <paramref name="size"/> bytes into the parameter, which may be an array.</summary>
    [LibraryImport(Library)]
    internal static partial void gs_effect_set_val(nint param, void* val, nuint size);

    [LibraryImport(Library)]
    internal static partial nint gs_texture_create(uint width, uint height, GsColorFormat format, uint levels, byte** data, uint flags);

    [LibraryImport(Library)]
    internal static partial void gs_texture_destroy(nint texture);

    /// <summary>Copies a whole image into a texture that was created with <see cref="ObsConst.GsDynamic"/>.</summary>
    [LibraryImport(Library)]
    internal static partial void gs_texture_set_image(nint texture, byte* data, uint linesize, [MarshalAs(UnmanagedType.U1)] bool invert);
}
