using System.Text.Json.Nodes;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Requests;

/// <summary>libobs objects described the way obs-websocket 5 describes them in responses and events.</summary>
internal static unsafe class ObsObjects
{
    public static string Name(nint source) => Utf8.Read(Obs.obs_source_get_name(source));

    public static string Uuid(nint source) => Utf8.Read(Obs.obs_source_get_uuid(source));

    public static string Kind(nint source) => Utf8.Read(Obs.obs_source_get_id(source));

    public static string UnversionedKind(nint source) => Utf8.Read(Obs.obs_source_get_unversioned_id(source));

    public static bool HasAudio(nint source) => (Obs.obs_source_get_output_flags(source) & ObsConst.SourceAudio) != 0;

    /// <summary>The scene (or group) an item is in, as a source (borrowed).</summary>
    public static nint SceneSourceOf(nint item) => Obs.obs_scene_get_source(Obs.obs_sceneitem_get_scene(item));

    /// <summary>A number for JSON; obs-websocket writes values that aren't finite as null.</summary>
    public static JsonNode? Number(double value) => double.IsFinite(value) ? JsonValue.Create(value) : null;

    /// <summary>ObjectHelper::GetSceneItemTransform.</summary>
    public static JsonObject Transform(nint item)
    {
        ObsTransformInfo info;
        ObsSceneItemCrop crop;
        Obs.obs_sceneitem_get_info2(item, &info);
        Obs.obs_sceneitem_get_crop(item, &crop);
        var source = Obs.obs_sceneitem_get_source(item);
        return Transform(info, crop, Obs.obs_source_get_width(source), Obs.obs_source_get_height(source));
    }

    /// <summary>A transform that isn't (or isn't only) on an item, described like ObjectHelper::GetSceneItemTransform.</summary>
    public static JsonObject Transform(in ObsTransformInfo info, in ObsSceneItemCrop crop, float width, float height) => new()
    {
        ["sourceWidth"] = width,
        ["sourceHeight"] = height,
        ["positionX"] = Number(info.Pos.X),
        ["positionY"] = Number(info.Pos.Y),
        ["rotation"] = Number(info.Rot),
        ["scaleX"] = Number(info.Scale.X),
        ["scaleY"] = Number(info.Scale.Y),
        ["width"] = Number(info.Scale.X * width),
        ["height"] = Number(info.Scale.Y * height),
        ["alignment"] = info.Alignment,
        ["boundsType"] = ObsNames.Bounds(info.BoundsType),
        ["boundsAlignment"] = info.BoundsAlignment,
        ["boundsWidth"] = Number(info.Bounds.X),
        ["boundsHeight"] = Number(info.Bounds.Y),
        ["cropLeft"] = crop.Left,
        ["cropRight"] = crop.Right,
        ["cropTop"] = crop.Top,
        ["cropBottom"] = crop.Bottom,
        ["cropToBounds"] = info.CropToBounds != 0,
    };

    /// <summary>One entry of GetSceneItemList (ArrayHelper::GetSceneItemList).</summary>
    public static JsonObject SceneItem(nint item, int index)
    {
        var source = Obs.obs_sceneitem_get_source(item);
        var type = Obs.obs_source_get_type(source);
        return new JsonObject
        {
            ["sceneItemId"] = Obs.obs_sceneitem_get_id(item),
            ["sceneItemIndex"] = index,
            ["sceneItemEnabled"] = Obs.obs_sceneitem_visible(item),
            ["sceneItemLocked"] = Obs.obs_sceneitem_locked(item),
            ["sceneItemTransform"] = Transform(item),
            ["sceneItemBlendMode"] = ObsNames.Blending(Obs.obs_sceneitem_get_blending_mode(item)),
            ["sourceName"] = Name(source),
            ["sourceUuid"] = Uuid(source),
            ["sourceType"] = ObsNames.SourceType(type),
            ["inputKind"] = type == ObsSourceType.Input ? Kind(source) : null,
            ["isGroup"] = type == ObsSourceType.Scene ? Obs.obs_source_is_group(source) : null,
        };
    }

    /// <summary>A scene's items, bottom first; <paramref name="basic"/> gives only ids and positions.</summary>
    public static JsonArray SceneItems(nint scene, bool basic = false)
    {
        var items = ObsEnum.SceneItems(scene);
        try
        {
            var list = new JsonArray();
            for (var i = 0; i < items.Count; i++)
            {
                list.Add((JsonNode)(basic
                    ? new JsonObject { ["sceneItemId"] = Obs.obs_sceneitem_get_id(items[i]), ["sceneItemIndex"] = i }
                    : SceneItem(items[i], i)));
            }

            return list;
        }
        finally
        {
            ObsEnum.DisposeAll(items);
        }
    }

    /// <summary>One entry of GetInputList.</summary>
    public static JsonObject InputListEntry(nint source) => new()
    {
        ["inputName"] = Name(source),
        ["inputUuid"] = Uuid(source),
        ["inputKind"] = Kind(source),
        ["unversionedInputKind"] = UnversionedKind(source),
        ["inputKindCaps"] = Obs.obs_source_get_output_flags(source),
    };

    /// <summary>The InputCreated event's data.</summary>
    public static JsonObject InputCreated(nint source)
    {
        var entry = InputListEntry(source);
        entry["inputSettings"] = ObsJson.SourceSettings(source);
        entry["defaultInputSettings"] = ObsJson.DefaultSettings(Kind(source));
        return entry;
    }

    /// <summary>One entry of GetSourceFilterList.</summary>
    public static JsonObject Filter(nint filter, int index) => new()
    {
        ["filterEnabled"] = Obs.obs_source_enabled(filter),
        ["filterIndex"] = index,
        ["filterKind"] = Kind(filter),
        ["filterName"] = Name(filter),
        ["filterSettings"] = ObsJson.SourceSettings(filter),
    };

    /// <summary>A source's filters, in the order they're applied.</summary>
    public static JsonArray Filters(nint source)
    {
        var filters = ObsEnum.Filters(source);
        try
        {
            var list = new JsonArray();
            for (var i = 0; i < filters.Count; i++)
            {
                list.Add((JsonNode)Filter(filters[i], i));
            }

            return list;
        }
        finally
        {
            ObsEnum.DisposeAll(filters);
        }
    }

    /// <summary>The volume fields of GetInputVolume and InputVolumeChanged.</summary>
    public static (double Mul, double Db) Volume(float mul) => (mul, ObsNames.DbForJson(ObsNames.MulToDb(mul)));
}
