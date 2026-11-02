using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Frontend;

/// <summary>
/// Lists libobs objects. Each entry carries its own reference (the caller disposes them), so nothing in the list
/// can disappear while it's being used.
/// </summary>
internal static unsafe class ObsEnum
{
    /// <summary>A scene's items, bottom of the stack first.</summary>
    public static List<SceneItemRef> SceneItems(nint scene)
    {
        var items = new List<SceneItemRef>();
        if (scene != 0)
        {
            var handle = GCHandle.Alloc(items);
            try
            {
                Obs.obs_scene_enum_items(scene, &OnSceneItem, GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }
        }

        return items;
    }

    /// <summary>A source's filters, in the order they're applied.</summary>
    public static List<SourceRef> Filters(nint source)
    {
        var filters = new List<SourceRef>();
        if (source != 0)
        {
            var handle = GCHandle.Alloc(filters);
            try
            {
                Obs.obs_source_enum_filters(source, &OnFilter, GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }
        }

        return filters;
    }

    /// <summary>Every public input and group (libobs' obs_enum_sources).</summary>
    public static List<SourceRef> Sources()
    {
        var sources = new List<SourceRef>();
        var handle = GCHandle.Alloc(sources);
        try
        {
            Obs.obs_enum_sources(&OnSource, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return sources;
    }

    /// <summary>Every public scene and group (libobs' obs_enum_scenes).</summary>
    public static List<SourceRef> Scenes()
    {
        var scenes = new List<SourceRef>();
        var handle = GCHandle.Alloc(scenes);
        try
        {
            Obs.obs_enum_scenes(&OnSource, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return scenes;
    }

    public static void DisposeAll(List<SceneItemRef> items)
    {
        foreach (var item in items)
        {
            item.Dispose();
        }

        items.Clear();
    }

    public static void DisposeAll(List<SourceRef> sources)
    {
        foreach (var source in sources)
        {
            source.Dispose();
        }

        sources.Clear();
    }

    [UnmanagedCallersOnly]
    private static byte OnSceneItem(nint scene, nint item, nint param)
    {
        try
        {
            Obs.obs_sceneitem_addref(item);
            ((List<SceneItemRef>)GCHandle.FromIntPtr(param).Target!).Add(new SceneItemRef(item));
        }
        catch
        {
            // Never let an exception cross into libobs.
        }

        return 1;
    }

    [UnmanagedCallersOnly]
    private static void OnFilter(nint parent, nint filter, nint param)
    {
        try
        {
            var reference = Obs.obs_source_get_ref(filter);
            if (reference != 0)
            {
                ((List<SourceRef>)GCHandle.FromIntPtr(param).Target!).Add(new SourceRef(reference));
            }
        }
        catch
        {
            // Never let an exception cross into libobs.
        }
    }

    [UnmanagedCallersOnly]
    private static byte OnSource(nint param, nint source)
    {
        try
        {
            var reference = Obs.obs_source_get_ref(source);
            if (reference != 0)
            {
                ((List<SourceRef>)GCHandle.FromIntPtr(param).Target!).Add(new SourceRef(reference));
            }
        }
        catch
        {
            // Never let an exception cross into libobs.
        }

        return 1;
    }
}
