using System.Runtime.InteropServices;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Frontend;

/// <summary>
/// Adds a source to a scene with its visibility, transform and crop set before the scene draws it, the way
/// obs-websocket does (so it never flashes in the wrong place).
/// </summary>
internal static unsafe class AtomicSceneItem
{
    [StructLayout(LayoutKind.Sequential)]
    private struct AddItemData
    {
        public nint Source;
        public byte Enabled;
        public ObsTransformInfo* Transform;
        public ObsSceneItemCrop* Crop;
        public nint Item;
    }

    /// <returns>The new item with a reference the caller releases, or a null reference.</returns>
    public static SceneItemRef Add(nint source, nint scene, bool enabled, ObsTransformInfo* transform = null, ObsSceneItemCrop* crop = null)
    {
        if (source == 0 || scene == 0)
        {
            return default;
        }

        var data = new AddItemData
        {
            Source = source,
            Enabled = enabled ? (byte)1 : (byte)0,
            Transform = transform,
            Crop = crop,
        };
        Obs.obs_enter_graphics();
        try
        {
            Obs.obs_scene_atomic_update(scene, &AddItemCallback, (nint)(&data));
        }
        finally
        {
            Obs.obs_leave_graphics();
        }

        if (data.Item == 0)
        {
            return default;
        }

        Obs.obs_sceneitem_addref(data.Item);
        return new SceneItemRef(data.Item);
    }

    [UnmanagedCallersOnly]
    private static void AddItemCallback(nint data, nint scene)
    {
        var add = (AddItemData*)data;
        var item = Obs.obs_scene_add(scene, add->Source);
        add->Item = item;
        if (item == 0)
        {
            return;
        }

        if (add->Transform != null)
        {
            Obs.obs_sceneitem_set_info2(item, add->Transform);
        }

        if (add->Crop != null)
        {
            Obs.obs_sceneitem_set_crop(item, add->Crop);
        }

        Obs.obs_sceneitem_set_visible(item, add->Enabled != 0);
    }
}
