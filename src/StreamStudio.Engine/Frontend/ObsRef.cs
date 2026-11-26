global using ArrayRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsDataArray>;
global using DataRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsData>;
global using SceneItemRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsSceneItem>;
global using SceneRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsScene>;
global using SourceRef = StreamStudio.Engine.Frontend.ObsRef<StreamStudio.Engine.Frontend.ObsSource>;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Frontend;

/// <summary>A kind of libobs reference, and how to let go of one.</summary>
internal interface IObsReleaser
{
    static abstract void Release(nint handle);
}

/// <summary>A libobs reference this code owns; releasing it is what <see cref="Dispose"/> is for.</summary>
internal readonly struct ObsRef<TKind>(nint handle) : IDisposable
    where TKind : struct, IObsReleaser
{
    public nint Handle { get; } = handle;

    public bool IsNull => Handle == 0;

    public static implicit operator nint(ObsRef<TKind> reference) => reference.Handle;

    public void Dispose()
    {
        if (Handle != 0)
        {
            TKind.Release(Handle);
        }
    }
}

internal readonly struct ObsSource : IObsReleaser
{
    public static void Release(nint handle) => Obs.obs_source_release(handle);
}

internal readonly struct ObsData : IObsReleaser
{
    public static void Release(nint handle) => Obs.obs_data_release(handle);
}

internal readonly struct ObsDataArray : IObsReleaser
{
    public static void Release(nint handle) => Obs.obs_data_array_release(handle);
}

/// <summary>An obs_scene_t: a scene or a group's scene.</summary>
internal readonly struct ObsScene : IObsReleaser
{
    public static void Release(nint handle) => Obs.obs_scene_release(handle);
}

internal readonly struct ObsSceneItem : IObsReleaser
{
    public static void Release(nint handle) => Obs.obs_sceneitem_release(handle);
}

/// <summary>A list of references this code owns; disposing it releases each one, in order, and empties it.</summary>
internal sealed class RefList<T> : List<T>, IDisposable
    where T : IDisposable
{
    public void Dispose()
    {
        foreach (var item in this)
        {
            item.Dispose();
        }

        Clear();
    }
}
