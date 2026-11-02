using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;

namespace StreamStudio.Engine.Events;

/// <summary>Scene items (obs-websocket's EventHandler_SceneItems).</summary>
internal sealed unsafe partial class EventBridge
{
    [UnmanagedCallersOnly]
    private static void OnItemAdd(nint data, nint cd) => Run("item_add", cd, static (b, c) => b.ItemAdded(c));

    [UnmanagedCallersOnly]
    private static void OnItemRemove(nint data, nint cd) => Run("item_remove", cd, static (b, c) => b.ItemRemoved(c));

    [UnmanagedCallersOnly]
    private static void OnReorder(nint data, nint cd) => Run("reorder", cd, static (b, c) => b.ItemsReordered(c));

    [UnmanagedCallersOnly]
    private static void OnItemVisible(nint data, nint cd) => Run("item_visible", cd, static (b, c) => b.ItemVisibilityChanged(c));

    [UnmanagedCallersOnly]
    private static void OnItemLocked(nint data, nint cd) => Run("item_locked", cd, static (b, c) => b.ItemLockChanged(c));

    [UnmanagedCallersOnly]
    private static void OnItemTransform(nint data, nint cd) => Run("item_transform", cd, static (b, c) => b.ItemTransformed(c));

    /// <summary>The scene (as a source) and the item a scene signal is about; zeros when either is missing.</summary>
    private static (nint Scene, nint Item) SceneAndItem(nint cd)
    {
        var scene = Obs.CalldataPointer(cd, "scene");
        var item = Obs.CalldataPointer(cd, "item");
        return scene == 0 || item == 0 ? (0, 0) : (Obs.obs_scene_get_source(scene), item);
    }

    /// <summary>sceneName, sceneUuid and sceneItemId, which most scene item events start with.</summary>
    private static JsonObject ItemEntry(nint sceneSource, nint item) => new()
    {
        ["sceneName"] = ObsObjects.Name(sceneSource),
        ["sceneUuid"] = ObsObjects.Uuid(sceneSource),
        ["sceneItemId"] = Obs.obs_sceneitem_get_id(item),
    };

    private void ItemAdded(nint cd)
    {
        var (scene, item) = SceneAndItem(cd);
        if (item == 0)
        {
            return;
        }

        Send("SceneItemCreated", Data("SceneItemCreated", () =>
        {
            var source = Obs.obs_sceneitem_get_source(item);
            return new JsonObject
            {
                ["sceneName"] = ObsObjects.Name(scene),
                ["sceneUuid"] = ObsObjects.Uuid(scene),
                ["sourceName"] = ObsObjects.Name(source),
                ["sourceUuid"] = ObsObjects.Uuid(source),
                ["sceneItemId"] = Obs.obs_sceneitem_get_id(item),
                ["sceneItemIndex"] = Obs.obs_sceneitem_get_order_position(item),
            };
        }), dirty: true);
    }

    /// <summary>Raised while libobs holds the scene's lock, so it only reads and queues.</summary>
    private void ItemRemoved(nint cd)
    {
        var (scene, item) = SceneAndItem(cd);
        if (item == 0)
        {
            return;
        }

        Send("SceneItemRemoved", Data("SceneItemRemoved", () =>
        {
            var source = Obs.obs_sceneitem_get_source(item);
            return new JsonObject
            {
                ["sceneName"] = ObsObjects.Name(scene),
                ["sceneUuid"] = ObsObjects.Uuid(scene),
                ["sourceName"] = ObsObjects.Name(source),
                ["sourceUuid"] = ObsObjects.Uuid(source),
                ["sceneItemId"] = Obs.obs_sceneitem_get_id(item),
            };
        }), dirty: true);
    }

    private void ItemsReordered(nint cd)
    {
        var scene = Obs.CalldataPointer(cd, "scene");
        if (scene == 0)
        {
            return;
        }

        Send("SceneItemListReindexed", Data("SceneItemListReindexed", () =>
        {
            var source = Obs.obs_scene_get_source(scene);
            return new JsonObject
            {
                ["sceneName"] = ObsObjects.Name(source),
                ["sceneUuid"] = ObsObjects.Uuid(source),
                ["sceneItems"] = ObsObjects.SceneItems(scene, basic: true),
            };
        }), dirty: true);
    }

    private void ItemVisibilityChanged(nint cd)
    {
        var (scene, item) = SceneAndItem(cd);
        if (item == 0)
        {
            return;
        }

        var visible = Obs.CalldataBool(cd, "visible");
        Send("SceneItemEnableStateChanged", Data("SceneItemEnableStateChanged", () =>
        {
            var entry = ItemEntry(scene, item);
            entry["sceneItemEnabled"] = visible;
            return entry;
        }), dirty: true);
    }

    private void ItemLockChanged(nint cd)
    {
        var (scene, item) = SceneAndItem(cd);
        if (item == 0)
        {
            return;
        }

        var locked = Obs.CalldataBool(cd, "locked");
        Send("SceneItemLockStateChanged", Data("SceneItemLockStateChanged", () =>
        {
            var entry = ItemEntry(scene, item);
            entry["sceneItemLocked"] = locked;
            return entry;
        }), dirty: true);
    }

    /// <summary>
    /// Raised on the graphics thread, up to once a frame per item while something is dragged. Changes are collected and
    /// sent once per dispatcher turn, with the latest transform of each item.
    /// </summary>
    private void ItemTransformed(nint cd)
    {
        if (!_events.Wants(TransformChanged))
        {
            return;
        }

        var scene = Obs.CalldataPointer(cd, "scene");
        var item = Obs.CalldataPointer(cd, "item");
        if (scene == 0 || item == 0)
        {
            return;
        }

        var id = Obs.obs_sceneitem_get_id(item);
        var queue = false;
        lock (_gate)
        {
            if (!_running)
            {
                return;
            }

            if (!_transforms.TryGetValue(scene, out var ids))
            {
                // Hold the scene so the flush can read it; obs_scene_get_ref is a plain atomic increment.
                if (Obs.obs_scene_get_ref(scene) == 0)
                {
                    return;
                }

                ids = [];
                _transforms[scene] = ids;
            }

            ids.Add(id);
            if (!_transformFlushQueued)
            {
                _transformFlushQueued = true;
                queue = true;
            }
        }

        if (queue)
        {
            Queue(FlushTransforms);
        }
    }

    private void FlushTransforms()
    {
        Dictionary<nint, HashSet<long>> pending;
        lock (_gate)
        {
            pending = _transforms;
            _transforms = [];
            _transformFlushQueued = false;
        }

        foreach (var (scene, ids) in pending)
        {
            try
            {
                if (_running && _events.Wants(TransformChanged))
                {
                    EmitTransforms(scene, ids);
                }
            }
            finally
            {
                Obs.obs_scene_release(scene);
            }
        }
    }

    private void EmitTransforms(nint scene, HashSet<long> ids)
    {
        var source = Obs.obs_scene_get_source(scene);
        var sceneName = ObsObjects.Name(source);
        var sceneUuid = ObsObjects.Uuid(source);
        var items = ObsEnum.SceneItems(scene);
        try
        {
            foreach (var item in items)
            {
                var id = Obs.obs_sceneitem_get_id(item);
                if (ids.Contains(id))
                {
                    _events.Emit(TransformChanged, new JsonObject
                    {
                        ["sceneName"] = sceneName,
                        ["sceneUuid"] = sceneUuid,
                        ["sceneItemId"] = id,
                        ["sceneItemTransform"] = ObsObjects.Transform(item),
                    });
                }
            }
        }
        finally
        {
            ObsEnum.DisposeAll(items);
        }
    }
}
