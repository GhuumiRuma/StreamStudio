using System.Runtime.InteropServices;

namespace StreamStudio.Engine.Interop;

/// <summary>Flags for <c>obs_canvas_create_private</c> (<c>enum obs_canvas_flags</c> in libobs' obs.h).</summary>
internal static class ObsCanvasFlags
{
    internal const uint Main = 1 << 0;
    internal const uint Activate = 1 << 1;
    internal const uint MixAudio = 1 << 2;
    internal const uint SceneRef = 1 << 3;
    internal const uint Ephemeral = 1 << 4;
}

internal static unsafe partial class Obs
{
    // --- Canvases ------------------------------------------------------------------------------------------

    /// <summary>Returns a new reference to a canvas that is not listed or saved. With a video info it gets its own mix.</summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint obs_canvas_create_private(string name, ObsVideoInfo* ovi, uint flags);

    [LibraryImport(Library)]
    internal static partial void obs_canvas_release(nint canvas);

    /// <summary>Holds its own reference to <paramref name="source"/>; pass 0 to clear the channel.</summary>
    [LibraryImport(Library)]
    internal static partial void obs_canvas_set_channel(nint canvas, uint channel, nint source);

    /// <summary>The canvas' <c>video_t</c>, owned by the canvas.</summary>
    [LibraryImport(Library)]
    internal static partial nint obs_canvas_get_video(nint canvas);
}
