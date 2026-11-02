using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;

namespace StreamStudio.Engine.Session;

internal sealed partial class EngineSession
{
    private void RegisterProperties()
    {
        _router.Add("GetSourcePropertiesForm", GetSourcePropertiesForm);
        _router.Add("PressInputPropertiesButton", PressInputPropertiesButton, RouteFlags.Mutates);
        _router.Add("PressSourceFilterPropertiesButton", PressSourceFilterPropertiesButton, RouteFlags.Mutates);
    }

    private JsonNode? GetSourcePropertiesForm(RequestArgs args)
    {
        using var source = args.Source("sourceName", "sourceUuid");
        if (args.OptionalString("filterName") is { Length: > 0 } filterName)
        {
            using var filter = new SourceRef(Obs.obs_source_get_filter_by_name(source, filterName));
            if (filter.IsNull)
            {
                throw new RequestFailure(EngineStatus.ResourceNotFound, "Unable to find a filter by that name.");
            }

            return BuildPropertiesForm(source, filter, filterName);
        }

        return BuildPropertiesForm(source, 0, null);
    }

    private JsonNode? PressInputPropertiesButton(RequestArgs args)
    {
        using var source = args.Source("sourceName", "sourceUuid");
        PressPropertyButton(source, args.String("propertyName"));
        return null;
    }

    private JsonNode? PressSourceFilterPropertiesButton(RequestArgs args)
    {
        var (source, filter) = args.Filter();
        using (source)
        using (filter)
        {
            PressPropertyButton(filter, args.String("propertyName"));
        }

        return null;
    }

    private static unsafe JsonObject BuildPropertiesForm(nint source, nint filter, string? filterName)
    {
        var target = filter != 0 ? filter : source;
        var kind = ObsObjects.Kind(target);
        var current = ObsJson.SourceSettings(target);
        var defaults = ObsJson.DefaultSettings(kind);
        using var currentData = ObsJson.ToData(current);
        var props = Obs.obs_source_properties(target);
        try
        {
            if (props != 0)
            {
                Obs.obs_properties_apply_settings(props, currentData);
            }

            return new JsonObject
            {
                ["sourceName"] = ObsObjects.Name(source),
                ["filterName"] = filterName,
                ["kind"] = kind,
                ["displayName"] = CleanLabel(Utf8.ReadOrNull(Obs.obs_source_get_display_name(kind)) ?? kind),
                ["settings"] = current,
                ["defaults"] = defaults,
                ["properties"] = PropertiesArray(props, current, defaults),
            };
        }
        finally
        {
            if (props != 0)
            {
                Obs.obs_properties_destroy(props);
            }
        }
    }

    private static unsafe void PressPropertyButton(nint source, string propertyName)
    {
        var props = Obs.obs_source_properties(source);
        try
        {
            if (props == 0)
            {
                throw new RequestFailure(EngineStatus.ResourceNotFound, "This source has no settings buttons.");
            }

            using var settings = new DataRef(Obs.obs_source_get_settings(source));
            Obs.obs_properties_apply_settings(props, settings);
            var property = Obs.obs_properties_get(props, propertyName);
            if (property == 0 || Obs.obs_property_get_type(property) != ObsPropertyType.Button)
            {
                throw new RequestFailure(EngineStatus.ResourceNotFound, "Unable to find a button by that name.");
            }

            Obs.obs_property_button_clicked(property, props, source);
        }
        finally
        {
            if (props != 0)
            {
                Obs.obs_properties_destroy(props);
            }
        }
    }

    private static unsafe JsonArray PropertiesArray(nint props, JsonObject current, JsonObject defaults)
    {
        var array = new JsonArray();
        if (props == 0)
        {
            return array;
        }

        for (var property = Obs.obs_properties_first(props); property != 0; Obs.obs_property_next(&property))
        {
            if (PropertyJson(property, current, defaults) is { } json)
            {
                array.Add((JsonNode)json);
            }
        }

        return array;
    }

