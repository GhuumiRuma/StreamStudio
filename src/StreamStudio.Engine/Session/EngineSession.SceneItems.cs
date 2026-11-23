using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;

namespace StreamStudio.Engine.Session;

/// <summary>Scene item requests: adding sources to scenes, and their position, size, crop, visibility, lock and order.</summary>
internal sealed partial class EngineSession
{
    private void RegisterSceneItems()
    {
        _router.Add("GetSceneItemList", GetSceneItemList);
        _router.Add("GetGroupSceneItemList", GetGroupSceneItemList);
        _router.Add("GetSceneItemId", GetSceneItemId);
        _router.Add("GetSceneItemSource", GetSceneItemSource);
        _router.Add("CreateSceneItem", CreateSceneItem, RouteFlags.Mutates);
        _router.Add("RemoveSceneItem", RemoveSceneItem, RouteFlags.Mutates);
        _router.Add("DuplicateSceneItem", DuplicateSceneItem, RouteFlags.Mutates);
        _router.Add("GetSceneItemTransform", GetSceneItemTransform);
        _router.Add("SetSceneItemTransform", SetSceneItemTransform, RouteFlags.Mutates);
        _router.Add("GetSceneItemEnabled", GetSceneItemEnabled);
        _router.Add("SetSceneItemEnabled", SetSceneItemEnabled, RouteFlags.Mutates);
        _router.Add("GetSceneItemLocked", GetSceneItemLocked);
        _router.Add("SetSceneItemLocked", SetSceneItemLocked, RouteFlags.Mutates);
        _router.Add("GetSceneItemIndex", GetSceneItemIndex);
        _router.Add("SetSceneItemIndex", SetSceneItemIndex, RouteFlags.Mutates);
        _router.Add("GetSceneItemBlendMode", GetSceneItemBlendMode);
        _router.Add("SetSceneItemBlendMode", SetSceneItemBlendMode, RouteFlags.Mutates);
        _router.Add("GetSceneItemExtras", GetSceneItemExtras);
        _router.Add("SetSceneItemExtras", SetSceneItemExtras, RouteFlags.Mutates);
    }

    private JsonNode? GetSceneItemList(RequestArgs args)
    {
        using var scene = args.Scene2(SceneFilter.SceneOnly);
        return new JsonObject { ["sceneItems"] = ObsObjects.SceneItems(scene.Handle) };
    }

    private JsonNode? GetGroupSceneItemList(RequestArgs args)
    {
        using var group = args.Scene2(SceneFilter.GroupOnly);
        return new JsonObject { ["sceneItems"] = ObsObjects.SceneItems(group.Handle) };
    }

    private JsonNode? GetSceneItemId(RequestArgs args)
    {
        using var scene = args.Scene2(SceneFilter.SceneOrGroup);
        var sourceName = args.String("sourceName");
        var offset = args.Contains("searchOffset") ? (int)args.Number("searchOffset", -1, int.MaxValue) : 0;
        var id = FindSceneItemId(scene.Handle, sourceName, offset);
        if (id is null)
        {
            throw new RequestFailure(EngineStatus.ResourceNotFound, "No scene items were found in the specified scene by that name or offset.");
        }

        return new JsonObject { ["sceneItemId"] = id.Value };
    }

    /// <summary>
    /// Like obs-websocket: the first item showing the source after skipping <paramref name="offset"/> matches, or the
    /// last match when the offset is -1. Items are searched from the bottom up.
    /// </summary>
    private static long? FindSceneItemId(nint scene, string sourceName, int offset)
    {
        long? found = null;
        var remaining = offset;
        var items = ObsEnum.SceneItems(scene);
        try
        {
            foreach (var item in items)
            {
                if (ObsObjects.Name(Obs.obs_sceneitem_get_source(item)) != sourceName)
                {
                    continue;
                }

                if (remaining > 0)
                {
                    remaining--;
                    continue;
                }

                found = Obs.obs_sceneitem_get_id(item);
                if (remaining == 0)
                {
                    break;
                }
            }
        }
        finally
        {
            ObsEnum.DisposeAll(items);
        }

        return found;
    }

    private JsonNode? GetSceneItemSource(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        var source = Obs.obs_sceneitem_get_source(item);
        return new JsonObject { ["sourceName"] = ObsObjects.Name(source), ["sourceUuid"] = ObsObjects.Uuid(source) };
    }

    private unsafe JsonNode? CreateSceneItem(RequestArgs args)
    {
        using var scene = args.Scene();
        using var source = args.Source("sourceName", "sourceUuid");
        if (scene.Handle == source.Handle)
        {
            throw new RequestFailure(EngineStatus.CannotAct, "You cannot create scene item of a scene within itself.");
        }

        var enabled = args.OptionalBool("sceneItemEnabled") ?? true;
        using var item = AtomicSceneItem.Add(source, Obs.obs_scene_from_source(scene), enabled);
        if (item.IsNull)
        {
            throw new RequestFailure(EngineStatus.ResourceCreationFailed, "Failed to create the scene item.");
        }

        return new JsonObject { ["sceneItemId"] = Obs.obs_sceneitem_get_id(item) };
    }

