using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// Something drawn on libobs's graphics thread after it draws each frame of the main canvas, through libobs's
/// main-rendered callback: <see cref="Attach"/> hooks it and <see cref="Detach"/> unhooks it.
/// </summary>
/// <param name="category">The log category for a frame that fails.</param>
/// <param name="failure">What the log says when a frame fails.</param>
internal abstract unsafe class MainRenderedHook(string category, string failure)
{
    private readonly string _category = category;
    private readonly string _failure = failure;
    private GCHandle _self;
    private bool _attached;
    private long _frame;

    /// <summary>Hooks the callback; false when it already was.</summary>
    protected bool Attach()
    {
        if (_attached)
        {
            return false;
        }

        _self = GCHandle.Alloc(this);
        Obs.obs_add_main_rendered_callback(&OnRendered, GCHandle.ToIntPtr(_self));
        _attached = true;
        return true;
    }

    /// <summary>Unhooks the callback; false when it wasn't hooked.</summary>
    protected bool Detach()
    {
        if (!_attached)
        {
            return false;
        }

        // Waits for a callback that is running right now (libobs holds the same lock while calling it).
        Obs.obs_remove_main_rendered_callback(&OnRendered, GCHandle.ToIntPtr(_self));
        _attached = false;
        _self.Free();
        return true;
    }

    /// <summary>
    /// The main canvas's texture when it's what libobs is drawing now (other mixes exist when an encoder scales the
    /// picture) and this is one of every <paramref name="divisor"/> such frames; otherwise 0.
    /// </summary>
    protected nint MainFrame(int divisor)
    {
        var main = Obs.obs_get_main_texture();
        if (main == 0 || Obs.gs_get_render_target() != main)
        {
            return 0;
        }

        return _frame++ % divisor == 0 ? main : 0;
    }

    /// <summary>Stops showing a source this kept showing, and lets go of the reference to it.</summary>
    protected static void StopShowing(nint source)
    {
        if (source != 0)
        {
            Obs.obs_source_dec_showing(source);
            Obs.obs_source_release(source);
        }
    }

    /// <summary>Runs on libobs's graphics thread, inside the graphics context, once per mix per frame.</summary>
    protected abstract void Render();

    [UnmanagedCallersOnly]
    private static void OnRendered(nint param)
    {
        MainRenderedHook? hook = null;
        try
        {
            hook = GCHandle.FromIntPtr(param).Target as MainRenderedHook;
            hook?.Render();
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(hook?._category ?? "render", hook?._failure ?? "A frame failed.", ex);
        }
    }
}
