using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Secrets;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Session;

/// <summary>Input requests: creating, naming and configuring sources, and their audio (mute, volume, listening in).</summary>
internal sealed partial class EngineSession
{
    private void RegisterInputs()
    {
        _router.Add("GetInputList", GetInputList);
        _router.Add("GetInputKindList", GetInputKindList);
        _router.Add("GetSpecialInputs", GetSpecialInputs);
        _router.Add("CreateInput", CreateInput, RouteFlags.Mutates);
        _router.Add("RemoveInput", RemoveInput, RouteFlags.Mutates);
        _router.Add("SetInputName", SetInputName, RouteFlags.Mutates);
        _router.Add("GetInputDefaultSettings", GetInputDefaultSettings);
        _router.Add("GetInputSettings", GetInputSettings);
        _router.Add("SetInputSettings", SetInputSettings, RouteFlags.Mutates);
        _router.Add("GetInputMute", GetInputMute);
        _router.Add("SetInputMute", SetInputMute, RouteFlags.Mutates);
        _router.Add("ToggleInputMute", ToggleInputMute, RouteFlags.Mutates);
        _router.Add("GetInputVolume", GetInputVolume);
        _router.Add("SetInputVolume", SetInputVolume, RouteFlags.Mutates);
        _router.Add("GetInputAudioMonitorType", GetInputAudioMonitorType);
        _router.Add("SetInputAudioMonitorType", SetInputAudioMonitorType, RouteFlags.Mutates);
        _router.Add("GetInputPropertiesListPropertyItems", GetInputPropertiesListPropertyItems);
        if (string.Equals(Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_DSHOW_BUSY_HOOK"), "1", StringComparison.Ordinal))
        {
            _router.Add("EngineTestInjectDShowBusy", EngineTestInjectDShowBusy);
            _router.Add("EngineTestDShowBusyReopenCount", _ => new JsonObject { ["count"] = _testReactivateRequests });
        }
    }

    private JsonNode? EngineTestInjectDShowBusy(RequestArgs args)
    {
        var source = args.String("sourceName");
        EngineLog.Current.Warn("libobs", $"{source}: HDevice::ConnectFilters: RenderStream failed (0x800705AA): Insufficient system resources exist to complete the requested service.");
        return null;
    }

    private JsonNode? GetInputList(RequestArgs args)
    {
        var kind = args.OptionalString("inputKind");
        var inputs = new JsonArray();
        var sources = ObsEnum.Sources();
        try
        {
            foreach (var source in sources)
            {
                if (Obs.obs_source_get_type(source) == ObsSourceType.Input && (kind is null || ObsObjects.Kind(source) == kind))
                {
                    inputs.Add((JsonNode)ObsObjects.InputListEntry(source));
                }
            }
        }
        finally
        {
            ObsEnum.DisposeAll(sources);
        }

        return new JsonObject { ["inputs"] = inputs };
    }

    private JsonNode? GetInputKindList(RequestArgs args)
    {
        var unversioned = args.OptionalBool("unversioned") ?? false;
        var kinds = new JsonArray();
        var listed = InputKinds(unversioned);
        if (FakeDevicesOn)
        {
            listed.AddRange(FakeDevices.Kinds.Where(kind => !listed.Contains(kind, StringComparer.Ordinal)));
        }

        foreach (var kind in listed)
        {
            kinds.Add((JsonNode?)kind);
        }

        return new JsonObject { ["inputKinds"] = kinds };
    }

    /// <summary>The kinds of input that can be created (as obs-websocket lists them: disabled ones left out).</summary>
    internal static unsafe List<string> InputKinds(bool unversioned = false)
    {
        var kinds = new List<string>();
        nint id = 0, unversionedId = 0;
        for (nuint i = 0; Obs.obs_enum_input_types2(i, &id, &unversionedId); i++)
        {
            var kind = Utf8.Read(id);
            if ((Obs.obs_get_source_output_flags(kind) & ObsConst.SourceCapDisabled) != 0)
            {
                continue;
            }

            kinds.Add(unversioned ? Utf8.Read(unversionedId) : kind);
        }

        return kinds;
    }

    private JsonNode? GetSpecialInputs(RequestArgs args)
    {
        static string? Channel(uint channel)
        {
            using var source = new SourceRef(Obs.obs_get_output_source(channel));
            return source.IsNull ? null : ObsObjects.Name(source);
        }

        return new JsonObject
        {
            ["desktop1"] = Channel(1),
            ["desktop2"] = Channel(2),
            ["mic1"] = Channel(3),
            ["mic2"] = Channel(4),
            ["mic3"] = Channel(5),
            ["mic4"] = Channel(6),
        };
    }

    private unsafe JsonNode? CreateInput(RequestArgs args)
    {
        using var scene = args.Scene();
        var name = args.String("inputName");
        var kind = args.String("inputKind");
        ThrowIfNameTaken(name, "A source already exists by that input name.");
        if (!InputKinds().Contains(kind) && !(FakeDevicesOn && FakeDevices.Kinds.Contains(kind, StringComparer.Ordinal)))
        {
            throw new RequestFailure(EngineStatus.InvalidInputKind,
                "Your specified input kind is not supported by OBS. Check that your specified kind is properly versioned and that any necessary plugins are loaded.");
        }

        var enabled = args.OptionalBool("sceneItemEnabled") ?? true;
        var settingsElement = args.OptionalObject("inputSettings", allowEmpty: true);
        var settingsJson = settingsElement is { } element ? JsonNode.Parse(element.GetRawText())!.AsObject() : null;
        if (settingsJson is not null && string.Equals(kind, "browser_source", StringComparison.Ordinal))
        {
            PrepareBrowserSettingsForUpdate(settingsJson);
        }

        using var settings = settingsJson is { } json ? ObsJson.ToData(json) : default;
        using var input = new SourceRef(Obs.obs_source_create(kind, name, settings.Handle, 0));
        if (input.IsNull)
        {
            throw new RequestFailure(EngineStatus.ResourceCreationFailed, "Creation of the input or scene item failed.");
        }

        if ((Obs.obs_source_get_output_flags(input) & ObsConst.SourceMonitorByDefault) != 0)
        {
            Obs.obs_source_set_monitoring_type(input, ObsMonitoringType.MonitorOnly);
        }

        using var item = AtomicSceneItem.Add(input, Obs.obs_scene_from_source(scene), enabled);
        if (item.IsNull)
        {
            Obs.obs_source_remove(input);
            throw new RequestFailure(EngineStatus.ResourceCreationFailed, "Creation of the input or scene item failed.");
        }

        return new JsonObject { ["inputUuid"] = ObsObjects.Uuid(input), ["sceneItemId"] = Obs.obs_sceneitem_get_id(item) };
    }

    private JsonNode? RemoveInput(RequestArgs args)
    {
        using var input = args.Input();
        var name = ObsObjects.Name(input);
        Obs.obs_source_remove(input);
        ForgetFrameFeedInput(name);
        return null;
    }

    private JsonNode? SetInputName(RequestArgs args)
    {
        using var input = args.Input();
        var newName = args.String("newInputName");
        ThrowIfNameTaken(newName, "A source already exists by that new input name.");
        var name = ObsObjects.Name(input);
        Obs.obs_source_set_name(input, newName);
        RenameFrameFeedInput(name, newName);
        return null;
    }

    private JsonNode? GetInputDefaultSettings(RequestArgs args)
    {
        var kind = args.String("inputKind");
        if (!InputKinds().Contains(kind))
        {
            throw new RequestFailure(EngineStatus.InvalidInputKind, string.Empty);
        }

        return new JsonObject { ["defaultInputSettings"] = ObsJson.DefaultSettings(kind) };
    }

    private JsonNode? GetInputSettings(RequestArgs args)
    {
        using var input = args.Input();
        var kind = ObsObjects.Kind(input);
        var settings = ObsJson.SourceSettings(input);
        if (string.Equals(kind, "browser_source", StringComparison.Ordinal))
        {
            settings = WebAddressSecrets.HidePrivateSettingsForApp(settings);
        }

        return new JsonObject { ["inputSettings"] = settings, ["inputKind"] = kind };
    }

    private JsonNode? SetInputSettings(RequestArgs args)
    {
        using var input = args.Input();
        var json = JsonNode.Parse(args.Object("inputSettings", allowEmpty: true).GetRawText())!.AsObject();
        if (json.ContainsKey("synchronous_activate"))
        {
            _testReactivateRequests++;
        }
        if (string.Equals(ObsObjects.Kind(input), "browser_source", StringComparison.Ordinal))
        {
            PrepareBrowserSettingsForUpdate(json);
        }

        var overlay = args.OptionalBool("overlay") ?? true;
        using var settings = ObsJson.ToData(json);
        if (overlay)
        {
            // Applies the new settings on top of the existing ones.
            Obs.obs_source_update(input, settings);
        }
        else
        {
            // Clears her settings (leaving the defaults) and then applies the new ones.
            Obs.obs_source_reset_settings(input, settings);
        }

        return null;
    }

    private static void PrepareBrowserSettingsForUpdate(JsonObject json)
    {
        var privateUnchanged = json["ss_url_private"]?.GetValue<bool>() == true &&
            json["url"]?.GetValue<string>() is "";
        if (privateUnchanged)
        {
            json.Remove("url");
        }
        else if (json["url"]?.GetValue<string>() is { Length: > 0 } url && WebAddressSecrets.IsPrivateUrl(url))
        {
            EngineLog.Current.Masker.Register(url);
        }

        json.Remove("ss_secret_url");
        json.Remove("ss_url_private");
        json.Remove("ss_url_label");
        json.Remove("ss_url_error");
    }

    private static SourceRef AudioInput(RequestArgs args)
    {
        var input = args.Input();
        if (!ObsObjects.HasAudio(input))
        {
            input.Dispose();
            throw new RequestFailure(EngineStatus.InvalidResourceState, "The specified input does not support audio.");
        }

        return input;
    }

    private JsonNode? GetInputMute(RequestArgs args)
    {
        using var input = AudioInput(args);
        return new JsonObject { ["inputMuted"] = Obs.obs_source_muted(input) };
    }

    private JsonNode? SetInputMute(RequestArgs args)
    {
        using var input = AudioInput(args);
        Obs.obs_source_set_muted(input, args.Bool("inputMuted"));
        return null;
    }

    private JsonNode? ToggleInputMute(RequestArgs args)
    {
        using var input = AudioInput(args);
        var muted = !Obs.obs_source_muted(input);
        Obs.obs_source_set_muted(input, muted);
        return new JsonObject { ["inputMuted"] = muted };
    }

    private JsonNode? GetInputVolume(RequestArgs args)
    {
        using var input = AudioInput(args);
        var (mul, db) = ObsObjects.Volume(Obs.obs_source_get_volume(input));
        return new JsonObject { ["inputVolumeMul"] = mul, ["inputVolumeDb"] = db };
    }

    private JsonNode? SetInputVolume(RequestArgs args)
    {
        using var input = args.Input();
        var hasMul = args.Contains("inputVolumeMul");
        var hasDb = args.Contains("inputVolumeDb");
        var mul = hasMul ? args.Number("inputVolumeMul", 0, 20) : 0;
        var db = hasDb ? args.Number("inputVolumeDb", -100, 26) : 0;
        if (hasMul && hasDb)
        {
            throw new RequestFailure(EngineStatus.TooManyRequestFields, "You may only specify one volume field.");
        }

        if (!hasMul && !hasDb)
        {
            throw new RequestFailure(EngineStatus.MissingRequestField, "You must specify one volume field.");
        }

        Obs.obs_source_set_volume(input, hasMul ? (float)mul : ObsNames.DbToMul((float)db));
        return null;
    }

    private JsonNode? GetInputAudioMonitorType(RequestArgs args)
    {
        using var input = AudioInput(args);
        return new JsonObject { ["monitorType"] = ObsNames.Monitoring(Obs.obs_source_get_monitoring_type(input)) };
    }

    private JsonNode? SetInputAudioMonitorType(RequestArgs args)
    {
        using var input = AudioInput(args);
        var text = args.String("monitorType");
        if (!ObsNames.TryParseMonitoring(text, out var type))
        {
            throw new RequestFailure(EngineStatus.InvalidRequestField, "The field `monitorType` has an invalid value.");
        }

        Obs.obs_source_set_monitoring_type(input, type);
        return null;
    }

    private static readonly bool FakeDevicesOn = FakeDevices.Enabled(Environment.GetEnvironmentVariable);

    private JsonNode? GetInputPropertiesListPropertyItems(RequestArgs args)
    {
        using var input = args.Input();
        var propertyName = args.String("propertyName");
        if (FakeDevicesOn && FakeDevices.Items(ObsObjects.Kind(input), propertyName) is { } fake)
        {
            return new JsonObject { ["propertyItems"] = fake };
        }

        var properties = Obs.obs_source_properties(input);
        try
        {
            var property = properties == 0 ? 0 : Obs.obs_properties_get(properties, propertyName);
            if (property == 0)
            {
                throw new RequestFailure(EngineStatus.ResourceNotFound, "Unable to find a property by that name.");
            }

            if (Obs.obs_property_get_type(property) != ObsPropertyType.List)
            {
                throw new RequestFailure(EngineStatus.InvalidResourceType, "The property found is not a list.");
            }

            var items = new JsonArray();
            var format = Obs.obs_property_list_format(property);
            var count = Obs.obs_property_list_item_count(property);
            for (nuint i = 0; i < count; i++)
            {
                items.Add((JsonNode)new JsonObject
                {
                    ["itemName"] = Utf8.ReadOrNull(Obs.obs_property_list_item_name(property, i)),
                    ["itemEnabled"] = !Obs.obs_property_list_item_disabled(property, i),
                    ["itemValue"] = format switch
                    {
                        ObsComboFormat.String => (JsonNode?)Utf8.ReadOrNull(Obs.obs_property_list_item_string(property, i)),
                        ObsComboFormat.Int => (JsonNode?)Obs.obs_property_list_item_int(property, i),
                        _ => null,
                    },
                });
            }

            return new JsonObject { ["propertyItems"] = items };
        }
        finally
        {
            if (properties != 0)
            {
                Obs.obs_properties_destroy(properties);
            }
        }
    }
}