    private static JsonObject? PropertyJson(nint property, JsonObject current, JsonObject defaults)
    {
        var name = Utf8.Read(Obs.obs_property_name(property));
        if (string.Equals(name, "url", StringComparison.Ordinal))
        {
            return null;
        }

        var type = Obs.obs_property_get_type(property);
        var json = new JsonObject
        {
            ["name"] = name,
            ["label"] = CleanLabel(Utf8.ReadOrNull(Obs.obs_property_description(property)) ?? name),
            ["type"] = TypeName(type),
            ["visible"] = Obs.obs_property_visible(property),
            ["enabled"] = Obs.obs_property_enabled(property),
        };
        if (current[name] is { } value) json["value"] = value.DeepClone();
        if (defaults[name] is { } fallback) json["defaultValue"] = fallback.DeepClone();

        switch (type)
        {
            case ObsPropertyType.Int:
                json["min"] = Obs.obs_property_int_min(property);
                json["max"] = Obs.obs_property_int_max(property);
                json["step"] = Obs.obs_property_int_step(property);
                json["suffix"] = Utf8.ReadOrNull(Obs.obs_property_int_suffix(property));
                json["slider"] = Obs.obs_property_int_type(property) == ObsNumberType.Slider;
                break;
            case ObsPropertyType.Float:
                json["min"] = ObsObjects.Number(Obs.obs_property_float_min(property));
                json["max"] = ObsObjects.Number(Obs.obs_property_float_max(property));
                json["step"] = ObsObjects.Number(Obs.obs_property_float_step(property));
                json["suffix"] = Utf8.ReadOrNull(Obs.obs_property_float_suffix(property));
                json["slider"] = Obs.obs_property_float_type(property) == ObsNumberType.Slider;
                break;
            case ObsPropertyType.Text:
                var textType = Obs.obs_property_text_type(property);
                json["password"] = textType == ObsTextType.Password;
                json["multiline"] = textType == ObsTextType.Multiline;
                json["info"] = textType == ObsTextType.Info;
                json["infoType"] = Obs.obs_property_text_info_type(property).ToString();
                break;
            case ObsPropertyType.Path:
                json["pathType"] = Obs.obs_property_path_type(property).ToString();
                json["filter"] = Utf8.ReadOrNull(Obs.obs_property_path_filter(property));
                json["defaultPath"] = Utf8.ReadOrNull(Obs.obs_property_path_default_path(property));
                break;
            case ObsPropertyType.List:
                json["listType"] = Obs.obs_property_list_type(property).ToString();
                json["listFormat"] = Obs.obs_property_list_format(property).ToString();
                json["items"] = ListItems(property);
                break;
            case ObsPropertyType.EditableList:
                json["listType"] = Obs.obs_property_editable_list_type(property).ToString();
                json["filter"] = Utf8.ReadOrNull(Obs.obs_property_editable_list_filter(property));
                json["defaultPath"] = Utf8.ReadOrNull(Obs.obs_property_editable_list_default_path(property));
                break;
            case ObsPropertyType.Group:
                var groupType = Obs.obs_property_group_type(property);
                json["checkable"] = groupType == ObsGroupType.Checkable;
                json["checked"] = groupType != ObsGroupType.Checkable || Obs.obs_property_group_checked(property);
                json["children"] = PropertiesArray(Obs.obs_property_group_content(property), current, defaults);
                break;
        }

        return json;
    }

    private static JsonArray ListItems(nint property)
    {
        var items = new JsonArray();
        var format = Obs.obs_property_list_format(property);
        var count = Obs.obs_property_list_item_count(property);
        for (nuint i = 0; i < count; i++)
        {
            items.Add((JsonNode)new JsonObject
            {
                ["name"] = CleanLabel(Utf8.ReadOrNull(Obs.obs_property_list_item_name(property, i)) ?? string.Empty),
                ["enabled"] = !Obs.obs_property_list_item_disabled(property, i),
                ["value"] = format switch
                {
                    ObsComboFormat.String => (JsonNode?)Utf8.ReadOrNull(Obs.obs_property_list_item_string(property, i)),
                    ObsComboFormat.Int => Obs.obs_property_list_item_int(property, i),
                    ObsComboFormat.Float => ObsObjects.Number(Obs.obs_property_list_item_float(property, i)),
                    ObsComboFormat.Bool => Obs.obs_property_list_item_bool(property, i),
                    _ => null,
                },
            });
        }

        return items;
    }

    private static string TypeName(ObsPropertyType type) => type switch
    {
        ObsPropertyType.Bool => "bool",
        ObsPropertyType.Int => "int",
        ObsPropertyType.Float => "float",
        ObsPropertyType.Text => "text",
        ObsPropertyType.Path => "path",
        ObsPropertyType.List => "list",
        ObsPropertyType.Color => "color",
        ObsPropertyType.ColorAlpha => "color-alpha",
        ObsPropertyType.Font => "font",
        ObsPropertyType.FrameRate => "frame-rate",
        ObsPropertyType.EditableList => "editable-list",
        ObsPropertyType.Group => "group",
        ObsPropertyType.Button => "button",
        _ => "unknown",
    };

    private static string CleanLabel(string value) => value.Replace("OBS", "Stream Studio", StringComparison.OrdinalIgnoreCase);
}