    private JsonNode? RemoveSceneItem(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOnly);
        Obs.obs_sceneitem_remove(item);
        return null;
    }

    private unsafe JsonNode? DuplicateSceneItem(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOnly);
        SceneRef destination;
        if (args.Contains("destinationSceneName") || args.Contains("destinationSceneUuid"))
        {
            using var destinationSource = args.Source("destinationSceneName", "destinationSceneUuid");
            if (Obs.obs_source_get_type(destinationSource) != ObsSourceType.Scene)
            {
                throw new RequestFailure(EngineStatus.InvalidResourceType, "The specified source is not a scene.");
            }

            if (Obs.obs_source_is_group(destinationSource))
            {
                throw new RequestFailure(EngineStatus.InvalidResourceType, "The specified source is not a scene. (Is group)");
            }

            destination = new SceneRef(Obs.obs_scene_get_ref(Obs.obs_scene_from_source(destinationSource)));
        }
        else
        {
            destination = new SceneRef(Obs.obs_scene_get_ref(Obs.obs_sceneitem_get_scene(item)));
        }

        using (destination)
        {
            if (destination.IsNull)
            {
                throw new RequestFailure(EngineStatus.RequestProcessingFailed, "The scene of that scene item couldn't be found.");
            }

            if (Obs.obs_sceneitem_is_group(item) && Obs.obs_sceneitem_get_scene(item) == destination.Handle)
            {
                throw new RequestFailure(EngineStatus.ResourceCreationFailed, "Scenes may only have one instance of a group.");
            }

            ObsTransformInfo transform;
            ObsSceneItemCrop crop;
            Obs.obs_sceneitem_get_info2(item, &transform);
            Obs.obs_sceneitem_get_crop(item, &crop);
            using var copy = AtomicSceneItem.Add(Obs.obs_sceneitem_get_source(item), destination.Handle, Obs.obs_sceneitem_visible(item), &transform, &crop);
            if (copy.IsNull)
            {
                throw new RequestFailure(EngineStatus.ResourceCreationFailed, "Failed to create the scene item.");
            }

            VerticalPicture.Copy(item, copy);
            return new JsonObject { ["sceneItemId"] = Obs.obs_sceneitem_get_id(copy) };
        }
    }

    private JsonNode? GetSceneItemTransform(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        return new JsonObject { ["sceneItemTransform"] = ObsObjects.Transform(item) };
    }

    private unsafe JsonNode? SetSceneItemTransform(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        var t = new RequestArgs(args.Object("sceneItemTransform"));
        ObsTransformInfo info;
        ObsSceneItemCrop crop;
        Obs.obs_sceneitem_get_info2(item, &info);
        Obs.obs_sceneitem_get_crop(item, &crop);
        var source = Obs.obs_sceneitem_get_source(item);
        TransformArgs.Apply(t, ref info, ref crop, Obs.obs_source_get_width(source), Obs.obs_source_get_height(source), out var transformChanged, out var cropChanged);

        if (!transformChanged && !cropChanged)
        {
            throw new RequestFailure(EngineStatus.CannotAct, "You have not provided any valid transform changes.");
        }

        if (transformChanged)
        {
            Obs.obs_sceneitem_set_info2(item, &info);
        }

        if (cropChanged)
        {
            Obs.obs_sceneitem_set_crop(item, &crop);
        }

        return null;
    }

    private JsonNode? GetSceneItemEnabled(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        return new JsonObject { ["sceneItemEnabled"] = Obs.obs_sceneitem_visible(item) };
    }

    private JsonNode? SetSceneItemEnabled(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        Obs.obs_sceneitem_set_visible(item, args.Bool("sceneItemEnabled"));
        return null;
    }

    private JsonNode? GetSceneItemLocked(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        return new JsonObject { ["sceneItemLocked"] = Obs.obs_sceneitem_locked(item) };
    }

    private JsonNode? SetSceneItemLocked(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        Obs.obs_sceneitem_set_locked(item, args.Bool("sceneItemLocked"));
        return null;
    }

    private JsonNode? GetSceneItemIndex(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        return new JsonObject { ["sceneItemIndex"] = Obs.obs_sceneitem_get_order_position(item) };
    }

    private JsonNode? GetSceneItemBlendMode(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        return new JsonObject { ["sceneItemBlendMode"] = ObsNames.Blending(Obs.obs_sceneitem_get_blending_mode(item)) };
    }

    private JsonNode? SetSceneItemBlendMode(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        if (!ObsNames.TryParseBlending(args.String("sceneItemBlendMode"), out var mode))
        {
            throw new RequestFailure(EngineStatus.InvalidRequestField, "The field sceneItemBlendMode is not a known blend mode.");
        }

        Obs.obs_sceneitem_set_blending_mode(item, mode);
        return null;
    }

    /// <summary>What an item keeps beyond OBS's standard requests: its scale filter and TikTok arrangement (null when it has none).</summary>
    private JsonNode? GetSceneItemExtras(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        return new JsonObject
        {
            ["sceneItemScaleFilter"] = ObsNames.ScaleFilter(Obs.obs_sceneitem_get_scale_filter(item)),
            ["sceneItemTikTok"] = VerticalPicture.ReadJson(item) is { } json ? JsonNode.Parse(json) : null,
        };
    }

    private JsonNode? SetSceneItemExtras(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        if (args.OptionalString("sceneItemScaleFilter") is { } filter)
        {
            if (!ObsNames.TryParseScaleFilter(filter, out var type))
            {
                throw new RequestFailure(EngineStatus.InvalidRequestField, "The field sceneItemScaleFilter is not a known scale filter.");
            }

            Obs.obs_sceneitem_set_scale_filter(item, type);
        }

        // Present but empty (or null) takes the arrangement off; missing leaves it alone.
        if (args.Data.TryGetProperty("sceneItemTikTok", out var tikTok))
        {
            VerticalPicture.WriteJson(item, tikTok.ValueKind == JsonValueKind.Object ? tikTok.GetRawText() : null);
        }

        return null;
    }

    private JsonNode? SetSceneItemIndex(RequestArgs args)
    {
        using var item = args.SceneItem(SceneFilter.SceneOrGroup);
        Obs.obs_sceneitem_set_order_position(item, (int)args.Number("sceneItemIndex", 0, 8192));
        return null;
    }
}
