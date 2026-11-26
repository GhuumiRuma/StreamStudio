using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Frontend;

/// <summary>
/// Lists libobs objects. Each entry carries its own reference, released when the list is disposed, so nothing in the
/// list can disappear while it's being used.
/// </summary>
internal static unsafe class ObsEnum
{
    /// <summary>A scene's items, bottom of the stack first.</summary>
    public static RefList<SceneItemRef> SceneItems(nint scene) =>
        scene == 0 ? [] : Collect<SceneItemRef>(list => Obs.obs_scene_enum_items(scene, &OnSceneItem, list));

    /// <summary>A source's filters, in the order they're applied.</summary>
    public static RefList<SourceRef> Filters(nint source) =>
        source == 0 ? [] : Collect<SourceRef>(list => Obs.obs_source_enum_filters(source, &OnFilter, list));

    /// <summary>Every public input and group (libobs' obs_enum_sources).</summary>
    public static RefList<SourceRef> Sources() => Collect<SourceRef>(static list => Obs.obs_enum_sources(&OnSource, list));

    /// <summary>Every public scene and group (libobs' obs_enum_scenes).</summary>
    public static RefList<SourceRef> Scenes() => Collect<SourceRef>(static list => Obs.obs_enum_scenes(&OnSource, list));

    /// <summary>Runs a libobs enumeration whose callback adds to the list it's handed.</summary>
    private static RefList<T> Collect<T>(Action<nint> enumerate)
        where T : IDisposable
    {
        var list = new RefList<T>();
        var handle = GCHandle.Alloc(list);
        try
        {
            enumerate(GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return list;
    }

    [UnmanagedCallersOnly]
    private static byte OnSceneItem(nint scene, nint item, nint param)
    {
        try
        {
            Obs.obs_sceneitem_addref(item);
            ((RefList<SceneItemRef>)GCHandle.FromIntPtr(param).Target!).Add(new SceneItemRef(item));
        }
        catch
        {
            // Never let an exception cross into libobs.
        }

        return 1;
    }

    [UnmanagedCallersOnly]
    private static void OnFilter(nint parent, nint filter, nint param) => AddSource(param, filter);

    [UnmanagedCallersOnly]
    private static byte OnSource(nint param, nint source)
    {
        AddSource(param, source);
        return 1;
    }

    private static void AddSource(nint param, nint source)
    {
        try
        {
            var reference = Obs.obs_source_get_ref(source);
            if (reference != 0)
            {
                ((RefList<SourceRef>)GCHandle.FromIntPtr(param).Target!).Add(new SourceRef(reference));
            }
        }
        catch
        {
            // Never let an exception cross into libobs.
        }
    }
}
